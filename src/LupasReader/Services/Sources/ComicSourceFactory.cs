namespace LupasReader.Services.Sources;

public static class ComicSourceFactory
{
    public static IComicSource Open(string filePath)
    {
        if (Directory.Exists(filePath))
            return new FolderComicSource(filePath);

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext switch
        {
            ".cbz" or ".zip" => new ZipComicSource(filePath),
            ".cbr" or ".rar" => new RarComicSource(filePath),
            ".cb7" or ".7z"  => new SevenZipComicSource(filePath),
            ".cbt" or ".tar" => new TarComicSource(filePath),
            ".pdf" when OperatingSystem.IsWindows() || OperatingSystem.IsLinux() || OperatingSystem.IsMacOS() => new PdfComicSource(filePath),
            ".pdf" => throw new PlatformNotSupportedException("PDF rendering is only supported on Windows, Linux, and macOS."),
            ".epub" => OpenEpubAsComic(filePath),
            _ => throw new NotSupportedException($"Formato no soportado: {ext}")
        };
    }

    private static EpubComicSource OpenEpubAsComic(string filePath)
    {
        var book = Epub.EpubBook.Open(filePath);
        if (!book.IsComicLike)
        {
            book.Dispose();
            throw new NotSupportedException("El archivo EPUB contiene texto y debe abrirse en el lector de libros.");
        }
        return new EpubComicSource(book);
    }
}
