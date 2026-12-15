namespace LupasReader.Models;

public enum ViewMode
{
    Single,
    Double,
    Webtoon
}

public enum FitMode
{
    FitWidth,
    FitHeight,
    Original
}

public enum ContinueBehavior
{
    Ask,
    Auto,
    Begin
}

public enum EndOfComicBehavior
{
    Ask,
    Auto,
    None
}

public enum ThumbSizePreset
{
    Small,
    Normal,
    Large
}

public enum LibrarySortMode
{
    Recent,
    Name,
    Progress
}

public enum LibraryReadingState
{
    Unread = 0,
    Reading = 1,
    Read = 2
}

public enum EpubReadingMode
{
    Scroll,
    Paginated
}

public enum EpubTheme
{
    Dark,
    Light,
    Sepia,
    Custom
}

public enum EpubFontFamily
{
    Serif,
    Sans,
    Mono
}
