using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Translation;
using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace LupasReader.Services;

/// <summary>
/// Downloads optional external plugins (FFmpeg, StarDict dictionaries, Piper TTS voices, and ONNX OCR models).
/// </summary>
public static class PluginDownloadService
{
    public static readonly string[] AllDictionaryIds =
    [
        "eng-spa",
        "spa-eng",
        "wikdict-en-es",
        "wikdict-es-en",
        "wikt-es",
        "wikt-en"
    ];

    private const string EspeakUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/espeak-ng-data.tar.bz2";
    private const string EspeakSha256 =
        "4135ccf82e1f40613491c0874d4945ae9e9c7840933d8e25a6f9e003d9ebf533";

    private const string PiperBaseUrl =
        "https://huggingface.co/rhasspy/piper-voices/resolve/6992629d6fdfcf57cbf19cae34e747a532a390f6";

    // SEC-05: techos anti-DoS. 4 GB cubre los archivos legítimos más grandes (modelos
    // Whisper/NLLB fp32); por entrada extraída, 2 GB.
    internal const long MaxDownloadBytes = 4L * 1024 * 1024 * 1024;
    internal const long MaxExtractEntryBytes = 2L * 1024 * 1024 * 1024;

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    private static HttpClient CreateSharedHttpClient()
    {
        var socketsHandler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            PooledConnectionLifetime = TimeSpan.FromMinutes(10)
        };
        var handler = new HttpsOnlyRedirectHandler(socketsHandler);
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LupasReader/1.0");
        return http;
    }

    /// <summary>
    /// SEC-05: sigue redirecciones manualmente validando que cada salto sea HTTPS
    /// ANTES de enviar la petición (evita tráfico en claro y cadenas https→http→https).
    /// </summary>
    internal sealed class HttpsOnlyRedirectHandler : DelegatingHandler
    {
        internal const int MaxRedirects = 10;

        public HttpsOnlyRedirectHandler(HttpMessageHandler innerHandler)
            : base(innerHandler)
        {
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            RequireHttps(request.RequestUri?.AbsoluteUri ?? "");
            var currentRequest = request;
            int redirects = 0;

            while (true)
            {
                var response = await base.SendAsync(currentRequest, cancellationToken).ConfigureAwait(false);
                if (!IsRedirectStatusCode(response.StatusCode) || response.Headers.Location is not { } location)
                    return response;

                var currentUri = currentRequest.RequestUri ?? throw new InvalidOperationException("La petición no tiene URI.");
                var nextUri = location.IsAbsoluteUri ? location : new Uri(currentUri, location);

                try
                {
                    RequireHttps(nextUri.AbsoluteUri);
                    redirects++;
                    if (redirects > MaxRedirects)
                        throw new HttpRequestException($"Se superó el límite de {MaxRedirects} redirecciones.");
                }
                catch
                {
                    response.Dispose();
                    if (!ReferenceEquals(currentRequest, request))
                        currentRequest.Dispose();
                    throw;
                }

                var method = response.StatusCode == HttpStatusCode.SeeOther ||
                             ((response.StatusCode == HttpStatusCode.MovedPermanently || response.StatusCode == HttpStatusCode.Found) &&
                              currentRequest.Method == HttpMethod.Post)
                    ? HttpMethod.Get
                    : currentRequest.Method;

                bool sameHost = string.Equals(currentUri.Host, nextUri.Host, StringComparison.OrdinalIgnoreCase) &&
                                currentUri.Port == nextUri.Port;

                var nextRequest = new HttpRequestMessage(method, nextUri)
                {
                    Version = request.Version,
                    VersionPolicy = request.VersionPolicy
                };

                foreach (var header in request.Headers)
                {
                    if (!sameHost && string.Equals(header.Key, "Authorization", StringComparison.OrdinalIgnoreCase))
                        continue;
                    nextRequest.Headers.TryAddWithoutValidation(header.Key, header.Value);
                }

                if (method != HttpMethod.Get && method != HttpMethod.Head && ReferenceEquals(currentRequest, request))
                    nextRequest.Content = request.Content;

                response.Dispose();
                if (!ReferenceEquals(currentRequest, request))
                    currentRequest.Dispose();

                currentRequest = nextRequest;
            }
        }

        private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
            statusCode is HttpStatusCode.MovedPermanently
                or HttpStatusCode.Found
                or HttpStatusCode.SeeOther
                or HttpStatusCode.TemporaryRedirect
                or HttpStatusCode.PermanentRedirect;
    }

    internal static bool IsSafePathSegment(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return false;
        if (value is "." or ".." || value.Contains("..", StringComparison.Ordinal)) return false;
        if (value.Contains('/') || value.Contains('\\') || value.Contains(':')) return false;
        return value.IndexOfAny(Path.GetInvalidFileNameChars()) < 0;
    }

    /// <summary>
    /// SEC-03: exige HTTPS para toda descarga (evita contenido en claro/MITM).
    /// Nota: los releases dinámicos de diccionarios (freedict/wikdict) no tienen SHA
    /// pineado; HTTPS + tope de tamaño es la mitigación disponible.
    /// </summary>
    internal static string RequireHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            !string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Se requiere HTTPS para la descarga: {url}");
        return url;
    }

    /// <summary>
    /// SEC-05: RequireHttps solo valida la URL inicial; el handler sigue redirecciones
    /// 301/302 incluso de https:// a http://. Tras cada petición se verifica el URI
    /// final (post-redirecciones) para evitar el downgrade a texto plano.
    /// </summary>
    private static void RequireHttpsAfterRedirects(HttpResponseMessage resp, string originalUrl)
    {
        Uri? finalUri = resp.RequestMessage?.RequestUri;
        RequireHttps(finalUri?.AbsoluteUri ?? originalUrl);
    }

    internal static void FlattenSingleNestedDictionaryFolder(string dest)
    {
        if (Directory.EnumerateFiles(dest, "*.ifo", SearchOption.TopDirectoryOnly).Any())
            return;

        var sub = Directory.EnumerateDirectories(dest)
            .FirstOrDefault(d => Directory.EnumerateFiles(d, "*.ifo", SearchOption.TopDirectoryOnly).Any());
        if (sub is null)
            return;

        // SEC-09: mover primero a un directorio temporal único para evitar pérdida de datos
        // si 'sub' contiene un subdirectorio con su mismo nombre (p. ej. dest/dict/dict/).
        string tempSub = Path.Combine(dest, $".flatten_{Guid.NewGuid():N}");
        Directory.Move(sub, tempSub);
        try
        {
            MoveDirectoryContents(tempSub, dest);
        }
        finally
        {
            try { if (Directory.Exists(tempSub)) Directory.Delete(tempSub, recursive: true); } catch { }
        }
    }

    private static void MoveDirectoryContents(string sourceDir, string targetDir)
    {
        if (string.Equals(Path.GetFullPath(sourceDir), Path.GetFullPath(targetDir),
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return;

        Directory.CreateDirectory(targetDir);

        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            string dstFile = Path.Combine(targetDir, Path.GetFileName(file));
            File.Move(file, dstFile, overwrite: true);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            string dstDir = Path.Combine(targetDir, Path.GetFileName(dir));
            if (Directory.Exists(dstDir))
            {
                MoveDirectoryContents(dir, dstDir);
                try { Directory.Delete(dir, recursive: true); } catch { }
            }
            else
            {
                Directory.Move(dir, dstDir);
            }
        }
    }

    public static async Task<string?> DownloadFfmpegAsync(IProgress<string>? status, CancellationToken ct, string? downloadingLabel = null)
    {
        string label = string.IsNullOrWhiteSpace(downloadingLabel) ? "Downloading FFmpeg..." : downloadingLabel.Trim();
        status?.Report(label);
        var progress = new Progress<double>(pct => status?.Report($"{label} {pct:0}%"));
        return await FfmpegHelper.DownloadWindowsFfmpegAsync(progress, ct).ConfigureAwait(false);
    }

    public static async Task<int> DownloadDictionariesAsync(
        IEnumerable<string> dictIds,
        string targetRoot,
        IProgress<string>? status,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetRoot);
        var http = SharedHttpClient;

        int installed = 0;
        var ids = dictIds.ToList();
        for (int i = 0; i < ids.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string id = ids[i];
            if (!IsSafePathSegment(id))
                throw new ArgumentException($"Invalid dictionary id: {id}", nameof(dictIds));
            string dest = Path.Combine(targetRoot, id);
            if (Directory.Exists(dest) && Directory.EnumerateFiles(dest, "*.ifo", SearchOption.AllDirectories).Any())
            {
                installed++;
                continue;
            }

            status?.Report($"[{i + 1}/{ids.Count}] {id}...");
            string url = await ResolveDictionaryUrlAsync(http, id, ct).ConfigureAwait(false);
            Directory.CreateDirectory(dest);

            string ext = url.Contains(".tar.zst", StringComparison.OrdinalIgnoreCase) ? ".tar.zst"
                : url.Contains(".tar.xz", StringComparison.OrdinalIgnoreCase) ? ".tar.xz"
                : url.Contains(".tar.bz2", StringComparison.OrdinalIgnoreCase) ? ".tar.bz2"
                : url.Contains(".tar.gz", StringComparison.OrdinalIgnoreCase) ? ".tar.gz"
                : ".zip";

            string stageDir = Path.Combine(targetRoot, $".{id}.stage_{Guid.NewGuid():N}");
            string arcPath = Path.Combine(stageDir, "dict_tmp" + ext);
            try
            {
                Directory.CreateDirectory(stageDir);
                await DownloadFileAsync(http, url, arcPath, ct).ConfigureAwait(false);
                await ExtractArchiveAsync(arcPath, stageDir, ct).ConfigureAwait(false);
                try { if (File.Exists(arcPath)) File.Delete(arcPath); } catch { }

                // Flatten single nested folder if .ifo is one level down (preserving subfolders like res/)
                FlattenSingleNestedDictionaryFolder(stageDir);

                if (Directory.Exists(dest))
                    Directory.Delete(dest, recursive: true);
                Directory.Move(stageDir, dest);
            }
            finally
            {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
            }

            if (Directory.EnumerateFiles(dest, "*.ifo", SearchOption.AllDirectories).Any())
                installed++;
        }

        return installed;
    }

    private static async Task<string> ResolveDictionaryUrlAsync(HttpClient http, string id, CancellationToken ct)
    {
        switch (id)
        {
            case "wikdict-en-es":
                return "https://download.wikdict.com/dictionaries/stardict/wikdict-en-es.zip";
            case "wikdict-es-en":
                return "https://download.wikdict.com/dictionaries/stardict/wikdict-es-en.zip";
            case "eng-spa":
            case "spa-eng":
            {
                using var jsonResp = await http.GetAsync("https://freedict.org/freedict-database.json", ct).ConfigureAwait(false);
                RequireHttpsAfterRedirects(jsonResp, "https://freedict.org/freedict-database.json"); // SEC-05
                jsonResp.EnsureSuccessStatusCode();
                string json = await jsonResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                foreach (var entry in doc.RootElement.EnumerateArray())
                {
                    if (!entry.TryGetProperty("name", out var nameProp) ||
                        !string.Equals(nameProp.GetString(), id, StringComparison.OrdinalIgnoreCase))
                        continue;

                    if (entry.TryGetProperty("releases", out var releases))
                    {
                        foreach (var rel in releases.EnumerateArray())
                        {
                            if (rel.TryGetProperty("platform", out var plat) &&
                                string.Equals(plat.GetString(), "stardict", StringComparison.OrdinalIgnoreCase) &&
                                rel.TryGetProperty("URL", out var urlProp))
                            {
                                string? u = urlProp.GetString();
                                if (!string.IsNullOrWhiteSpace(u))
                                    return RequireHttps(u);
                            }
                        }
                    }
                }
                throw new InvalidOperationException($"FreeDict release not found for {id}.");
            }
            case "wikt-es":
            case "wikt-en":
            {
                string lang = id == "wikt-es" ? "es" : "en";
                using var jsonResp = await http.GetAsync(
                    "https://api.github.com/repos/xxyzz/wiktionary_stardict/releases/latest", ct).ConfigureAwait(false);
                RequireHttpsAfterRedirects(jsonResp, "https://api.github.com/repos/xxyzz/wiktionary_stardict/releases/latest"); // SEC-05
                jsonResp.EnsureSuccessStatusCode();
                string json = await jsonResp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                string? tag = doc.RootElement.TryGetProperty("tag_name", out var tProp) ? tProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(tag))
                    throw new InvalidOperationException("Could not resolve xxyzz/wiktionary_stardict release tag.");
                // SEC-05: el tag se interpola en la URL; validar segmento seguro y escapar.
                if (!IsSafePathSegment(tag))
                    throw new InvalidOperationException($"Tag de release no válido: {tag}");
                return $"https://huggingface.co/buckets/xxyzz/wiktionary_stardict/resolve/{Uri.EscapeDataString(tag)}/{lang}/{lang}-{lang}.tar.zst?download=true";
            }
            default:
                throw new ArgumentException($"Unknown dictionary id: {id}", nameof(id));
        }
    }

    public static async Task DownloadPiperVoiceAsync(
        string voiceId,
        string targetRoot,
        bool ensureEspeak,
        IProgress<string>? status,
        CancellationToken ct)
    {
        if (!IsSafePathSegment(voiceId))
            throw new ArgumentException($"Invalid Piper voice ID: {voiceId}", nameof(voiceId));

        // SEC-04: solo voces del catálogo (con SHA-256 verificado); se valida
        // antes de cualquier descarga (incluido espeak-ng-data).
        var descriptor = PiperVoiceCatalog.FindById(voiceId)
            ?? throw new ArgumentException($"Voz Piper fuera del catálogo (sin SHA-256): {voiceId}", nameof(voiceId));

        Directory.CreateDirectory(targetRoot);
        var http = SharedHttpClient;

        if (ensureEspeak && PiperVoiceDiscovery.FindEspeakDataDir() is null)
        {
            status?.Report("espeak-ng-data...");
            string stageDir = Path.Combine(targetRoot, $".espeak.stage_{Guid.NewGuid():N}");
            string arcPath = Path.Combine(stageDir, "espeak-ng-data.tar.bz2");
            try
            {
                Directory.CreateDirectory(stageDir);
                await DownloadFileAsync(http, EspeakUrl, arcPath, ct, EspeakSha256).ConfigureAwait(false);
                await ExtractArchiveAsync(arcPath, stageDir, ct).ConfigureAwait(false);
                try { if (File.Exists(arcPath)) File.Delete(arcPath); } catch { }
                MoveDirectoryContents(stageDir, targetRoot);
            }
            finally
            {
                try { if (Directory.Exists(stageDir)) Directory.Delete(stageDir, recursive: true); } catch { }
            }
        }

        // Format: <locale>-<voiceName>-<quality>, e.g. es_ES-davefx-medium
        var parts = voiceId.Split('-', 3);
        if (parts.Length < 3)
            throw new ArgumentException($"Invalid Piper voice ID: {voiceId}", nameof(voiceId));

        string locale = parts[0];
        string voiceName = parts[1];
        string quality = parts[2];
        int us = locale.IndexOf('_');
        string fam = us > 0 ? locale[..us] : locale;
        if (!IsSafePathSegment(locale) || !IsSafePathSegment(voiceName) || !IsSafePathSegment(quality) || !IsSafePathSegment(fam))
            throw new ArgumentException($"Invalid Piper voice ID: {voiceId}", nameof(voiceId));

        string baseUrl = $"{PiperBaseUrl}/{fam}/{locale}/{voiceName}/{quality}/{voiceId}";
        string dest = Path.Combine(targetRoot, fam, voiceId);
        Directory.CreateDirectory(dest);

        string onnxDest = Path.Combine(dest, $"{voiceId}.onnx");
        string jsonDest = Path.Combine(dest, $"{voiceId}.onnx.json");

        status?.Report($"{voiceId}...");
        await DownloadFileAsync(http, baseUrl + ".onnx", onnxDest, ct, descriptor.OnnxSha256).ConfigureAwait(false);
        await DownloadFileAsync(http, baseUrl + ".onnx.json", jsonDest, ct, descriptor.JsonSha256).ConfigureAwait(false);

        try
        {
            string cardUrl = $"{PiperBaseUrl}/{fam}/{locale}/{voiceName}/{quality}/MODEL_CARD";
            await DownloadFileAsync(http, cardUrl, Path.Combine(dest, "MODEL_CARD"), ct, descriptor.ModelCardSha256).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Optional MODEL_CARD
        }
    }

    public static async Task<int> DownloadPiperVoicesAsync(
        IEnumerable<string> voiceIds,
        string targetRoot,
        IProgress<string>? status,
        CancellationToken ct)
    {
        var ids = voiceIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        int completed = 0;
        for (int i = 0; i < ids.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string voiceId = ids[i];
            int index = i;
            var itemStatus = new Progress<string>(msg =>
                status?.Report($"[{index + 1}/{ids.Count}] {msg}"));
            await DownloadPiperVoiceAsync(voiceId, targetRoot, ensureEspeak: i == 0, itemStatus, ct)
                .ConfigureAwait(false);
            completed++;
        }

        return completed;
    }

    public static Task DownloadOcrModelsAsync(
        string targetRoot,
        IProgress<string>? status,
        CancellationToken ct)
    {
        var defaultIds = OcrModelCatalog.Models.Where(m => m.IsDefault).Select(m => m.Id);
        return DownloadOcrModelsAsync(defaultIds, targetRoot, status, ct);
    }

    public static async Task<int> DownloadOcrModelsAsync(
        IEnumerable<string> modelIds,
        string targetRoot,
        IProgress<string>? status,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetRoot);
        var http = SharedHttpClient;

        var descriptors = modelIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(OcrModelCatalog.FindById)
            .Where(d => d is not null)
            .Cast<OcrModelDescriptor>()
            .ToList();

        int completed = 0;
        for (int i = 0; i < descriptors.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var model = descriptors[i];

            foreach (var file in model.Files)
            {
                ct.ThrowIfCancellationRequested();
                string dest = Path.Combine(targetRoot, file.LocalFileName);
                if (File.Exists(dest) && new FileInfo(dest).Length > 0)
                    continue;

                string prefix = $"[{i + 1}/{descriptors.Count}] {model.Id}: {file.LocalFileName}";
                status?.Report(prefix + "...");
                await DownloadFileWithProgressAsync(http, file.Url, dest, pct =>
                {
                    status?.Report(pct.HasValue ? $"{prefix} ({pct.Value:0}%)" : $"{prefix}...");
                }, ct, file.Sha256).ConfigureAwait(false);
            }

            completed++;
        }

        return completed;
    }

    public static async Task<int> DownloadTranslationModelsAsync(
        IEnumerable<string> modelIds,
        string targetRoot,
        IProgress<string>? status,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetRoot);
        var http = SharedHttpClient;

        var descriptors = modelIds
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(TranslationModelCatalog.FindById)
            .Where(d => d is not null)
            .Cast<TranslationModelDescriptor>()
            .ToList();

        int completed = 0;
        for (int i = 0; i < descriptors.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var model = descriptors[i];
            string modelDir = Path.Combine(targetRoot, model.FolderName);
            Directory.CreateDirectory(modelDir);

            foreach (var file in model.Files)
            {
                ct.ThrowIfCancellationRequested();
                string dest = Path.Combine(modelDir, file.LocalFileName);
                if (File.Exists(dest) && new FileInfo(dest).Length > 0)
                    continue;

                string url = TranslationModelCatalog.GetRemoteUrl(model, file);
                string? sha256 = TranslationModelCatalog.GetFileSha256(model, file);
                string prefix = $"[{i + 1}/{descriptors.Count}] {model.Id}: {file.LocalFileName}";
                status?.Report(prefix + "...");

                try
                {
                    await DownloadFileWithProgressAsync(http, url, dest, pct =>
                    {
                        status?.Report(pct.HasValue ? $"{prefix} ({pct.Value:0}%)" : $"{prefix}...");
                    }, ct, sha256).ConfigureAwait(false);
                }
                catch (Exception ex) when (file.Optional && ex is not OperationCanceledException)
                {
                    // Optional metadata files (e.g. generation_config.json) may not exist on all repos.
                }
            }

            completed++;
        }

        return completed;
    }

    internal static async Task<string> ComputeFileSha256Async(string filePath, CancellationToken ct)
    {
        await using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        byte[] hash = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    internal static void VerifySha256OrThrow(string actualSha256, string expectedSha256, string label)
    {
        if (!string.Equals(actualSha256, expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException($"SHA-256 mismatch for {label}: expected {expectedSha256}, got {actualSha256}.");
    }

    internal static async Task VerifyDownloadedFileAsync(string tmpPath, string? expectedSha256, string label, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(expectedSha256))
            return;
        string actual = await ComputeFileSha256Async(tmpPath, ct).ConfigureAwait(false);
        VerifySha256OrThrow(actual, expectedSha256, label);
    }

    /// <summary>SEC-05: copia <c>src</c>→<c>dst</c> abortando si se supera <paramref name="maxBytes"/>.</summary>
    internal static async Task<long> CopyWithLimitAsync(Stream src, Stream dst, long maxBytes, string label, CancellationToken ct)
    {
        long total = 0;
        byte[] buffer = new byte[81920];
        int read;
        while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
                throw new InvalidDataException($"{label} supera el límite de {maxBytes} bytes.");
            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
        return total;
    }

    private static async Task DownloadFileWithProgressAsync(
        HttpClient http,
        string url,
        string destPath,
        Action<double?>? onProgress,
        CancellationToken ct,
        string? expectedSha256 = null)
    {
        RequireHttps(url); // SEC-03: defensa en profundidad; toda descarga debe ser HTTPS.
        string tmpPath = destPath + ".dl.tmp";
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            RequireHttpsAfterRedirects(resp, url); // SEC-05: evita downgrade HTTPS→HTTP en redirecciones.
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            if (totalBytes is > MaxDownloadBytes)
                throw new InvalidDataException($"La descarga supera el límite de {MaxDownloadBytes} bytes.");

            long received = 0;
            int lastReportedPct = -1;

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var local = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    received += read;
                    if (received > MaxDownloadBytes)
                        throw new InvalidDataException($"La descarga supera el límite de {MaxDownloadBytes} bytes.");
                    await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    if (totalBytes is > 0)
                    {
                        int pct = (int)Math.Clamp(received * 100L / totalBytes.Value, 0, 100);
                        if (pct != lastReportedPct)
                        {
                            lastReportedPct = pct;
                            onProgress?.Invoke(pct);
                        }
                    }
                }
            }

            await VerifyDownloadedFileAsync(tmpPath, expectedSha256, Path.GetFileName(destPath), ct).ConfigureAwait(false);
            File.Move(tmpPath, destPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    private static async Task DownloadFileAsync(
        HttpClient http,
        string url,
        string destPath,
        CancellationToken ct,
        string? expectedSha256 = null)
    {
        RequireHttps(url); // SEC-03: defensa en profundidad; toda descarga debe ser HTTPS.
        string tmpPath = destPath + ".dl.tmp";
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            RequireHttpsAfterRedirects(resp, url); // SEC-05: evita downgrade HTTPS→HTTP en redirecciones.
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            if (totalBytes is > MaxDownloadBytes)
                throw new InvalidDataException($"La descarga supera el límite de {MaxDownloadBytes} bytes.");

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var local = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await CopyWithLimitAsync(remote, local, MaxDownloadBytes, $"La descarga de {Path.GetFileName(destPath)}", ct).ConfigureAwait(false);
            }
            await VerifyDownloadedFileAsync(tmpPath, expectedSha256, Path.GetFileName(destPath), ct).ConfigureAwait(false);
            File.Move(tmpPath, destPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    internal static string ResolveSafeExtractPath(string destDir, string entryKey)
    {
        if (string.IsNullOrWhiteSpace(entryKey) || entryKey.Contains('\0'))
            throw new InvalidDataException($"Unsafe archive entry path: {entryKey}");

        string normalizedEntry = entryKey.Replace('\\', '/');
        if (normalizedEntry.StartsWith('/') || Path.IsPathRooted(entryKey))
            throw new InvalidDataException($"Unsafe archive entry path: {entryKey}");

        var segments = normalizedEntry.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
            throw new InvalidDataException($"Unsafe archive entry path: {entryKey}");

        if (segments[0].Contains(':'))
            throw new InvalidDataException($"Unsafe archive entry path: {entryKey}");

        foreach (var seg in segments)
        {
            if (seg == "..")
                throw new InvalidDataException($"Unsafe archive entry path: {entryKey}");
        }

        string destRoot = Path.GetFullPath(destDir);
        string destRootWithSep = destRoot.EndsWith(Path.DirectorySeparatorChar)
            ? destRoot
            : destRoot + Path.DirectorySeparatorChar;

        string relativePath = string.Join(Path.DirectorySeparatorChar, segments);
        string fullPath = Path.GetFullPath(Path.Combine(destRoot, relativePath));
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

        if (!fullPath.StartsWith(destRootWithSep, comparison))
            throw new InvalidDataException($"Unsafe archive entry path: {entryKey}");

        return fullPath;
    }

    internal static async Task<(int ExitCode, string StdOut, string StdErr)> RunProcessAsync(
        ProcessStartInfo psi,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        using var proc = Process.Start(psi);
        if (proc is null)
            return (-1, "", "");

        Task<string> stdOutTask = psi.RedirectStandardOutput
            ? proc.StandardOutput.ReadToEndAsync(CancellationToken.None)
            : Task.FromResult("");
        Task<string> stdErrTask = psi.RedirectStandardError
            ? proc.StandardError.ReadToEndAsync(CancellationToken.None)
            : Task.FromResult("");

        try
        {
            await proc.WaitForExitAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            try
            {
                if (!proc.HasExited)
                    proc.Kill(entireProcessTree: true);
            }
            catch
            {
                // Best-effort cleanup of cancelled/failed child process tree.
            }
            // SEC-09: observar las tareas de stdout/stderr para evitar UnobservedTaskException.
            try { await Task.WhenAll(stdOutTask, stdErrTask).WaitAsync(TimeSpan.FromMilliseconds(500)).ConfigureAwait(false); }
            catch { }
            _ = stdOutTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            _ = stdErrTask.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            throw;
        }

        string stdOut = await stdOutTask.ConfigureAwait(false);
        string stdErr = await stdErrTask.ConfigureAwait(false);
        return (proc.ExitCode, stdOut, stdErr);
    }

    internal static async Task ExtractArchiveAsync(
        string archivePath,
        string destDir,
        CancellationToken ct,
        long maxEntryBytes = MaxExtractEntryBytes,
        long maxTotalBytes = MaxDownloadBytes)
    {
        Directory.CreateDirectory(destDir);

        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            await ExtractZipSafelyAsync(archivePath, destDir, ct, maxEntryBytes, maxTotalBytes).ConfigureAwait(false);
            return;
        }

        // SEC-01: extracción gestionada con SharpCompress para tar/tar.gz/tar.bz2/tar.xz/tar.zst:
        // las rutas se validan ANTES de escribir (sin TOCTOU), symlinks/hardlinks se rechazan,
        // y se aplican límites por entrada y acumulado. Sin dependencia de tar.exe.
        await ExtractTarManagedAsync(archivePath, destDir, ct, maxEntryBytes, maxTotalBytes).ConfigureAwait(false);
    }

    private static async Task ExtractZipSafelyAsync(string archivePath, string destDir, CancellationToken ct, long maxEntryBytes, long maxTotalBytes)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        long totalExtracted = 0;
        foreach (var entry in zip.Entries)
        {
            ct.ThrowIfCancellationRequested();
            if (entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\'))
                continue;

            const int unixSymlinkMask = 0xF000;
            const int unixSymlinkType = 0xA000;
            if (((entry.ExternalAttributes >> 16) & unixSymlinkMask) == unixSymlinkType)
                throw new InvalidDataException($"Disallowed archive symlink entry: {entry.FullName}");

            long remaining = maxTotalBytes - totalExtracted;
            if (remaining <= 0)
                throw new InvalidDataException($"La extracción supera el límite acumulado de {maxTotalBytes} bytes.");

            string targetPath = ResolveSafeExtractPath(destDir, entry.FullName);
            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            await using var entryStream = entry.Open();
            await using var outStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            long written = await CopyWithLimitAsync(entryStream, outStream, Math.Min(maxEntryBytes, remaining), $"La entrada {entry.FullName}", ct).ConfigureAwait(false);
            totalExtracted += written;
        }
    }

    /// <summary>
    /// SEC-01: extracción TAR gestionada (tar, tar.gz, tar.bz2, tar.xz, tar.zst) con
    /// SharpCompress en streaming. Sustituye a la delegación en tar.exe, que: (1) se
    /// saltaba la validación de rutas si `tar -tf` fallaba; (2) materializaba
    /// symlinks/hardlinks en disco y validaba DESPUÉS de extraer (TOCTOU); (3) no
    /// aplicaba ningún límite de tamaño.
    /// </summary>
    private static async Task ExtractTarManagedAsync(string archivePath, string destDir, CancellationToken ct, long maxEntryBytes, long maxTotalBytes)
    {
        ct.ThrowIfCancellationRequested();

        await using var fs = new FileStream(archivePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = ReaderFactory.OpenReader(fs);
        long totalExtracted = 0;
        while (reader.MoveToNextEntry())
        {
            ct.ThrowIfCancellationRequested();
            var entry = reader.Entry;
            if (entry.IsDirectory) continue;

            // Symlinks y hardlinks se rechazan antes de escribir: nunca se materializan.
            if (!string.IsNullOrEmpty(entry.LinkTarget))
                throw new InvalidDataException($"Disallowed archive link entry: {entry.Key}");

            if (entry.Size > maxEntryBytes)
                throw new InvalidDataException($"La entrada {entry.Key} supera el límite por entrada de {maxEntryBytes} bytes.");

            long remaining = maxTotalBytes - totalExtracted;
            if (remaining <= 0)
                throw new InvalidDataException($"La extracción supera el límite acumulado de {maxTotalBytes} bytes.");

            // Validación de ruta ANTES de abrir el stream de salida (sin TOCTOU).
            string targetPath = ResolveSafeExtractPath(destDir, entry.Key ?? "");
            string? parentDir = Path.GetDirectoryName(targetPath);
            if (!string.IsNullOrEmpty(parentDir))
                Directory.CreateDirectory(parentDir);

            await using var entryStream = reader.OpenEntryStream();
            await using var outStream = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
            long written = await CopyWithLimitAsync(entryStream, outStream, Math.Min(maxEntryBytes, remaining), $"La entrada {entry.Key}", ct).ConfigureAwait(false);
            totalExtracted += written;
        }
    }

    internal static async Task ExtractWithSharpCompressAsync(string archivePath, string destDir, CancellationToken ct, long maxEntryBytes = MaxExtractEntryBytes)
    {
        Directory.CreateDirectory(destDir);
        await ExtractTarManagedAsync(archivePath, destDir, ct, maxEntryBytes, MaxDownloadBytes).ConfigureAwait(false);
    }
}
