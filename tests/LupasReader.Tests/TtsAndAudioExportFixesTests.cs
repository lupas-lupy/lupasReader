using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Services.Epub;
using Xunit;

namespace LupasReader.Tests;

public sealed class TtsAndAudioExportFixesTests
{
    // ------------------------------------------------------------------
    // EPUB-01: SherpaModelLeasePool lifetime & SherpaTtsService safety
    // ------------------------------------------------------------------

    private sealed class TrackingModel(string id) : IDisposable
    {
        public string Id { get; } = id;
        public int DisposeCount;
        public bool IsDisposed => Volatile.Read(ref DisposeCount) > 0;
        public void Dispose() => Interlocked.Increment(ref DisposeCount);
    }

    [Fact]
    public void SherpaModelLeasePool_VoiceSwitch_DefersDisposeUntilActiveLeaseEnds()
    {
        using var pool = new SherpaModelLeasePool<TrackingModel>();
        var modelA = new TrackingModel("voiceA");
        var modelB = new TrackingModel("voiceB");

        Assert.True(pool.InstallAndAcquire("voiceA", modelA, CancellationToken.None, out var leaseA));
        Assert.NotNull(leaseA);
        Assert.Same(modelA, leaseA.Value);

        // Switching to voiceB while voiceA is actively synthesizing/speaking must NOT dispose modelA.
        Assert.True(pool.InstallAndAcquire("voiceB", modelB, CancellationToken.None, out var leaseB));
        Assert.NotNull(leaseB);
        Assert.Same(modelB, leaseB.Value);
        Assert.False(modelA.IsDisposed);

        // Double dispose on leaseA is idempotent and disposes modelA exactly once.
        leaseA.Dispose();
        leaseA.Dispose();
        Assert.Equal(1, modelA.DisposeCount);
        Assert.False(modelB.IsDisposed);

        // Cached re-acquire for voiceB succeeds without creating a new model.
        Assert.True(pool.TryAcquireCached("voiceB", out var leaseB2));
        Assert.NotNull(leaseB2);
        Assert.Same(modelB, leaseB2.Value);

        leaseB.Dispose();
        Assert.False(modelB.IsDisposed);
        leaseB2.Dispose();
        Assert.False(modelB.IsDisposed); // still cached in pool
    }

    [Fact]
    public void SherpaModelLeasePool_Dispose_DefersModelDisposeAndRejectsNewInstalls()
    {
        var pool = new SherpaModelLeasePool<TrackingModel>();
        var modelA = new TrackingModel("voiceA");
        var modelLate = new TrackingModel("voiceLate");

        Assert.True(pool.InstallAndAcquire("voiceA", modelA, CancellationToken.None, out var leaseA));
        Assert.NotNull(leaseA);

        pool.Dispose();
        Assert.True(pool.IsDisposed);
        Assert.False(modelA.IsDisposed);

        Assert.False(pool.TryAcquireCached("voiceA", out var cached));
        Assert.Null(cached);

        Assert.False(pool.InstallAndAcquire("voiceLate", modelLate, CancellationToken.None, out var lateLease));
        Assert.Null(lateLease);
        Assert.Equal(1, modelLate.DisposeCount);

        leaseA.Dispose();
        Assert.Equal(1, modelA.DisposeCount);
    }

    [Fact]
    public void SherpaTtsService_DoubleDisposeAndPostDisposeCalls_DoNotThrow()
    {
        var svc = new SherpaTtsService();
        svc.Dispose();
        svc.Dispose();
        svc.Speak("hola", null, 0, 100, 0);
        svc.Pause();
        svc.Resume();
        svc.Stop();
        Assert.False(svc.IsSupported);
    }

    // ------------------------------------------------------------------
    // EPUB-02: AudioExportService.RunFfmpeg (stdout + stderr no deadlock)
    // ------------------------------------------------------------------

    [Fact]
    public void RunFfmpeg_LargeStdOutAndStdErr_DoesNotDeadlock()
    {
        string exe = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh";
        string args = OperatingSystem.IsWindows()
            ? "-NoProfile -Command \"[Console]::Out.Write('O' * 24576); [Console]::Error.Write('E' * 24576)\""
            : "-c \"head -c 24576 /dev/zero | tr '\\0' 'O'; head -c 24576 /dev/zero | tr '\\0' 'E' >&2\"";

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        AudioExportService.RunFfmpeg(exe, args, cts.Token);
    }

    [Fact]
    public void RunFfmpeg_PreCancelledToken_ThrowsOperationCanceled()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        Assert.ThrowsAny<OperationCanceledException>(() =>
            AudioExportService.RunFfmpeg(OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh", "", cts.Token));
    }

    [Fact]
    public void RunFfmpeg_CancelMidExecution_KillsProcessAndThrowsOperationCanceled()
    {
        string exe = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh";
        string args = OperatingSystem.IsWindows()
            ? "-NoProfile -Command \"Start-Sleep -Seconds 30\""
            : "-c \"sleep 30\"";

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(350));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Assert.ThrowsAny<OperationCanceledException>(() =>
            AudioExportService.RunFfmpeg(exe, args, cts.Token));
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"RunFfmpeg took too long after cancel: {sw.Elapsed}");
    }

    [Fact]
    public void RunFfmpeg_NonZeroExit_ThrowsInvalidOperationWithStdErr()
    {
        string exe = OperatingSystem.IsWindows() ? "powershell.exe" : "/bin/sh";
        string args = OperatingSystem.IsWindows()
            ? "-NoProfile -Command \"[Console]::Error.Write('boom_err_msg'); exit 7\""
            : "-c \"echo boom_err_msg >&2; exit 7\"";

        var ex = Assert.Throws<InvalidOperationException>(() =>
            AudioExportService.RunFfmpeg(exe, args, CancellationToken.None));
        Assert.Contains("boom_err_msg", ex.Message);
    }

    // ------------------------------------------------------------------
    // EPUB-03: WindowsTtsService dedicated STA thread (no STA/lock deadlock)
    // ------------------------------------------------------------------

    [Fact]
    public void WindowsTtsService_FromUnpumpedStaThread_RapidSpeakPauseResumeStopDispose_DoesNotDeadlock()
    {
        if (!OperatingSystem.IsWindows())
            return;

        Exception? workerException = null;
        using var done = new ManualResetEventSlim(false);

        var staThread = new Thread(() =>
        {
            try
            {
                using var tts = new WindowsTtsService();
                Assert.True(tts.IsSupported);

                // No Win32 message pump is running on this STA thread, mirroring deadlock conditions.
                var outputs = tts.GetAudioOutputs();
                Assert.NotNull(outputs);

                for (int i = 0; i < 6; i++)
                {
                    tts.Speak("Hola mundo, prueba rápida de lectura en silencio.", null, 0, 0, 0);
                    tts.Pause();
                    tts.Resume();
                    tts.Stop();
                }

                tts.Speak("Frase final de prueba en silencio.", null, 0, 0, 0);
                tts.Dispose();
                Assert.False(tts.IsSupported);
            }
            catch (Exception ex)
            {
                workerException = ex;
            }
            finally
            {
                done.Set();
            }
        })
        {
            IsBackground = true
        };
        staThread.SetApartmentState(ApartmentState.STA);
        staThread.Start();

        Assert.True(done.Wait(TimeSpan.FromSeconds(10)), "WindowsTtsService deadlocked on unpumped STA thread.");
        Assert.Null(workerException);
    }

    // ------------------------------------------------------------------
    // BUG-02: WindowsTtsService constructor timeout (no startup hang)
    // ------------------------------------------------------------------

    [Fact]
    public void WindowsTtsService_WhenComInitHangs_ThrowsTimeoutExceptionAndCleansUp()
    {
        if (!OperatingSystem.IsWindows())
            return;

        using var releaseFactory = new ManualResetEventSlim(false);
        using var factoryEntered = new ManualResetEventSlim(false);

        Assert.Throws<TimeoutException>(() =>
        {
            _ = new WindowsTtsService(
                log: null,
                voiceFactory: () =>
                {
                    factoryEntered.Set();
                    releaseFactory.Wait(TimeSpan.FromSeconds(5));
                    return new object();
                },
                initTimeout: TimeSpan.FromMilliseconds(80));
        });

        Assert.True(factoryEntered.IsSet);
        // Unblock the stalled STA thread after timeout to confirm it exits without throwing.
        releaseFactory.Set();
    }
}
