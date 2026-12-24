using System.Text;
using System.Text.Json;
using Avalonia;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Sources;
using LupasReader.Services.Translation;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class LowFixesTests : IDisposable
{
    private readonly string _tempDir;

    public LowFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_LowFixes_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore transient locks on Windows.
        }
    }

    [Fact]
    public void Core12_ResolveInitialFileArg_SkipsFlagsAndHandlesResetAnywhere()
    {
        string cbzPath = Path.Combine(_tempDir, "sample.cbz");
        File.WriteAllBytes(cbzPath, [0x50, 0x4B, 0x03, 0x04]);

        Assert.Equal(cbzPath, App.ResolveInitialFileArg(["--some-flag", cbzPath]));
        Assert.Null(App.ResolveInitialFileArg([cbzPath, "--reset"]));
        Assert.Null(App.ResolveInitialFileArg(["--reset", cbzPath]));
    }

    [Fact]
    public void Core14_AllSixLocaleFilesHaveIdenticalKeysAndNoDeletedAnexoBKeys()
    {
        string localesDir = Path.Combine(AppContext.BaseDirectory, "Assets", "Locales");
        if (!Directory.Exists(localesDir))
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "LupasReader", "Assets", "Locales")))
                dir = dir.Parent;
            Assert.NotNull(dir);
            localesDir = Path.Combine(dir!.FullName, "src", "LupasReader", "Assets", "Locales");
        }

        string[] codes = ["es", "en", "fr", "it", "pt", "ca"];
        HashSet<string>? baseline = null;

        foreach (var code in codes)
        {
            string file = Path.Combine(localesDir, $"{code}.json");
            Assert.True(File.Exists(file), $"Missing locale file: {file}");

            using var doc = JsonDocument.Parse(File.ReadAllText(file, Encoding.UTF8));
            var keys = new HashSet<string>(doc.RootElement.EnumerateObject().Select(p => p.Name), StringComparer.Ordinal);

            if (baseline is null)
                baseline = keys;
            else
                Assert.True(baseline.SetEquals(keys), $"Key set mismatch in {code}.json");

            Assert.Contains("win.restore", keys);
            Assert.Contains("plugins.ocrSpanishHf", keys);
            Assert.Contains("epub.metaAuthor", keys);
            Assert.Contains("explorer.propBytes", keys);
        }
    }

    [Fact]
    public void Data08_SetReadingStates_ReadSetsCurrentPageToLastZeroBasedIndex()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "data08.db"));
        var repo = new LibraryRepository(db);
        string path = Path.Combine(_tempDir, "book.cbz");

        repo.TouchOpened(path, totalPages: 12, new ComicImageSettings());
        repo.SetReadingStates([path], LibraryReadingState.Read);

        var entry = repo.GetByPath(path);
        Assert.NotNull(entry);
        Assert.Equal(LibraryReadingState.Read, entry!.ReadingState);
        Assert.Equal(11, entry.CurrentPage);
    }

    [Fact]
    public void Data09_SettingsRepository_RejectsNonFiniteDoublesNormalizesFormatAndDeletesNullKeys()
    {
        var db = new AppDatabase(Path.Combine(_tempDir, "data09.db"));
        var repo = new SettingsRepository(db);

        repo.Set(nameof(AppSettings.EpubFontSize), "NaN");
        repo.Set(nameof(AppSettings.MagnifierZoom), "Infinity");
        repo.Set(nameof(AppSettings.ExportFormat), " JPG ");
        repo.Set(nameof(AppSettings.ExplorerSidebarWidth), "9999");
        repo.Set(nameof(AppSettings.ExplorerBookmarksHeight), "9999");
        repo.Set(nameof(AppSettings.LogFilePath), "C:\\temp\\old.log");

        var loaded = repo.Load();
        var defaults = new AppSettings();
        Assert.Equal(defaults.EpubFontSize, loaded.EpubFontSize);
        Assert.Equal(defaults.MagnifierZoom, loaded.MagnifierZoom);
        Assert.Equal("jpg", loaded.ExportFormat);
        Assert.Equal(1600, loaded.ExplorerSidebarWidth);
        Assert.Equal(1600, loaded.ExplorerBookmarksHeight);

        loaded.LogFilePath = null!;
        repo.SaveAll(loaded);

        using var conn = db.CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COUNT(*) FROM Settings WHERE Key = $k;";
        cmd.Parameters.AddWithValue("$k", nameof(AppSettings.LogFilePath));
        Assert.Equal(0L, (long)(cmd.ExecuteScalar() ?? -1L));
    }

    [Fact]
    public async Task Src24_ClipboardComicSource_ValidatesNullAndIdentifiesImageViaHelper()
    {
        Assert.Throws<ArgumentNullException>(() => new ClipboardComicSource(null!));

        using var bmp = new SKBitmap(8, 6);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 100);
        var bytes = data.ToArray();

        using var src = new ClipboardComicSource(bytes);
        var info = await src.GetPageInfoAsync(0);
        Assert.NotNull(info);
        Assert.Equal(8, info!.Width);
        Assert.Equal(6, info.Height);
        Assert.Equal("PNG", info.Format);
        Assert.Null(await src.GetPageInfoAsync(1));
    }

    [Fact]
    public void Ai18_OcrModelCatalog_IsInstalled_FindsCoLocatedSubdirectoryFilesOnly()
    {
        var model = OcrModelCatalog.FindById("es");
        Assert.NotNull(model);

        string root = Path.Combine(_tempDir, "ocr_root");
        string sub = Path.Combine(root, "nested");
        string otherSub = Path.Combine(root, "other");
        Directory.CreateDirectory(sub);
        Directory.CreateDirectory(otherSub);

        // Files split across different subdirectories should NOT count as installed.
        File.WriteAllBytes(Path.Combine(sub, model!.Files[0].LocalFileName), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(otherSub, model.Files[1].LocalFileName), [1, 2, 3]);
        Assert.False(OcrModelCatalog.IsInstalled(model, root));

        // Co-located in the same subdirectory SHOULD count as installed.
        File.WriteAllBytes(Path.Combine(sub, model.Files[1].LocalFileName), [1, 2, 3]);
        Assert.True(OcrModelCatalog.IsInstalled(model, root));
    }

    [Fact]
    public void Ai19_SentencePieceUnigramTokenizer_HandlesSurrogatePairsWithoutSplitting()
    {
        // Build minimal SentencePiece ModelProto with a couple of single-char pieces (no emoji piece).
        using var ms = new MemoryStream();
        WritePiece(ms, "\u2581", -1.0f);
        WritePiece(ms, "a", -1.0f);
        ms.Position = 0;

        var tokenizer = SentencePieceUnigramTokenizer.Load(ms);
        var pieces = tokenizer.EncodeToPieces("a😀a");

        Assert.Contains("😀", pieces);
        Assert.All(pieces, p =>
        {
            // No lone surrogate halves should ever be emitted.
            for (int i = 0; i < p.Length; i++)
            {
                if (char.IsHighSurrogate(p[i]))
                {
                    Assert.True(i + 1 < p.Length && char.IsLowSurrogate(p[i + 1]));
                    i++;
                }
                else
                {
                    Assert.False(char.IsLowSurrogate(p[i]));
                }
            }
        });
    }

    private static void WritePiece(Stream target, string piece, float score)
    {
        byte[] pieceBytes = Encoding.UTF8.GetBytes(piece);
        using var msg = new MemoryStream();
        // field 1 (string piece): tag = (1 << 3) | 2 = 0x0A
        msg.WriteByte(0x0A);
        msg.WriteByte((byte)pieceBytes.Length);
        msg.Write(pieceBytes);
        // field 2 (float score): tag = (2 << 3) | 5 = 0x15
        msg.WriteByte(0x15);
        msg.Write(BitConverter.GetBytes(score));

        byte[] msgBytes = msg.ToArray();
        target.WriteByte(0x0A);
        target.WriteByte((byte)msgBytes.Length);
        target.Write(msgBytes);
    }

    [Fact]
    public void Epub31_Hyphenator_UsesLanguageClustersAndContextualY()
    {
        var fr = EpubHyphenator.GetForLanguage("fr");
        // In French "embryon", 'y' after consonant 'r' acts as a vowel (em-bry-on).
        var frPoints = fr.GetHyphenationPoints("embryon");
        Assert.NotEmpty(frPoints);
        Assert.Contains(2, frPoints); // em-bryon

        var es = EpubHyphenator.GetForLanguage("es");
        // In Spanish "caballo", 'll' is inseparable -> ca-ba-llo (not split between l and l).
        var esPoints = es.GetHyphenationPoints("caballo");
        Assert.DoesNotContain(5, esPoints);
    }

    [Fact]
    public void Book28_ComputeTtsLineVisuals_ClampsInsideAvailableLeftGutter()
    {
        var lineBounds = new Rect(0, 10, 400, 24);

        var (wideBand, wideMarker) = JustifiedParagraphControl.ComputeTtsLineVisuals(lineBounds, 400, 20);
        Assert.Equal(-6, wideBand.X);
        Assert.Equal(-13, wideMarker.X);

        var (tightBand, tightMarker) = JustifiedParagraphControl.ComputeTtsLineVisuals(lineBounds, 400, 6);
        Assert.True(tightMarker.X >= -6);
        Assert.True(tightBand.X >= tightMarker.X);

        var (zeroBand, zeroMarker) = JustifiedParagraphControl.ComputeTtsLineVisuals(lineBounds, 400, 0);
        Assert.Equal(0, zeroMarker.X);
        Assert.Equal(0, zeroBand.X);
    }
}
