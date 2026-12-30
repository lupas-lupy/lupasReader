using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LupasReader.Services.Epub;

public sealed record DictionaryLookupResult(
    string DictionaryName,
    string MatchedWord,
    string Definition);

internal sealed class StarDictEntry
{
    public required string Word { get; init; }
    public required long Offset { get; init; }
    public required int Size { get; init; }
}

/// <summary>
/// Pure C# StarDict (.ifo + .idx[.gz] + .dict[.dz]) reader with random-access dictzip support.
/// </summary>
public sealed partial class StarDictDictionary
{
    private readonly object _sync = new();
    private readonly string _idxPath;
    private readonly string _dictPath;
    private readonly bool _isIdxGz;
    private readonly bool _isDictDz;
    private readonly int _offsetBits;
    private readonly string _sameTypeSequence;

    private volatile List<StarDictEntry>? _entries;
    private DictZipHeader? _dzHeader;

    public string BookName { get; }
    public int WordCount { get; }

    private StarDictDictionary(
        string idxPath,
        bool isIdxGz,
        string dictPath,
        bool isDictDz,
        string bookName,
        int wordCount,
        int offsetBits,
        string sameTypeSequence)
    {
        _idxPath = idxPath;
        _isIdxGz = isIdxGz;
        _dictPath = dictPath;
        _isDictDz = isDictDz;
        BookName = bookName;
        WordCount = wordCount;
        _offsetBits = offsetBits;
        _sameTypeSequence = sameTypeSequence;
    }

    public static StarDictDictionary? TryOpen(string ifoPath, LogService? log = null)
    {
        try
        {
            var meta = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var line in File.ReadLines(ifoPath, Encoding.UTF8))
            {
                int eq = line.IndexOf('=');
                if (eq > 0)
                    meta[line[..eq].Trim()] = line[(eq + 1)..].Trim();
            }

            string dir = Path.GetDirectoryName(ifoPath) ?? "";
            string stem = Path.GetFileNameWithoutExtension(ifoPath);

            string idxPath = Path.Combine(dir, stem + ".idx");
            bool isIdxGz = false;
            if (!File.Exists(idxPath))
            {
                string gz = idxPath + ".gz";
                if (!File.Exists(gz)) return null;
                idxPath = gz;
                isIdxGz = true;
            }

            string dictPath = Path.Combine(dir, stem + ".dict.dz");
            bool isDictDz = true;
            if (!File.Exists(dictPath))
            {
                dictPath = Path.Combine(dir, stem + ".dict");
                isDictDz = false;
                if (!File.Exists(dictPath)) return null;
            }

            string bookName = meta.TryGetValue("bookname", out var bn) && !string.IsNullOrWhiteSpace(bn)
                ? bn
                : stem;
            int wordCount = meta.TryGetValue("wordcount", out var wc) && int.TryParse(wc, out int w) ? w : 0;
            int offsetBits = meta.TryGetValue("idxoffsetbits", out var ob) && int.TryParse(ob, out int b) && b == 64 ? 64 : 32;
            string sameType = meta.TryGetValue("sametypesequence", out var sts) ? sts : "";

            return new StarDictDictionary(idxPath, isIdxGz, dictPath, isDictDz, bookName, wordCount, offsetBits, sameType);
        }
        catch (Exception ex)
        {
            if (log is not null) log.Warn("Dictionary", $"No se pudo abrir el diccionario '{ifoPath}'", ex);
            else Trace.TraceWarning($"[Dictionary] No se pudo abrir '{ifoPath}': {ex.Message}");
            return null;
        }
    }

    public IReadOnlyList<DictionaryLookupResult> Lookup(string query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return Array.Empty<DictionaryLookupResult>();

        EnsureLoaded();
        if (_entries is null || _entries.Count == 0)
            return Array.Empty<DictionaryLookupResult>();

        string clean = query.Trim();
        var candidates = BuildCandidateForms(clean);

        var matches = new List<StarDictEntry>();
        var seenOffsets = new HashSet<long>();

        foreach (var cand in candidates)
        {
            FindExactMatches(cand, matches, seenOffsets);
            if (matches.Count >= 6) break;
        }

        if (matches.Count == 0)
        {
            // O(1) folded accent-insensitive index lookup across all normalized/inflected candidates.
            var foldedIndex = EnsureFoldedIndex();
            var triedFolded = new HashSet<string>(StringComparer.Ordinal);
            foreach (var cand in candidates)
            {
                string folded = RemoveDiacritics(cand).ToLowerInvariant();
                if (string.IsNullOrEmpty(folded) || !triedFolded.Add(folded))
                    continue;
                if (foldedIndex.TryGetValue(folded, out var foldedMatches))
                {
                    foreach (var entry in foldedMatches)
                    {
                        if (seenOffsets.Add(entry.Offset))
                            matches.Add(entry);
                        if (matches.Count >= 4) break;
                    }
                }
                if (matches.Count >= 4) break;
            }
        }

        var results = new List<DictionaryLookupResult>(matches.Count);
        foreach (var m in matches)
        {
            string? def = ReadDefinition(m);
            if (!string.IsNullOrWhiteSpace(def))
                results.Add(new DictionaryLookupResult(BookName, m.Word, def));
        }
        return results;
    }

    private void FindExactMatches(string target, List<StarDictEntry> matches, HashSet<long> seenOffsets)
    {
        if (_entries is null) return;

        // Binary search using OrdinalIgnoreCase (StarDict indices are ASCII/UTF-8 sorted)
        int lo = 0, hi = _entries.Count - 1;
        int found = -1;
        while (lo <= hi)
        {
            int mid = lo + ((hi - lo) >> 1);
            int cmp = string.Compare(_entries[mid].Word, target, StringComparison.OrdinalIgnoreCase);
            if (cmp == 0)
            {
                found = mid;
                break;
            }
            if (cmp < 0) lo = mid + 1;
            else hi = mid - 1;
        }

        if (found < 0) return;

        int i = found;
        while (i > 0 && string.Equals(_entries[i - 1].Word, target, StringComparison.OrdinalIgnoreCase))
            i--;

        while (i < _entries.Count && string.Equals(_entries[i].Word, target, StringComparison.OrdinalIgnoreCase))
        {
            if (seenOffsets.Add(_entries[i].Offset))
                matches.Add(_entries[i]);
            i++;
        }
    }

    private const long MaxIdxBytes = 128L * 1024 * 1024;
    private const int MaxEntrySizeBytes = 16 * 1024 * 1024;
    private const int MaxInitialEntryCapacity = 1_000_000;

    private static byte[] ReadStreamBounded(Stream stream, long maxBytes)
    {
        using var ms = new MemoryStream();
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException("StarDict compressed stream exceeds maximum allowed size.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private void EnsureLoaded()
    {
        if (_entries is not null) return;

        lock (_sync)
        {
            if (_entries is not null) return;

            byte[] idxBytes;
            if (_isIdxGz)
            {
                using var fs = new FileStream(_idxPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var gz = new GZipStream(fs, CompressionMode.Decompress);
                idxBytes = ReadStreamBounded(gz, MaxIdxBytes);
            }
            else
            {
                var info = new FileInfo(_idxPath);
                if (info.Length > MaxIdxBytes)
                    throw new InvalidDataException("StarDict index file exceeds maximum allowed size.");
                idxBytes = File.ReadAllBytes(_idxPath);
            }

            int maxFromIdx = idxBytes.Length / 6 + 16;
            int initialCap = Math.Clamp(WordCount, 16, Math.Min(MaxInitialEntryCapacity, maxFromIdx));
            var list = new List<StarDictEntry>(initialCap);
            int pos = 0;
            int offsetLen = _offsetBits == 64 ? 8 : 4;

            while (pos < idxBytes.Length)
            {
                int zero = Array.IndexOf(idxBytes, (byte)0, pos);
                if (zero < 0 || zero + 1 + offsetLen + 4 > idxBytes.Length)
                    break;

                string word = Encoding.UTF8.GetString(idxBytes, pos, zero - pos);
                pos = zero + 1;

                long offset = offsetLen == 8
                    ? BinaryPrimitives.ReadInt64BigEndian(idxBytes.AsSpan(pos, 8))
                    : BinaryPrimitives.ReadUInt32BigEndian(idxBytes.AsSpan(pos, 4));
                pos += offsetLen;

                uint rawSize = BinaryPrimitives.ReadUInt32BigEndian(idxBytes.AsSpan(pos, 4));
                pos += 4;

                if (!string.IsNullOrEmpty(word) && offset >= 0 && rawSize > 0 && rawSize <= MaxEntrySizeBytes)
                    list.Add(new StarDictEntry { Word = word, Offset = offset, Size = (int)rawSize });
            }

            list.Sort((a, b) => string.Compare(a.Word, b.Word, StringComparison.OrdinalIgnoreCase));

            if (_isDictDz)
                _dzHeader = DictZipHeader.TryRead(_dictPath);

            _entries = list;
        }

        // AI-18: precalentar índice folded en segundo plano para evitar latencia O(n) en el primer miss.
        _ = Task.Run(() => EnsureFoldedIndex());
    }

    internal bool IsFoldedIndexBuilt => Volatile.Read(ref _foldedIndex) is not null;

    private Dictionary<string, List<StarDictEntry>>? _foldedIndex;

    private Dictionary<string, List<StarDictEntry>> EnsureFoldedIndex()
    {
        var existing = Volatile.Read(ref _foldedIndex);
        if (existing is not null) return existing;

        lock (_sync)
        {
            if (_foldedIndex is not null) return _foldedIndex;
            var entries = _entries ?? [];
            var map = new Dictionary<string, List<StarDictEntry>>(StringComparer.Ordinal);
            foreach (var entry in entries)
            {
                string key = RemoveDiacritics(entry.Word).ToLowerInvariant();
                if (!map.TryGetValue(key, out var list))
                {
                    list = [];
                    map[key] = list;
                }
                if (list.Count < 4)
                    list.Add(entry);
            }
            Volatile.Write(ref _foldedIndex, map);
            return map;
        }
    }

    private string? ReadDefinition(StarDictEntry entry)
    {
        if (entry.Offset < 0 || entry.Size <= 0 || entry.Size > MaxEntrySizeBytes)
            return null;

        try
        {
            byte[] raw;
            if (_isDictDz)
            {
                raw = _dzHeader is not null
                    ? ReadDictZipRange(_dictPath, _dzHeader, entry.Offset, entry.Size)
                    : ReadGZipSequentialRange(_dictPath, entry.Offset, entry.Size);
            }
            else
            {
                using var fs = new FileStream(_dictPath, FileMode.Open, FileAccess.Read, FileShare.Read);
                if (entry.Offset >= fs.Length) return null;
                fs.Seek(entry.Offset, SeekOrigin.Begin);
                int toRead = (int)Math.Min(entry.Size, fs.Length - entry.Offset);
                raw = new byte[toRead];
                int total = 0;
                while (total < toRead)
                {
                    int read = fs.Read(raw, total, toRead - total);
                    if (read <= 0) break;
                    total += read;
                }
                if (total < raw.Length) Array.Resize(ref raw, total);
            }

            return FormatEntryBytes(raw);
        }
        catch
        {
            return null;
        }
    }

    private string FormatEntryBytes(byte[] raw)
    {
        if (raw.Length == 0) return "";

        var parts = new List<string>();
        int pos = 0;

        if (!string.IsNullOrEmpty(_sameTypeSequence))
        {
            for (int i = 0; i < _sameTypeSequence.Length && pos < raw.Length; i++)
            {
                char typeChar = _sameTypeSequence[i];
                bool isLast = i == _sameTypeSequence.Length - 1;
                if (!ReadAndFormatField(raw, ref pos, typeChar, isLast, parts))
                    break;
            }
        }
        else
        {
            while (pos < raw.Length)
            {
                char typeChar = (char)raw[pos++];
                if (!ReadAndFormatField(raw, ref pos, typeChar, isLast: false, parts))
                    break;
            }
        }

        if (parts.Count == 0) return "";
        string combined = string.Join("\n\n", parts);
        combined = combined.Replace("\r\n", "\n");
        combined = InlineSenseBreakRegex().Replace(combined, "\n");
        combined = SectionHeaderRegex().Replace(combined, "\n\n");
        combined = MultiBlankLinesRegex().Replace(combined, "\n\n").Trim();
        combined = NumberedSenseRegex().Replace(combined, "${n} - ");
        return combined;
    }

    private static bool ReadAndFormatField(byte[] raw, ref int pos, char typeChar, bool isLast, List<string> parts)
    {
        if (pos >= raw.Length) return false;
        bool isBinary = char.IsUpper(typeChar);
        if (isBinary)
        {
            if (isLast)
            {
                pos = raw.Length;
                return false;
            }
            if (pos + 4 > raw.Length) return false;
            uint len = BinaryPrimitives.ReadUInt32BigEndian(raw.AsSpan(pos, 4));
            pos += 4;
            if (len > (uint)(raw.Length - pos)) return false;
            pos += (int)len;
            return true;
        }

        int end;
        if (isLast)
        {
            end = raw.Length;
            while (end > pos && raw[end - 1] == 0)
                end--;
        }
        else
        {
            int zero = Array.IndexOf(raw, (byte)0, pos);
            end = zero >= 0 ? zero : raw.Length;
        }

        if (end > pos)
        {
            string text = Encoding.UTF8.GetString(raw, pos, end - pos);
            if (typeChar is 'h' or 'g' or 'x' or 'k')
            {
                text = HtmlBreakRegex().Replace(text, "\n");
                text = HtmlLineEndRegex().Replace(text, "\n");
                text = HtmlBlockEndRegex().Replace(text, "\n\n");
                text = HtmlTagRegex().Replace(text, "");
                text = WebUtility.HtmlDecode(text);
            }
            text = text.Trim();
            if (!string.IsNullOrEmpty(text))
                parts.Add(text);
        }

        pos = end < raw.Length && raw[end] == 0 ? end + 1 : end;
        return true;
    }

    private static byte[] ReadDictZipRange(string path, DictZipHeader hdr, long offset, int size)
    {
        if (offset < 0 || size <= 0 || size > MaxEntrySizeBytes || hdr.ChunkLength <= 0)
            return [];
        if (offset > long.MaxValue - (size - 1))
            return [];

        long startChunkL = offset / hdr.ChunkLength;
        long endChunkL = (offset + size - 1) / hdr.ChunkLength;
        if (startChunkL < 0 || startChunkL >= hdr.ChunkOffsets.Length || endChunkL < startChunkL)
            return [];

        int startChunk = (int)startChunkL;
        int endChunk = (int)Math.Min(endChunkL, hdr.ChunkOffsets.Length - 1);
        long maxChunkDecomp = Math.Max((long)hdr.ChunkLength * 2, 1024L * 1024);

        var output = new byte[size];
        int written = 0;

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        for (int c = startChunk; c <= endChunk; c++)
        {
            long chunkFileStart = hdr.DataStart + hdr.ChunkOffsets[c];
            int compressedLen = hdr.ChunkSizes[c];
            if (compressedLen <= 0 || compressedLen > MaxEntrySizeBytes || chunkFileStart < 0 || chunkFileStart >= fs.Length)
                break;

            fs.Seek(chunkFileStart, SeekOrigin.Begin);
            byte[] comp = new byte[compressedLen];
            int got = 0;
            while (got < compressedLen)
            {
                int r = fs.Read(comp, got, compressedLen - got);
                if (r <= 0) break;
                got += r;
            }

            using var compMs = new MemoryStream(comp, 0, got);
            using var deflate = new DeflateStream(compMs, CompressionMode.Decompress);
            byte[] chunkData = ReadStreamBounded(deflate, maxChunkDecomp);

            long chunkLogicalStart = (long)c * hdr.ChunkLength;
            int copyFrom = (int)Math.Max(0, offset - chunkLogicalStart);
            int avail = chunkData.Length - copyFrom;
            int toCopy = Math.Min(avail, size - written);
            if (toCopy > 0)
            {
                Buffer.BlockCopy(chunkData, copyFrom, output, written, toCopy);
                written += toCopy;
            }
        }

        if (written < size) Array.Resize(ref output, written);
        return output;
    }

    private static byte[] ReadGZipSequentialRange(string path, long offset, int size)
    {
        if (offset < 0 || size <= 0 || size > MaxEntrySizeBytes)
            return [];

        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var gz = new GZipStream(fs, CompressionMode.Decompress);
        byte[] skip = new byte[8192];
        long remaining = offset;
        long maxSkip = 512L * 1024 * 1024;
        if (remaining > maxSkip) return [];

        while (remaining > 0)
        {
            int r = gz.Read(skip, 0, (int)Math.Min(skip.Length, remaining));
            if (r <= 0) break;
            remaining -= r;
        }

        byte[] result = new byte[size];
        int total = 0;
        while (total < size)
        {
            int r = gz.Read(result, total, size - total);
            if (r <= 0) break;
            total += r;
        }
        if (total < size) Array.Resize(ref result, total);
        return result;
    }

    private static List<string> BuildCandidateForms(string word)
    {
        var forms = new List<string> { word };
        string lower = word.ToLowerInvariant();
        if (lower != word) forms.Add(lower);

        // Strip trailing punctuation if user selected a word with punctuation
        string trimmed = lower.Trim('.', ',', ';', ':', '!', '?', '¡', '¿', '"', '\'', '(', ')', '[', ']', '«', '»');
        if (!string.IsNullOrEmpty(trimmed) && !forms.Contains(trimmed))
            forms.Add(trimmed);

        // Basic plural/inflection fallbacks (EN/ES)
        if (trimmed.Length > 3)
        {
            if (trimmed.EndsWith("ies", StringComparison.Ordinal))
                forms.Add(trimmed[..^3] + "y");
            if (trimmed.EndsWith("es", StringComparison.Ordinal))
                forms.Add(trimmed[..^2]);
            if (trimmed.EndsWith("s", StringComparison.Ordinal))
                forms.Add(trimmed[..^1]);
            if (trimmed.EndsWith("ed", StringComparison.Ordinal) && trimmed.Length > 4)
                forms.Add(trimmed[..^2]);
            if (trimmed.EndsWith("ing", StringComparison.Ordinal) && trimmed.Length > 5)
                forms.Add(trimmed[..^3]);
        }
        return forms;
    }

    private static string RemoveDiacritics(string text)
    {
        var norm = text.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(norm.Length);
        foreach (char c in norm)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
                sb.Append(c);
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    private sealed class DictZipHeader
    {
        public required int ChunkLength { get; init; }
        public required long DataStart { get; init; }
        public required int[] ChunkSizes { get; init; }
        public required long[] ChunkOffsets { get; init; }

        public static DictZipHeader? TryRead(string path, LogService? log = null)
        {
            try
            {
                using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                using var br = new BinaryReader(fs);
                byte id1 = br.ReadByte();
                byte id2 = br.ReadByte();
                byte cm = br.ReadByte();
                byte flg = br.ReadByte();
                if (id1 != 0x1F || id2 != 0x8B || cm != 8 || (flg & 0x04) == 0)
                    return null;

                fs.Seek(6, SeekOrigin.Current); // MTIME + XFL + OS
                ushort xlen = br.ReadUInt16();
                long extraEnd = fs.Position + xlen;

                int chunkLength = 0;
                int[]? chunkSizes = null;

                while (fs.Position + 4 <= extraEnd)
                {
                    byte s1 = br.ReadByte();
                    byte s2 = br.ReadByte();
                    ushort slen = br.ReadUInt16();
                    if (s1 == (byte)'R' && s2 == (byte)'A' && slen >= 6)
                    {
                        ushort ver = br.ReadUInt16();
                        if (ver == 1)
                        {
                            chunkLength = br.ReadUInt16();
                            ushort chunkCount = br.ReadUInt16();
                            if (slen < 6 + chunkCount * 2 || fs.Position + chunkCount * 2 > extraEnd || fs.Position + chunkCount * 2 > fs.Length)
                                return null;
                            chunkSizes = new int[chunkCount];
                            for (int i = 0; i < chunkCount; i++)
                                chunkSizes[i] = br.ReadUInt16();
                        }
                        break;
                    }
                    fs.Seek(slen, SeekOrigin.Current);
                }

                if (chunkLength <= 0 || chunkSizes is null || chunkSizes.Length == 0)
                    return null;

                fs.Position = extraEnd;
                if ((flg & 0x08) != 0) while (fs.ReadByte() > 0) { } // FNAME
                if ((flg & 0x10) != 0) while (fs.ReadByte() > 0) { } // FCOMMENT
                if ((flg & 0x02) != 0) fs.Seek(2, SeekOrigin.Current); // FHCRC

                long dataStart = fs.Position;
                var offsets = new long[chunkSizes.Length];
                long acc = 0;
                for (int i = 0; i < chunkSizes.Length; i++)
                {
                    offsets[i] = acc;
                    acc += chunkSizes[i];
                }

                return new DictZipHeader
                {
                    ChunkLength = chunkLength,
                    DataStart = dataStart,
                    ChunkSizes = chunkSizes,
                    ChunkOffsets = offsets
                };
            }
            catch (Exception ex)
            {
                if (log is not null) log.Warn("Dictionary", $"No se pudo leer cabecera dictzip '{path}'", ex);
                else Trace.TraceWarning($"[Dictionary] Error leyendo cabecera dictzip '{path}': {ex.Message}");
                return null;
            }
        }
    }

    [GeneratedRegex(@"<br\s*/?>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBreakRegex();

    [GeneratedRegex(@"</(?:li|tr|dd|dt)>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlLineEndRegex();

    [GeneratedRegex(@"</(?:p|div|ul|ol|dl|h[1-6]|blockquote)>", RegexOptions.IgnoreCase)]
    private static partial Regex HtmlBlockEndRegex();

    [GeneratedRegex(@"<[^>]+>")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex(@"(?m)(?<=[^\n])\n(?=(?:Sin[oó]nimos|Ant[oó]nimos|Etimolog[ií]a|Pronunciaci[oó]n|Traducciones|Derivados|Compuestos|Locuciones|V[eé]ase tambi[eé]n|Ejemplos|Notas|Synonyms|Antonyms|Etymology|Pronunciation|Translations|Derived terms|Related terms|See also|Usage notes|Examples|Notes)(?:\s*:|\s*$))", RegexOptions.IgnoreCase)]
    private static partial Regex SectionHeaderRegex();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex MultiBlankLinesRegex();

    [GeneratedRegex(@"(?<=[.!?;:)\]""»])\s*(?=[1-9]\d?(?:[.)]\s*|(?=(?!st\b|nd\b|rd\b|th\b)[\p{Lu}(\[])))")]
    private static partial Regex InlineSenseBreakRegex();

    [GeneratedRegex(@"(?m)^(?<n>[1-9]\d?)(?:[.)]\s*|(?=(?!st\b|nd\b|rd\b|th\b)[\p{L}(\[«""¡¿]))")]
    private static partial Regex NumberedSenseRegex();
}

/// <summary>
/// Discovers and queries StarDict dictionaries from &lt;exe&gt;\dictionaries\ and %AppData%\LupasReader\dictionaries\.
/// </summary>
public sealed class DictionaryService
{
    private readonly object _sync = new();
    private readonly LogService? _log;
    private List<StarDictDictionary> _dictionaries = [];

    public static string ExecutableDictionariesRoot => Path.Combine(AppContext.BaseDirectory, "dictionaries");

    public static string UserDataDictionariesRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LupasReader",
        "dictionaries");

    public static string GetPreferredDictionariesFolder()
    {
        if (Directory.Exists(ExecutableDictionariesRoot))
            return ExecutableDictionariesRoot;
        try { Directory.CreateDirectory(UserDataDictionariesRoot); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"[Dictionary] No se pudo crear '{UserDataDictionariesRoot}': {ex.Message}");
        }
        return UserDataDictionariesRoot;
    }

    public DictionaryService(LogService? log = null)
    {
        _log = log;
        RefreshDictionaries();
    }

    public int DictionaryCount
    {
        get { lock (_sync) return _dictionaries.Count; }
    }

    public void RefreshDictionaries()
    {
        var loaded = new List<StarDictDictionary>();
        var seenNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var root in new[] { ExecutableDictionariesRoot, UserDataDictionariesRoot })
        {
            if (!Directory.Exists(root)) continue;

            List<string> ifos;
            try
            {
                var enumOpts = new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true };
                ifos = Directory.EnumerateFiles(root, "*.ifo", enumOpts).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogWarn($"No se pudieron enumerar diccionarios en '{root}'", ex);
                continue;
            }

            foreach (var ifo in ifos)
            {
                var dict = StarDictDictionary.TryOpen(ifo, _log);
                if (dict is not null && seenNames.Add(dict.BookName))
                    loaded.Add(dict);
            }
        }

        lock (_sync)
            _dictionaries = loaded;
    }

    public IReadOnlyList<DictionaryLookupResult> Lookup(string word)
    {
        List<StarDictDictionary> snapshot;
        lock (_sync)
            snapshot = [.. _dictionaries];

        var results = new List<DictionaryLookupResult>();
        foreach (var dict in snapshot)
        {
            try
            {
                results.AddRange(dict.Lookup(word));
            }
            catch (Exception ex)
            {
                // Keep searching other dictionaries if one dictionary file is corrupt.
                LogWarn($"Error consultando '{word}' en diccionario '{dict.BookName}'", ex);
            }
        }
        return results;
    }

    private void LogWarn(string message, Exception? ex = null)
    {
        if (_log is not null) _log.Warn("Dictionary", message, ex);
        else Trace.TraceWarning(ex is null ? $"[Dictionary] {message}" : $"[Dictionary] {message}: {ex.Message}");
    }
}
