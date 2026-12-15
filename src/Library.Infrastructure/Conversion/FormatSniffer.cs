using System.IO.Compression;
using Library.Core.Model;

namespace Library.Infrastructure.Conversion;

/// <summary>Detects the book format from content, never from the file extension.</summary>
public static class FormatSniffer
{
    private static readonly byte[] PdfMagic = "%PDF-"u8.ToArray();
    private static readonly byte[] ZipMagic = [0x50, 0x4B, 0x03, 0x04];

    public static BookFormat Detect(string path)
    {
        using var stream = File.OpenRead(path);
        return Detect(stream);
    }

    public static BookFormat Detect(Stream stream)
    {
        Span<byte> head = stackalloc byte[8];
        var read = stream.Read(head);
        if (read >= PdfMagic.Length && head[..PdfMagic.Length].SequenceEqual(PdfMagic))
        {
            return BookFormat.Pdf;
        }

        if (read >= ZipMagic.Length && head[..ZipMagic.Length].SequenceEqual(ZipMagic) && stream.CanSeek)
        {
            stream.Position = 0;
            return IsEpubContainer(stream) ? BookFormat.Epub : BookFormat.Unknown;
        }

        return BookFormat.Unknown;
    }

    private static bool IsEpubContainer(Stream stream)
    {
        try
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Read, leaveOpen: true);
            var mimetype = zip.GetEntry("mimetype");
            if (mimetype is null)
            {
                // Some producers omit the mimetype entry; the OPF container descriptor is the other defining file.
                return zip.GetEntry("META-INF/container.xml") is not null;
            }

            using var reader = new StreamReader(mimetype.Open());
            return reader.ReadToEnd().Trim() == "application/epub+zip";
        }
        catch (InvalidDataException)
        {
            return false;
        }
    }
}
