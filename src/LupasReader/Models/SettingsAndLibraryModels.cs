using System.Text.Json.Serialization;

namespace LupasReader.Models;

public sealed class ComicImageSettings
{
    public int Brightness { get; set; } = 100;
    public int Contrast { get; set; } = 100;
    public int Sharp { get; set; } = 0;
    public int Gamma { get; set; } = 100;
    public int BlackLevel { get; set; } = 0;       // -20..25 -> -0.20..+0.25
    public int Exposure { get; set; } = 0;         // -30..30 -> -3.0..+3.0 EV
    public int TempOriginal { get; set; } = 6500;  // 2000..12000 K
    public int TempIntended { get; set; } = 6500;  // 2000..12000 K
    public int Saturation { get; set; } = 100;     // 0..200 (%)
    public bool AutoLevels { get; set; } = false;
    public bool AutoCrop { get; set; } = false;
    public bool WarmPaperFilter { get; set; } = false;
    public bool GrayscaleCleanFilter { get; set; } = false;
    public bool InvertColorsFilter { get; set; } = false;
    public int Rotation { get; set; } = 0;
    public Dictionary<int, int>? PageRotations { get; set; } = null;
    public string ReaderBg { get; set; } = "default";
    public int? ThumbColumns { get; set; } = null;

    public ComicImageSettings Clone() => new()
    {
        Brightness = Brightness,
        Contrast = Contrast,
        Sharp = Sharp,
        Gamma = Gamma,
        BlackLevel = BlackLevel,
        Exposure = Exposure,
        TempOriginal = TempOriginal,
        TempIntended = TempIntended,
        Saturation = Saturation,
        AutoLevels = AutoLevels,
        AutoCrop = AutoCrop,
        WarmPaperFilter = WarmPaperFilter,
        GrayscaleCleanFilter = GrayscaleCleanFilter,
        InvertColorsFilter = InvertColorsFilter,
        Rotation = Rotation,
        PageRotations = PageRotations is null ? null : new Dictionary<int, int>(PageRotations),
        ReaderBg = ReaderBg,
        ThumbColumns = ThumbColumns
    };

    public static ComicImageSettings FromDefaults(AppSettings s) => new()
    {
        Brightness = s.Brightness,
        Contrast = s.Contrast,
        Sharp = s.Sharp,
        AutoLevels = s.AutoLevels,
        AutoCrop = s.AutoCrop,
        Rotation = s.Rotation,
        ReaderBg = string.IsNullOrWhiteSpace(s.ReaderBg) ? "default" : s.ReaderBg
    };
}

public sealed class AppSettings
{
    public string Language { get; set; } = "auto";
    public string Theme { get; set; } = "dark";
    public int LibraryCardScaleIndex { get; set; } = 1; // 0=0.75x, 1=1x, 2=1.5x, 3=2x
    public string ReaderBg { get; set; } = "default";
    public ViewMode ViewMode { get; set; } = ViewMode.Single;
    public FitMode FitMode { get; set; } = FitMode.FitWidth;
    public bool MangaMode { get; set; } = false;
    public bool DoubleCoverOffset { get; set; } = true;
    public bool NightFilter { get; set; } = false;
    public int NightFilterIntensity { get; set; } = 30;

    public int Brightness { get; set; } = 100;
    public int Contrast { get; set; } = 100;
    public int Sharp { get; set; } = 0;
    public bool AutoLevels { get; set; } = false;
    public bool AutoCrop { get; set; } = false;
    public int Rotation { get; set; } = 0;

    public int PrecachePages { get; set; } = 30;
    public bool EnableThumbnailCache { get; set; } = true;
    public bool ShowThumbFolders { get; set; } = false;
    public int ThumbnailCacheMinPages { get; set; } = 30;
    public ThumbSizePreset ThumbSize { get; set; } = ThumbSizePreset.Normal;
    public double ThumbPanelWidth { get; set; } = 220;

    public int MagnifierSize { get; set; } = 220;
    public double MagnifierZoom { get; set; } = 2.5;
    public ContinueBehavior ContinuePrevious { get; set; } = ContinueBehavior.Ask;
    public EndOfComicBehavior EndOfComicAction { get; set; } = EndOfComicBehavior.Ask;

    public string ExportFormat { get; set; } = "webp";
    public int ExportQuality { get; set; } = 78;
    public string ExportScaleMode { get; set; } = "original";
    public int ExportScaleValue { get; set; } = 75;
    public int ExportThreads { get; set; } = 0;
    public string ExportOutputFolder { get; set; } = "";
    public string ExportFileSuffix { get; set; } = "_export";
    public string LogFilePath { get; set; } = "";

    public double WindowWidth { get; set; } = 1280;
    public double WindowHeight { get; set; } = 800;
    public int? WindowX { get; set; }
    public int? WindowY { get; set; }
    public bool WindowMaximized { get; set; } = false;
    public bool WindowFullscreen { get; set; } = false;

    public bool ExplorerRememberDriveFolder { get; set; } = false;
    public string ExplorerLastFolder { get; set; } = "";
    public int ExplorerFilterIndex { get; set; } = 2;
    public int ExplorerSortIndex { get; set; } = 0;
    public int ExplorerCardScaleIndex { get; set; } = 1;
    public string ExplorerDrivePathsJson { get; set; } = "{}";
    public bool ExplorerSidebarOpen { get; set; } = true;
    public bool ExplorerBookmarksOpen { get; set; } = true;
    public double ExplorerSidebarWidth { get; set; } = 280;
    public double ExplorerBookmarksHeight { get; set; } = 260;
    public bool ExplorerShowFileSize { get; set; } = true;
    public bool ExplorerShowFoldersInGrid { get; set; } = true;
    public bool ExplorerIsDetailView { get; set; } = false;
    public int ExplorerDetailScaleIndex { get; set; } = 1;
    public bool ExplorerSortDescending { get; set; } = false;
    public double ExplorerDetailColImageWidth { get; set; } = 64;
    public double ExplorerDetailColNameWidth { get; set; } = 420;
    public double ExplorerDetailColSizeWidth { get; set; } = 110;
    public double ExplorerDetailColDateWidth { get; set; } = 160;

    public EpubReadingMode EpubReadingMode { get; set; } = EpubReadingMode.Scroll;
    public EpubTheme EpubTheme { get; set; } = EpubTheme.Dark;
    public EpubFontFamily EpubFontFamily { get; set; } = EpubFontFamily.Serif;
    public string EpubFontKey { get; set; } = "preset:serif";
    public bool EpubJustify { get; set; } = false;
    public string EpubCustomBg { get; set; } = "#FAF9F5";
    public string EpubCustomFg { get; set; } = "#1F1F24";
    public double EpubFontSize { get; set; } = 18;
    public double EpubLineHeight { get; set; } = 1.6;
    public double EpubMaxWidth { get; set; } = 740;
    public double EpubMarginTop { get; set; } = 28;
    public double EpubMarginBottom { get; set; } = 28;
    public double EpubMarginLeft { get; set; } = 36;
    public double EpubMarginRight { get; set; } = 36;
    public double EpubTocWidth { get; set; } = 280;
    public bool EpubClickToTurnPage { get; set; } = true;
    public bool ComicClickToTurnPage { get; set; } = true;
    public bool EpubShowHighlights { get; set; } = true;

    public string TtsVoiceName { get; set; } = "";
    public string TtsLanguageFilter { get; set; } = "";
    public string TtsAudioOutputId { get; set; } = "";
    public int TtsRate { get; set; } = 0;
    public int TtsVolume { get; set; } = 100;
    public int TtsPitch { get; set; } = 0;
    public int TtsParagraphPauseMs { get; set; } = 0;
    public bool TtsAutoAdvanceChapter { get; set; } = true;
    public bool TtsHighlightParagraph { get; set; } = true;
    public bool TtsAutoScroll { get; set; } = true;
}

public sealed class LibraryEntry
{
    public string FilePath { get; set; } = "";
    public string Title { get; set; } = "";
    public int CurrentPage { get; set; }
    public int TotalPages { get; set; }
    public byte[]? CoverBytes { get; set; }
    public DateTime LastOpenedUtc { get; set; } = DateTime.UtcNow;
    public ComicImageSettings? ImageSettings { get; set; }
    public ComicMetadata? Metadata { get; set; }
}

public sealed class SessionTabEntry
{
    public int OrderIndex { get; set; }
    public string FilePath { get; set; } = "";
    public int CurrentPage { get; set; }
    public bool IsActive { get; set; }
}

public sealed class ExportOptions
{
    public string OutputPath { get; set; } = "";
    public string Format { get; set; } = "webp";
    public int Quality { get; set; } = 78;
    public string ScaleMode { get; set; } = "original";
    public int ScaleValue { get; set; } = 75;
    public int Threads { get; set; } = 1;
    public ComicImageSettings Filters { get; set; } = new();
}
