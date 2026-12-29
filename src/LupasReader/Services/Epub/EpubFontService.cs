using Avalonia.Media;
using LupasReader.Models;
using SkiaSharp;

namespace LupasReader.Services.Epub;

public sealed record EpubFontChoice(string Key, string DisplayName, FontFamily FontFamily, string Category);

public static class EpubFontService
{
    public static readonly FontFamily SerifFallback = new("Georgia, Palatino Linotype, Times New Roman, serif");
    public static readonly FontFamily SansFallback = new("Segoe UI, Inter, Arial, sans-serif");
    public static readonly FontFamily MonoFallback = new("Cascadia Code, Consolas, Courier New, monospace");

    public static string ExecutableFontsRoot => Path.Combine(AppContext.BaseDirectory, "fonts");

    public static string UserDataFontsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LupasReader",
        "fonts");

    public static string GetPreferredFontsFolder()
    {
        if (Directory.Exists(ExecutableFontsRoot))
            return ExecutableFontsRoot;
        try
        {
            Directory.CreateDirectory(UserDataFontsRoot);
        }
        catch
        {
            // Ignorar si no hay permisos para crear la carpeta de fuentes de usuario
        }
        return UserDataFontsRoot;
    }

    public static IReadOnlyList<EpubFontChoice> GetPresetFonts() =>
    [
        new("preset:serif", "Serif", SerifFallback, "preset"),
        new("preset:sans", "Sans-serif", SansFallback, "preset"),
        new("preset:mono", "Monoespaciada", MonoFallback, "preset")
    ];

    public static IReadOnlyList<EpubFontChoice> LoadFonts(string? customFontsDirectory = null)
    {
        var result = new List<EpubFontChoice>(GetPresetFonts());

        // 1. Fuentes portables en <exe>/fonts o en %AppData%/LupasReader/fonts
        string fontsDir = customFontsDirectory ?? GetPreferredFontsFolder();
        if (Directory.Exists(fontsDir))
        {
            try
            {
                string fullRoot = Path.GetFullPath(fontsDir);
                var seenLocal = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var enumOpts = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                };

                foreach (var file in Directory.EnumerateFiles(fullRoot, "*.*", enumOpts)
                    .Where(f => f.EndsWith(".ttf", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".otf", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
                {
                    try
                    {
                        using var tf = SKTypeface.FromFile(file);
                        var family = tf?.FamilyName;
                        if (string.IsNullOrWhiteSpace(family) || !seenLocal.Add(family))
                            continue;

                        string fileDir = Path.GetDirectoryName(file) ?? fullRoot;
                        string dirWithSep = Path.GetFullPath(fileDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                        var fileFolderUri = new Uri(dirWithSep);
                        var ff = new FontFamily(fileFolderUri, $"#{family}");
                        result.Add(new EpubFontChoice($"local:{family}", $"[Portable] {family}", ff, "local"));
                    }
                    catch
                    {
                        // Ignorar fuente inválida
                    }
                }
            }
            catch
            {
                // Ignorar error de acceso al directorio de fuentes portables
            }
        }

        // 2. Fuentes instaladas en el sistema
        try
        {
            var sysFonts = FontManager.Current?.SystemFonts;
            if (sysFonts is not null)
            {
                foreach (var ff in sysFonts
                    .Where(f => !string.IsNullOrWhiteSpace(f.Name))
                    .DistinctBy(f => f.Name, StringComparer.OrdinalIgnoreCase)
                    .OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
                {
                    result.Add(new EpubFontChoice($"system:{ff.Name}", ff.Name, ff, "system"));
                }
            }
        }
        catch
        {
            // En entornos headless/tests sin FontManager inicializado
        }

        return result;
    }

    public static int FindFontIndex(string? key, IReadOnlyList<EpubFontChoice> choices, EpubFontFamily legacyFallback = EpubFontFamily.Serif)
    {
        if (!string.IsNullOrWhiteSpace(key))
        {
            for (int i = 0; i < choices.Count; i++)
            {
                if (string.Equals(choices[i].Key, key, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }

        string presetKey = legacyFallback switch
        {
            EpubFontFamily.Sans => "preset:sans",
            EpubFontFamily.Mono => "preset:mono",
            _ => "preset:serif"
        };

        for (int i = 0; i < choices.Count; i++)
        {
            if (string.Equals(choices[i].Key, presetKey, StringComparison.OrdinalIgnoreCase))
                return i;
        }

        return 0;
    }

    public static FontFamily ResolveFontFamily(string? key, IReadOnlyList<EpubFontChoice> choices, EpubFontFamily legacyFallback = EpubFontFamily.Serif)
    {
        if (choices.Count == 0) return SerifFallback;
        int idx = FindFontIndex(key, choices, legacyFallback);
        return choices[idx].FontFamily;
    }
}
