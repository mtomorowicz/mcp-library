using System.Net;
using Library.Infrastructure.Mdns;

namespace Library.Infrastructure.Tests.Mdns;

public sealed class MdnsLinkTests
{
    private static readonly MdnsResponder.MdnsInterface Lan = Interface(2, "192.168.0.206", "255.255.255.0");
    private static readonly MdnsResponder.MdnsInterface Docker = Interface(5, "172.17.0.1", "255.255.0.0");

    [Fact]
    public void An_interface_is_joined_once_while_it_stays()
    {
        var calls = new List<MdnsResponder.MdnsInterface>();
        var memberships = new MdnsResponder.Memberships(e => { calls.Add(e); return true; });

        memberships.Update([Lan, Docker]).ShouldBe([Lan, Docker]);
        memberships.Update([Lan, Docker]).ShouldBeEmpty();
        memberships.Update([Docker, Lan]).ShouldBeEmpty();
        calls.ShouldBe([Lan, Docker]);
    }

    [Fact]
    public void An_interface_that_went_away_and_came_back_with_its_address_is_joined_again()
    {
        var memberships = new MdnsResponder.Memberships(_ => true);
        memberships.Update([Lan, Docker]);

        // The cable was pulled, or Docker took its bridge down: the kernel dropped the membership with the interface.
        memberships.Update([Docker]).ShouldBeEmpty();
        memberships.Update([Lan, Docker]).ShouldBe([Lan]);

        // The same address on a new interface, as after a bridge was made again.
        var remade = Docker with { Index = 9 };
        memberships.Update([Lan, remade]).ShouldBe([remade]);
    }

    [Fact]
    public void A_join_that_failed_is_tried_again_at_the_next_look()
    {
        var ready = false;
        var memberships = new MdnsResponder.Memberships(_ => ready);

        memberships.Update([Lan]).ShouldBeEmpty();
        ready = true;
        memberships.Update([Lan]).ShouldBe([Lan]);
        memberships.Update([Lan]).ShouldBeEmpty();
    }

    [Theory]
    [InlineData("192.168.0.17", false, true)]   // a neighbour on the LAN, asking this host directly
    [InlineData("172.17.3.4", false, true)]     // a container on the bridge
    [InlineData("127.0.0.1", false, true)]      // the host itself
    [InlineData("192.168.0.206", false, true)]  // the host by its own address
    [InlineData("192.168.1.17", false, false)]  // the next network over
    [InlineData("203.0.113.9", false, false)]   // anywhere else, or a forged source
    [InlineData("203.0.113.9", true, true)]     // multicast does not cross a router, whatever the source says
    public void A_direct_query_is_answered_only_from_this_host_or_its_networks(string source, bool viaMulticast, bool answered) =>
        MdnsResponder.FromThisLink(IPAddress.Parse(source), viaMulticast, [Lan, Docker]).ShouldBe(answered);

    [Fact]
    public void Without_a_mask_or_an_interface_only_multicast_and_the_host_itself_are_answered()
    {
        var unmasked = new MdnsResponder.MdnsInterface(2, "eth0", IPAddress.Parse("192.168.0.206"), null);

        MdnsResponder.FromThisLink(IPAddress.Parse("192.168.0.17"), false, [unmasked]).ShouldBeFalse();
        MdnsResponder.FromThisLink(IPAddress.Parse("192.168.0.17"), true, [unmasked]).ShouldBeTrue();
        MdnsResponder.FromThisLink(IPAddress.Parse("192.168.0.17"), false, []).ShouldBeFalse();
        MdnsResponder.FromThisLink(IPAddress.Loopback, false, []).ShouldBeTrue();
        MdnsResponder.FromThisLink(IPAddress.IPv6Loopback, false, [Lan]).ShouldBeTrue();
        MdnsResponder.FromThisLink(IPAddress.Parse("fe80::1"), false, [Lan]).ShouldBeFalse();
    }

    private static MdnsResponder.MdnsInterface Interface(int index, string address, string mask) =>
        new(index, "eth" + index, IPAddress.Parse(address), IPAddress.Parse(mask));
}
