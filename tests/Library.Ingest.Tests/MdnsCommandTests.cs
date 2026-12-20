using System.Net;
using System.Net.Sockets;

namespace Library.Ingest.Tests;

/// <summary>The command runs before there is a stack: no test here has a database.</summary>
public sealed class MdnsCommandTests
{
    /// <summary>Not an exit: under <c>restart: unless-stopped</c> an exit would be a restart loop, and a name from one's own DNS is a valid .env.</summary>
    [Fact]
    public async Task Without_a_name_it_says_what_to_set_and_waits()
    {
        await using var services = IngestCliFixture.BuildServices("", "");
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var (exit, output) = await IngestCliFixture.RunAsync(services, ["mdns"], stop.Token);

        stop.IsCancellationRequested.ShouldBeTrue("it should have waited to be stopped");
        exit.ShouldBe(0, output);
        output.ShouldContain("LIBRARY_HOSTNAME is not set");
        output.ShouldContain("mcp-library.local");
        output.ShouldContain("docker-compose.mdns.yml");
    }

    [Fact]
    public async Task A_name_from_dns_announces_nothing_and_waits()
    {
        await using var services = IngestCliFixture.BuildServices("", "", settings: new() { ["Mdns:Hostname"] = "library.example.lan" });
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));

        var (exit, output) = await IngestCliFixture.RunAsync(services, ["mdns"], stop.Token);

        stop.IsCancellationRequested.ShouldBeTrue("it should have waited to be stopped");
        exit.ShouldBe(0, output);
        output.ShouldContain("Nothing to announce");
        output.ShouldContain("one label and .local");
    }

    /// <summary>Asks like a plain DNS client from loopback, which needs no multicast, and reads the answer's bytes as they are on the wire.</summary>
    [Fact]
    public async Task Answers_for_the_name_until_it_is_stopped()
    {
        var port = FreeUdpPort();
        await using var services = IngestCliFixture.BuildServices("", "", settings: new()
        {
            ["Mdns:Hostname"] = "test-shelf.local",
            ["Mdns:Address"] = "192.0.2.10",
            ["Mdns:Port"] = port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        });
        using var stop = new CancellationTokenSource();
        var running = IngestCli.Build(services).Parse(["mdns"]).InvokeAsync(cancellationToken: stop.Token);

        using var client = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { ReceiveTimeout = 1000 };
        client.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        byte[] query =
        [
            0x01, 0x01, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, // id 0x0101, a query with one question
            10, (byte)'t', (byte)'e', (byte)'s', (byte)'t', (byte)'-', (byte)'s', (byte)'h', (byte)'e', (byte)'l', (byte)'f', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0,
            0, 1, 0, 1, // type A, class IN
        ];
        var buffer = new byte[1500];
        var received = 0;
        for (var attempt = 0; attempt < 5 && received == 0; attempt++)
        {
            await client.SendToAsync(query, new IPEndPoint(IPAddress.Loopback, port));
            try
            {
                received = client.Receive(buffer);
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.TimedOut)
            {
            }
        }

        received.ShouldBeGreaterThan(12);
        buffer[..2].ShouldBe([0x01, 0x01], "the id of the query comes back");
        (buffer[2] & 0x80).ShouldBe(0x80, "it is a response");
        // Type A, class IN, TTL 10, four bytes of address.
        buffer.AsSpan(0, received).IndexOf<byte>([0, 1, 0, 1, 0, 0, 0, 10, 0, 4, 192, 0, 2, 10]).ShouldBeGreaterThan(0);

        await stop.CancelAsync();
        (await running).ShouldBe(0);
    }

    private static int FreeUdpPort()
    {
        using var probe = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        probe.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint)probe.LocalEndPoint!).Port;
    }
}
