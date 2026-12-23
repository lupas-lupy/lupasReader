using System.Xml;
using System.Xml.Linq;
using LupasReader.Models;

namespace LupasReader.Services;

public static class ComicInfoParser
{
    public const int MaxXmlBytes = 1024 * 1024;

    public static ComicMetadata? Parse(byte[] xmlBytes)
    {
        if (xmlBytes.Length == 0 || xmlBytes.Length > MaxXmlBytes) return null;
        try
        {
            using var ms = new MemoryStream(xmlBytes, writable: false);
            return ParseValidatedStream(ms);
        }
        catch
        {
            return null;
        }
    }

    public static ComicMetadata? Parse(Stream stream)
    {
        try
        {
            if (stream.CanSeek)
            {
                long remaining = stream.Length - stream.Position;
                if (remaining <= 0 || remaining > MaxXmlBytes) return null;
            }

            using var bounded = new MemoryStream();
            var buffer = new byte[8192];
            long totalRead = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                totalRead += read;
                if (totalRead > MaxXmlBytes) return null;
                bounded.Write(buffer, 0, read);
            }

            if (bounded.Length == 0) return null;
            bounded.Position = 0;
            return ParseValidatedStream(bounded);
        }
        catch
        {
            return null;
        }
    }

    private static ComicMetadata? ParseValidatedStream(Stream stream)
    {
        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxXmlBytes
        };

        using var reader = XmlReader.Create(stream, settings);
        var doc = XDocument.Load(reader);
        var root = doc.Root;
        if (root is null) return null;

        string? Get(string name) =>
            root.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, name, StringComparison.OrdinalIgnoreCase))
                ?.Value?.Trim();

        int? year = int.TryParse(Get("Year"), out int y) ? y : null;

        var meta = new ComicMetadata
        {
            Title = EmptyToNull(Get("Title")),
            Series = EmptyToNull(Get("Series")),
            Number = EmptyToNull(Get("Number")),
            Writer = EmptyToNull(Get("Writer")),
            Penciller = EmptyToNull(Get("Penciller")),
            Publisher = EmptyToNull(Get("Publisher")),
            Year = year,
            Summary = EmptyToNull(Get("Summary"))
        };

        return meta.Title is null && meta.Series is null && meta.Writer is null && meta.Summary is null
            ? null
            : meta;
    }

    private static string? EmptyToNull(string? s)
        => string.IsNullOrWhiteSpace(s) ? null : s;
}
