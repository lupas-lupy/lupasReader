namespace LupasReader.Models;

public sealed record ComicPage(
    int Index,
    string Name,
    string RelativePath,
    string Folder,
    string EntryKey
);

public sealed record ChapterInfo(
    string Name,
    int FirstIndex,
    bool IsRoot
);

public sealed record ImageMetadataInfo(
    int Width,
    int Height,
    int BitsPerPixel,
    string Format
);
