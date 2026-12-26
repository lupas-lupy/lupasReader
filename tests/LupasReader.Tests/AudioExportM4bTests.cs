using System.Text;
using LupasReader.Services;
using LupasReader.Services.Epub;
using LupasReader.ViewModels;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class AudioExportM4bTests : IDisposable
{
    private readonly string _tempDir;

    public AudioExportM4bTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_M4bTests_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    private static void WriteSyntheticWav(string path, int sampleRate, int durationMs, bool includeJunkChunk = false)
    {
        int channels = 1;
        int bitsPerSample = 16;
        int bytesPerSample = bitsPerSample / 8;
        int byteRate = sampleRate * channels * bytesPerSample;
        int sampleCount = (int)Math.Round(sampleRate * (durationMs / 1000.0));
        int dataSize = sampleCount * bytesPerSample;
        int junkSize = includeJunkChunk ? 12 : 0;
        int riffSize = 4 + (8 + 16) + (includeJunkChunk ? 8 + junkSize : 0) + (8 + dataSize);

        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var bw = new BinaryWriter(fs);

        bw.Write(Encoding.ASCII.GetBytes("RIFF"));
        bw.Write(riffSize);
        bw.Write(Encoding.ASCII.GetBytes("WAVE"));

        bw.Write(Encoding.ASCII.GetBytes("fmt "));
        bw.Write(16);
        bw.Write((ushort)1); // PCM
        bw.Write((ushort)channels);
        bw.Write(sampleRate);
        bw.Write(byteRate);
        bw.Write((ushort)(channels * bytesPerSample));
        bw.Write((ushort)bitsPerSample);

        if (includeJunkChunk)
        {
            bw.Write(Encoding.ASCII.GetBytes("JUNK"));
            bw.Write(junkSize);
            bw.Write(new byte[junkSize]);
        }

        bw.Write(Encoding.ASCII.GetBytes("data"));
        bw.Write(dataSize);
        bw.Write(new byte[dataSize]); // silence
    }

    private static void WriteTinyPng(string path)
    {
        using var bmp = new SKBitmap(16, 16);
        using var canvas = new SKCanvas(bmp);
        canvas.Clear(new SKColor(40, 100, 180));
        using var image = SKImage.FromBitmap(bmp);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(path, data.ToArray());
    }

    [Fact]
    public void GetWavDurationMs_CalculatesExactDuration_EvenWithExtraChunks()
    {
        var wavPath = Path.Combine(_tempDir, "dur.wav");
        WriteSyntheticWav(wavPath, sampleRate: 16000, durationMs: 1250, includeJunkChunk: true);

        long ms = AudioExportService.GetWavDurationMs(wavPath);
        Assert.Equal(1250, ms);
    }

    [Fact]
    public void BuildFfMetadata_EscapesSpecialCharsAndBuildsCumulativeChapters()
    {
        var meta = AudioExportService.BuildFfMetadata(
            title: "Book = #1; Part\\A",
            artist: "Author Name",
            includeGlobalMetadata: true,
            chapters:
            [
                ("Intro; Part=1", 1200),
                ("Chapter #2\nSecond Line", 2500)
            ]);

        Assert.StartsWith(";FFMETADATA1\n", meta);
        Assert.Contains("title=Book \\= \\#1\\; Part\\\\A\n", meta);
        Assert.Contains("album=Book \\= \\#1\\; Part\\\\A\n", meta);
        Assert.Contains("artist=Author Name\n", meta);
        Assert.Contains("genre=Audiobook\n", meta);

        Assert.Contains("[CHAPTER]\nTIMEBASE=1/1000\nSTART=0\nEND=1200\ntitle=Intro\\; Part\\=1\n", meta);
        Assert.Contains("[CHAPTER]\nTIMEBASE=1/1000\nSTART=1200\nEND=3700\ntitle=Chapter \\#2\\\nSecond Line\n", meta);
    }

    [Fact]
    public void DialogViewModel_SelectingM4b_ConfiguresSingleFileAacMode()
    {
        var book = EpubBook.CreatePrebuilt(
            filePath: Path.Combine(_tempDir, "mybook.epub"),
            title: "My Book",
            metadata: new LupasReader.Models.ComicMetadata(),
            coverBytes: null,
            chapters:
            [
                new EpubChapterInfo(0, "c1", "c1.xhtml", "Ch 1"),
                new EpubChapterInfo(1, "c2", "c2.xhtml", "Ch 2")
            ],
            toc: [],
            chapterBlocks: [[], []]);

        var loc = new LocalizationService();
        loc.SetLanguage("es");

        var vm = new AudioExportDialogViewModel(
            book,
            tts: null!,
            loc,
            isWholeBook: true,
            currentChapterIndex: 0,
            voiceId: null,
            voiceDisplayName: "Test",
            rate: 0,
            volume: 100,
            pitch: 0,
            paragraphPauseMs: 250);

        vm.FormatIndex = 1; // M4B

        Assert.True(vm.IsM4bSelected);
        Assert.True(vm.IsFileTargetMode);
        Assert.False(vm.ShowMergeCheckbox);
        // U7: la opción "omitir existentes" ahora también se muestra en modo archivo único (M4B/fusión).
        Assert.True(vm.ShowSkipExistingCheckbox);
        Assert.True(vm.ShowMetadataAndCoverOption);
        Assert.False(vm.ShowDualProgress);
        Assert.EndsWith(".m4b", vm.OutputPath, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(5, vm.QualityOptions.Count);
        Assert.Equal(64, vm.QualityOptions[vm.QualityIndex].Value);

        // Verify updating voice settings refreshes SummaryText
        Assert.Contains("Test", vm.SummaryText);
        vm.UpdateVoiceSettings("new-voice", "Helena Neural", 2, 90, 5, 300);
        Assert.Contains("Helena Neural", vm.SummaryText);
    }

    [Fact]
    public void MergeToM4b_WhenFfmpegAvailable_ProducesValidMp4File()
    {
        string? ffmpeg = FfmpegHelper.FindFfmpegPath();
        if (string.IsNullOrEmpty(ffmpeg))
            return;

        var wav1 = Path.Combine(_tempDir, "c1.wav");
        var wav2 = Path.Combine(_tempDir, "c2.wav");
        var cover = Path.Combine(_tempDir, "cover.png");
        var concat = Path.Combine(_tempDir, "concat.txt");
        var metaPath = Path.Combine(_tempDir, "chapters.txt");
        var outM4b = Path.Combine(_tempDir, "out.m4b");

        WriteSyntheticWav(wav1, 16000, 500);
        WriteSyntheticWav(wav2, 16000, 750);
        WriteTinyPng(cover);

        File.WriteAllText(concat,
            $"file '{wav1.Replace("'", "'\\''")}'\nfile '{wav2.Replace("'", "'\\''")}'\n",
            new UTF8Encoding(false));

        string meta = AudioExportService.BuildFfMetadata(
            "Test Audiobook",
            "Test Author",
            includeGlobalMetadata: true,
            chapters: [("Chapter 1", 500), ("Chapter 2", 750)]);
        File.WriteAllText(metaPath, meta, new UTF8Encoding(false));

        AudioExportService.MergeToM4b(ffmpeg, concat, metaPath, outM4b, bitrateKbps: 64, coverPath: cover, CancellationToken.None);

        Assert.True(File.Exists(outM4b));
        var bytes = File.ReadAllBytes(outM4b);
        Assert.True(bytes.Length > 256);
        string header = Encoding.ASCII.GetString(bytes, 4, 4);
        Assert.Equal("ftyp", header);
    }
}
