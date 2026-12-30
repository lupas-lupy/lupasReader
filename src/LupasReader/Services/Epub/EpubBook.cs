using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using LupasReader.Models;
using LupasReader.Services.Sources;

namespace LupasReader.Services.Epub;

public sealed record EpubChapterInfo(int Index, string Id, string Href, string Title);

public sealed partial class EpubTocItem : ObservableObject
{
    public string Title { get; }
    public string Href { get; }
    public int ChapterIndex { get; }
    public ObservableCollection<EpubTocItem> Children { get; } = [];

    [ObservableProperty] private bool _isActive;

    public EpubTocItem(string title, string href, int chapterIndex)
    {
        Title = title;
        Href = href;
        ChapterIndex = chapterIndex;
    }
}

public sealed partial class EpubBook : IDisposable
{
    private readonly ZipArchive? _archive;
    private readonly object _zipLock = new();
    private readonly Dictionary<string, ZipArchiveEntry>? _entryMap;
    private readonly IReadOnlyList<IReadOnlyList<EpubContentBlock>>? _prebuiltChapterBlocks;
    private readonly Func<string, byte[]?>? _resourceResolver;
    private readonly Dictionary<string, string> _cssTextCache = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _disposed;

    public string FilePath { get; }
    public string Title { get; }
    public ComicMetadata Metadata { get; }
    public string? Language { get; }
    public byte[]? CoverBytes { get; }
    public IReadOnlyList<EpubChapterInfo> Chapters { get; }
    public IReadOnlyList<EpubTocItem> Toc { get; }
    public bool IsComicLike { get; }
    public IReadOnlyList<string> ComicImageEntries { get; }

    private EpubBook(
        ZipArchive? archive,
        Dictionary<string, ZipArchiveEntry>? entryMap,
        string filePath,
        string title,
        ComicMetadata metadata,
        byte[]? coverBytes,
        IReadOnlyList<EpubChapterInfo> chapters,
        IReadOnlyList<EpubTocItem> toc,
        bool isComicLike,
        IReadOnlyList<string> comicImageEntries,
        IReadOnlyList<IReadOnlyList<EpubContentBlock>>? prebuiltChapterBlocks = null,
        Func<string, byte[]?>? resourceResolver = null,
        string? language = null)
    {
        _archive = archive;
        _entryMap = entryMap;
        FilePath = filePath;
        Title = title;
        Metadata = metadata;
        Language = language;
        CoverBytes = coverBytes;
        Chapters = chapters;
        Toc = toc;
        IsComicLike = isComicLike;
        ComicImageEntries = comicImageEntries;
        _prebuiltChapterBlocks = prebuiltChapterBlocks;
        _resourceResolver = resourceResolver;
    }

    internal static EpubBook CreatePrebuilt(
        string filePath,
        string title,
        ComicMetadata metadata,
        byte[]? coverBytes,
        IReadOnlyList<EpubChapterInfo> chapters,
        IReadOnlyList<EpubTocItem> toc,
        IReadOnlyList<IReadOnlyList<EpubContentBlock>> chapterBlocks,
        Func<string, byte[]?>? resourceResolver = null,
        string? language = null)
    {
        return new EpubBook(
            archive: null,
            entryMap: null,
            filePath: filePath,
            title: title,
            metadata: metadata,
            coverBytes: coverBytes,
            chapters: chapters,
            toc: toc,
            isComicLike: false,
            comicImageEntries: [],
            prebuiltChapterBlocks: chapterBlocks,
            resourceResolver: resourceResolver,
            language: language);
    }

    public static EpubBook OpenDocument(string filePath)
    {
        if (filePath.EndsWith(".fb2.zip", StringComparison.OrdinalIgnoreCase))
            return Fb2Parser.Open(filePath);

        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".fb2" => Fb2Parser.Open(filePath),
            ".md" or ".markdown" => MarkdownBookParser.Open(filePath),
            ".txt" => TextBookParser.Open(filePath),
            ".epub" => Open(filePath),
            _ => throw new NotSupportedException($"Formato no soportado: {Path.GetExtension(filePath)}")
        };
    }

    public static EpubBook Open(string filePath)
    {
        var archive = ZipFile.OpenRead(filePath);
        try
        {
            var entryMap = new Dictionary<string, ZipArchiveEntry>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in archive.Entries)
            {
                var norm = NormalizePath(e.FullName);
                if (!string.IsNullOrEmpty(norm))
                    entryMap[norm] = e;
            }

            string opfPath = FindOpfPath(entryMap);

            var opfDoc = ReadXml(entryMap, opfPath)
                ?? throw new InvalidDataException("No se pudo leer el paquete OPF del archivo EPUB.");
            var opfRoot = opfDoc.Root
                ?? throw new InvalidDataException("El archivo OPF del EPUB está vacío.");

            var metadataEl = opfRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "metadata");
            var manifestEl = opfRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "manifest");
            var spineEl = opfRoot.Elements().FirstOrDefault(e => e.Name.LocalName == "spine");

            // Manifest: id -> (href, mediaType, properties)
            var manifest = new Dictionary<string, (string Href, string MediaType, string Properties)>(StringComparer.OrdinalIgnoreCase);
            string? navHref = null;
            string? ncxHref = null;
            string? coverImageHref = null;

            if (manifestEl is not null)
            {
                foreach (var item in manifestEl.Elements().Where(e => e.Name.LocalName == "item"))
                {
                    var id = (string?)item.Attribute("id") ?? "";
                    var href = (string?)item.Attribute("href") ?? "";
                    var mediaType = (string?)item.Attribute("media-type") ?? "";
                    var props = (string?)item.Attribute("properties") ?? "";
                    if (string.IsNullOrEmpty(id) || string.IsNullOrEmpty(href)) continue;

                    var fullHref = ResolveRelativePath(opfPath, href);
                    manifest[id] = (fullHref, mediaType, props);

                    if (props.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("nav", StringComparer.OrdinalIgnoreCase))
                        navHref ??= fullHref;
                    if (props.Split(' ', StringSplitOptions.RemoveEmptyEntries).Contains("cover-image", StringComparer.OrdinalIgnoreCase))
                        coverImageHref ??= fullHref;
                    if (string.Equals(mediaType, "application/x-dtbncx+xml", StringComparison.OrdinalIgnoreCase))
                        ncxHref ??= fullHref;
                }
            }

            if (ncxHref is null && spineEl?.Attribute("toc")?.Value is { Length: > 0 } tocId && manifest.TryGetValue(tocId, out var tocItem))
                ncxHref = tocItem.Href;

            var metadata = ParseMetadata(metadataEl, Path.GetFileNameWithoutExtension(filePath));
            if (coverImageHref is null && metadataEl is not null)
            {
                var coverMeta = metadataEl.Elements().FirstOrDefault(e =>
                    e.Name.LocalName == "meta" &&
                    string.Equals((string?)e.Attribute("name"), "cover", StringComparison.OrdinalIgnoreCase));
                var coverId = (string?)coverMeta?.Attribute("content");
                if (!string.IsNullOrEmpty(coverId) && manifest.TryGetValue(coverId, out var covItem))
                    coverImageHref = covItem.Href;
            }

            if (coverImageHref is null)
            {
                coverImageHref = SelectDeterministicCoverFallback(
                    manifest.Values.Select(m => (m.Href, m.MediaType)));
            }

            byte[]? coverBytes = coverImageHref is not null ? ReadBytesStatic(entryMap, coverImageHref) : null;

            // Spine -> Chapters
            var spineIds = spineEl?.Elements()
                .Where(e => e.Name.LocalName == "itemref")
                .Select(e => (string?)e.Attribute("idref"))
                .Where(id => !string.IsNullOrEmpty(id))
                .Cast<string>()
                .ToList() ?? [];

            var chapters = new List<EpubChapterInfo>();
            var hrefToChapters = new Dictionary<string, List<int>>(StringComparer.OrdinalIgnoreCase);

            int chIdx = 0;
            foreach (var idref in spineIds)
            {
                if (!manifest.TryGetValue(idref, out var item)) continue;
                var href = StripFragment(item.Href);
                if (!hrefToChapters.TryGetValue(href, out var list))
                {
                    list = [];
                    hrefToChapters[href] = list;
                }
                list.Add(chIdx);
                chapters.Add(new EpubChapterInfo(chIdx, idref, href, Path.GetFileNameWithoutExtension(href)));
                chIdx++;
            }

            // TOC (EPUB 3 nav -> EPUB 2 ncx -> fallback spine)
            var toc = new List<EpubTocItem>();
            if (navHref is not null)
                toc = ParseNavToc(entryMap, navHref, hrefToChapters);
            if (toc.Count == 0 && ncxHref is not null)
                toc = ParseNcxToc(entryMap, ncxHref, hrefToChapters);

            // Enrich chapter titles from TOC if available
            var titleByChapter = new Dictionary<int, string>();
            void CollectTitles(IEnumerable<EpubTocItem> items)
            {
                foreach (var t in items)
                {
                    if (t.ChapterIndex >= 0 && !titleByChapter.ContainsKey(t.ChapterIndex) && !string.IsNullOrWhiteSpace(t.Title))
                        titleByChapter[t.ChapterIndex] = t.Title;
                    CollectTitles(t.Children);
                }
            }
            CollectTitles(toc);

            for (int i = 0; i < chapters.Count; i++)
            {
                if (titleByChapter.TryGetValue(i, out var tocTitle))
                    chapters[i] = chapters[i] with { Title = tocTitle };
                else
                    chapters[i] = chapters[i] with { Title = $"Capítulo {i + 1}" };
            }

            if (toc.Count == 0)
            {
                foreach (var ch in chapters)
                    toc.Add(new EpubTocItem(ch.Title, ch.Href, ch.Index));
            }

            // Detect comic-like EPUB (chapters contain primarily images and almost no text)
            var (isComicLike, comicImages) = DetectComicLike(entryMap, chapters);
            if (coverBytes is null && comicImages.Count > 0)
                coverBytes = ReadBytesStatic(entryMap, comicImages[0]);

            string bookTitle = !string.IsNullOrWhiteSpace(metadata.Title)
                ? metadata.Title!
                : Path.GetFileNameWithoutExtension(filePath);

            string? bookLang = metadataEl?.Elements()
                .FirstOrDefault(e => string.Equals(e.Name.LocalName, "language", StringComparison.OrdinalIgnoreCase))?
                .Value.Trim();

            return new EpubBook(
                archive,
                entryMap,
                filePath,
                bookTitle,
                metadata,
                coverBytes,
                chapters,
                toc,
                isComicLike,
                comicImages,
                language: bookLang);
        }
        catch
        {
            archive.Dispose();
            throw;
        }
    }

    public IReadOnlyList<EpubContentBlock> ReadChapterBlocks(int chapterIndex)
    {
        if (chapterIndex < 0 || chapterIndex >= Chapters.Count)
            return [];
        if (_prebuiltChapterBlocks is not null)
            return chapterIndex < _prebuiltChapterBlocks.Count ? _prebuiltChapterBlocks[chapterIndex] : [];

        string href = Chapters[chapterIndex].Href;
        string html = ReadChapterHtml(chapterIndex);
        EpubStylesheet? stylesheet = BuildChapterStylesheet(html, href);
        return EpubHtmlParser.Parse(html, href, stylesheet);
    }

    private EpubStylesheet? BuildChapterStylesheet(string html, string chapterHref)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        EpubStylesheet? sheet = null;
        foreach (Match m in StylesheetLinkRegex().Matches(html))
        {
            string tag = m.Value;
            if (!tag.Contains("stylesheet", StringComparison.OrdinalIgnoreCase))
                continue;
            var hrefMatch = HrefAttrRegex().Match(tag);
            if (!hrefMatch.Success) continue;
            string rawHref = WebUtility.HtmlDecode(hrefMatch.Groups[1].Value.Trim());
            if (string.IsNullOrEmpty(rawHref)) continue;

            string resolved = ResolveRelativePath(chapterHref, rawHref);
            string css = ReadCachedCss(resolved);
            if (string.IsNullOrWhiteSpace(css)) continue;

            sheet ??= new EpubStylesheet();
            sheet.MergeFrom(css);
        }
        return sheet;
    }

    private string ReadCachedCss(string resolvedPath)
    {
        lock (_cssTextCache)
        {
            if (_cssTextCache.TryGetValue(resolvedPath, out var cached))
                return cached;
        }

        string css = "";
        var bytes = ReadResourceBytes(resolvedPath);
        if (bytes is { Length: > 0 })
            css = DecodeTextBytes(bytes); // EBOOK-06: respeta BOM/declaración

        lock (_cssTextCache)
        {
            _cssTextCache[resolvedPath] = css;
        }
        return css;
    }

    [GeneratedRegex(@"<link\b[^>]*>", RegexOptions.IgnoreCase)]
    private static partial Regex StylesheetLinkRegex();

    [GeneratedRegex(@"href\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase)]
    private static partial Regex HrefAttrRegex();

    public byte[]? GetOrRenderCoverBytes()
    {
        if (CoverBytes is { Length: > 0 })
            return CoverBytes;
        if (IsComicLike)
            return null;
        return EpubCoverRenderer.RenderFirstPageCover(this);
    }

    public string ReadChapterHtml(int chapterIndex)
    {
        if (chapterIndex < 0 || chapterIndex >= Chapters.Count)
            return "";
        var bytes = ReadResourceBytes(Chapters[chapterIndex].Href);
        return bytes is null ? "" : DecodeTextBytes(bytes); // EBOOK-06: respeta BOM/declaración
    }

    private static readonly bool s_codePagesRegistered = RegisterCodePagesOnce();

    private static bool RegisterCodePagesOnce()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
        return true;
    }

    // EBOOK-06 / EPUB-33: decodificador único compartido entre EPUB y TXT/MD/FB2.
    internal static string DecodeTextBytes(byte[] bytes)
        => DecodeTextBytesCore(bytes, checkXmlEncodingDeclaration: true);

    internal static string DecodeTextBytesCore(byte[] bytes, bool checkXmlEncodingDeclaration)
    {
        if (bytes.Length == 0) return "";
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        if (bytes.Length >= 4 && bytes[0] == 0xFF && bytes[1] == 0xFE && bytes[2] == 0x00 && bytes[3] == 0x00)
            return Encoding.UTF32.GetString(bytes, 4, bytes.Length - 4);
        if (bytes.Length >= 4 && bytes[0] == 0x00 && bytes[1] == 0x00 && bytes[2] == 0xFE && bytes[3] == 0xFF)
            return new UTF32Encoding(bigEndian: true, byteOrderMark: false).GetString(bytes, 4, bytes.Length - 4);
        if (bytes.Length >= 2)
        {
            if (bytes[0] == 0xFF && bytes[1] == 0xFE)
                return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
            if (bytes[0] == 0xFE && bytes[1] == 0xFF)
                return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (checkXmlEncodingDeclaration)
        {
            // Declaración XML: <?xml ... encoding="..."?> (solo en los primeros bytes).
            int scan = Math.Min(bytes.Length, 512);
            string head = Encoding.UTF8.GetString(bytes, 0, scan);
            Match m = XmlEncodingDeclarationRegex().Match(head);
            if (m.Success)
            {
                try
                {
                    _ = s_codePagesRegistered;
                    Encoding enc = Encoding.GetEncoding(m.Groups[1].Value);
                    if (enc.CodePage != Encoding.UTF8.CodePage)
                        return enc.GetString(bytes);
                }
                catch
                {
                    // Codificación desconocida: continúa con UTF-8 estricto y fallback 1252.
                }
            }
        }

        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            try
            {
                _ = s_codePagesRegistered;
                return Encoding.GetEncoding(1252).GetString(bytes);
            }
            catch
            {
                return Encoding.Latin1.GetString(bytes);
            }
        }
    }

    internal static string? SelectDeterministicCoverFallback(IEnumerable<(string Href, string MediaType)> manifestItems)
        => manifestItems
            .Where(m => m.MediaType.StartsWith("image/", StringComparison.OrdinalIgnoreCase)
                        && Path.GetFileNameWithoutExtension(m.Href).Contains("cover", StringComparison.OrdinalIgnoreCase))
            .OrderBy(m => m.Href, StringComparer.OrdinalIgnoreCase)
            .Select(m => m.Href)
            .FirstOrDefault();

    [GeneratedRegex("encoding\\s*=\\s*[\"']([A-Za-z0-9_\\-:.]+)[\"']", RegexOptions.IgnoreCase)]
    private static partial Regex XmlEncodingDeclarationRegex();

    public int FindChapterIndexByHref(string resolvedHref)
    {
        if (string.IsNullOrWhiteSpace(resolvedHref)) return -1;
        string pathOnly = resolvedHref.Split('#')[0].Replace('\\', '/');
        for (int i = 0; i < Chapters.Count; i++)
        {
            if (string.Equals(Chapters[i].Href.Replace('\\', '/'), pathOnly, StringComparison.OrdinalIgnoreCase))
                return i;
        }
        // Fallback: filename match if relative path normalization differed
        string fileName = Path.GetFileName(pathOnly);
        if (!string.IsNullOrEmpty(fileName))
        {
            for (int i = 0; i < Chapters.Count; i++)
            {
                if (string.Equals(Path.GetFileName(Chapters[i].Href), fileName, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
        }
        return -1;
    }

    public (int ChapterIndex, string? Fragment, string? FootnoteText, bool IsFootnoteTarget) ResolveInternalLink(
        int currentChapterIndex,
        string linkHref)
    {
        if (string.IsNullOrWhiteSpace(linkHref) || EpubHtmlParser.IsExternalUrl(linkHref))
            return (-1, null, null, false);

        int hashIdx = linkHref.IndexOf('#');
        string filePart = hashIdx >= 0 ? linkHref[..hashIdx] : linkHref;
        string? fragment = hashIdx >= 0 && hashIdx + 1 < linkHref.Length
            ? linkHref[(hashIdx + 1)..]
            : null;

        int targetChapter = string.IsNullOrWhiteSpace(filePart)
            ? currentChapterIndex
            : FindChapterIndexByHref(filePart);

        if (targetChapter < 0 || targetChapter >= Chapters.Count)
            return (-1, fragment, null, false);

        if (string.IsNullOrWhiteSpace(fragment))
            return (targetChapter, null, null, false);

        if (_prebuiltChapterBlocks is not null)
        {
            int foundCh = -1;
            int foundBlock = -1;

            if (targetChapter >= 0 && targetChapter < _prebuiltChapterBlocks.Count)
            {
                foundBlock = FindBlockIndexByAnchor(_prebuiltChapterBlocks[targetChapter], fragment);
                if (foundBlock >= 0) foundCh = targetChapter;
            }
            if (foundCh < 0 && string.IsNullOrWhiteSpace(filePart))
            {
                for (int ch = 0; ch < _prebuiltChapterBlocks.Count; ch++)
                {
                    if (ch == targetChapter) continue;
                    int bi = FindBlockIndexByAnchor(_prebuiltChapterBlocks[ch], fragment);
                    if (bi >= 0)
                    {
                        foundCh = ch;
                        foundBlock = bi;
                        break;
                    }
                }
            }

            if (foundCh < 0)
                return (targetChapter, fragment, null, false);

            var blockText = ExtractPrebuiltFootnoteText(_prebuiltChapterBlocks[foundCh], foundBlock, fragment);
            bool isNote = foundCh != currentChapterIndex && !string.IsNullOrWhiteSpace(blockText);
            return (foundCh, fragment, blockText, isNote);
        }

        string html = ReadChapterHtml(targetChapter);
        var (text, isExplicit) = EpubHtmlParser.ExtractFootnoteText(html, fragment);
        bool isFootnoteTarget = isExplicit || (!string.IsNullOrWhiteSpace(text) && text.Length <= 2500);
        return (targetChapter, fragment, text, isFootnoteTarget);
    }

    private static int FindBlockIndexByAnchor(IReadOnlyList<EpubContentBlock> blocks, string fragment)
    {
        for (int i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].AnchorIds is { Count: > 0 } anchors &&
                anchors.Contains(fragment, StringComparer.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }

    private static string? ExtractPrebuiltFootnoteText(IReadOnlyList<EpubContentBlock> blocks, int startIdx, string fragment)
    {
        if (startIdx < 0 || startIdx >= blocks.Count) return null;
        var sb = new StringBuilder();
        for (int i = startIdx; i < blocks.Count && sb.Length < 2500; i++)
        {
            var blk = blocks[i];
            if (i > startIdx)
            {
                if (blk.Kind is EpubBlockKind.Heading1 or EpubBlockKind.Heading2 or EpubBlockKind.Divider)
                    break;
                if (blk.AnchorIds is { Count: > 0 } nextAnchors &&
                    !nextAnchors.Contains(fragment, StringComparer.OrdinalIgnoreCase))
                {
                    break;
                }
            }
            string line = string.Concat(blk.Inlines.Select(s => s.Text)).Trim();
            if (string.IsNullOrWhiteSpace(line)) continue;
            if (sb.Length > 0) sb.AppendLine();
            sb.Append(line);
        }
        return sb.Length > 0 ? sb.ToString() : null;
    }

    internal static string SafeUnescapeDataString(string value)
    {
        if (string.IsNullOrEmpty(value) || !value.Contains('%')) return value;
        try { return Uri.UnescapeDataString(value); }
        catch (UriFormatException) { return value; }
    }

    public byte[]? ReadResourceBytes(string normalizedPath)
        => ReadResourceBytes(normalizedPath, MaxResourceEntryBytes);

    internal byte[]? ReadResourceBytes(string normalizedPath, long maxBytes)
    {
        if (_disposed) return null;
        if (_resourceResolver is not null)
            return _resourceResolver(normalizedPath);
        if (_entryMap is null) return null;
        var clean = NormalizePath(StripFragment(normalizedPath));
        lock (_zipLock)
        {
            if (_disposed) return null;
            try
            {
                return ReadBytesStatic(_entryMap, clean, maxBytes);
            }
            catch (InvalidDataException ex)
            {
                Trace.TraceWarning($"[EPUB] {ex.Message}");
                return null;
            }
        }
    }

    public static string ResolveRelativePath(string baseFileOrDir, string relativeHref)
    {
        var cleanRel = SafeUnescapeDataString(StripFragment(relativeHref)).Replace('\\', '/');
        if (cleanRel.StartsWith('/'))
            return NormalizePath(cleanRel);

        string baseDir = baseFileOrDir.EndsWith('/')
            ? baseFileOrDir
            : GetDirectory(baseFileOrDir);

        var combined = string.IsNullOrEmpty(baseDir) ? cleanRel : $"{baseDir}/{cleanRel}";
        var parts = combined.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var stack = new List<string>();
        foreach (var p in parts)
        {
            if (p == ".") continue;
            if (p == "..")
            {
                if (stack.Count > 0) stack.RemoveAt(stack.Count - 1);
            }
            else
            {
                stack.Add(p);
            }
        }
        return string.Join('/', stack);
    }

    internal static string ResolveRelativePathWithFragment(string baseFileOrDir, string relativeHref)
    {
        int hashIdx = relativeHref.IndexOf('#');
        string basePart = hashIdx >= 0 ? relativeHref[..hashIdx] : relativeHref;
        string fragment = hashIdx >= 0 ? relativeHref[hashIdx..] : "";
        string resolvedBase = ResolveRelativePath(baseFileOrDir, basePart);
        return string.IsNullOrEmpty(fragment) ? resolvedBase : resolvedBase + fragment;
    }

    internal static int ResolveTocChapterIndex(
        Dictionary<string, List<int>> hrefToChapters,
        string strippedHref,
        ref int lastAssignedChapter,
        bool advanceIfDuplicate = false)
    {
        if (!hrefToChapters.TryGetValue(strippedHref, out var indices) || indices.Count == 0)
            return -1;

        if (indices.Count == 1)
        {
            if (indices[0] > lastAssignedChapter)
                lastAssignedChapter = indices[0];
            return indices[0];
        }

        // EPUB-22: para hrefs reutilizados en varios spine items, elegir en orden de contexto.
        int chosen = indices[^1];
        for (int i = 0; i < indices.Count; i++)
        {
            bool match = advanceIfDuplicate
                ? indices[i] > lastAssignedChapter
                : indices[i] >= lastAssignedChapter;
            if (match)
            {
                chosen = indices[i];
                break;
            }
        }
        lastAssignedChapter = chosen;
        return chosen;
    }

    private static string FindOpfPath(Dictionary<string, ZipArchiveEntry> entryMap)
    {
        var containerDoc = ReadXml(entryMap, "META-INF/container.xml");
        var rootfile = containerDoc?.Descendants().FirstOrDefault(e => e.Name.LocalName == "rootfile");
        var fullPath = (string?)rootfile?.Attribute("full-path");
        if (!string.IsNullOrWhiteSpace(fullPath))
        {
            string unescaped = NormalizePath(SafeUnescapeDataString(fullPath));
            if (entryMap.ContainsKey(unescaped))
                return unescaped;
            string rawNorm = NormalizePath(fullPath);
            if (entryMap.ContainsKey(rawNorm))
                return rawNorm;
            return unescaped;
        }

        var opfEntry = entryMap.Keys.FirstOrDefault(k => k.EndsWith(".opf", StringComparison.OrdinalIgnoreCase));
        return opfEntry ?? throw new InvalidDataException("No se encontró el archivo OPF dentro del EPUB.");
    }

    private static ComicMetadata ParseMetadata(XElement? metadataEl, string fallbackTitle)
    {
        if (metadataEl is null)
            return new ComicMetadata { Title = fallbackTitle };

        string? GetVal(string localName) => metadataEl.Elements()
            .FirstOrDefault(e => string.Equals(e.Name.LocalName, localName, StringComparison.OrdinalIgnoreCase))?
            .Value.Trim();

        int? year = null;
        var dateStr = GetVal("date");
        if (!string.IsNullOrWhiteSpace(dateStr) && dateStr.Length >= 4 && int.TryParse(dateStr[..4], out int y))
            year = y;

        return new ComicMetadata
        {
            Title = GetVal("title") ?? fallbackTitle,
            Writer = GetVal("creator"),
            Publisher = GetVal("publisher"),
            Year = year,
            Summary = StripHtmlTags(GetVal("description") ?? "")
        };
    }

    private static List<EpubTocItem> ParseNavToc(
        Dictionary<string, ZipArchiveEntry> entryMap,
        string navPath,
        Dictionary<string, List<int>> hrefToChapters)
    {
        var doc = ReadXml(entryMap, navPath);
        if (doc?.Root is null) return [];

        var tocNav = doc.Descendants()
            .FirstOrDefault(e => e.Name.LocalName == "nav" &&
                e.Attributes().Any(a => a.Name.LocalName == "type" &&
                    string.Equals(a.Value, "toc", StringComparison.OrdinalIgnoreCase)))
            ?? doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "nav");

        var rootOl = tocNav?.Elements().FirstOrDefault(e => e.Name.LocalName == "ol");
        if (rootOl is null) return [];

        var result = new List<EpubTocItem>();
        int lastChapter = 0;
        foreach (var li in rootOl.Elements().Where(e => e.Name.LocalName == "li"))
        {
            var item = ParseNavLi(li, navPath, hrefToChapters, ref lastChapter);
            if (item is not null) result.Add(item);
        }
        return result;
    }

    private static EpubTocItem? ParseNavLi(XElement li, string navPath, Dictionary<string, List<int>> hrefToChapters, ref int lastChapter)
    {
        var a = li.Elements().FirstOrDefault(e => e.Name.LocalName == "a")
             ?? li.Elements().FirstOrDefault(e => e.Name.LocalName == "span");
        string title = a is not null ? NormalizeWhitespace(a.Value) : "";
        string rawHref = (string?)a?.Attribute("href") ?? "";
        string resolved = string.IsNullOrEmpty(rawHref) ? "" : ResolveRelativePathWithFragment(navPath, rawHref);
        int chIdx = ResolveTocChapterIndex(hrefToChapters, StripFragment(resolved), ref lastChapter);

        var item = string.IsNullOrWhiteSpace(title) ? null : new EpubTocItem(title, resolved, chIdx);
        var childOl = li.Elements().FirstOrDefault(e => e.Name.LocalName == "ol");
        if (item is not null && childOl is not null)
        {
            foreach (var childLi in childOl.Elements().Where(e => e.Name.LocalName == "li"))
            {
                var child = ParseNavLi(childLi, navPath, hrefToChapters, ref lastChapter);
                if (child is not null) item.Children.Add(child);
            }
        }
        return item;
    }

    private static List<EpubTocItem> ParseNcxToc(
        Dictionary<string, ZipArchiveEntry> entryMap,
        string ncxPath,
        Dictionary<string, List<int>> hrefToChapters)
    {
        var doc = ReadXml(entryMap, ncxPath);
        var navMap = doc?.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "navMap");
        if (navMap is null) return [];

        var result = new List<EpubTocItem>();
        int lastChapter = 0;
        foreach (var np in navMap.Elements().Where(e => e.Name.LocalName == "navPoint"))
        {
            var item = ParseNavPoint(np, ncxPath, hrefToChapters, ref lastChapter);
            if (item is not null) result.Add(item);
        }
        return result;
    }

    private static EpubTocItem? ParseNavPoint(XElement np, string ncxPath, Dictionary<string, List<int>> hrefToChapters, ref int lastChapter)
    {
        var label = np.Elements().FirstOrDefault(e => e.Name.LocalName == "navLabel")?
            .Elements().FirstOrDefault(e => e.Name.LocalName == "text")?.Value;
        var src = (string?)np.Elements().FirstOrDefault(e => e.Name.LocalName == "content")?.Attribute("src") ?? "";
        string resolved = string.IsNullOrEmpty(src) ? "" : ResolveRelativePathWithFragment(ncxPath, src);
        int chIdx = ResolveTocChapterIndex(hrefToChapters, StripFragment(resolved), ref lastChapter);

        var title = NormalizeWhitespace(label ?? "");
        if (string.IsNullOrWhiteSpace(title)) return null;

        var item = new EpubTocItem(title, resolved, chIdx);
        foreach (var childNp in np.Elements().Where(e => e.Name.LocalName == "navPoint"))
        {
            var child = ParseNavPoint(childNp, ncxPath, hrefToChapters, ref lastChapter);
            if (child is not null) item.Children.Add(child);
        }
        return item;
    }

    private static (bool IsComic, List<string> Images) DetectComicLike(
        Dictionary<string, ZipArchiveEntry> entryMap,
        List<EpubChapterInfo> chapters)
    {
        if (chapters.Count == 0) return (false, []);

        var comicImages = new List<string>();
        var seenImages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int totalVisibleChars = 0;
        int imageChapters = 0;
        int scanned = 0;

        // Fase 1 (EBOOK-05): clasificar con los primeros 12 capítulos para evitar
        // decodificar libros de texto grandes enteros al abrir.
        int sampleLimit = Math.Min(12, chapters.Count);
        for (int i = 0; i < sampleLimit; i++)
        {
            var ch = chapters[i];
            scanned++;
            var bytes = ReadBytesStatic(entryMap, ch.Href);
            if (bytes is null) continue;
            var html = DecodeTextBytes(bytes);

            var imgs = ExtractImageSources(html, ch.Href, entryMap);
            if (imgs.Count > 0)
            {
                imageChapters++;
                foreach (var img in imgs)
                {
                    if (seenImages.Add(img))
                        comicImages.Add(img);
                }
            }

            totalVisibleChars += GetVisibleBodyTextLength(html);
            if (totalVisibleChars >= scanned * 120)
                return (false, []);
        }

        if (comicImages.Count < 2)
            return (false, []);

        double avgChars = (double)totalVisibleChars / scanned;
        double imgRatio = (double)imageChapters / scanned;
        bool isComic = avgChars < 80 || (imgRatio >= 0.7 && totalVisibleChars < scanned * 120);
        if (!isComic)
            return (false, []);

        // Fase 2 (EPUB-02): una vez clasificado como EPUB-cómic, recolectar las imágenes
        // de todos los capítulos restantes para no truncar el libro a 12 páginas.
        for (int i = sampleLimit; i < chapters.Count; i++)
        {
            var ch = chapters[i];
            var bytes = ReadBytesStatic(entryMap, ch.Href);
            if (bytes is null) continue;
            var html = DecodeTextBytes(bytes);
            foreach (var img in ExtractImageSources(html, ch.Href, entryMap))
            {
                if (seenImages.Add(img))
                    comicImages.Add(img);
            }
        }

        return (true, comicImages);
    }

    private static List<string> ExtractImageSources(string html, string chapterHref, Dictionary<string, ZipArchiveEntry> entryMap)
    {
        var list = new List<string>();
        foreach (Match m in ImgSrcRegex().Matches(html))
        {
            var src = m.Groups["src"].Value;
            if (string.IsNullOrWhiteSpace(src) || src.StartsWith("data:", StringComparison.OrdinalIgnoreCase)) continue;
            var resolved = ResolveRelativePath(chapterHref, src);
            if (entryMap.ContainsKey(resolved) && ComicSourceHelpers.IsImageFile(resolved))
                list.Add(resolved);
        }
        return list;
    }

    private static int GetVisibleBodyTextLength(string html)
    {
        var bodyMatch = BodyRegex().Match(html);
        var content = bodyMatch.Success ? bodyMatch.Groups[1].Value : html;
        content = ScriptStyleRegex().Replace(content, " ");
        content = HtmlTagRegex().Replace(content, " ");
        content = WebUtility.HtmlDecode(content);
        return NormalizeWhitespace(content).Length;
    }

    private const long MaxXmlEntryBytes = 32L * 1024 * 1024;
    private const long MaxResourceEntryBytes = 100L * 1024 * 1024;

    private static XDocument? ReadXml(Dictionary<string, ZipArchiveEntry> entryMap, string path)
    {
        var bytes = ReadBytesStatic(entryMap, path, MaxXmlEntryBytes);
        if (bytes is null || bytes.Length == 0) return null;
        try
        {
            var settings = new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Ignore,
                XmlResolver = null,
                MaxCharactersFromEntities = 1024
            };
            using var ms = new MemoryStream(bytes, writable: false);
            using var xr = XmlReader.Create(ms, settings);
            return XDocument.Load(xr, LoadOptions.None);
        }
        catch
        {
            return null;
        }
    }

    private static byte[]? ReadBytesStatic(Dictionary<string, ZipArchiveEntry> entryMap, string path, long maxBytes = MaxResourceEntryBytes)
    {
        var norm = NormalizePath(path);
        if (!entryMap.TryGetValue(norm, out var entry)) return null;
        using var stream = entry.Open();
        int initCap = (int)Math.Clamp(entry.Length, 256, 1024 * 1024);
        using var ms = new MemoryStream(initCap);
        byte[] buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"EPUB entry '{norm}' exceeds maximum allowed size.");
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    internal static string NormalizePath(string path)
    {
        if (string.IsNullOrEmpty(path)) return "";
        var segments = path.Replace('\\', '/').Split('/');
        var parts = new List<string>(segments.Length);
        foreach (var seg in segments)
        {
            if (seg.Length == 0 || seg == ".")
                continue;
            if (seg == "..")
            {
                if (parts.Count > 0)
                    parts.RemoveAt(parts.Count - 1);
                continue;
            }
            parts.Add(seg);
        }
        return string.Join('/', parts);
    }

    private static string StripFragment(string href)
    {
        int hash = href.IndexOf('#');
        return hash >= 0 ? href[..hash] : href;
    }

    private static string GetDirectory(string normalizedPath)
    {
        int idx = normalizedPath.LastIndexOf('/');
        return idx <= 0 ? "" : normalizedPath[..idx];
    }

    private static string StripHtmlTags(string html)
        => NormalizeWhitespace(WebUtility.HtmlDecode(HtmlTagRegex().Replace(html, " ")));

    private static string NormalizeWhitespace(string text)
        => WhitespaceRegex().Replace(text, " ").Trim();

    public void Dispose()
    {
        if (_disposed) return;
        lock (_zipLock)
        {
            if (_disposed) return;
            _disposed = true;
            _archive?.Dispose();
        }
    }

    [GeneratedRegex("""<(?:img|image)\b[^>]*(?:src|xlink:href|href)\s*=\s*["'](?<src>[^"']+)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex ImgSrcRegex();

    [GeneratedRegex("""<body\b[^>]*>(.*?)</body>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex BodyRegex();

    [GeneratedRegex("""<(script|style)\b[^>]*>.*?</\1>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ScriptStyleRegex();

    [GeneratedRegex("""<[^>]+>""")]
    private static partial Regex HtmlTagRegex();

    [GeneratedRegex("""\s+""")]
    private static partial Regex WhitespaceRegex();
}
