using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Mdns;

/// <summary>Answers to one name over mDNS (RFC 6762), so that the stack has an address on the local network without DNS.</summary>
public sealed partial class MdnsResponder(IOptions<MdnsOptions> options, ILogger<MdnsResponder> logger, TimeProvider clock)
{
    public const int MdnsPort = 5353;

    private const uint Ttl = 120;

    /// <summary>A querier that does not speak mDNS caches for a few seconds only, since it never sees the goodbye (RFC 6762, 6.7).</summary>
    private const uint LegacyTtl = 10;

    private static readonly IPAddress Group = IPAddress.Parse("224.0.0.251");
    private static readonly TimeSpan MulticastGap = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan RefreshEvery = TimeSpan.FromMinutes(1);

    /// <summary>At boot the container can be up before the LAN interface has its address.</summary>
    private static readonly TimeSpan RetryWithoutInterfaces = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan SettleAfterChange = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ConflictWarningGap = TimeSpan.FromMinutes(5);

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var name = settings.Hostname.TrimEnd('.').ToLowerInvariant();
        var fixedAddress = FixedAddress(settings.Address);
        if (fixedAddress is null && !string.IsNullOrWhiteSpace(settings.Address) && settings.Address.Trim() != "0.0.0.0")
        {
            Log.AddressIgnored(logger, settings.Address);
        }

        using var socket = OpenSocket(settings.Port);
        var lan = new Interfaces(socket, logger);
        lan.Refresh();
        if (lan.Entries.Count == 0)
        {
            Log.NoInterfaces(logger, name);
        }
        else
        {
            var address = fixedAddress?.ToString() ?? "the address of each interface";
            var interfaces = string.Join(", ", lan.Entries.Select(e => $"{e.Name} {e.Address}"));
            Log.Listening(logger, name, address, interfaces);
        }

        using var session = new Session(socket, lan, name, fixedAddress, logger, clock);
        // One token for both loops, so that neither outlives the socket when the other fails.
        using var loops = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var receiving = session.ReceiveAsync(loops.Token);
        var refreshing = session.RefreshLoopAsync(loops.Token);
        try
        {
            await session.ProbeAsync(loops.Token).ConfigureAwait(false);
            await session.AnnounceAsync(Ttl, loops.Token).ConfigureAwait(false);
            await Task.Delay(MulticastGap, clock, loops.Token).ConfigureAwait(false);
            await session.AnnounceAsync(Ttl, loops.Token).ConfigureAwait(false);
            await Task.WhenAny(receiving, refreshing).ConfigureAwait(false);
            await loops.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(receiving, refreshing).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
        finally
        {
            await loops.CancelAsync().ConfigureAwait(false);
        }

        // Goodbye: a TTL of zero makes every cache drop the name now instead of two minutes from now.
        using var grace = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            await session.AnnounceAsync(0, grace.Token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
        }
    }

    private static IPAddress? FixedAddress(string? setting) =>
        string.IsNullOrWhiteSpace(setting) || !IPAddress.TryParse(setting, out var address) || address.Equals(IPAddress.Any) ? null : address;

    private static Socket OpenSocket(int port)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            // avahi-daemon and systemd-resolved hold 5353 with address and port reuse, and so must this one to live beside them.
            // On Linux .NET sets SO_REUSEPORT along with SO_REUSEADDR for this option; a raw option number is refused there.
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            if (OperatingSystem.IsWindows())
            {
                // SIO_UDP_CONNRESET off: a querier that closed its port would otherwise fail the next receive on this socket.
                socket.IOControl(unchecked((int)0x9800000C), [0, 0, 0, 0], null);
            }

            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, 255);
            // Loopback on: with it off, no socket on this host, the host's own resolver included, would see the multicast answers.
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastLoopback, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, port));
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Which interfaces are in the mDNS group. The kernel forgets a membership with the interface it was made on, so
    /// one that went away is forgotten here too: remembered by its address alone, an interface that came back with
    /// the address it had would never be joined again and the name would go quiet on that network.
    /// </summary>
    internal sealed class Memberships(Func<MdnsInterface, bool> join)
    {
        private readonly HashSet<(int Index, IPAddress Address)> joined = [];

        /// <returns>The interfaces joined by this call.</returns>
        public List<MdnsInterface> Update(IReadOnlyList<MdnsInterface> present)
        {
            joined.IntersectWith(present.Select(e => (e.Index, e.Address)));
            var fresh = new List<MdnsInterface>();
            foreach (var entry in present)
            {
                if (!joined.Contains((entry.Index, entry.Address)) && join(entry))
                {
                    joined.Add((entry.Index, entry.Address));
                    fresh.Add(entry);
                }
            }

            return fresh;
        }
    }

    internal sealed record MdnsInterface(int Index, string Name, IPAddress Address, IPAddress? Mask)
    {
        public bool OnSameNetwork(IPAddress remote)
        {
            if (Mask is null || remote.AddressFamily != AddressFamily.InterNetwork)
            {
                return false;
            }

            Span<byte> own = stackalloc byte[4];
            Span<byte> mask = stackalloc byte[4];
            Span<byte> other = stackalloc byte[4];
            Address.TryWriteBytes(own, out _);
            Mask.TryWriteBytes(mask, out _);
            remote.TryWriteBytes(other, out _);
            for (var i = 0; i < 4; i++)
            {
                if ((own[i] & mask[i]) != (other[i] & mask[i]))
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>
    /// A query that came by multicast is from this link by nature. One sent straight to this host is answered only
    /// when it comes from the host itself or from a network an interface is on (RFC 6762, 11): otherwise anybody who
    /// can reach the port could have an answer sent to an address of their choosing.
    /// </summary>
    internal static bool FromThisLink(IPAddress source, bool viaMulticast, IReadOnlyList<MdnsInterface> interfaces) =>
        viaMulticast || IPAddress.IsLoopback(source) || interfaces.Any(e => e.OnSameNetwork(source));

    /// <summary>The host's IPv4 interfaces, each joined to the mDNS group.</summary>
    private sealed class Interfaces
    {
        private readonly Memberships memberships;

        public Interfaces(Socket socket, ILogger logger) => memberships = new Memberships(entry =>
        {
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership, new MulticastOption(Group, entry.Address));
                return true;
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.AddressAlreadyInUse)
            {
                // The address left and came back while its interface stayed: the kernel still has the membership.
                return true;
            }
            catch (SocketException ex)
            {
                Log.JoinFailed(logger, entry.Name, entry.Address, ex.Message);
                return false;
            }
        });

        public List<MdnsInterface> Entries { get; private set; } = [];

        /// <returns>The interfaces that are new since the last look and now listen.</returns>
        public List<MdnsInterface> Refresh()
        {
            var entries = new List<MdnsInterface>();
            foreach (var nic in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback || !nic.SupportsMulticast)
                {
                    continue;
                }

                var properties = nic.GetIPProperties();
                int index;
                try
                {
                    index = properties.GetIPv4Properties().Index;
                }
                catch (NetworkInformationException)
                {
                    continue;
                }

                foreach (var unicast in properties.UnicastAddresses)
                {
                    if (unicast.Address.AddressFamily == AddressFamily.InterNetwork)
                    {
                        entries.Add(new MdnsInterface(index, nic.Name, unicast.Address, unicast.IPv4Mask));
                    }
                }
            }

            var fresh = memberships.Update(entries);
            Entries = entries;
            return fresh;
        }

        /// <summary>The address that reaches the querier: on its own network first, then the interface the query came in on.</summary>
        public MdnsInterface? ForQuerier(IPAddress remote, int arrivalInterface)
        {
            var entries = Entries;
            return entries.Find(e => e.OnSameNetwork(remote)) ?? entries.Find(e => e.Index == arrivalInterface) ?? (entries.Count > 0 ? entries[0] : null);
        }

        public bool Owns(IPAddress address) => Entries.Exists(e => e.Address.Equals(address));
    }

    private sealed class Session(Socket socket, Interfaces lan, string name, IPAddress? fixedAddress, ILogger logger, TimeProvider clock) : IDisposable
    {
        private static readonly IPEndPoint GroupEndpoint = new(Group, MdnsPort);
        private static readonly IPEndPoint AnyEndpoint = new(IPAddress.Any, 0);

        private readonly SemaphoreSlim sending = new(1, 1);
        private readonly SemaphoreSlim addressesChanged = new(0);
        private readonly Dictionary<(int Interface, ushort Type), long> lastMulticast = [];
        private long? lastConflictWarning;

        public void Dispose()
        {
            sending.Dispose();
            addressesChanged.Dispose();
        }

        /// <summary>Looks for interfaces that came or went, on a change of addresses and once a minute, and announces the name on new ones. It needs no traffic: a container that starts before the LAN interface has its address would otherwise never join it.</summary>
        public async Task RefreshLoopAsync(CancellationToken cancellationToken)
        {
            NetworkAddressChangedEventHandler onChange = (_, _) => addressesChanged.Release();
            NetworkChange.NetworkAddressChanged += onChange;
            try
            {
                while (true)
                {
                    var wait = lan.Entries.Count == 0 ? RetryWithoutInterfaces : RefreshEvery;
                    if (await addressesChanged.WaitAsync(wait, cancellationToken).ConfigureAwait(false))
                    {
                        // Addresses come in bursts; one look after the burst.
                        await Task.Delay(SettleAfterChange, clock, cancellationToken).ConfigureAwait(false);
                        while (addressesChanged.CurrentCount > 0)
                        {
                            await addressesChanged.WaitAsync(cancellationToken).ConfigureAwait(false);
                        }
                    }

                    foreach (var entry in lan.Refresh())
                    {
                        await AnnounceOnAsync(entry, Ttl, cancellationToken).ConfigureAwait(false);
                    }
                }
            }
            finally
            {
                NetworkChange.NetworkAddressChanged -= onChange;
            }
        }

        public async Task ReceiveAsync(CancellationToken cancellationToken)
        {
            var buffer = new byte[9000];
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                SocketReceiveMessageFromResult received;
                try
                {
                    received = await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, AnyEndpoint, cancellationToken).ConfigureAwait(false);
                }
                catch (SocketException ex)
                {
                    Log.ReceiveFailed(logger, ex.Message);
                    continue;
                }

                if (received.RemoteEndPoint is IPEndPoint remote)
                {
                    var viaMulticast = Group.Equals(received.PacketInformation.Address);
                    await HandleAsync(buffer.AsMemory(0, received.ReceivedBytes), remote, received.PacketInformation.Interface, viaMulticast, cancellationToken).ConfigureAwait(false);
                }
            }
        }

        /// <summary>Asks three times whether somebody answers to the name already; the answers reach <see cref="ReceiveAsync"/>, which warns.</summary>
        public async Task ProbeAsync(CancellationToken cancellationToken)
        {
            var probe = DnsMessage.Query(name, DnsMessage.TypeAny, unicastResponse: true);
            for (var i = 0; i < 3; i++)
            {
                foreach (var entry in lan.Entries)
                {
                    await MulticastDatagramAsync(probe, entry, cancellationToken).ConfigureAwait(false);
                }

                await Task.Delay(TimeSpan.FromMilliseconds(250), clock, cancellationToken).ConfigureAwait(false);
            }
        }

        public async Task AnnounceAsync(uint ttl, CancellationToken cancellationToken)
        {
            foreach (var entry in lan.Entries)
            {
                await AnnounceOnAsync(entry, ttl, cancellationToken).ConfigureAwait(false);
            }
        }

        private Task AnnounceOnAsync(MdnsInterface entry, uint ttl, CancellationToken cancellationToken)
        {
            var address = fixedAddress ?? entry.Address;
            return MulticastAsync([DnsMessage.ARecord(name, address, ttl, cacheFlush: true), DnsMessage.NsecRecord(name, ttl, cacheFlush: true)], entry, rateLimited: false, cancellationToken);
        }

        private async Task HandleAsync(ReadOnlyMemory<byte> datagram, IPEndPoint remote, int arrivalInterface, bool viaMulticast, CancellationToken cancellationToken)
        {
            if (!DnsMessage.TryParse(datagram.Span, out var message))
            {
                return;
            }

            if (message.IsResponse)
            {
                NoteOtherAnswers(message, remote);
                return;
            }

            if (!FromThisLink(remote.Address, viaMulticast, lan.Entries))
            {
                Log.NotFromThisLink(logger, remote);
                return;
            }

            // A query from any other port comes from a plain DNS client: it gets a unicast answer that repeats its question (RFC 6762, 6.7).
            var legacy = remote.Port != MdnsPort;
            var unicast = legacy;
            var wantAddress = false;
            var wantNsec = false;
            var asked = new List<DnsMessage.Question>();
            foreach (var question in message.Questions)
            {
                if (!DnsMessage.SameName(question.Name, name) || question.Class is not (DnsMessage.ClassIn or DnsMessage.ClassAny))
                {
                    continue;
                }

                switch (question.Type)
                {
                    case DnsMessage.TypeA or DnsMessage.TypeAny:
                        wantAddress = true;
                        wantNsec = true;
                        break;
                    case DnsMessage.TypeAaaa:
                        wantNsec = true;
                        break;
                    default:
                        continue;
                }

                unicast |= question.UnicastResponse;
                asked.Add(question);
            }

            if (asked.Count == 0)
            {
                return;
            }

            var entry = lan.ForQuerier(remote.Address, arrivalInterface);
            var address = fixedAddress ?? entry?.Address;
            if (address is null)
            {
                Log.NoAddress(logger, remote);
                return;
            }

            // Known-answer suppression: the querier says what it has, and a fresh copy of the same record is not sent again (RFC 6762, 7.1).
            if (wantAddress && message.Answers.Any(a => a.Type == DnsMessage.TypeA && DnsMessage.SameName(a.Name, name) && a.Data.AsSpan().SequenceEqual(address.GetAddressBytes()) && a.Ttl >= Ttl / 2))
            {
                wantAddress = false;
            }

            if (!wantAddress && !wantNsec)
            {
                return;
            }

            var ttl = legacy ? LegacyTtl : Ttl;
            var records = new List<DnsMessage.Record>(2);
            if (wantAddress)
            {
                records.Add(DnsMessage.ARecord(name, address, ttl, cacheFlush: !legacy));
            }

            if (wantNsec)
            {
                records.Add(DnsMessage.NsecRecord(name, ttl, cacheFlush: !legacy));
            }

            Log.Answered(logger, remote, name, address, unicast ? "unicast" : "multicast");
            if (unicast)
            {
                await SendAsync(DnsMessage.Response(legacy ? message.Id : (ushort)0, legacy ? asked : [], records), remote, cancellationToken).ConfigureAwait(false);
            }
            else if (entry is not null)
            {
                await MulticastAsync(records, entry, rateLimited: true, cancellationToken).ConfigureAwait(false);
            }
        }

        private void NoteOtherAnswers(DnsMessage.Message message, IPEndPoint remote)
        {
            foreach (var answer in message.Answers)
            {
                if (answer.Type != DnsMessage.TypeA || answer.Ttl == 0 || answer.Data.Length != 4 || !DnsMessage.SameName(answer.Name, name))
                {
                    continue;
                }

                var other = new IPAddress(answer.Data);
                var ours = fixedAddress is not null ? other.Equals(fixedAddress) : lan.Owns(other);
                if (ours || (lastConflictWarning is { } last && clock.GetElapsedTime(last) < ConflictWarningGap))
                {
                    continue;
                }

                lastConflictWarning = clock.GetTimestamp();
                Log.Conflict(logger, remote.Address, name, other);
            }
        }

        private async Task SendAsync(byte[] datagram, IPEndPoint to, CancellationToken cancellationToken)
        {
            await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                await socket.SendToAsync(datagram, SocketFlags.None, to, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                Log.SendFailed(logger, to, ex.Message);
            }
            finally
            {
                sending.Release();
            }
        }

        private async Task MulticastDatagramAsync(byte[] datagram, MdnsInterface entry, CancellationToken cancellationToken)
        {
            await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, entry.Address.GetAddressBytes());
                await socket.SendToAsync(datagram, SocketFlags.None, GroupEndpoint, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException ex)
            {
                Log.MulticastFailed(logger, entry.Name, ex.Message);
            }
            finally
            {
                sending.Release();
            }
        }

        /// <summary>Sends records on one interface; a rate-limited record is left out while its last copy on that interface is under a second old (RFC 6762, 6).</summary>
        private async Task MulticastAsync(IReadOnlyList<DnsMessage.Record> records, MdnsInterface entry, bool rateLimited, CancellationToken cancellationToken)
        {
            await sending.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var due = rateLimited
                    ? records.Where(r => !lastMulticast.TryGetValue((entry.Index, r.Type), out var last) || clock.GetElapsedTime(last) >= MulticastGap).ToList()
                    : records;
                if (due.Count == 0)
                {
                    return;
                }

                socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface, entry.Address.GetAddressBytes());
                await socket.SendToAsync(DnsMessage.Response(0, [], due), SocketFlags.None, GroupEndpoint, cancellationToken).ConfigureAwait(false);
                foreach (var record in due)
                {
                    lastMulticast[(entry.Index, record.Type)] = clock.GetTimestamp();
                }
            }
            catch (SocketException ex)
            {
                Log.MulticastFailed(logger, entry.Name, ex.Message);
            }
            finally
            {
                sending.Release();
            }
        }
    }

    private static partial class Log
    {
        [LoggerMessage(Level = LogLevel.Information, Message = "Answering to {Name} with {Address} on {Interfaces}")]
        public static partial void Listening(ILogger logger, string name, string address, string interfaces);

        [LoggerMessage(Level = LogLevel.Warning, Message = "No network interface with an IPv4 address and multicast yet: {Name} is answered to unicast queries only, and the interfaces are looked at again in a few seconds")]
        public static partial void NoInterfaces(ILogger logger, string name);

        [LoggerMessage(Level = LogLevel.Warning, Message = "BIND_ADDRESS {Address} is not an IPv4 address, so the answer carries the address of each interface instead")]
        public static partial void AddressIgnored(ILogger logger, string address);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Not listening for mDNS on {Interface} ({Address}): {Error}")]
        public static partial void JoinFailed(ILogger logger, string @interface, IPAddress address, string error);

        [LoggerMessage(Level = LogLevel.Debug, Message = "Receive failed: {Error}")]
        public static partial void ReceiveFailed(ILogger logger, string error);

        [LoggerMessage(Level = LogLevel.Debug, Message = "{Remote} asked from another network without multicast; not answered")]
        public static partial void NotFromThisLink(ILogger logger, IPEndPoint remote);

        [LoggerMessage(Level = LogLevel.Debug, Message = "No address to answer {Remote} with")]
        public static partial void NoAddress(ILogger logger, IPEndPoint remote);

        [LoggerMessage(Level = LogLevel.Debug, Message = "{Remote} asked for {Name}: {Address} by {How}")]
        public static partial void Answered(ILogger logger, IPEndPoint remote, string name, IPAddress address, string how);

        [LoggerMessage(Level = LogLevel.Warning, Message = "Another machine ({Remote}) answers to {Name} with {Address}. Both will answer; give one of them another name (LIBRARY_HOSTNAME)")]
        public static partial void Conflict(ILogger logger, IPAddress remote, string name, IPAddress address);

        [LoggerMessage(Level = LogLevel.Debug, Message = "Answer to {Remote} not sent: {Error}")]
        public static partial void SendFailed(ILogger logger, IPEndPoint remote, string error);

        [LoggerMessage(Level = LogLevel.Debug, Message = "Multicast on {Interface} failed: {Error}")]
        public static partial void MulticastFailed(ILogger logger, string @interface, string error);
    }
}
