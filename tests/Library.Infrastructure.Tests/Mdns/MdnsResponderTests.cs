using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using Library.Infrastructure.Mdns;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Library.Infrastructure.Tests.Mdns;

/// <summary>Asks like a plain DNS client, from a port of its own on loopback: that path needs no multicast, so it runs on any machine.</summary>
public sealed class MdnsResponderTests : IAsyncLifetime, IDisposable
{
    private const string Name = "test-shelf.local";
    private static readonly IPAddress Address = IPAddress.Parse("192.0.2.10");

    private readonly CancellationTokenSource stop = new();
    private readonly Socket client = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 2000 };
    private Task running = Task.CompletedTask;
    private IPEndPoint responder = new(IPAddress.Loopback, 0);

    public Task InitializeAsync()
    {
        var port = FreeUdpPort();
        responder = new IPEndPoint(IPAddress.Loopback, port);
        client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        var options = Options.Create(new MdnsOptions { Hostname = Name.ToUpperInvariant(), Address = Address.ToString(), Port = port });
        running = new MdnsResponder(options, NullLogger<MdnsResponder>.Instance, TimeProvider.System).RunAsync(stop.Token);
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await stop.CancelAsync();
        await running;
    }

    public void Dispose()
    {
        client.Dispose();
        stop.Dispose();
    }

    [Fact]
    public async Task A_plain_dns_query_gets_a_unicast_answer_with_its_question_and_a_short_ttl()
    {
        var answer = await AskAsync(Query(0x4242, "Test-Shelf.local", DnsMessage.TypeA));

        answer.ShouldNotBeNull();
        answer.Id.ShouldBe((ushort)0x4242);
        answer.IsResponse.ShouldBeTrue();
        answer.Questions.ShouldHaveSingleItem().Name.ShouldBe("Test-Shelf.local");
        var a = answer.Answers.Where(r => r.Type == DnsMessage.TypeA).ShouldHaveSingleItem();
        new IPAddress(a.Data).ShouldBe(Address);
        a.Ttl.ShouldBe(10u);
        a.CacheFlush.ShouldBeFalse();
        answer.Answers.ShouldContain(r => r.Type == DnsMessage.TypeNsec);
    }

    [Fact]
    public async Task An_aaaa_query_is_told_that_only_an_a_record_exists()
    {
        var answer = await AskAsync(Query(7, Name, DnsMessage.TypeAaaa));

        answer.ShouldNotBeNull();
        var nsec = answer.Answers.ShouldHaveSingleItem();
        nsec.Type.ShouldBe(DnsMessage.TypeNsec);
        nsec.Data[^3..].ShouldBe([0, 1, 0x40]);
    }

    [Fact]
    public async Task Binds_beside_another_responder_that_holds_the_same_port()
    {
        // As avahi-daemon binds 5353: every address, with address reuse.
        using var avahi = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        avahi.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        avahi.Bind(new IPEndPoint(IPAddress.Any, 0));
        var port = ((IPEndPoint)avahi.LocalEndPoint!).Port;
        using var stopSecond = new CancellationTokenSource();
        var options = Options.Create(new MdnsOptions { Hostname = "second-shelf.local", Address = Address.ToString(), Port = port });

        var second = new MdnsResponder(options, NullLogger<MdnsResponder>.Instance, TimeProvider.System).RunAsync(stopSecond.Token);

        var first = await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(500)));
        first.ShouldNotBe(second, "the responder stopped instead of running beside the other socket");
        await stopSecond.CancelAsync();
        await second;
    }

    [Fact]
    public async Task An_address_that_is_not_ipv4_is_ignored_rather_than_fatal()
    {
        var port = FreeUdpPort();
        using var stopSecond = new CancellationTokenSource();
        var options = Options.Create(new MdnsOptions { Hostname = "third-shelf.local", Address = "::", Port = port });

        var second = new MdnsResponder(options, NullLogger<MdnsResponder>.Instance, TimeProvider.System).RunAsync(stopSecond.Token);

        var first = await Task.WhenAny(second, Task.Delay(TimeSpan.FromMilliseconds(500)));
        first.ShouldNotBe(second, "the responder stopped instead of answering with the interfaces' addresses");
        await stopSecond.CancelAsync();
        await second;
    }

    [Fact]
    public async Task Another_name_is_not_answered() => (await AskAsync(Query(8, "other-shelf.local", DnsMessage.TypeA))).ShouldBeNull();

    [Fact]
    public async Task A_known_answer_is_not_repeated()
    {
        var query = Query(9, Name, DnsMessage.TypeA);
        var known = DnsMessage.Response(0, [], [DnsMessage.ARecord(Name, Address, 120, cacheFlush: false)])[12..];
        var bytes = query.Concat(known).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), 1);

        var answer = await AskAsync(bytes);

        answer.ShouldNotBeNull();
        answer.Answers.ShouldNotContain(r => r.Type == DnsMessage.TypeA);
        answer.Answers.ShouldContain(r => r.Type == DnsMessage.TypeNsec);
    }

    private static byte[] Query(ushort id, string name, ushort type)
    {
        var bytes = DnsMessage.Query(name, type, unicastResponse: false);
        BinaryPrimitives.WriteUInt16BigEndian(bytes, id);
        return bytes;
    }

    private async Task<DnsMessage.Message?> AskAsync(byte[] query)
    {
        await client.SendToAsync(query, responder);
        var buffer = new byte[1500];
        try
        {
            var received = await Task.Run(() => client.Receive(buffer));
            DnsMessage.TryParse(buffer.AsSpan(0, received), out var message).ShouldBeTrue();
            return message;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
        {
            return null;
        }
    }

    private static int FreeUdpPort()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }
}
