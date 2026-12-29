using System.Reflection;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// Bloque 2 de críticos (IA local):
/// - AI-01: TryRunWithTimeout mantiene vivo el lease hasta que termina el Run huérfano.
/// - AI-02: Acquire libera newDet/newRec si Dispose ocurre durante las factories fuera del lock.
/// - AI-03: Acquire reintenta sin NRE/KeyNotFoundException si Refresh limpia el pool durante las factories.
/// - AI-04 / AI-05: SherpaTtsService sin Dispose prematuro de _playCts ante ráfagas Speak/Stop.
/// - AI-06: OpenAlAudioPlayer sin finalizador y con Dispose idempotente.
/// </summary>
public sealed class Block2AiCriticalFixesTests
{
    private sealed class TrackingSession : IDisposable
    {
        public string Name { get; }
        public int DisposeCount => Volatile.Read(ref _disposeCount);
        private int _disposeCount;

        public TrackingSession(string name) => Name = name;
        public void Dispose() => Interlocked.Increment(ref _disposeCount);
    }

    // ── AI-01 ──

    [Fact]
    public async Task OnnxOcrService_TryRunWithTimeout_KeepsSessionAliveUntilOrphanRunCompletes()
    {
        var session = new TrackingSession("det");
        var pool = new OnnxSessionPool<TrackingSession>();
        var (detLease, recLease, _) = pool.Acquire(
            "det.onnx",
            "rec.onnx",
            _ => session,
            _ => (new TrackingSession("rec"), []));

        var runStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowRunFinish = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool sawDisposedDuringRun = false;

        bool completed = OnnxOcrService.TryRunWithTimeout(
            detLease,
            s =>
            {
                runStarted.TrySetResult();
                allowRunFinish.Task.GetAwaiter().GetResult();
                sawDisposedDuringRun = s.DisposeCount > 0;
                return 123;
            },
            TimeSpan.FromMilliseconds(50),
            out _);

        Assert.False(completed);
        await runStarted.Task;

        // El llamador y el pool se disponen mientras el Run huérfano sigue vivo.
        detLease.Dispose();
        recLease.Dispose();
        pool.Dispose();

        // La sesión NO debe haber sido liberada todavía.
        Assert.Equal(0, session.DisposeCount);

        allowRunFinish.TrySetResult();
        for (int i = 0; i < 100 && session.DisposeCount == 0; i++)
            await Task.Delay(10);

        Assert.False(sawDisposedDuringRun);
        Assert.Equal(1, session.DisposeCount);
    }

    // ── AI-02 ──

    [Fact]
    public async Task OnnxSessionPool_Acquire_DisposesSessionsCreatedDuringConcurrentDispose()
    {
        var pool = new OnnxSessionPool<TrackingSession>();
        var inFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        TrackingSession? createdDet = null;
        TrackingSession? createdRec = null;

        var acquireTask = Task.Run(() => pool.Acquire(
            "det.onnx",
            "rec.onnx",
            _ =>
            {
                createdDet = new TrackingSession("det");
                inFactory.TrySetResult();
                continueFactory.Task.GetAwaiter().GetResult();
                return createdDet;
            },
            _ =>
            {
                createdRec = new TrackingSession("rec");
                return (createdRec, []);
            }));

        await inFactory.Task;
        pool.Dispose();
        continueFactory.TrySetResult();

        await Assert.ThrowsAsync<ObjectDisposedException>(() => acquireTask);
        Assert.NotNull(createdDet);
        Assert.NotNull(createdRec);
        Assert.Equal(1, createdDet!.DisposeCount);
        Assert.Equal(1, createdRec!.DisposeCount);
    }

    // ── AI-03 ──

    [Fact]
    public async Task OnnxSessionPool_Acquire_RetriesCleanlyAfterConcurrentRefresh()
    {
        using var pool = new OnnxSessionPool<TrackingSession>();
        int detCreates = 0;
        int recCreates = 0;

        // Pre-poblar el pool con det.onnx + rec1.onnx para que el segundo Acquire
        // solo tenga detMiss == false y recMiss == true.
        var (d0, r0, _) = pool.Acquire(
            "det.onnx",
            "rec1.onnx",
            _ => new TrackingSession($"det-{Interlocked.Increment(ref detCreates)}"),
            _ => (new TrackingSession($"rec1"), ["1"]));
        d0.Dispose();
        r0.Dispose();

        var inRecFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueRecFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var acquireTask = Task.Run(() => pool.Acquire(
            "det.onnx",
            "rec2.onnx",
            _ => new TrackingSession($"det-{Interlocked.Increment(ref detCreates)}"),
            _ =>
            {
                int n = Interlocked.Increment(ref recCreates);
                if (n == 1)
                {
                    inRecFactory.TrySetResult();
                    continueRecFactory.Task.GetAwaiter().GetResult();
                }
                return (new TrackingSession($"rec2-{n}"), ["a"]);
            }));

        await inRecFactory.Task;
        // Refresh limpia _detSession mientras recFactory sigue fuera del lock.
        pool.Refresh();
        continueRecFactory.TrySetResult();

        var (detLease, recLease, charset) = await acquireTask;
        using (detLease)
        using (recLease)
        {
            Assert.NotNull(detLease.Value);
            Assert.NotNull(recLease.Value);
            Assert.Equal(["a"], charset);
        }
        Assert.True(detCreates >= 2);
    }

    // ── AI-05 ──

    [Fact]
    public void SherpaTtsService_CancelPlaybackLocked_DoesNotDisposePlayCts()
    {
        using var svc = new SherpaTtsService();
        using var cts = new CancellationTokenSource();

        var playCtsField = typeof(SherpaTtsService).GetField("_playCts", BindingFlags.Instance | BindingFlags.NonPublic)!;
        var cancelMethod = typeof(SherpaTtsService).GetMethod("CancelPlaybackLocked", BindingFlags.Instance | BindingFlags.NonPublic)!;

        playCtsField.SetValue(svc, cts);
        cancelMethod.Invoke(svc, null);

        Assert.True(cts.IsCancellationRequested);
        Assert.Null(playCtsField.GetValue(svc));

        // Si CancelPlaybackLocked hubiera llamado a Dispose(), acceder a WaitHandle lanzaría ObjectDisposedException.
        var handle = cts.Token.WaitHandle;
        Assert.NotNull(handle);
    }

    [Fact]
    public void SherpaTtsService_RapidSpeakStopBurst_DoesNotThrowObjectDisposed()
    {
        using var svc = new SherpaTtsService();
        for (int i = 0; i < 20; i++)
        {
            svc.Speak("Hola mundo. Segunda frase.", null, 0, 100, 100);
            svc.Stop();
        }
    }

    // ── AI-06 ──

    [Fact]
    public void OpenAlAudioPlayer_HasNoFinalizer_AndDisposeIsIdempotent()
    {
        var finalizeMethod = typeof(OpenAlAudioPlayer).GetMethod(
            "Finalize",
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);

        Assert.Null(finalizeMethod);

        var player = new OpenAlAudioPlayer();
        player.Dispose();
        player.Dispose();
    }
}
