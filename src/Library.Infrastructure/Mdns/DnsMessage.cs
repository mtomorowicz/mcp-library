using System.Buffers;
using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Net;
using System.Text;

namespace Library.Infrastructure.Mdns;

/// <summary>The part of the DNS wire format (RFC 1035) that answering one name over mDNS (RFC 6762) needs.</summary>
internal static class DnsMessage
{
    public const ushort TypeA = 1;
    public const ushort TypeAaaa = 28;
    public const ushort TypeNsec = 47;
    public const ushort TypeAny = 255;
    public const ushort ClassIn = 1;
    public const ushort ClassAny = 255;

    private const ushort ResponseFlags = 0x8400; // QR and AA
    private const ushort QueryFlag = 0x8000;
    private const ushort TopBit = 0x8000; // "unicast response, please" in a question, "flush your cache" in a record
    private const int HeaderLength = 12;
    private const int MaxPointerJumps = 16;
    private const int MaxNameLength = 253; // as text; 255 bytes on the wire with the first length and the root (RFC 1035, 2.3.4)
    private const int MinQuestionLength = 5; // the root name, type and class
    private const int MinRecordLength = 11; // the root name, type, class, TTL and data length

    public sealed record Question(string Name, ushort Type, ushort Class, bool UnicastResponse);

    public sealed record Record(string Name, ushort Type, ushort Class, bool CacheFlush, uint Ttl, byte[] Data);

    public sealed record Message(ushort Id, bool IsResponse, IReadOnlyList<Question> Questions, IReadOnlyList<Record> Answers);

    public static bool TryParse(ReadOnlySpan<byte> datagram, [NotNullWhen(true)] out Message? message)
    {
        message = null;
        if (datagram.Length < HeaderLength)
        {
            return false;
        }

        var id = BinaryPrimitives.ReadUInt16BigEndian(datagram);
        var flags = BinaryPrimitives.ReadUInt16BigEndian(datagram[2..]);
        int questionCount = BinaryPrimitives.ReadUInt16BigEndian(datagram[4..]);
        int answerCount = BinaryPrimitives.ReadUInt16BigEndian(datagram[6..]);
        var offset = HeaderLength;

        // The counts are the sender's word. Twelve bytes that announce 65,535 questions and as many answers must not
        // reserve room for them.
        if (questionCount * MinQuestionLength + answerCount * MinRecordLength > datagram.Length - HeaderLength)
        {
            return false;
        }

        var questions = new List<Question>(questionCount);
        for (var i = 0; i < questionCount; i++)
        {
            if (!TryReadName(datagram, ref offset, out var name) || offset + 4 > datagram.Length)
            {
                return false;
            }

            var type = BinaryPrimitives.ReadUInt16BigEndian(datagram[offset..]);
            var klass = BinaryPrimitives.ReadUInt16BigEndian(datagram[(offset + 2)..]);
            offset += 4;
            questions.Add(new Question(name, type, (ushort)(klass & ~TopBit), (klass & TopBit) != 0));
        }

        var answers = new List<Record>(answerCount);
        for (var i = 0; i < answerCount; i++)
        {
            if (!TryReadName(datagram, ref offset, out var name) || offset + 10 > datagram.Length)
            {
                return false;
            }

            var type = BinaryPrimitives.ReadUInt16BigEndian(datagram[offset..]);
            var klass = BinaryPrimitives.ReadUInt16BigEndian(datagram[(offset + 2)..]);
            var ttl = BinaryPrimitives.ReadUInt32BigEndian(datagram[(offset + 4)..]);
            int length = BinaryPrimitives.ReadUInt16BigEndian(datagram[(offset + 8)..]);
            offset += 10;
            if (offset + length > datagram.Length)
            {
                return false;
            }

            answers.Add(new Record(name, type, (ushort)(klass & ~TopBit), (klass & TopBit) != 0, ttl, datagram.Slice(offset, length).ToArray()));
            offset += length;
        }

        // Authority and additional records are not needed for answering, so a datagram cut after the answers still counts.
        message = new Message(id, (flags & QueryFlag) != 0, questions, answers);
        return true;
    }

    public static byte[] Query(string name, ushort type, bool unicastResponse)
    {
        var buffer = new ArrayBufferWriter<byte>(64);
        WriteHeader(buffer, 0, 0, 1, 0);
        WriteQuestion(buffer, new Question(name, type, ClassIn, unicastResponse));
        return buffer.WrittenSpan.ToArray();
    }

    public static byte[] Response(ushort id, IReadOnlyList<Question> questions, IReadOnlyList<Record> answers)
    {
        var buffer = new ArrayBufferWriter<byte>(256);
        WriteHeader(buffer, id, ResponseFlags, (ushort)questions.Count, (ushort)answers.Count);
        foreach (var question in questions)
        {
            WriteQuestion(buffer, question);
        }

        foreach (var record in answers)
        {
            WriteName(buffer, record.Name);
            var fixedPart = buffer.GetSpan(10);
            BinaryPrimitives.WriteUInt16BigEndian(fixedPart, record.Type);
            BinaryPrimitives.WriteUInt16BigEndian(fixedPart[2..], (ushort)(record.Class | (record.CacheFlush ? TopBit : 0)));
            BinaryPrimitives.WriteUInt32BigEndian(fixedPart[4..], record.Ttl);
            BinaryPrimitives.WriteUInt16BigEndian(fixedPart[8..], (ushort)record.Data.Length);
            buffer.Advance(10);
            buffer.Write(record.Data);
        }

        return buffer.WrittenSpan.ToArray();
    }

    public static Record ARecord(string name, IPAddress address, uint ttl, bool cacheFlush) =>
        new(name, TypeA, ClassIn, cacheFlush, ttl, address.GetAddressBytes());

    /// <summary>Says that the name has an A record and nothing else, so a querier does not wait for an AAAA that never comes (RFC 6762, 6.1).</summary>
    public static Record NsecRecord(string name, uint ttl, bool cacheFlush)
    {
        var buffer = new ArrayBufferWriter<byte>(80);
        WriteName(buffer, name);
        buffer.Write<byte>([0, 1, 0x40]); // window 0, one byte of bitmap, bit 1 = type A
        return new Record(name, TypeNsec, ClassIn, cacheFlush, ttl, buffer.WrittenSpan.ToArray());
    }

    public static bool SameName(string a, string b) => string.Equals(a.TrimEnd('.'), b.TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    private static void WriteHeader(ArrayBufferWriter<byte> buffer, ushort id, ushort flags, ushort questions, ushort answers)
    {
        var header = buffer.GetSpan(HeaderLength);
        header[..HeaderLength].Clear();
        BinaryPrimitives.WriteUInt16BigEndian(header, id);
        BinaryPrimitives.WriteUInt16BigEndian(header[2..], flags);
        BinaryPrimitives.WriteUInt16BigEndian(header[4..], questions);
        BinaryPrimitives.WriteUInt16BigEndian(header[6..], answers);
        buffer.Advance(HeaderLength);
    }

    private static void WriteQuestion(ArrayBufferWriter<byte> buffer, Question question)
    {
        WriteName(buffer, question.Name);
        var span = buffer.GetSpan(4);
        BinaryPrimitives.WriteUInt16BigEndian(span, question.Type);
        BinaryPrimitives.WriteUInt16BigEndian(span[2..], (ushort)(question.Class | (question.UnicastResponse ? TopBit : 0)));
        buffer.Advance(4);
    }

    private static void WriteName(ArrayBufferWriter<byte> buffer, string name)
    {
        foreach (var label in name.TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries))
        {
            var bytes = Encoding.ASCII.GetBytes(label);
            if (bytes.Length > 63)
            {
                throw new ArgumentException($"A DNS label is at most 63 bytes: '{label}'", nameof(name));
            }

            buffer.Write<byte>([(byte)bytes.Length]);
            buffer.Write(bytes);
        }

        buffer.Write<byte>([0]);
    }

    private static bool TryReadName(ReadOnlySpan<byte> datagram, ref int offset, out string name)
    {
        var labels = new StringBuilder();
        var position = offset;
        var jumps = 0;
        var end = -1; // where the next field starts: after the first pointer, if any
        while (true)
        {
            if (position >= datagram.Length)
            {
                name = "";
                return false;
            }

            int length = datagram[position];
            if (length == 0)
            {
                position++;
                break;
            }

            if ((length & 0xC0) == 0xC0)
            {
                if (position + 1 >= datagram.Length || ++jumps > MaxPointerJumps)
                {
                    name = "";
                    return false;
                }

                if (end < 0)
                {
                    end = position + 2;
                }

                position = ((length & 0x3F) << 8) | datagram[position + 1];
                continue;
            }

            if ((length & 0xC0) != 0 || position + 1 + length > datagram.Length)
            {
                name = "";
                return false;
            }

            // Without the limit a few pointers into one long run of labels make every record of a datagram carry a
            // name as long as the datagram itself.
            if (labels.Length + (labels.Length > 0 ? 1 : 0) + length > MaxNameLength)
            {
                name = "";
                return false;
            }

            if (labels.Length > 0)
            {
                labels.Append('.');
            }

            labels.Append(Encoding.ASCII.GetString(datagram.Slice(position + 1, length)));
            position += 1 + length;
        }

        offset = end < 0 ? position : end;
        name = labels.ToString();
        return true;
    }
}
