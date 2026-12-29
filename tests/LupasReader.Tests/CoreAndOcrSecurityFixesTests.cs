using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Services;
using LupasReader.Services.Ocr;
using SkiaSharp;
using Xunit;

namespace LupasReader.Tests;

public sealed class CoreAndOcrSecurityFixesTests : IDisposable
{
    private readonly string _tempDir;

    public CoreAndOcrSecurityFixesTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "LupasReader_SecFixes_" + Guid.NewGuid().ToString("N"));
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

    // ------------------------------------------------------------------
    // CORE-01: PlatformService.DibToSKBitmap
    // ------------------------------------------------------------------

    [Fact]
    public void DibToSKBitmap_24bpp_BottomUp_OddWidth_ReadsExactPixelsWithoutOverrun()
    {
        const int w = 3;
        const int h = 2;
        SKColor[,] expected =
        {
            { new(255, 0, 0, 255), new(0, 255, 0, 255), new(0, 0, 255, 255) },
            { new(12, 34, 56, 255), new(200, 150, 100, 255), new(9, 180, 240, 255) }
        };

        byte[] dib = BuildDib(w, h, bitCount: 24, topDown: false, (x, y) => expected[y, x]);
        using var bmp = PlatformService.DibToSKBitmap(dib);

        Assert.NotNull(bmp);
        Assert.Equal(w, bmp.Width);
        Assert.Equal(h, bmp.Height);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
                Assert.Equal(expected[y, x], bmp.GetPixel(x, y));
        }
    }

    [Fact]
    public void DibToSKBitmap_24bpp_TopDown_ReadsExactPixelsWithoutOverrun()
    {
        const int w = 5;
        const int h = 3;
        SKColor Expected(int x, int y) => new(
            (byte)(x * 40 + 10),
            (byte)(y * 70 + 20),
            (byte)(x * 20 + y * 30 + 5),
            255);

        byte[] dib = BuildDib(w, h, bitCount: 24, topDown: true, Expected);
        using var bmp = PlatformService.DibToSKBitmap(dib);

        Assert.NotNull(bmp);
        Assert.Equal(w, bmp.Width);
        Assert.Equal(h, bmp.Height);
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
                Assert.Equal(Expected(x, y), bmp.GetPixel(x, y));
        }
    }

    [Fact]
    public void DibToSKBitmap_32bpp_ZeroAlphaBecomesOpaque_RealAlphaPreserved()
    {
        byte[] allZeroAlpha = BuildDib(2, 2, bitCount: 32, topDown: true, (x, y) => new((byte)(10 + x), (byte)(20 + y), 30, 0));
        using (var bmp = PlatformService.DibToSKBitmap(allZeroAlpha))
        {
            Assert.NotNull(bmp);
            Assert.Equal((byte)255, bmp.GetPixel(0, 0).Alpha);
            Assert.Equal((byte)10, bmp.GetPixel(0, 0).Red);
            Assert.Equal((byte)21, bmp.GetPixel(0, 1).Green);
        }

        byte[] withAlpha = BuildDib(2, 1, bitCount: 32, topDown: true, (x, _) => x == 0 ? new(100, 150, 200, 128) : new(10, 20, 30, 255));
        using (var bmp = PlatformService.DibToSKBitmap(withAlpha))
        {
            Assert.NotNull(bmp);
            Assert.Equal((byte)128, bmp.GetPixel(0, 0).Alpha);
            Assert.Equal((byte)255, bmp.GetPixel(1, 0).Alpha);
        }
    }

    [Fact]
    public void DibToSKBitmap_MinValueHeight_ReturnsNull()
    {
        byte[] dib = new byte[40];
        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), 40);
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), 1);
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), int.MinValue);
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), (short)24);
        Assert.Null(PlatformService.DibToSKBitmap(dib));
    }

    private static byte[] BuildDib(int width, int height, short bitCount, bool topDown, Func<int, int, SKColor> pixel)
    {
        int bpp = bitCount / 8;
        int stride = (width * bpp + 3) & ~3;
        byte[] dib = new byte[40 + stride * height];

        BitConverter.TryWriteBytes(dib.AsSpan(0, 4), 40);
        BitConverter.TryWriteBytes(dib.AsSpan(4, 4), width);
        BitConverter.TryWriteBytes(dib.AsSpan(8, 4), topDown ? -height : height);
        BitConverter.TryWriteBytes(dib.AsSpan(12, 2), (short)1);
        BitConverter.TryWriteBytes(dib.AsSpan(14, 2), bitCount);
        BitConverter.TryWriteBytes(dib.AsSpan(16, 4), 0); // BI_RGB

        for (int y = 0; y < height; y++)
        {
            int dstRow = topDown ? y : height - 1 - y;
            int rowOffset = 40 + dstRow * stride;
            for (int x = 0; x < width; x++)
            {
                var c = pixel(x, y);
                int o = rowOffset + x * bpp;
                dib[o] = c.Blue;
                dib[o + 1] = c.Green;
                dib[o + 2] = c.Red;
                if (bitCount == 32)
                    dib[o + 3] = c.Alpha;
            }
        }

        return dib;
    }

    // ------------------------------------------------------------------
    // CORE-02: PluginDownloadService (ZipSlip + stderr deadlock + kill)
    // ------------------------------------------------------------------

    [Fact]
    public void ResolveSafeExtractPath_AllowsNestedRelative_RejectsTraversalAndRooted()
    {
        string dest = Path.Combine(_tempDir, "extract_root");
        string safe = PluginDownloadService.ResolveSafeExtractPath(dest, "sub/dir/file.txt");
        Assert.Equal(Path.GetFullPath(Path.Combine(dest, "sub", "dir", "file.txt")), safe);

        string[] unsafePaths =
        [
            "../evil.txt",
            "a/../../evil.txt",
            "/etc/passwd",
            @"C:\evil.txt",
            @"\\server\share\a.txt",
            "ok\0bad.txt",
            "",
            "   "
        ];

        foreach (var bad in unsafePaths)
            Assert.Throws<InvalidDataException>(() => PluginDownloadService.ResolveSafeExtractPath(dest, bad));
    }

    [Fact]
    public async Task ExtractArchiveAsync_Zip_ExtractsValid_AndBlocksZipSlip()
    {
        string goodZip = Path.Combine(_tempDir, "good.zip");
        string goodDest = Path.Combine(_tempDir, "good_out");
        using (var zip = ZipFile.Open(goodZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("nested/hello.txt");
            using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
            sw.Write("hola");
        }

        await PluginDownloadService.ExtractArchiveAsync(goodZip, goodDest, CancellationToken.None);
        Assert.Equal("hola", File.ReadAllText(Path.Combine(goodDest, "nested", "hello.txt")));

        string evilZip = Path.Combine(_tempDir, "evil.zip");
        string evilDest = Path.Combine(_tempDir, "evil_out", "inner");
        string escaped = Path.Combine(_tempDir, "evil_out", "escape.txt");
        using (var zip = ZipFile.Open(evilZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("../escape.txt");
            using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
            sw.Write("pwned");
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.ExtractArchiveAsync(evilZip, evilDest, CancellationToken.None));
        Assert.False(File.Exists(escaped));
    }

    [Fact]
    public async Task ExtractWithSharpCompressAsync_Tar_ExtractsValid_AndBlocksZipSlip()
    {
        string goodTar = Path.Combine(_tempDir, "good.tar");
        string goodDest = Path.Combine(_tempDir, "tar_good_out");
        File.WriteAllBytes(goodTar, BuildSingleEntryTar("dir/ok.txt", "tar-content"u8.ToArray()));

        await PluginDownloadService.ExtractWithSharpCompressAsync(goodTar, goodDest, CancellationToken.None);
        Assert.Equal("tar-content", File.ReadAllText(Path.Combine(goodDest, "dir", "ok.txt")));

        string evilTar = Path.Combine(_tempDir, "evil.tar");
        string evilDest = Path.Combine(_tempDir, "tar_evil_out", "inner");
        string escaped = Path.Combine(_tempDir, "tar_evil_out", "escape.txt");
        File.WriteAllBytes(evilTar, BuildSingleEntryTar("../escape.txt", "pwned"u8.ToArray()));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.ExtractWithSharpCompressAsync(evilTar, evilDest, CancellationToken.None));
        Assert.False(File.Exists(escaped));
    }

    [Fact]
    public async Task ExtractArchiveAsync_TarGz_ExtractsValid_AndBlocksZipSlip()
    {
        string goodTarGz = Path.Combine(_tempDir, "good.tar.gz");
        string goodDest = Path.Combine(_tempDir, "targz_good_out");
        WriteGZipFile(goodTarGz, BuildSingleEntryTar("dir/ok.txt", "targz-content"u8.ToArray()));

        await PluginDownloadService.ExtractArchiveAsync(goodTarGz, goodDest, CancellationToken.None);
        Assert.Equal("targz-content", File.ReadAllText(Path.Combine(goodDest, "dir", "ok.txt")));

        string evilTarGz = Path.Combine(_tempDir, "evil.tar.gz");
        string evilDest = Path.Combine(_tempDir, "targz_evil_out", "inner");
        string escaped = Path.Combine(_tempDir, "targz_evil_out", "escape.txt");
        WriteGZipFile(evilTarGz, BuildSingleEntryTar("../escape.txt", "pwned"u8.ToArray()));

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.ExtractArchiveAsync(evilTarGz, evilDest, CancellationToken.None));
        Assert.False(File.Exists(escaped));
    }

    [Fact]
    public async Task HttpsOnlyRedirectHandler_BlocksHttpDowngrades_AndAllowsHttpsRedirects()
    {
        // 1) https → http debe bloquearse ANTES de enviar la petición HTTP.
        bool httpCalled = false;
        var downgradeHandler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.Scheme == Uri.UriSchemeHttp)
                httpCalled = true;
            if (req.RequestUri.Host == "start.example")
                return RedirectResponse(HttpStatusCode.Found, "http://plain.example/file");
            return OkResponse("should-not-happen");
        });
        using (var client = new HttpClient(new PluginDownloadService.HttpsOnlyRedirectHandler(downgradeHandler)))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.GetAsync("https://start.example/file"));
        }
        Assert.False(httpCalled);

        // 2) https → http → https también debe bloquearse antes del salto HTTP.
        bool intermediateHttpCalled = false;
        var chainHandler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.Scheme == Uri.UriSchemeHttp)
            {
                intermediateHttpCalled = true;
                return RedirectResponse(HttpStatusCode.Found, "https://final.example/file");
            }
            if (req.RequestUri.Host == "start.example")
                return RedirectResponse(HttpStatusCode.Found, "http://mid.example/file");
            return OkResponse("should-not-happen");
        });
        using (var client = new HttpClient(new PluginDownloadService.HttpsOnlyRedirectHandler(chainHandler)))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                client.GetAsync("https://start.example/file"));
        }
        Assert.False(intermediateHttpCalled);

        // 3) https → https debe seguir la redirección y devolver 200 OK.
        var httpsOnlyHandler = new StubHttpHandler(req =>
        {
            if (req.RequestUri!.Host == "start.example")
                return RedirectResponse(HttpStatusCode.MovedPermanently, "https://cdn.example/file");
            return OkResponse("ok-https");
        });
        using (var client = new HttpClient(new PluginDownloadService.HttpsOnlyRedirectHandler(httpsOnlyHandler)))
        {
            using var resp = await client.GetAsync("https://start.example/file");
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            Assert.Equal("ok-https", await resp.Content.ReadAsStringAsync());
        }
    }

    private static void WriteGZipFile(string path, byte[] raw)
    {
        using var fs = File.Create(path);
        using var gz = new GZipStream(fs, CompressionLevel.Fastest);
        gz.Write(raw, 0, raw.Length);
    }

    private static HttpResponseMessage RedirectResponse(HttpStatusCode code, string location)
    {
        var resp = new HttpResponseMessage(code);
        resp.Headers.Location = new Uri(location);
        return resp;
    }

    private static HttpResponseMessage OkResponse(string body) =>
        new(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "text/plain") };

    private sealed class StubHttpHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, HttpResponseMessage> _responder;
        public StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) => _responder = responder;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(_responder(request));
    }

    [Fact]
    public async Task CopyWithLimitAsync_AndExtract_AppliesSizeCaps()
    {
        // SEC-05: CopyWithLimitAsync aborta al superar el techo y copia todo si cabe.
        using var src = new MemoryStream(new byte[10]);
        using var dst = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.CopyWithLimitAsync(src, dst, 5, "test", CancellationToken.None));

        using var src2 = new MemoryStream(new byte[5]);
        using var dst2 = new MemoryStream();
        await PluginDownloadService.CopyWithLimitAsync(src2, dst2, 5, "test", CancellationToken.None);
        Assert.Equal(5L, dst2.Length);

        // SEC-05: extracción ZIP con techo por entrada.
        string bigZip = Path.Combine(_tempDir, "big_entry.zip");
        string bigDest = Path.Combine(_tempDir, "big_out");
        using (var zip = ZipFile.Open(bigZip, ZipArchiveMode.Create))
        {
            var entry = zip.CreateEntry("big.bin");
            using var es = entry.Open();
            es.Write(new byte[200]);
        }

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.ExtractArchiveAsync(bigZip, bigDest, CancellationToken.None, maxEntryBytes: 100));

        // Con techo suficiente, el mismo archivo extrae con normalidad.
        await PluginDownloadService.ExtractArchiveAsync(bigZip, bigDest, CancellationToken.None, maxEntryBytes: 1000);
        Assert.Equal(200L, new FileInfo(Path.Combine(bigDest, "big.bin")).Length);
    }

    private static byte[] BuildSingleEntryTar(string name, byte[] content)
    {
        byte[] header = new byte[512];
        byte[] nameBytes = Encoding.ASCII.GetBytes(name);
        Array.Copy(nameBytes, 0, header, 0, nameBytes.Length);

        WriteOctal(header, 100, 8, 0644);
        WriteOctal(header, 108, 8, 0);
        WriteOctal(header, 116, 8, 0);
        WriteOctal(header, 124, 12, content.Length);
        WriteOctal(header, 136, 12, 0);
        for (int i = 148; i < 156; i++) header[i] = (byte)' ';
        header[156] = (byte)'0'; // regular file
        Encoding.ASCII.GetBytes("ustar").CopyTo(header, 257);
        header[263] = (byte)'0';
        header[264] = (byte)'0';

        int checksum = 0;
        foreach (byte b in header) checksum += b;
        WriteOctal(header, 148, 7, checksum);
        header[155] = (byte)' ';

        int paddedContentLen = ((content.Length + 511) / 512) * 512;
        byte[] tar = new byte[512 + paddedContentLen + 1024];
        Array.Copy(header, 0, tar, 0, 512);
        Array.Copy(content, 0, tar, 512, content.Length);
        return tar;
    }

    private static void WriteOctal(byte[] buf, int offset, int length, long value)
    {
        string oct = Convert.ToString(value, 8).PadLeft(length - 1, '0');
        byte[] bytes = Encoding.ASCII.GetBytes(oct);
        Array.Copy(bytes, 0, buf, offset, Math.Min(bytes.Length, length - 1));
        buf[offset + length - 1] = 0;
    }

    [Fact]
    public async Task RunProcessAsync_LargeStdErr_DoesNotDeadlock()
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add("[Console]::Error.Write('E' * 24576)");
        }
        else
        {
            psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("head -c 24576 /dev/zero | tr '\\0' 'E' >&2");
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var (exitCode, _, stdErr) = await PluginDownloadService.RunProcessAsync(psi, cts.Token);
        Assert.Equal(0, exitCode);
        Assert.True(stdErr.Length >= 24576);
    }

    [Fact]
    public async Task RunProcessAsync_Cancellation_ThrowsOperationCanceled()
    {
        ProcessStartInfo psi;
        if (OperatingSystem.IsWindows())
        {
            psi = new ProcessStartInfo("powershell.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-NoProfile");
            psi.ArgumentList.Add("-Command");
            psi.ArgumentList.Add("Start-Sleep -Seconds 30");
        }
        else
        {
            psi = new ProcessStartInfo("/bin/sh")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("sleep 30");
        }

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            PluginDownloadService.RunProcessAsync(psi, cts.Token));
    }

    // ------------------------------------------------------------------
    // AI-01: OnnxSessionPool lifetime & OnnxOcrService dispose safety
    // ------------------------------------------------------------------

    private sealed class TrackingSession(string name) : IDisposable
    {
        public string Name { get; } = name;
        public int DisposeCount;
        public bool IsDisposed => Volatile.Read(ref DisposeCount) > 0;
        public void Dispose() => Interlocked.Increment(ref DisposeCount);
    }

    [Fact]
    public void OnnxSessionPool_Refresh_DefersDisposeUntilActiveLeaseEnds()
    {
        using var pool = new OnnxSessionPool<TrackingSession>();
        int createdCount = 0;

        var (det1, rec1, _) = pool.Acquire(
            "detA", "recA",
            p => new TrackingSession($"{p}#{Interlocked.Increment(ref createdCount)}"),
            p => (new TrackingSession($"{p}#{Interlocked.Increment(ref createdCount)}"), Array.Empty<string>()));

        var det1Session = det1.Value;
        var rec1Session = rec1.Value;

        using var refreshDone = new ManualResetEventSlim(false);
        var refreshTask = Task.Run(() =>
        {
            pool.Refresh();
            refreshDone.Set();
        });

        Assert.True(refreshDone.Wait(TimeSpan.FromSeconds(5)));
        Assert.False(det1Session.IsDisposed);
        Assert.False(rec1Session.IsDisposed);

        // Next Acquire creates fresh sessions while old leases remain valid.
        var (det2, rec2, _) = pool.Acquire(
            "detA", "recA",
            p => new TrackingSession($"{p}#{Interlocked.Increment(ref createdCount)}"),
            p => (new TrackingSession($"{p}#{Interlocked.Increment(ref createdCount)}"), Array.Empty<string>()));
        using (det2)
        using (rec2)
        {
            Assert.NotSame(det1Session, det2.Value);
            Assert.NotSame(rec1Session, rec2.Value);
            Assert.False(det1Session.IsDisposed);
            Assert.False(rec1Session.IsDisposed);
        }

        det1.Dispose();
        rec1.Dispose();

        Assert.Equal(1, det1Session.DisposeCount);
        Assert.Equal(1, rec1Session.DisposeCount);
    }

    [Fact]
    public void OnnxSessionPool_Dispose_DefersDisposeUntilLeaseEnds_AndBlocksSubsequentAcquire()
    {
        var pool = new OnnxSessionPool<TrackingSession>();
        int factoryCalls = 0;

        var (det, rec, _) = pool.Acquire(
            "detA", "recA",
            p => { Interlocked.Increment(ref factoryCalls); return new TrackingSession(p); },
            p => { Interlocked.Increment(ref factoryCalls); return (new TrackingSession(p), Array.Empty<string>()); });

        var detSession = det.Value;
        var recSession = rec.Value;

        pool.Dispose();
        Assert.True(pool.IsDisposed);
        Assert.False(detSession.IsDisposed);
        Assert.False(recSession.IsDisposed);

        int callsBefore = Volatile.Read(ref factoryCalls);
        Assert.Throws<ObjectDisposedException>(() => pool.Acquire(
            "detB", "recB",
            p => { Interlocked.Increment(ref factoryCalls); return new TrackingSession(p); },
            p => { Interlocked.Increment(ref factoryCalls); return (new TrackingSession(p), Array.Empty<string>()); }));
        Assert.Equal(callsBefore, Volatile.Read(ref factoryCalls));

        det.Dispose();
        rec.Dispose();
        Assert.Equal(1, detSession.DisposeCount);
        Assert.Equal(1, recSession.DisposeCount);
    }

    [Fact]
    public void OnnxSessionPool_ReplacingDetPath_DefersOldDetDisposeUntilLeaseEnds()
    {
        using var pool = new OnnxSessionPool<TrackingSession>();

        var (detOld, rec1, _) = pool.Acquire(
            "det1", "recA",
            p => new TrackingSession(p),
            p => (new TrackingSession(p), Array.Empty<string>()));

        var oldSession = detOld.Value;
        var (detNew, rec2, _) = pool.Acquire(
            "det2", "recA",
            p => new TrackingSession(p),
            p => (new TrackingSession(p), Array.Empty<string>()));

        Assert.NotSame(oldSession, detNew.Value);
        Assert.False(oldSession.IsDisposed);

        detOld.Dispose();
        rec1.Dispose();
        Assert.Equal(1, oldSession.DisposeCount);

        detNew.Dispose();
        rec2.Dispose();
    }

    // CONC-06: creación fuera del lock; una sola sesión publicada por ruta,
    // las huérfanas liberadas (sin fuga de sesiones nativas).
    [Fact]
    public void OnnxSessionPool_ConcurrentAcquire_PublishesOneSessionPerPath_AndDisposesOrphans()
    {
        using var pool = new OnnxSessionPool<TrackingSession>();
        const int Threads = 8;
        var createdDet = new System.Collections.Concurrent.ConcurrentBag<TrackingSession>();
        var createdRec = new System.Collections.Concurrent.ConcurrentBag<TrackingSession>();
        var leases = new System.Collections.Concurrent.ConcurrentBag<(SessionLease<TrackingSession> Det, SessionLease<TrackingSession> Rec)>();
        var barrier = new Barrier(Threads);

        var tasks = Enumerable.Range(0, Threads).Select(_ => Task.Run(() =>
        {
            barrier.SignalAndWait();
            var (det, rec, _) = pool.Acquire(
                "detA", "recA",
                p => { var s = new TrackingSession(p); createdDet.Add(s); return s; },
                p => { var s = new TrackingSession(p); createdRec.Add(s); return (s, Array.Empty<string>()); });
            leases.Add((det, rec));
        })).ToArray();

        Task.WaitAll(tasks, TimeSpan.FromSeconds(10));
        Assert.Equal(Threads, leases.Count);

        // Todas las leases comparten la misma sesión publicada por ruta.
        var first = leases.First();
        Assert.All(leases, l => Assert.Same(first.Det.Value, l.Det.Value));
        Assert.All(leases, l => Assert.Same(first.Rec.Value, l.Rec.Value));

        // Exactamente una det y un rec quedan vivos (publicados); el resto, huérfanos, liberados.
        Assert.Equal(1, createdDet.Count(s => !s.IsDisposed));
        Assert.Equal(1, createdRec.Count(s => !s.IsDisposed));

        foreach (var (det, rec) in leases)
        {
            det.Dispose();
            rec.Dispose();
        }
    }

    // CONC-07: evicción de recognizers idle; los con lease activo se conservan.
    [Fact]
    public void OnnxSessionPool_EvictsIdleRecognizers_KeepsLeasedOnes()
    {
        using var pool = new OnnxSessionPool<TrackingSession>();

        var (det1, rec1, _) = pool.Acquire("detA", "rec1",
            p => new TrackingSession(p), p => (new TrackingSession(p), Array.Empty<string>()));
        var rec1Session = rec1.Value;

        var (det2, rec2, _) = pool.Acquire("detA", "rec2",
            p => new TrackingSession(p), p => (new TrackingSession(p), Array.Empty<string>()));
        var rec2Session = rec2.Value;
        det2.Dispose();
        rec2.Dispose(); // rec2 queda idle (solo pin del pool)

        var (det3, rec3, _) = pool.Acquire("detA", "rec3",
            p => new TrackingSession(p), p => (new TrackingSession(p), Array.Empty<string>()));
        var rec3Session = rec3.Value;
        det3.Dispose();
        rec3.Dispose(); // al publicar rec3 el diccionario llega a 3 → evicta rec2 (idle)

        Assert.True(rec2Session.IsDisposed);          // evictado
        Assert.False(rec1Session.IsDisposed);         // lease activo: intocable
        Assert.False(rec3Session.IsDisposed);         // el recién usado

        det1.Dispose();
        rec1.Dispose();
        // El pin del pool mantiene rec1 cacheada (no disposed) hasta Refresh/Dispose.
        Assert.Equal(0, rec1Session.DisposeCount);
    }

    // CONC-08: TryRunWithTimeout expira sin bloquear y libera el resultado tardío.
    [Fact]
    public void OnnxSessionPool_TryRunWithTimeout_ExpiresAndDisposesLateResult()
    {
        Assert.True(OnnxOcrService.TryRunWithTimeout(() => 42, TimeSpan.FromSeconds(5), out var ok));
        Assert.Equal(42, ok);

        var slow = new TrackingSession("slow");
        Assert.False(OnnxOcrService.TryRunWithTimeout(
            () => { Thread.Sleep(600); return slow; }, TimeSpan.FromMilliseconds(100), out _));

        // Best effort: al terminar el Run tardío, el resultado se disposea.
        for (int i = 0; i < 50 && !slow.IsDisposed; i++)
            Thread.Sleep(50);
        Assert.True(slow.IsDisposed);
    }

    [Fact]
    public async Task OnnxOcrService_RecognizeAsync_AfterDispose_ReturnsFailureWithoutThrowing()
    {
        var svc = new OnnxOcrService(() => new OcrModelInventory(
            _tempDir,
            Path.Combine(_tempDir, "det.onnx"),
            [new DiscoveredOcrRecModel("es", "Spanish", Path.Combine(_tempDir, "rec.onnx"), null)],
            2));

        svc.Dispose();

        using var bmp = new SKBitmap(32, 32);
        var result = await svc.RecognizeAsync(bmp, "es");
        Assert.False(result.Success);
    }

    // ═══════════════════════════════════════════════════════════════
    // BUG-05: SHA-256 verification and pinned commit URLs in catalogs
    // ═══════════════════════════════════════════════════════════════

    [Fact]
    public async Task VerifyDownloadedFileAsync_AcceptsMatchingHash_AndRejectsMismatch()
    {
        string path = Path.Combine(_tempDir, "payload.bin");
        byte[] data = "LupasReader integrity check"u8.ToArray();
        await File.WriteAllBytesAsync(path, data);

        string expected = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data)).ToLowerInvariant();
        await PluginDownloadService.VerifyDownloadedFileAsync(path, expected.ToUpperInvariant(), "payload.bin", CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDataException>(() =>
            PluginDownloadService.VerifyDownloadedFileAsync(path, new string('0', 64), "payload.bin", CancellationToken.None));
    }

    [Fact]
    public void ModelAndVoiceCatalogs_UsePinnedCommitUrlsAndValidSha256()
    {
        static void AssertValidSha256(string? sha, string label)
        {
            Assert.False(string.IsNullOrWhiteSpace(sha), $"Missing SHA-256 for {label}");
            Assert.Equal(64, sha!.Length);
            Assert.All(sha, c => Assert.True(Uri.IsHexDigit(c), $"Non-hex char '{c}' in SHA-256 for {label}"));
        }

        foreach (var model in OcrModelCatalog.Models)
        {
            foreach (var file in model.Files)
            {
                Assert.DoesNotContain("/resolve/main/", file.Url, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("/PaddleOCR/main/", file.Url, StringComparison.OrdinalIgnoreCase);
                AssertValidSha256(file.Sha256, $"OCR {model.Id}/{file.LocalFileName}");
            }
        }

        foreach (var voice in LupasReader.Services.Epub.PiperVoiceCatalog.Voices)
        {
            AssertValidSha256(voice.OnnxSha256, $"Piper {voice.Id}.onnx");
            AssertValidSha256(voice.JsonSha256, $"Piper {voice.Id}.onnx.json");
            AssertValidSha256(voice.ModelCardSha256, $"Piper {voice.Id}/MODEL_CARD");
        }

        foreach (var tr in LupasReader.Services.Translation.TranslationModelCatalog.Models)
        {
            Assert.NotEqual("main", tr.CommitSha);
            Assert.Equal(40, tr.CommitSha.Length);
            foreach (var file in tr.Files)
            {
                string url = LupasReader.Services.Translation.TranslationModelCatalog.GetRemoteUrl(tr, file);
                Assert.DoesNotContain("/resolve/main/", url, StringComparison.OrdinalIgnoreCase);
                string? sha = LupasReader.Services.Translation.TranslationModelCatalog.GetFileSha256(tr, file);
                AssertValidSha256(sha, $"Translation {tr.Id}/{file.RemotePath}");
            }
        }
    }
}
