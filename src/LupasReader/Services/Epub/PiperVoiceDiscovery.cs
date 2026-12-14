using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace LupasReader.Services.Epub;

internal sealed record DiscoveredPiperVoice(
    string Id,
    string DisplayName,
    string LanguageCode,
    string LanguageName,
    string ModelPath,
    string ConfigJsonPath,
    string TokensPath,
    string VoiceFolder);

/// <summary>
/// Discovers Piper ONNX voices under &lt;exe&gt;\voices\ and %AppData%\LupasReader\voices\,
/// and prepares raw rhasspy/piper-voices models for sherpa-onnx on first use.
/// </summary>
internal static class PiperVoiceDiscovery
{
    public const string IdPrefix = "sherpa:";

    public static string ExecutableVoicesRoot => Path.Combine(AppContext.BaseDirectory, "voices");

    public static string UserDataVoicesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LupasReader",
        "voices");

    public static string GetPreferredVoicesFolder()
    {
        if (Directory.Exists(ExecutableVoicesRoot))
            return ExecutableVoicesRoot;
        Directory.CreateDirectory(UserDataVoicesRoot);
        return UserDataVoicesRoot;
    }

    public static string? FindEspeakDataDir()
    {
        string[] candidates =
        [
            Path.Combine(ExecutableVoicesRoot, "espeak-ng-data"),
            Path.Combine(AppContext.BaseDirectory, "espeak-ng-data"),
            Path.Combine(UserDataVoicesRoot, "espeak-ng-data"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LupasReader", "espeak-ng-data")
        ];

        foreach (var dir in candidates)
        {
            if (Directory.Exists(dir) && File.Exists(Path.Combine(dir, "phontab")))
                return dir;
        }
        return null;
    }

    public static IReadOnlyList<DiscoveredPiperVoice> DiscoverVoices()
    {
        var result = new List<DiscoveredPiperVoice>();
        var seenIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in new[] { ExecutableVoicesRoot, UserDataVoicesRoot })
        {
            if (!Directory.Exists(root)) continue;

            IEnumerable<string> onnxFiles;
            try
            {
                onnxFiles = Directory.EnumerateFiles(root, "*.onnx", SearchOption.AllDirectories);
            }
            catch
            {
                continue;
            }

            foreach (var modelPath in onnxFiles)
            {
                var voiceFolder = Path.GetDirectoryName(modelPath);
                if (string.IsNullOrEmpty(voiceFolder)) continue;

                var stem = Path.GetFileNameWithoutExtension(modelPath);
                if (string.IsNullOrWhiteSpace(stem)) continue;

                string id = IdPrefix + stem;
                if (!seenIds.Add(id)) continue;

                string jsonPath = modelPath + ".json";
                if (!File.Exists(jsonPath))
                {
                    var altJson = Path.Combine(voiceFolder, "config.json");
                    if (File.Exists(altJson)) jsonPath = altJson;
                }

                string tokensPath = Path.Combine(voiceFolder, "tokens.txt");
                var (langCode, langName, displayName) = ParseVoiceMetadata(stem, jsonPath);

                result.Add(new DiscoveredPiperVoice(
                    Id: id,
                    DisplayName: displayName,
                    LanguageCode: langCode,
                    LanguageName: langName,
                    ModelPath: modelPath,
                    ConfigJsonPath: jsonPath,
                    TokensPath: tokensPath,
                    VoiceFolder: voiceFolder));
            }
        }

        result.Sort((a, b) =>
        {
            int c = string.Compare(a.LanguageName, b.LanguageName, StringComparison.CurrentCultureIgnoreCase);
            return c != 0 ? c : string.Compare(a.DisplayName, b.DisplayName, StringComparison.CurrentCultureIgnoreCase);
        });

        return result;
    }

    /// <summary>
    /// Ensures tokens.txt and ONNX metadata_props (comment=piper) exist for raw Piper models.
    /// </summary>
    public static void EnsureSherpaReady(DiscoveredPiperVoice voice)
    {
        if (!File.Exists(voice.ConfigJsonPath))
            return;

        using var doc = JsonDocument.Parse(File.ReadAllText(voice.ConfigJsonPath, Encoding.UTF8));
        var root = doc.RootElement;

        if (NeedsTokensRegeneration(voice.TokensPath) &&
            root.TryGetProperty("phoneme_id_map", out var idMap) &&
            idMap.ValueKind == JsonValueKind.Object)
        {
            using var writer = new StreamWriter(voice.TokensPath, append: false, new UTF8Encoding(false));
            foreach (var prop in idMap.EnumerateObject())
            {
                if (CountRunes(prop.Name) == 1 &&
                    prop.Value.ValueKind == JsonValueKind.Array &&
                    prop.Value.GetArrayLength() > 0)
                {
                    int tokenId = prop.Value[0].GetInt32();
                    writer.Write(prop.Name);
                    writer.Write(' ');
                    writer.Write(tokenId);
                    writer.Write('\n');
                }
            }
        }

        if (!HasPiperCommentMetadata(voice.ModelPath))
        {
            string language = TryGetNestedString(root, "language", "name_english") ?? "English";
            string espeakVoice = TryGetNestedString(root, "espeak", "voice") ?? "en-us";
            int nSpeakers = root.TryGetProperty("num_speakers", out var ns) && ns.ValueKind == JsonValueKind.Number
                ? ns.GetInt32()
                : 1;
            int sampleRate = root.TryGetProperty("audio", out var audio) &&
                             audio.TryGetProperty("sample_rate", out var sr) &&
                             sr.ValueKind == JsonValueKind.Number
                ? sr.GetInt32()
                : 22050;

            AppendOnnxMetadataProps(voice.ModelPath,
            [
                ("model_type", "vits"),
                ("comment", "piper"),
                ("language", language),
                ("voice", espeakVoice),
                ("has_espeak", "1"),
                ("n_speakers", nSpeakers.ToString(CultureInfo.InvariantCulture)),
                ("sample_rate", sampleRate.ToString(CultureInfo.InvariantCulture))
            ]);
        }
    }

    private static bool NeedsTokensRegeneration(string tokensPath)
    {
        if (!File.Exists(tokensPath)) return true;
        try
        {
            foreach (var line in File.ReadLines(tokensPath, Encoding.UTF8))
            {
                int idx = line.LastIndexOf(' ');
                if (idx <= 0 || CountRunes(line[..idx]) != 1)
                    return true;
            }
            return false;
        }
        catch
        {
            return true;
        }
    }

    private static int CountRunes(string s)
    {
        int count = 0;
        foreach (var _ in s.EnumerateRunes()) count++;
        return count;
    }

    private static (string LangCode, string LangName, string DisplayName) ParseVoiceMetadata(string stem, string jsonPath)
    {
        // Typical Piper stem: es_ES-davefx-medium
        string[] parts = stem.Split('-', 3, StringSplitOptions.RemoveEmptyEntries);
        string rawLocale = parts.Length >= 2 && parts[0].Contains('_') ? parts[0] : "";
        string speaker = parts.Length >= 2 && !string.IsNullOrEmpty(rawLocale) ? parts[1] : stem;
        string quality = parts.Length >= 3 ? parts[2] : "";

        if (string.IsNullOrEmpty(rawLocale) && File.Exists(jsonPath))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(jsonPath, Encoding.UTF8));
                rawLocale = TryGetNestedString(doc.RootElement, "language", "code")
                         ?? TryGetNestedString(doc.RootElement, "espeak", "voice")
                         ?? "";
            }
            catch { }
        }

        string langCode = rawLocale.Replace('_', '-');
        string langName = ResolveLanguageName(langCode);
        string displayName = string.IsNullOrEmpty(quality)
            ? speaker
            : $"{speaker} ({quality})";

        return (langCode, langName, displayName);
    }

    private static string ResolveLanguageName(string bcp47)
    {
        if (string.IsNullOrWhiteSpace(bcp47)) return "";
        try
        {
            var culture = CultureInfo.GetCultureInfo(bcp47);
            string native = culture.NativeName;
            return string.IsNullOrEmpty(native) ? bcp47 : char.ToUpper(native[0]) + native[1..];
        }
        catch
        {
            return bcp47;
        }
    }

    private static string? TryGetNestedString(JsonElement root, string objName, string propName)
    {
        if (root.TryGetProperty(objName, out var obj) &&
            obj.ValueKind == JsonValueKind.Object &&
            obj.TryGetProperty(propName, out var prop) &&
            prop.ValueKind == JsonValueKind.String)
        {
            return prop.GetString();
        }
        return null;
    }

    /// <summary>
    /// Scans top-level protobuf fields of an ONNX ModelProto to check if metadata_props (field 14)
    /// already contains comment=piper.
    /// </summary>
    private static bool HasPiperCommentMetadata(string onnxPath)
    {
        try
        {
            using var fs = new FileStream(onnxPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            while (fs.Position < fs.Length)
            {
                if (!TryReadVarint(fs, out ulong tag)) break;
                int fieldNumber = (int)(tag >> 3);
                int wireType = (int)(tag & 0x7);

                if (wireType == 2) // Length-delimited
                {
                    if (!TryReadVarint(fs, out ulong len)) break;
                    if (fieldNumber == 14 && len > 0 && len < 4096)
                    {
                        byte[] entry = new byte[len];
                        if (fs.Read(entry, 0, entry.Length) != entry.Length) break;
                        if (IsCommentPiperEntry(entry)) return true;
                    }
                    else
                    {
                        fs.Seek((long)len, SeekOrigin.Current);
                    }
                }
                else if (wireType == 0) // Varint
                {
                    if (!TryReadVarint(fs, out _)) break;
                }
                else if (wireType == 1) // 64-bit
                {
                    fs.Seek(8, SeekOrigin.Current);
                }
                else if (wireType == 5) // 32-bit
                {
                    fs.Seek(4, SeekOrigin.Current);
                }
                else
                {
                    break;
                }
            }
        }
        catch
        {
            return false;
        }
        return false;
    }

    private static bool IsCommentPiperEntry(byte[] entry)
    {
        int pos = 0;
        string? key = null;
        string? val = null;

        while (pos < entry.Length)
        {
            if (!TryReadVarint(entry, ref pos, out ulong tag)) break;
            int field = (int)(tag >> 3);
            int wire = (int)(tag & 0x7);
            if (wire != 2) break;
            if (!TryReadVarint(entry, ref pos, out ulong len) || pos + (int)len > entry.Length) break;
            string s = Encoding.UTF8.GetString(entry, pos, (int)len);
            pos += (int)len;
            if (field == 1) key = s;
            else if (field == 2) val = s;
        }

        return string.Equals(key, "comment", StringComparison.Ordinal) &&
               string.Equals(val, "piper", StringComparison.OrdinalIgnoreCase);
    }

    private static void AppendOnnxMetadataProps(string onnxPath, (string Key, string Value)[] props)
    {
        using var ms = new MemoryStream();
        foreach (var (key, value) in props)
        {
            byte[] keyBytes = Encoding.UTF8.GetBytes(key);
            byte[] valBytes = Encoding.UTF8.GetBytes(value);

            using var entry = new MemoryStream();
            // StringStringEntryProto.key (field 1, wire 2 -> 0x0A)
            entry.WriteByte(0x0A);
            WriteVarint(entry, (ulong)keyBytes.Length);
            entry.Write(keyBytes);
            // StringStringEntryProto.value (field 2, wire 2 -> 0x12)
            entry.WriteByte(0x12);
            WriteVarint(entry, (ulong)valBytes.Length);
            entry.Write(valBytes);

            byte[] entryBytes = entry.ToArray();
            // ModelProto.metadata_props (field 14, wire 2 -> 0x72)
            ms.WriteByte(0x72);
            WriteVarint(ms, (ulong)entryBytes.Length);
            ms.Write(entryBytes);
        }

        using var fs = new FileStream(onnxPath, FileMode.Append, FileAccess.Write, FileShare.None);
        ms.Position = 0;
        ms.CopyTo(fs);
    }

    private static bool TryReadVarint(Stream s, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (true)
        {
            int b = s.ReadByte();
            if (b < 0) return false;
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
            if (shift >= 64) return false;
        }
    }

    private static bool TryReadVarint(byte[] buf, ref int pos, out ulong value)
    {
        value = 0;
        int shift = 0;
        while (pos < buf.Length)
        {
            byte b = buf[pos++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0) return true;
            shift += 7;
            if (shift >= 64) return false;
        }
        return false;
    }

    private static void WriteVarint(Stream s, ulong value)
    {
        while (value >= 0x80)
        {
            s.WriteByte((byte)((value & 0x7F) | 0x80));
            value >>= 7;
        }
        s.WriteByte((byte)value);
    }
}
