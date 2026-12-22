using System.Buffers.Binary;
using System.Net;
using Library.Infrastructure.Mdns;

namespace Library.Infrastructure.Tests.Mdns;

public sealed class DnsMessageTests
{
    [Fact]
    public void A_query_comes_back_as_it_went()
    {
        var bytes = DnsMessage.Query("Shelf.local", DnsMessage.TypeA, unicastResponse: true);

        DnsMessage.TryParse(bytes, out var message).ShouldBeTrue();
        message!.IsResponse.ShouldBeFalse();
        message.Answers.ShouldBeEmpty();
        var question = message.Questions.ShouldHaveSingleItem();
        question.Name.ShouldBe("Shelf.local");
        question.Type.ShouldBe(DnsMessage.TypeA);
        question.Class.ShouldBe(DnsMessage.ClassIn);
        question.UnicastResponse.ShouldBeTrue();
    }

    [Fact]
    public void A_response_carries_its_records_with_the_cache_flush_bit()
    {
        var address = DnsMessage.ARecord("shelf.local", IPAddress.Parse("192.0.2.10"), 120, cacheFlush: true);
        var nsec = DnsMessage.NsecRecord("shelf.local", 120, cacheFlush: false);
        var question = new DnsMessage.Question("shelf.local", DnsMessage.TypeA, DnsMessage.ClassIn, false);

        var bytes = DnsMessage.Response(0x1234, [question], [address, nsec]);

        DnsMessage.TryParse(bytes, out var message).ShouldBeTrue();
        message!.Id.ShouldBe((ushort)0x1234);
        message.IsResponse.ShouldBeTrue();
        message.Questions.ShouldBe([question]);
        message.Answers.Count.ShouldBe(2);
        // A record holds its data as an array, so the fields are compared one by one.
        message.Answers[0].ShouldBeEquivalentTo(address);
        message.Answers[0].CacheFlush.ShouldBeTrue();
        message.Answers[1].ShouldBeEquivalentTo(nsec);
        message.Answers[1].CacheFlush.ShouldBeFalse();
        new IPAddress(message.Answers[0].Data).ShouldBe(IPAddress.Parse("192.0.2.10"));
    }

    [Fact]
    public void The_nsec_record_says_that_only_an_a_record_exists()
    {
        var record = DnsMessage.NsecRecord("shelf.local", 120, cacheFlush: true);

        record.Type.ShouldBe(DnsMessage.TypeNsec);
        // The name again, then window 0 with one byte of bitmap in which bit 1 (type A) is set.
        record.Data.ShouldBe([5, (byte)'s', (byte)'h', (byte)'e', (byte)'l', (byte)'f', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0, 0, 1, 0x40]);
    }

    [Fact]
    public void A_compressed_name_in_an_answer_is_followed_to_the_question()
    {
        var query = DnsMessage.Query("shelf.local", DnsMessage.TypeA, false);
        var record = new byte[] { 0xC0, 12, 0, 1, 0x80, 1, 0, 0, 0, 120, 0, 4, 192, 0, 2, 10 };
        var bytes = query.Concat(record).ToArray();
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), 1);

        DnsMessage.TryParse(bytes, out var message).ShouldBeTrue();
        var answer = message!.Answers.ShouldHaveSingleItem();
        answer.Name.ShouldBe("shelf.local");
        answer.CacheFlush.ShouldBeTrue();
        answer.Ttl.ShouldBe(120u);
        answer.Data.ShouldBe([192, 0, 2, 10]);
    }

    [Theory]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 1 })]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 5, (byte)'s', (byte)'h' })]
    [InlineData(new byte[] { 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0xC0, 12, 0, 1, 0, 1 })]
    public void A_cut_or_looping_datagram_is_not_a_message(byte[] bytes) => DnsMessage.TryParse(bytes, out _).ShouldBeFalse();

    [Theory]
    [InlineData(65535, 0)]
    [InlineData(0, 65535)]
    [InlineData(3, 0)]
    [InlineData(0, 2)]
    public void Counts_the_datagram_has_no_room_for_are_refused_before_anything_is_reserved(int questions, int answers)
    {
        // Twelve bytes of header and twelve of body: room for two questions or one record at the very least.
        var bytes = new byte[24];
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4), (ushort)questions);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(6), (ushort)answers);

        DnsMessage.TryParse(bytes, out _).ShouldBeFalse();
    }

    [Fact]
    public void A_name_is_at_most_255_bytes_however_it_is_put_together()
    {
        var longest = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 61));
        DnsMessage.TryParse(DnsMessage.Query(longest, DnsMessage.TypeA, false), out var message).ShouldBeTrue();
        message!.Questions.Single().Name.ShouldBe(longest);

        var tooLong = string.Join('.', new string('a', 63), new string('b', 63), new string('c', 63), new string('d', 62));
        DnsMessage.TryParse(DnsMessage.Query(tooLong, DnsMessage.TypeA, false), out _).ShouldBeFalse();

        // Four labels of 63 bytes that end in a pointer back to their own start: sixteen laps would make a name of
        // four thousand bytes, and one such name for each record of a datagram.
        var lap = Enumerable.Range(0, 4).SelectMany(_ => new byte[] { 63 }.Concat(Enumerable.Repeat((byte)'x', 63))).ToArray();
        byte[] bomb = [0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, .. lap, 0xC0, 12, 0, 1, 0, 1];
        DnsMessage.TryParse(bomb, out _).ShouldBeFalse();
    }

    [Fact]
    public void Names_match_without_case_or_the_trailing_dot()
    {
        DnsMessage.SameName("Shelf.Local.", "shelf.local").ShouldBeTrue();
        DnsMessage.SameName("shelf.local", "shelf.lan").ShouldBeFalse();
    }

    [Fact]
    public void A_label_over_63_bytes_is_refused() =>
        Should.Throw<ArgumentException>(() => DnsMessage.Query(new string('a', 64) + ".local", DnsMessage.TypeA, false));
}
