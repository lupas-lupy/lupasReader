using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Avalonia.Platform;

namespace LupasReader.Services;

public sealed record LanguageOption(string Code, string Name);

public sealed class LocalizationService : INotifyPropertyChanged
{
    public const string FallbackLang = "en";
    public const string BaseLang = "es";

    public static readonly IReadOnlyList<LanguageOption> SupportedLanguages =
    [
        new("es", "Español"),
        new("en", "English"),
        new("it", "Italiano"),
        new("fr", "Français"),
        new("pt", "Português"),
        new("ca", "Català")
    ];

    private readonly Dictionary<string, Dictionary<string, string>> _dicts = new(StringComparer.OrdinalIgnoreCase);

    public string CurrentSetting { get; private set; } = "auto";
    public string CurrentLanguage { get; private set; } = BaseLang;

    public event PropertyChangedEventHandler? PropertyChanged;

    public LocalizationService()
    {
        LoadAllLocales();
    }

    private void LoadAllLocales()
    {
        foreach (var lang in SupportedLanguages)
        {
            try
            {
                string? json = null;
                try
                {
                    var uri = new Uri($"avares://LupasReader/Assets/Locales/{lang.Code}.json");
                    if (AssetLoader.Exists(uri))
                    {
                        using var stream = AssetLoader.Open(uri);
                        using var sr = new StreamReader(stream);
                        json = sr.ReadToEnd();
                    }
                }
                catch
                {
                    // AssetLoader puede no estar inicializado en tests unitarios
                }

                if (json is null)
                {
                    var diskPath = Path.Combine(AppContext.BaseDirectory, "Assets", "Locales", $"{lang.Code}.json");
                    if (File.Exists(diskPath))
                        json = File.ReadAllText(diskPath);
                }

                if (!string.IsNullOrWhiteSpace(json))
                {
                    var dict = JsonSerializer.Deserialize<Dictionary<string, string>>(json);
                    if (dict is not null)
                        _dicts[lang.Code] = dict;
                }
            }
            catch
            {
                // Ignorar locale dañado
            }
        }
    }

    public string this[string key] => Translate(key);

    public void SetLanguage(string? setting)
    {
        CurrentSetting = string.IsNullOrWhiteSpace(setting) ? "auto" : setting;
        CurrentLanguage = ResolveLanguage(CurrentSetting, CultureInfo.CurrentUICulture.Name);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CurrentLanguage)));
    }

    public static string ResolveLanguage(string? setting, string? systemLocale)
    {
        if (!string.IsNullOrWhiteSpace(setting) &&
            !string.Equals(setting, "auto", StringComparison.OrdinalIgnoreCase) &&
            SupportedLanguages.Any(l => string.Equals(l.Code, setting, StringComparison.OrdinalIgnoreCase)))
        {
            return setting.ToLowerInvariant();
        }

        var baseCode = (systemLocale ?? "").ToLowerInvariant().Split('-', '_')[0];
        return SupportedLanguages.Any(l => l.Code == baseCode) ? baseCode : FallbackLang;
    }

    public string Translate(string key, params (string Key, object? Value)[] args)
    {
        string raw = LookupRaw(key);
        if (args.Length == 0) return StripSmallHtml(raw);

        foreach (var (k, v) in args)
        {
            raw = raw.Replace("{" + k + "}", v?.ToString() ?? "", StringComparison.Ordinal);
        }
        return StripSmallHtml(raw);
    }

    private string LookupRaw(string key)
    {
        foreach (var code in new[] { CurrentLanguage, FallbackLang, BaseLang }.Distinct())
        {
            if (_dicts.TryGetValue(code, out var dict) && dict.TryGetValue(key, out var val))
                return val;
        }
        return key;
    }

    private static string StripSmallHtml(string text)
    {
        if (!text.Contains('<')) return text;
        return Regex.Replace(text, "</?(small|strong|b|i)>", "", RegexOptions.IgnoreCase);
    }
}
