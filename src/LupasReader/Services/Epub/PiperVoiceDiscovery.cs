using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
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
        try { Directory.CreateDirectory(UserDataVoicesRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"[PiperVoiceDiscovery] No se pudo crear '{UserDataVoicesRoot}': {ex.Message}");
        }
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

            List<string> onnxFiles;
            try
            {
                var enumOpts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                onnxFiles = Directory.EnumerateFiles(root, "*.onnx", enumOpts).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"[PiperVoiceDiscovery] No se pudieron enumerar voces en '{root}': {ex.Message}");
                continue;
            }

            foreach (var modelPath in onnxFiles)
            {
                if (PiperVoiceCatalog.IsInsidePreparedFolder(modelPath, root)) continue;
                try
                {
                    if (new FileInfo(modelPath).Length <= 0) continue;
                }
                catch { continue; }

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

    private static readonly ConcurrentDictionary<string, object> ModelLocks = new(StringComparer.OrdinalIgnoreCase);

    private enum MetadataCheckStatus
    {
        Present,
        Missing,
        Error
    }

    /// <summary>
    /// Ensures tokens.txt and ONNX metadata_props (comment=piper) exist for raw Piper models.
    /// SEC-06: never modifies the user's files in-place; preparation always happens on a
    /// copy under %AppData%\LupasReader\voices\.prepared\.
    /// </summary>
    public static DiscoveredPiperVoice EnsureSherpaReady(DiscoveredPiperVoice voice)
    {
        if (!File.Exists(voice.ConfigJsonPath))
            return voice;

        string key = Path.GetFullPath(voice.ModelPath);
        object gate = ModelLocks.GetOrAdd(key, _ => new object());
        lock (gate)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(voice.ConfigJsonPath, Encoding.UTF8));
            var root = doc.RootElement;

            bool needsTokens = NeedsTokensRegeneration(voice.TokensPath);
            var metaStatus = HasPiperCommentMetadata(voice.ModelPath);
            bool needsMetadata = metaStatus == MetadataCheckStatus.Missing;

            if (!needsTokens && !needsMetadata)
                return voice;

            // Work on the writable prepared copy; the original folder is left untouched.
            DiscoveredPiperVoice target = MirrorToPreparedFolder(voice);
            bool mirrorNeedsTokens = NeedsTokensRegeneration(target.TokensPath);
            bool mirrorNeedsMeta = HasPiperCommentMetadata(target.ModelPath) == MetadataCheckStatus.Missing;
            PrepareVoiceInPlace(target, root, mirrorNeedsTokens, mirrorNeedsMeta);
            return target;
        }
    }

    private static void PrepareVoiceInPlace(
        DiscoveredPiperVoice voice,
        JsonElement root,
        bool needsTokens,
        bool needsMetadata)
    {
        if (needsTokens &&
            root.TryGetProperty("phoneme_id_map", out var idMap) &&
            idMap.ValueKind == JsonValueKind.Object)
        {
            string tempTokens = $"{voice.TokensPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                using (var writer = new StreamWriter(tempTokens, append: false, new UTF8Encoding(false)))
                {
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

                File.Move(tempTokens, voice.TokensPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tempTokens)) File.Delete(tempTokens); } catch { }
            }
        }

        if (needsMetadata)
        {
            // Re-check status right before appending to avoid duplicate appends on concurrent/read errors.
            if (HasPiperCommentMetadata(voice.ModelPath) != MetadataCheckStatus.Missing)
                return;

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

            // AI-14: añadir metadatos a una copia temporal y reemplazar atómicamente para no corromper .prepared.
            string tempModel = $"{voice.ModelPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                File.Copy(voice.ModelPath, tempModel, overwrite: true);
                AppendOnnxMetadataProps(tempModel,
                [
                    ("model_type", "vits"),
                    ("comment", "piper"),
                    ("language", language),
                    ("voice", espeakVoice),
                    ("has_espeak", "1"),
                    ("n_speakers", nSpeakers.ToString(CultureInfo.InvariantCulture)),
                    ("sample_rate", sampleRate.ToString(CultureInfo.InvariantCulture))
                ]);
                File.Move(tempModel, voice.ModelPath, overwrite: true);
            }
            finally
            {
                try { if (File.Exists(tempModel)) File.Delete(tempModel); } catch { }
            }
        }
    }

    private static DiscoveredPiperVoice MirrorToPreparedFolder(DiscoveredPiperVoice voice)
    {
        string hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(voice.ModelPath))))[..16];
        string preparedDir = Path.Combine(UserDataVoicesRoot, ".prepared", hash);
        Directory.CreateDirectory(preparedDir);

        string modelDst = Path.Combine(preparedDir, Path.GetFileName(voice.ModelPath));
        string configDst = Path.Combine(preparedDir, Path.GetFileName(voice.ConfigJsonPath));
        string tokensDst = Path.Combine(preparedDir, "tokens.txt");

        if (!File.Exists(modelDst) || new FileInfo(modelDst).Length < new FileInfo(voice.ModelPath).Length)
            CopyFileAtomic(voice.ModelPath, modelDst);
        if (!File.Exists(configDst))
            CopyFileAtomic(voice.ConfigJsonPath, configDst);
        if (!File.Exists(tokensDst) && File.Exists(voice.TokensPath))
            CopyFileAtomic(voice.TokensPath, tokensDst);

        return voice with
        {
            ModelPath = modelDst,
            ConfigJsonPath = configDst,
            TokensPath = tokensDst,
            VoiceFolder = preparedDir
        };
    }

    private static void CopyFileAtomic(string src, string dst)
    {
        string tmp = $"{dst}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.Copy(src, tmp, overwrite: true);
            File.Move(tmp, dst, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
        }
    }

    internal static bool NeedsTokensRegeneration(string tokensPath)
    {
        if (!File.Exists(tokensPath)) return true;
        try
        {
            int count = 0;
            foreach (var line in File.ReadLines(tokensPath, Encoding.UTF8))
            {
                if (string.IsNullOrEmpty(line)) continue;
                int idx = line.LastIndexOf(' ');
                if (idx <= 0 || CountRunes(line[..idx]) != 1)
                    return true;
                count++;
            }
            return count == 0;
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
            catch (Exception ex)
            {
                Trace.TraceWarning($"[PiperVoiceDiscovery] Metadatos JSON inválidos en '{jsonPath}': {ex.Message}");
            }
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
    /// already contains comment=piper. Fails closed (Error) on I/O errors to avoid duplicate appends.
    /// </summary>
    private static MetadataCheckStatus HasPiperCommentMetadata(string onnxPath)
    {
        try
        {
            using var fs = new FileStream(onnxPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            while (fs.Position < fs.Length)
            {
                if (!TryReadVarint(fs, out ulong tag)) return MetadataCheckStatus.Error;
                int fieldNumber = (int)(tag >> 3);
                int wireType = (int)(tag & 0x7);

                if (wireType == 2) // Length-delimited
                {
                    if (!TryReadVarint(fs, out ulong len)) return MetadataCheckStatus.Error;
                    ulong remaining = (ulong)Math.Max(0, fs.Length - fs.Position);
                    if (len > remaining) return MetadataCheckStatus.Error;

                    if (fieldNumber == 14 && len > 0 && len < 4096)
                    {
                        byte[] entry = new byte[len];
                        if (!ReadExact(fs, entry)) return MetadataCheckStatus.Error;
                        if (IsCommentPiperEntry(entry)) return MetadataCheckStatus.Present;
                    }
                    else
                    {
                        fs.Seek((long)len, SeekOrigin.Current);
                    }
                }
                else if (wireType == 0) // Varint
                {
                    if (!TryReadVarint(fs, out _)) return MetadataCheckStatus.Error;
                }
                else if (wireType == 1) // 64-bit
                {
                    if (fs.Length - fs.Position < 8) return MetadataCheckStatus.Error;
                    fs.Seek(8, SeekOrigin.Current);
                }
                else if (wireType == 5) // 32-bit
                {
                    if (fs.Length - fs.Position < 4) return MetadataCheckStatus.Error;
                    fs.Seek(4, SeekOrigin.Current);
                }
                else
                {
                    return MetadataCheckStatus.Error;
                }
            }
            return MetadataCheckStatus.Missing;
        }
        catch
        {
            return MetadataCheckStatus.Error;
        }
    }

    private static bool ReadExact(Stream s, byte[] buffer)
    {
        int offset = 0;
        while (offset < buffer.Length)
        {
            int r = s.Read(buffer, offset, buffer.Length - offset);
            if (r <= 0) return false;
            offset += r;
        }
        return true;
    }

    internal static bool IsCommentPiperEntry(byte[] entry)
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
            // AI-14: comparar len en ulong antes de castear a int para evitar desbordamiento (0x1_0000_0000 → 0).
            if (!TryReadVarint(entry, ref pos, out ulong len) || len > (ulong)(entry.Length - pos)) break;
            int sliceLen = (int)len;
            string s = Encoding.UTF8.GetString(entry, pos, sliceLen);
            pos += sliceLen;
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
