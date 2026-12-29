using System.Collections.Concurrent;
using System.Reflection;
using LupasReader.Services.Sources;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// SRC-01 / SRC-02 / SRC-03 / COM-26: ruta de archivos sólidos de
/// SharpCompressComicSource (waiters compartidos, contabilidad de caché
/// y rutas que difieren solo en casing). SharpCompress no puede escribir
/// 7z sólidos ni RAR, así que se usan dobles de IArchive/IReader.
/// </summary>
public sealed class SolidStreamTests
{
    private static readonly BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly Type SourceType = typeof(SharpCompressComicSource);

    private static T GetField<T>(object obj, string name) =>
        (T)SourceType.GetField(name, Flags)!.GetValue(obj)!;

    private static void InvokeStoreSolidPage(SharpCompressComicSource source, int index, byte[] data) =>
        SourceType.GetMethod("StoreSolidPage", Flags)!.Invoke(source, [index, data]);

    private static async Task WaitForBackgroundFinishedAsync(SharpCompressComicSource source)
    {
        for (int i = 0; i < 500; i++)
        {
            if (GetField<bool>(source, "_bgFinished")) return;
            await Task.Delay(10);
        }
        throw new TimeoutException("El reader de fondo no terminó en 5 s.");
    }

    // ── Dobles (interfaces reales de SharpCompress 0.50) ──

    private sealed class FakeArchive : IArchive
    {
        private readonly IArchiveEntry[] _entries;
        public FakeArchive(IArchiveEntry[] entries) => _entries = entries;
        public IEnumerable<IArchiveEntry> Entries => _entries;
        public IEnumerable<SharpCompress.Common.IVolume> Volumes => [];
        public SharpCompress.Common.ArchiveType Type => SharpCompress.Common.ArchiveType.SevenZip;
        public SharpCompress.Readers.ReaderOptions ReaderOptions { get; } = new();
        public IReader ExtractAllEntries() => throw new NotSupportedException();
        public bool IsSolid => true;
        public bool IsComplete => true;
        public long TotalSize => _entries.Sum(e => e.Size);
        public long TotalUncompressedSize => _entries.Sum(e => e.Size);
        public bool IsEncrypted => false;
        public void Dispose() { }
    }

    private sealed class FakeArchiveEntry : IArchiveEntry
    {
        public FakeArchiveEntry(string key, byte[] data)
        {
            Key = key;
            Data = data;
        }

        public string Key { get; }
        public byte[] Data { get; }
        public bool IsDirectory => false;
        public long Size => Data.Length;
        public long CompressedSize => Data.Length;
        public long Crc => 0;
        public DateTime? ArchivedTime => null;
        public DateTime? CreatedTime => null;
        public DateTime? LastAccessedTime => null;
        public DateTime? LastModifiedTime => DateTime.UtcNow;
        public string? LinkTarget => null;
        public bool IsEncrypted => false;
        public bool IsSplitAfter => false;
        public bool IsSolid => true;
        public int VolumeIndexFirst => 0;
        public int VolumeIndexLast => 0;
        public int? Attrib => null;
        public SharpCompress.Common.CompressionType CompressionType => SharpCompress.Common.CompressionType.None;
        public SharpCompress.Common.Options.IReaderOptions Options => null!;
        public bool IsComplete => true;
        public IArchive Archive => null!;
        public Stream OpenEntryStream() => new MemoryStream(Data);
        public ValueTask<Stream> OpenEntryStreamAsync(CancellationToken cancellationToken)
            => new(OpenEntryStream());
    }

    /// <summary>Reader sólido controlable: cada MoveToNextEntry espera la gate.</summary>
    private sealed class GatedReader : IReader
    {
        private readonly (string Key, byte[] Data)[] _entries;
        private readonly Task _gate;
        private int _pos = -1;

        public GatedReader(Task gate, params (string Key, byte[] Data)[] entries)
        {
            _gate = gate;
            _entries = entries;
        }

        public SharpCompress.Common.ArchiveType Type => SharpCompress.Common.ArchiveType.SevenZip;
        public IEntry Entry => new FakeArchiveEntry(_entries[_pos].Key, _entries[_pos].Data);
        public bool Cancelled => false;
        public void Cancel() { }
        public void WriteEntryTo(Stream destination) => throw new NotSupportedException();

        public bool MoveToNextEntry()
        {
            _gate.GetAwaiter().GetResult();
            _pos++;
            return _pos < _entries.Length;
        }

        public EntryStream OpenEntryStream() =>
            // El único ctor de EntryStream es internal: se usa Activator.
            (EntryStream)Activator.CreateInstance(typeof(EntryStream),
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null, [this, new MemoryStream(_entries[_pos].Data), true], null)!;
        public void Dispose() { }
    }

    private sealed class FakeSolidSource : SharpCompressComicSource
    {
        private readonly Func<IReader> _readerFactory;

        public FakeSolidSource(IArchiveEntry[] entries, Func<IReader> readerFactory)
            : base("fake_solid.cbz", new FakeArchive(entries))
        {
            _readerFactory = readerFactory;
        }

        protected override SequentialReaderScope OpenSequentialReaderScope()
            => new SequentialReaderScope(_readerFactory());
    }

    private static CancellationTokenSource Deadline(int seconds = 10) =>
        new(TimeSpan.FromSeconds(seconds));

    // ── SRC-03: rutas que difieren solo en casing ──

    [Fact]
    public async Task SolidSource_CaseDivergentPaths_BothPagesDelivered()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bytesA = new byte[] { 1, 2, 3, 4 };
        var bytesB = new byte[] { 5, 6, 7, 8 };

        using var source = new FakeSolidSource(
            [new FakeArchiveEntry("Ch1/01.jpg", bytesA), new FakeArchiveEntry("ch1/01.jpg", bytesB)],
            () => new GatedReader(gate.Task, ("Ch1/01.jpg", bytesA), ("ch1/01.jpg", bytesB)));

        gate.TrySetResult();
        using var cts = Deadline();

        var p0 = await source.GetPageBytesAsync(0, cts.Token);
        var p1 = await source.GetPageBytesAsync(1, cts.Token);

        // Con el bug: ambas entradas del archivo apuntaban al índice 1 (el diccionario
        // OrdinalIgnoreCase sobrescribía) y la página 0 quedaba null permanentemente.
        Assert.NotNull(p0);
        Assert.NotNull(p1);
        Assert.NotEqual(p0, p1);
        Assert.Contains(bytesA, new[] { p0!, p1! });
        Assert.Contains(bytesB, new[] { p0!, p1! });
    }

    [Fact]
    public async Task SolidSource_CaseDivergentPaths_ReversedOrderAndEvicted_PreserveExactMapping()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bytesUpper = new byte[] { 10, 20, 30, 40 };
        var bytesLower = new byte[] { 50, 60, 70, 80 };

        // El reader entrega primero "ch1/01.jpg" (orden inverso al natural/índice).
        // Con comparación Ordinal, cada clave mapea exactamente a su propia página.
        using var source = new FakeSolidSource(
            [new FakeArchiveEntry("Ch1/01.jpg", bytesUpper), new FakeArchiveEntry("ch1/01.jpg", bytesLower)],
            () => new GatedReader(gate.Task, ("ch1/01.jpg", bytesLower), ("Ch1/01.jpg", bytesUpper)));

        gate.TrySetResult();
        await WaitForBackgroundFinishedAsync(source);

        int upperIdx = source.Pages[0].RelativePath == "Ch1/01.jpg" ? 0 : 1;
        int lowerIdx = upperIdx == 0 ? 1 : 0;

        using var cts = Deadline();
        Assert.Equal(bytesUpper, await source.GetPageBytesAsync(upperIdx, cts.Token));
        Assert.Equal(bytesLower, await source.GetPageBytesAsync(lowerIdx, cts.Token));

        // Simular expulsión de caché para verificar que ExtractEvictedSolidPageAsync
        // también discrimina por casing exacto (Ordinal).
        var cache = GetField<ConcurrentDictionary<int, byte[]>>(source, "_solidCache");
        var evicted = GetField<ConcurrentDictionary<int, byte>>(source, "_evictedSolidPages");
        cache.TryRemove(upperIdx, out _);
        cache.TryRemove(lowerIdx, out _);
        evicted[upperIdx] = 1;
        evicted[lowerIdx] = 1;

        Assert.Equal(bytesUpper, await source.GetPageBytesAsync(upperIdx, cts.Token));
        Assert.Equal(bytesLower, await source.GetPageBytesAsync(lowerIdx, cts.Token));
    }

    // ── SRC-01: waiters compartidos nunca quedan colgados ──

    [Fact]
    public async Task SolidSource_ConcurrentWaiters_NeverDeadlock()
    {
        // Estrés de la ventana StoreSolidPage→TryRemove del reader de fondo: un
        // llamador concurrente que acierte la caché en esa ventana removía el TCS
        // compartido sin completarlo → deadlock permanente con ct=None.
        // 25 iteraciones × 3005 llamadores: cobertura suficiente de la ventana
        // StoreSolidPage→TryRemove con una carga de thread pool acotada.
        for (int iter = 0; iter < 25; iter++)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var data = new byte[] { 9, 9, 9, 9 };
            using var source = new FakeSolidSource(
                [new FakeArchiveEntry("p0.jpg", data)],
                () => new GatedReader(gate.Task, ("p0.jpg", data)));

            using var cts = Deadline(30); // margen amplio: 3000 llamadores × 50 iteraciones bajo carga paralela
            var tasks = new List<Task<byte[]?>>();

            // Waiters registrados antes de que el fondo entregue la página
            // (comparten el mismo TCS por GetOrAdd).
            for (int i = 0; i < 5; i++)
                tasks.Add(source.GetPageBytesAsync(0, cts.Token));
            await Task.Delay(5);
            gate.TrySetResult();

            // Tormenta de llamadores: algunos pasan el chequeo de caché antes del
            // StoreSolidPage del fondo y reverifican después — atrapando la ventana
            // StoreSolidPage→TryRemove donde el bug removía el TCS sin completarlo.
            for (int i = 0; i < 3000; i++)
                tasks.Add(source.GetPageBytesAsync(0, cts.Token));

            var results = await Task.WhenAll(tasks);
            if (results.Any(r => r is null))
                Assert.Fail($"iter {iter}: {results.Count(r => r is null)} nulls; LastSolidReadError={source.LastSolidReadError}; bgFinished={GetField<bool>(source, "_bgFinished")}; cache={GetField<System.Collections.Concurrent.ConcurrentDictionary<int, byte[]>>(source, "_solidCache").Count}; evicted={GetField<System.Collections.Concurrent.ConcurrentDictionary<int, byte[]>>(source, "_evictedSolidPages").Count}");
            Assert.All(results, r => Assert.NotNull(r));
        }
    }

    [Fact]
    public async Task SolidSource_CompleteAndRemoveWaiter_CompletesSharedTcs()
    {
        // Determinista: la rama de caché/evicted/bgFinished de GetPageBytesAsync
        // removía el TCS compartido sin completarlo → waiters concurrentes colgados.
        var data = new byte[] { 7, 7 };
        using var source = new FakeSolidSource(
            [new FakeArchiveEntry("p0.jpg", data)],
            () => new GatedReader(Task.CompletedTask, ("p0.jpg", data)));
        await WaitForBackgroundFinishedAsync(source);

        var waiters = GetField<ConcurrentDictionary<int, TaskCompletionSource<byte[]?>>>(source, "_solidWaiters");
        var tcs = new TaskCompletionSource<byte[]?>(TaskCreationOptions.RunContinuationsAsynchronously);
        waiters[0] = tcs;

        typeof(SharpCompressComicSource)
            .GetMethod("CompleteAndRemoveSolidWaiter", Flags)!
            .Invoke(source, [0, tcs, data]);

        Assert.True(tcs.Task.IsCompleted);
        Assert.Equal(data, await tcs.Task);
        Assert.Empty(waiters);
    }

    // ── COM-26: cancelación no fuga waiters; el fondo los completa ──

    [Fact]
    public async Task SolidSource_CancelledWaiter_IsCompletedByBackground_NoLeak()
    {
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var data = new byte[] { 3, 1, 4, 1, 5 };
        using var source = new FakeSolidSource(
            [new FakeArchiveEntry("p0.jpg", data)],
            () => new GatedReader(gate.Task, ("p0.jpg", data)));

        var waiters = GetField<ConcurrentDictionary<int, TaskCompletionSource<byte[]?>>>(source, "_solidWaiters");

        using var cts = new CancellationTokenSource();
        var waiting = source.GetPageBytesAsync(0, cts.Token);

        for (int i = 0; i < 500 && waiters.Count == 0; i++)
            await Task.Delay(10);
        Assert.Single(waiters);

        cts.Cancel();
        // WaitAsync propaga TaskCanceledException (subclase de OperationCanceledException).
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);

        // El waiter queda registrado tras la cancelación; el fondo debe completarlo
        // al almacenar la página (garantía de no acumulación).
        gate.TrySetResult();

        using var deadline = Deadline();
        var cached = await source.GetPageBytesAsync(0, deadline.Token);
        Assert.Equal(data, cached);
        Assert.Empty(waiters);
    }

    // ── SRC-02: contabilidad de caché y sincronización con Dispose ──

    [Fact]
    public async Task SolidSource_Overwrite_SolidCacheBytesSubtractsPrevious()
    {
        var data = new byte[] { 1 };
        using var source = new FakeSolidSource(
            [new FakeArchiveEntry("p0.jpg", data)],
            () => new GatedReader(Task.CompletedTask, ("p0.jpg", data)));

        await WaitForBackgroundFinishedAsync(source);

        InvokeStoreSolidPage(source, 0, new byte[100]);
        InvokeStoreSolidPage(source, 0, new byte[200]); // sobreescritura de la misma clave

        // Con el bug: 100 + 200 = 300 (el tamaño previo nunca se restaba).
        Assert.Equal(200L, GetField<long>(source, "_solidCacheBytes"));
    }

    [Fact]
    public async Task SolidSource_Dispose_ClearsCache_AndBlocksRestore()
    {
        var data = new byte[] { 1 };
        var source = new FakeSolidSource(
            [new FakeArchiveEntry("p0.jpg", data)],
            () => new GatedReader(Task.CompletedTask, ("p0.jpg", data)));

        await WaitForBackgroundFinishedAsync(source);
        var cache = GetField<ConcurrentDictionary<int, byte[]>>(source, "_solidCache");
        Assert.False(cache.IsEmpty);

        source.Dispose();
        Assert.Empty(cache);
        Assert.Equal(0L, GetField<long>(source, "_solidCacheBytes"));

        // Sin sincronización con TryFinalizeDispose, el reader de fondo podía
        // reinsertir buffers hasta 256 MB después del cierre.
        InvokeStoreSolidPage(source, 0, new byte[50]);
        Assert.Empty(cache);
        Assert.Equal(0L, GetField<long>(source, "_solidCacheBytes"));
    }
}
