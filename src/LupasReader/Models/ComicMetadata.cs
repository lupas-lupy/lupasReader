namespace LupasReader.Models;

public sealed class ComicMetadata
{
    public string? Title { get; set; }
    public string? Series { get; set; }
    public string? Number { get; set; }
    public string? Writer { get; set; }
    public string? Penciller { get; set; }
    public string? Publisher { get; set; }
    public int? Year { get; set; }
    public string? Summary { get; set; }

    public string FormatSubtitle()
    {
        if (!string.IsNullOrWhiteSpace(Series) && !string.IsNullOrWhiteSpace(Number))
            return $"{Series} #{Number}";
        if (!string.IsNullOrWhiteSpace(Series))
            return Series;
        if (!string.IsNullOrWhiteSpace(Title))
            return Title;
        return "";
    }
}
