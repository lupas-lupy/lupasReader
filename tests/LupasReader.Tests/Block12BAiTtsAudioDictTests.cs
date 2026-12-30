using System.Buffers.Binary;
using System.IO;
using System.Text;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 12B — Cierre de Sección 4 (IA local: TTS, Audio y StarDict):
/// AI-15, AI-17, AI-18, AI-27, AI-28.
/// </summary>
public sealed class Block12BAiTtsAudioDictTests : IDisposable
{
    private readonly string _tempDir;

    public Block12BAiTtsAudioDictTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_Block12B_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Best-effort temp cleanup.
        }
    }

    // ── AI-15 & AI-18: StarDict folded fallback checks all candidates + background warmup ──

    [Fact]
    public async Task StarDict_FoldedFallback_HandlesPunctuationAndInflections_AndWarmsUpIndex()
    {
        string ifoPath = CreateSyntheticStarDict(
            ("canción", "Composición musical."),
            ("árbol", "Planta de tronco leñoso."));

        var dict = StarDictDictionary.TryOpen(ifoPath);
        Assert.NotNull(dict);

        // Punctuation + missing accent
        var songResults = dict!.Lookup("cancion,");
        Assert.Contains(songResults, r => r.MatchedWord == "canción");

        // Plural inflection + missing accent
        var treeResults = dict.Lookup("arboles");
        Assert.Contains(treeResults, r => r.MatchedWord == "árbol");

        // Wait briefly for background folded index warmup
        for (int i = 0; i < 40 && !dict.IsFoldedIndexBuilt; i++)
            await Task.Delay(15);
        Assert.True(dict.IsFoldedIndexBuilt);
    }

    private string CreateSyntheticStarDict(params (string Word, string Definition)[] entries)
    {
        string stem = Path.Combine(_tempDir, "testdict");
        using var dictMs = new MemoryStream();
        using var idxMs = new MemoryStream();
        Span<byte> u32 = stackalloc byte[4];

        foreach (var (word, def) in entries)
        {
            uint offset = (uint)dictMs.Length;
            byte[] defBytes = Encoding.UTF8.GetBytes(def);
            dictMs.Write(defBytes);

            idxMs.Write(Encoding.UTF8.GetBytes(word));
            idxMs.WriteByte(0);
            BinaryPrimitives.WriteUInt32BigEndian(u32, offset);
            idxMs.Write(u32);
            BinaryPrimitives.WriteUInt32BigEndian(u32, (uint)defBytes.Length);
            idxMs.Write(u32);
        }

        File.WriteAllBytes(stem + ".dict", dictMs.ToArray());
        File.WriteAllBytes(stem + ".idx", idxMs.ToArray());
        string ifo = $"StarDict's dict ifo file\nversion=2.4.2\nwordcount={entries.Length}\nidxfilesize={idxMs.Length}\nbookname=TestDict\nsametypesequence=m\n";
        File.WriteAllText(stem + ".ifo", ifo, new UTF8Encoding(false));
        return stem + ".ifo";
    }

    // ── AI-27: OpenAL WaitUntilDrained aborts after pause grace period ──

    [Fact]
    public void OpenAlAudioPlayer_ShouldAbortDrainWhilePaused_OnlyWhenPausedPastTimeout()
    {
        Assert.False(OpenAlAudioPlayer.ShouldAbortDrainWhilePaused(paused: false, pausedMs: OpenAlAudioPlayer.PauseGraceMs + 5000));
        Assert.False(OpenAlAudioPlayer.ShouldAbortDrainWhilePaused(paused: true, pausedMs: OpenAlAudioPlayer.PauseGraceMs - 1));
        Assert.True(OpenAlAudioPlayer.ShouldAbortDrainWhilePaused(paused: true, pausedMs: OpenAlAudioPlayer.PauseGraceMs));
    }

    // ── AI-28: Merged MP3 title and preserving completed .part file on late cancellation ──

    [Fact]
    public void AudioExportService_ResolveMergedMp3Title_UsesChapterTitleForSingleChapter()
    {
        Assert.Equal("Capítulo 1", AudioExportService.ResolveMergedMp3Title(["Capítulo 1"], "Mi Libro"));
        Assert.Equal("Mi Libro", AudioExportService.ResolveMergedMp3Title(["Cap 1", "Cap 2"], "Mi Libro"));
        Assert.Equal("Mi Libro", AudioExportService.ResolveMergedMp3Title([""], "Mi Libro"));
    }

    [Fact]
    public void AudioExportService_EvaluateFfmpegExit_PreservesCompletedFileOnLateCancellation()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        // Exit code 0 must NOT throw even if ct was cancelled right as ffmpeg finished.
        AudioExportService.EvaluateFfmpegExit(0, "", cts.Token);

        // Non-zero exit with cancelled ct surfaces as OperationCanceledException.
        Assert.Throws<OperationCanceledException>(() =>
            AudioExportService.EvaluateFfmpegExit(1, "aborted", cts.Token));

        // Non-zero exit without cancellation throws InvalidOperationException.
        Assert.Throws<InvalidOperationException>(() =>
            AudioExportService.EvaluateFfmpegExit(1, "bad args", CancellationToken.None));
    }

    // ── AI-17: WindowsTtsService timeout defers _wakeEvent disposal safely ──

    [Fact]
    public void WindowsTtsService_InitTimeout_DoesNotThrowObjectDisposedWhenWorkerExitsLater()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var gate = new ManualResetEventSlim(false);
        Assert.Throws<TimeoutException>(() =>
            new WindowsTtsService(
                log: null,
                voiceFactory: () =>
                {
                    gate.Wait(TimeSpan.FromSeconds(2));
                    return new object();
                },
                initTimeout: TimeSpan.FromMilliseconds(100)));

        // Release worker after constructor already timed out; no unobserved ObjectDisposedException.
        gate.Set();
    }
}
