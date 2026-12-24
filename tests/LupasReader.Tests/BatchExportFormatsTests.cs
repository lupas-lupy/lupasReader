using System.IO.Compression;
using LupasReader.Data;
using LupasReader.Models;
using LupasReader.Services;
using LupasReader.ViewModels;
using Microsoft.Data.Sqlite;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class BatchExportFormatsTests : IDisposable
{
    private readonly string _tempDir;

    public BatchExportFormatsTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_BatchFmt_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch { }
    }

    [Theory]
    [InlineData(BatchOutputFormat.Cbz, ".cbz")]
    [InlineData(BatchOutputFormat.Epub, ".epub")]
    [InlineData(BatchOutputFormat.Pdf, ".pdf")]
    public async Task BatchExportViewModel_ExportsSelectedFormat(BatchOutputFormat format, string expectedExt)
    {
        string inputCbz = Path.Combine(_tempDir, "sample.cbz");
        CreateSampleCbz(inputCbz);

        string outDir = Path.Combine(_tempDir, $"out_{format}");
        var db = new AppDatabase(Path.Combine(_tempDir, $"batch_{format}.db"));
        var presetRepo = new EffectPresetRepository(db);
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();

        using var vm = new BatchExportViewModel(
            new CbzExportService(imgProc),
            new AppSettings { ExportFormat = "png", ExportQuality = 80 },
            loc,
            presetRepo,
            logService: null,
            epubExportService: new EpubExportService(imgProc),
            pdfExportService: new PdfExportService(imgProc));

        vm.Open();
        vm.OutputFolder = outDir;
        vm.FileSuffix = "_conv";
        vm.KeepFolderStructure = false;
        vm.AddFiles([inputCbz]);

        await vm.RunConversionForTestAsync(format);

        string expectedOutput = Path.Combine(outDir, "sample_conv" + expectedExt);
        Assert.True(File.Exists(expectedOutput), $"Expected '{expectedOutput}' to exist.");
        Assert.True(new FileInfo(expectedOutput).Length > 0);
        Assert.Contains(Path.GetFullPath(expectedOutput), vm.ProgressLogText);

        // Second run with skip-existing should also log the full destination path.
        vm.AddFiles([inputCbz]);
        vm.ExistingFileModeIndex = 0;
        await vm.RunConversionForTestAsync(format);
        Assert.Contains($"[{loc["batch.skipped"]}] {Path.GetFullPath(expectedOutput)}", vm.ProgressLogText);
    }

    [Fact]
    public async Task BatchExportViewModel_DeleteOriginalConfirmation_PreservesSelectedFormat()
    {
        string inputCbz = Path.Combine(_tempDir, "del_sample.cbz");
        CreateSampleCbz(inputCbz);

        string outDir = Path.Combine(_tempDir, "out_del_epub");
        var db = new AppDatabase(Path.Combine(_tempDir, "batch_del.db"));
        var presetRepo = new EffectPresetRepository(db);
        var loc = new LocalizationService();
        loc.SetLanguage("es");
        var imgProc = new ImageProcessingService();

        using var vm = new BatchExportViewModel(
            new CbzExportService(imgProc),
            new AppSettings { ExportFormat = "png", ExportQuality = 80 },
            loc,
            presetRepo,
            logService: null,
            epubExportService: new EpubExportService(imgProc),
            pdfExportService: new PdfExportService(imgProc));

        vm.Open();
        vm.OutputFolder = outDir;
        vm.FileSuffix = "_out";
        vm.KeepFolderStructure = false;
        vm.DeleteOriginal = true;
        vm.AddFiles([inputCbz]);

        await vm.StartConversionEpubCommand.ExecuteAsync(null);
        Assert.True(vm.IsDeleteConfirmOpen);

        vm.ConfirmDeleteAndStartCommand.Execute(null);
        string expectedOutput = Path.Combine(outDir, "del_sample_out.epub");
        var deadline = Environment.TickCount64 + 5000;
        while (Environment.TickCount64 < deadline && (vm.IsConverting || !File.Exists(expectedOutput)))
            await Task.Delay(25);

        Assert.True(File.Exists(expectedOutput));
        Assert.False(File.Exists(inputCbz));
    }

    private static void CreateSampleCbz(string path)
    {
        using var bmp = new SKBitmap(40, 60);
        bmp.Erase(SKColors.SteelBlue);
        using var img = SKImage.FromBitmap(bmp);
        using var png = img.Encode(SKEncodedImageFormat.Png, 90);
        using var fs = File.Create(path);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("001.png");
        using var es = entry.Open();
        png.SaveTo(es);
    }
}
