using System.Xml.Linq;
using LupasReader.Models;

namespace LupasReader.Services;

public static class ComicInfoParser
{
    public static ComicMetadata? Parse(byte[] xmlBytes)
    {
        if (xmlBytes.Length == 0) return null;
        try
        {
            using var ms = new MemoryStream(xmlBytes, writable: false);
            return Parse(ms);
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
            var doc = XDocument.Load(stream);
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
        catch
        {
            return null;
        }
    }

    private static string? EmptyToNull(string? s)
        => string.IsNullOrWhiteSpace(s) ? null : s;
}
