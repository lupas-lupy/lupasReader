using System.IO.Compression;
using System.Text;
using LupasReader.Controls;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.Services.Sources;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class Block9AExportAndCanvasTests : IDisposable
{
    private readonly string _tempDir;
    private readonly AppDatabase _db;
    private readonly SettingsRepository _settingsRepo;
    private readonly LogService _log;
    private readonly LocalizationService _loc;

    public Block9AExportAndCanvasTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "lupas_b9a_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        string dbPath = Path.Combine(_tempDir, "test.db");
        _db = new AppDatabase(dbPath);
        _settingsRepo = new SettingsRepository(_db);
        _log = new LogService(new AppSettings { LogFilePath = Path.Combine(_tempDir, "app.log") }, _settingsRepo);
        _loc = new LocalizationService();
    }

    public void Dispose()
    {
        _log.Dispose();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    private static byte[] CreateTinyPngBytes(int w = 16, int h = 16)
    {
        using var bmp = new SKBitmap(w, h);
        bmp.Erase(SKColors.SteelBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var data = img.Encode(SKEncodedImageFormat.Png, 90);
        return data.ToArray();
    }

    private string CreateMinimalEpub(string fileName = "SampleBook.epub")
    {
        string path = Path.Combine(_tempDir, fileName);
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);

        var mime = zip.CreateEntry("mimetype", CompressionLevel.NoCompression);
        using (var w = new StreamWriter(mime.Open(), new UTF8Encoding(false)))
            w.Write("application/epub+zip");

        var container = zip.CreateEntry("META-INF/container.xml");
        using (var w = new StreamWriter(container.Open(), Encoding.UTF8))
            w.Write("""
                <?xml version="1.0" encoding="UTF-8"?>
                <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                  <rootfiles>
                    <rootfile full-path="OEBPS/content.opf" media-type="application/oebps-package+xml"/>
                  </rootfiles>
                </container>
                """);

        var opf = zip.CreateEntry("OEBPS/content.opf");
        using (var w = new StreamWriter(opf.Open(), Encoding.UTF8))
            w.Write("""
                <?xml version="1.0" encoding="UTF-8"?>
                <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="id">
                  <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                    <dc:identifier id="id">urn:uuid:11111111-1111-1111-1111-111111111111</dc:identifier>
                    <dc:title>Sample Book</dc:title>
                    <dc:language>en</dc:language>
                  </metadata>
                  <manifest>
                    <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
                  </manifest>
                  <spine>
                    <itemref idref="ch1"/>
                  </spine>
                </package>
                """);

        var ch1 = zip.CreateEntry("OEBPS/ch1.xhtml");
        using (var w = new StreamWriter(ch1.Open(), Encoding.UTF8))
            w.Write("""
                <html xmlns="http://www.w3.org/1999/xhtml"><body><h1>Chapter 1</h1><p>Hello world.</p></body></html>
                """);

        return path;
    }

    private sealed class FakeComicSource : IComicSource
    {
        private readonly byte[] _png = CreateTinyPngBytes();
        public string FilePath { get; }
        public IReadOnlyList<ComicPage> Pages { get; }
        public IReadOnlyList<ChapterInfo> Chapters => [];
        public ComicMetadata? Metadata { get; }
        public bool IsSolidStream => false;

        public FakeComicSource(string filePath = "fake.cbz", int pageCount = 2, ComicMetadata? metadata = null)
        {
            FilePath = filePath;
            Metadata = metadata;
            Pages = Enumerable.Range(0, pageCount)
                .Select(i => new ComicPage(i, $"page_{i + 1:00}.png", $"page_{i + 1:00}.png", "", ""))
                .ToList();
        }

        public Task<byte[]?> GetPageBytesAsync(int index, CancellationToken ct = default) => Task.FromResult<byte[]?>(_png);
        public Task<SKBitmap?> DecodePageAsync(int index, CancellationToken ct = default) => Task.FromResult<SKBitmap?>(SKBitmap.Decode(_png));
        public Task<ImageMetadataInfo?> GetPageInfoAsync(int index, CancellationToken ct = default) => Task.FromResult<ImageMetadataInfo?>(null);
        public void Dispose() { }
    }

    private sealed class DummyTtsService : ITtsService
    {
        public bool IsSupported => true;
        public event EventHandler? SpeakCompleted;
        public IReadOnlyList<TtsVoiceChoice> GetVoices() => [];
        public IReadOnlyList<TtsAudioOutputChoice> GetAudioOutputs() => [];
        public void Speak(string text, string? voiceName, int rate, int volume, int pitchPercent, string? audioOutputId = null)
            => SpeakCompleted?.Invoke(this, EventArgs.Empty);
        public void Pause() { }
        public void Resume() { }
        public void Stop() { }
        public void Dispose() { }
    }

    // ── SHL-33: SettingsRepository.Load clamps ExportScaleValue ──

    [Theory]
    [InlineData("percent", "99999", "percent", 100)]
    [InlineData("percent", "-50", "percent", 10)]
    [InlineData("maxWidth", "99999", "maxWidth", 8000)]
    [InlineData("maxWidth", "0", "maxWidth", 200)]
    [InlineData("maxHeight", "99999", "maxHeight", 8000)]
    [InlineData("maxHeight", "5", "maxHeight", 200)]
    [InlineData("original", "99999", "original", 8000)]
    [InlineData("original", "-5", "original", 10)]
    [InlineData("bogus", "99999", "original", 8000)]
    public void SettingsRepository_Load_ClampsExportScaleValue(
        string storedMode, string storedValue, string expectedMode, int expectedValue)
    {
        _settingsRepo.Set(nameof(AppSettings.ExportScaleMode), storedMode);
        _settingsRepo.Set(nameof(AppSettings.ExportScaleValue), storedValue);

        var loaded = _settingsRepo.Load();

        Assert.Equal(expectedMode, loaded.ExportScaleMode);
        Assert.Equal(expectedValue, loaded.ExportScaleValue);
    }

    // ── COM-07: ExportDialogViewModel & SettingsViewModel scale coercion order ──

    [Fact]
    public void ExportDialogViewModel_SwitchingScaleMode_EmitsLimitsBeforeValue_AndPersists1600()
    {
        var imgProc = new ImageProcessingService();
        var settings = new AppSettings { ExportScaleMode = "percent", ExportScaleValue = 75 };
        using var vm = new ExportDialogViewModel(
            new CbzExportService(imgProc),
            new EpubExportService(imgProc),
            new PdfExportService(imgProc),
            _settingsRepo,
            _loc,
            settings,
            _log);

        using var src = new FakeComicSource();
        vm.OpenForComic(src, "Demo", new ComicImageSettings());

        var notifications = new List<string?>();
        bool coercing = false;
        vm.PropertyChanged += (_, e) =>
        {
            notifications.Add(e.PropertyName);
            // Simula NumericUpDown TwoWay coaccionando ScaleValue contra ScaleMin/ScaleMax actuales.
            if (e.PropertyName == nameof(ExportDialogViewModel.ScaleValue) && !coercing)
            {
                coercing = true;
                try
                {
                    int clamped = Math.Clamp(vm.ScaleValue, vm.ScaleMin, vm.ScaleMax);
                    if (clamped != vm.ScaleValue)
                        vm.ScaleValue = clamped;
                }
                finally
                {
                    coercing = false;
                }
            }
        };

        // percent (1) -> maxWidth (2)
        vm.ScaleModeIndex = 2;

        int minIdx = notifications.IndexOf(nameof(ExportDialogViewModel.ScaleMin));
        int maxIdx = notifications.IndexOf(nameof(ExportDialogViewModel.ScaleMax));
        int valIdx = notifications.IndexOf(nameof(ExportDialogViewModel.ScaleValue));
        Assert.True(minIdx >= 0 && maxIdx >= 0 && valIdx >= 0);
        Assert.True(minIdx < valIdx && maxIdx < valIdx);

        Assert.Equal(1600, vm.ScaleValue);
        Assert.Equal(1600, settings.ExportScaleValue);
        Assert.Equal(1600, _settingsRepo.Load().ExportScaleValue);
    }

    [Fact]
    public void SettingsViewModel_SwitchingExportScaleMode_EmitsLimitsBeforeValue_AndPersists1600()
    {
        var settings = new AppSettings { ExportScaleMode = "percent", ExportScaleValue = 75 };
        using var vm = new SettingsViewModel(
            _settingsRepo,
            _db,
            new ThumbnailCacheRepository(_db),
            new ExplorerRepository(_db),
            _log,
            _loc,
            settings);

        vm.ExportScaleModeIndex = 1;

        var notifications = new List<string?>();
        bool coercing = false;
        vm.PropertyChanged += (_, e) =>
        {
            notifications.Add(e.PropertyName);
            if (e.PropertyName == nameof(SettingsViewModel.ExportScaleValue) && !coercing)
            {
                coercing = true;
                try
                {
                    int clamped = Math.Clamp(vm.ExportScaleValue, vm.ExportScaleMin, vm.ExportScaleMax);
                    if (clamped != vm.ExportScaleValue)
                        vm.ExportScaleValue = clamped;
                }
                finally
                {
                    coercing = false;
                }
            }
        };

        vm.ExportScaleModeIndex = 2;

        int minIdx = notifications.IndexOf(nameof(SettingsViewModel.ExportScaleMin));
        int maxIdx = notifications.IndexOf(nameof(SettingsViewModel.ExportScaleMax));
        int valIdx = notifications.IndexOf(nameof(SettingsViewModel.ExportScaleValue));
        Assert.True(minIdx >= 0 && maxIdx >= 0 && valIdx >= 0);
        Assert.True(minIdx < valIdx && maxIdx < valIdx);

        Assert.Equal(1600, vm.ExportScaleValue);
        Assert.Equal(1600, settings.ExportScaleValue);
        Assert.Equal(1600, _settingsRepo.Load().ExportScaleValue);
    }

    [Fact]
    public async Task ExportDialogViewModel_PreventsReentrancy_AndHandlesCloseDuringPicker()
    {
        var imgProc = new ImageProcessingService();
        var settings = new AppSettings();
        using var vm = new ExportDialogViewModel(
            new CbzExportService(imgProc),
            new EpubExportService(imgProc),
            new PdfExportService(imgProc),
            _settingsRepo,
            _loc,
            settings,
            _log);

        using var src = new FakeComicSource();
        vm.OpenForComic(src, "Demo", new ComicImageSettings());

        var pickerTcs = new TaskCompletionSource<string?>();
        int pickerCalls = 0;
        vm.RequestSaveFilePathAsync = (_, _) =>
        {
            Interlocked.Increment(ref pickerCalls);
            return pickerTcs.Task;
        };

        var first = vm.StartExportCommand.ExecuteAsync(null);
        var second = vm.StartExportCommand.ExecuteAsync(null);
        Assert.Equal(1, pickerCalls);

        // Simular cierre del diálogo mientras el picker está abierto.
        vm.CancelOrCloseCommand.Execute(null);
        pickerTcs.SetResult(Path.Combine(_tempDir, "should_not_exist.cbz"));

        await Task.WhenAll(first, second);
        Assert.False(File.Exists(Path.Combine(_tempDir, "should_not_exist.cbz")));
        Assert.False(vm.IsExporting);
    }

    // ── COM-12: AudioExportDialogViewModel path reconstruction on mode change ──

    [Fact]
    public void AudioExportDialogViewModel_M4bToMp3OrWav_RebuildsFolderOutputPath()
    {
        string epubPath = CreateMinimalEpub();
        using var book = EpubBook.Open(epubPath);
        var vm = new AudioExportDialogViewModel(
            book,
            new DummyTtsService(),
            _loc,
            isWholeBook: true,
            currentChapterIndex: 0,
            voiceId: null,
            voiceDisplayName: "Default",
            rate: 0,
            volume: 100,
            pitch: 0,
            paragraphPauseMs: 300);

        vm.MergeIntoSingleFile = false;

        // Cambiar a M4B (modo archivo)
        vm.FormatIndex = 1;
        Assert.True(vm.IsFileTargetMode);
        Assert.EndsWith(".m4b", vm.OutputPath, StringComparison.OrdinalIgnoreCase);

        // Volver a MP3 (modo carpeta cuando IsWholeBook && !MergeIntoSingleFile)
        vm.FormatIndex = 0;
        Assert.False(vm.IsFileTargetMode);
        Assert.False(vm.OutputPath.EndsWith(".m4b", StringComparison.OrdinalIgnoreCase));
        Assert.False(vm.OutputPath.EndsWith(".mp3", StringComparison.OrdinalIgnoreCase));

        // Repetir M4B -> WAV
        vm.FormatIndex = 1;
        Assert.EndsWith(".m4b", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        vm.FormatIndex = 2;
        Assert.False(vm.IsFileTargetMode);
        Assert.False(vm.OutputPath.EndsWith(".m4b", StringComparison.OrdinalIgnoreCase));
        Assert.False(vm.OutputPath.EndsWith(".wav", StringComparison.OrdinalIgnoreCase));
    }

    // ── COM-13: FallbackTitle avoids .tmp_<guid> in PDF/EPUB ──

    [Fact]
    public async Task PdfExportService_UsesFallbackTitle_InsteadOfTempGuid()
    {
        using var src = new FakeComicSource(metadata: null);
        string tmpPdf = Path.Combine(_tempDir, $"MyComic.tmp_{Guid.NewGuid():N}.pdf");

        await new PdfExportService(new ImageProcessingService()).ExportAsync(
            src,
            new ExportOptions
            {
                OutputPath = tmpPdf,
                FallbackTitle = "MyComic",
                Format = "png"
            },
            null,
            CancellationToken.None);

        string pdfText = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(tmpPdf));
        string expectedHex = "FEFF" + Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes("MyComic"));
        string tmpHex = Convert.ToHexString(Encoding.BigEndianUnicode.GetBytes(".tmp_"));
        Assert.Contains($"/Title <{expectedHex}>", pdfText);
        Assert.DoesNotContain(tmpHex, pdfText);
    }

    [Fact]
    public async Task EpubExportService_UsesFallbackTitle_InsteadOfTempGuid()
    {
        using var src = new FakeComicSource(metadata: null);
        string tmpEpub = Path.Combine(_tempDir, $"MyComic.tmp_{Guid.NewGuid():N}.epub");

        await new EpubExportService(new ImageProcessingService()).ExportAsync(
            src,
            new ExportOptions
            {
                OutputPath = tmpEpub,
                FallbackTitle = "MyComic",
                Format = "png"
            },
            null,
            CancellationToken.None);

        using var zip = ZipFile.OpenRead(tmpEpub);
        var opfEntry = zip.GetEntry("OEBPS/content.opf")!;
        using var reader = new StreamReader(opfEntry.Open(), Encoding.UTF8);
        string opf = await reader.ReadToEndAsync();

        Assert.Contains("<dc:title>MyComic</dc:title>", opf);
        Assert.DoesNotContain(".tmp_", opf);
    }

    [Fact]
    public void BatchExportViewModel_CommitConvertedFile_CancelledThrowsWithoutMovingOrDeleting()
    {
        string source = Path.Combine(_tempDir, "source.cbz");
        string temp = Path.Combine(_tempDir, "temp.cbz");
        string dest = Path.Combine(_tempDir, "dest.cbz");
        File.WriteAllText(source, "orig");
        File.WriteAllText(temp, "new");

        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            BatchExportViewModel.CommitConvertedFile(temp, dest, source, samePath: false, deleteOriginal: true, cts.Token));

        Assert.True(File.Exists(source));
        Assert.True(File.Exists(temp));
        Assert.False(File.Exists(dest));
    }

    // ── SRC-19: AreSamePath respects case sensitivity flag ──

    [Fact]
    public void BatchExportViewModel_AreSamePath_RespectsIgnoreCase()
    {
        Assert.True(BatchExportViewModel.AreSamePath("/comics/A.cbz", "/comics/a.cbz", ignoreCase: true));
        Assert.False(BatchExportViewModel.AreSamePath("/comics/A.cbz", "/comics/a.cbz", ignoreCase: false));
        Assert.True(BatchExportViewModel.AreSamePath("/comics/A.cbz", "/comics/A.cbz", ignoreCase: false));
    }

    // ── SRC-20: BatchExportViewModel.Dispose is idempotent ──

    [Fact]
    public void BatchExportViewModel_Dispose_IsIdempotent()
    {
        var vm = new BatchExportViewModel(
            new CbzExportService(new ImageProcessingService()),
            new AppSettings(),
            _loc,
            new EffectPresetRepository(_db),
            _log);

        vm.Dispose();
        vm.Dispose();
    }

    // ── COM-09: ComputeOcrCaptureDimensions downscales >4096 preserving aspect ratio ──

    [Fact]
    public void ComicCanvasControl_ComputeOcrCaptureDimensions_DownscalesLargeCaptures()
    {
        var (w1, h1, s1) = ComicCanvasControl.ComputeOcrCaptureDimensions(800, 1200);
        Assert.Equal(800, w1);
        Assert.Equal(1200, h1);
        Assert.Equal(1.0, s1);

        var (w2, h2, s2) = ComicCanvasControl.ComputeOcrCaptureDimensions(800, 8192);
        Assert.Equal(0.5, s2, precision: 6);
        Assert.Equal(400, w2);
        Assert.Equal(4096, h2);

        var (w3, h3, s3) = ComicCanvasControl.ComputeOcrCaptureDimensions(8192, 1024);
        Assert.Equal(0.5, s3, precision: 6);
        Assert.Equal(4096, w3);
        Assert.Equal(512, h3);
    }

    // ── COM-17: ComputeWheelAction handles vertical, horizontal, Shift and TurnPage ──

    [Fact]
    public void ComicCanvasControl_ComputeWheelAction_HandlesAllCases()
    {
        var tall = ComicCanvasControl.ComputeWheelAction(0, -1, false, 800, 2000, 1000, 800);
        Assert.Equal(ComicCanvasControl.WheelAction.PanVertical, tall.Action);
        Assert.Equal(-25.0, tall.PanDelta);

        var wide = ComicCanvasControl.ComputeWheelAction(0, -1, false, 2000, 600, 1000, 800);
        Assert.Equal(ComicCanvasControl.WheelAction.PanHorizontal, wide.Action);
        Assert.Equal(-25.0, wide.PanDelta);

        var shiftWide = ComicCanvasControl.ComputeWheelAction(0, 1, true, 2000, 2000, 1000, 800);
        Assert.Equal(ComicCanvasControl.WheelAction.PanHorizontal, shiftWide.Action);
        Assert.Equal(25.0, shiftWide.PanDelta);

        var nativeHoriz = ComicCanvasControl.ComputeWheelAction(-2, 0, false, 2000, 2000, 1000, 800);
        Assert.Equal(ComicCanvasControl.WheelAction.PanHorizontal, nativeHoriz.Action);
        Assert.Equal(-50.0, nativeHoriz.PanDelta);

        var fits = ComicCanvasControl.ComputeWheelAction(0, -1, false, 800, 600, 1000, 800);
        Assert.Equal(ComicCanvasControl.WheelAction.TurnPage, fits.Action);
        Assert.Equal(1, fits.PageDelta);

        var fitsUp = ComicCanvasControl.ComputeWheelAction(0, 1, false, 800, 600, 1000, 800);
        Assert.Equal(ComicCanvasControl.WheelAction.TurnPage, fitsUp.Action);
        Assert.Equal(-1, fitsUp.PageDelta);
    }
}
