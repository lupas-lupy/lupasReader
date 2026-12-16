using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LupasReader.Services.Epub;
using LupasReader.Services.Ocr;
using LupasReader.Services.Translation;
using SharpCompress.Archives;
using SharpCompress.Common;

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

    private const string PiperBaseUrl =
        "https://huggingface.co/rhasspy/piper-voices/resolve/main";

    private static HttpClient CreateHttpClient()
    {
        var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("LupasReader/1.0");
        return http;
    }

    public static async Task<string?> DownloadFfmpegAsync(IProgress<string>? status, CancellationToken ct)
    {
        status?.Report("Descargando FFmpeg...");
        var progress = new Progress<double>(pct => status?.Report($"Descargando FFmpeg... {pct:0}%"));
        return await FfmpegHelper.DownloadWindowsFfmpegAsync(progress, ct).ConfigureAwait(false);
    }

    public static async Task<int> DownloadDictionariesAsync(
        IEnumerable<string> dictIds,
        string targetRoot,
        IProgress<string>? status,
        CancellationToken ct)
    {
        Directory.CreateDirectory(targetRoot);
        using var http = CreateHttpClient();

        int installed = 0;
        var ids = dictIds.ToList();
        for (int i = 0; i < ids.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            string id = ids[i];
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

            string arcPath = Path.Combine(dest, "dict_tmp" + ext);
            try
            {
                await DownloadFileAsync(http, url, arcPath, ct).ConfigureAwait(false);
                await ExtractArchiveAsync(arcPath, dest, ct).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(arcPath)) File.Delete(arcPath); } catch { }
            }

            // Flatten single nested folder if .ifo is one level down
            if (!Directory.EnumerateFiles(dest, "*.ifo", SearchOption.TopDirectoryOnly).Any())
            {
                var sub = Directory.EnumerateDirectories(dest)
                    .FirstOrDefault(d => Directory.EnumerateFiles(d, "*.ifo", SearchOption.TopDirectoryOnly).Any());
                if (sub is not null)
                {
                    foreach (var file in Directory.EnumerateFiles(sub))
                    {
                        string dstFile = Path.Combine(dest, Path.GetFileName(file));
                        File.Move(file, dstFile, overwrite: true);
                    }
                    try { Directory.Delete(sub, recursive: true); } catch { }
                }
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
                string json = await http.GetStringAsync("https://freedict.org/freedict-database.json", ct).ConfigureAwait(false);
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
                                    return u;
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
                string json = await http.GetStringAsync(
                    "https://api.github.com/repos/xxyzz/wiktionary_stardict/releases/latest", ct).ConfigureAwait(false);
                using var doc = JsonDocument.Parse(json);
                string? tag = doc.RootElement.TryGetProperty("tag_name", out var tProp) ? tProp.GetString() : null;
                if (string.IsNullOrWhiteSpace(tag))
                    throw new InvalidOperationException("Could not resolve xxyzz/wiktionary_stardict release tag.");
                return $"https://huggingface.co/buckets/xxyzz/wiktionary_stardict/resolve/{tag}/{lang}/{lang}-{lang}.tar.zst?download=true";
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
        Directory.CreateDirectory(targetRoot);
        using var http = CreateHttpClient();

        if (ensureEspeak && PiperVoiceDiscovery.FindEspeakDataDir() is null)
        {
            status?.Report("espeak-ng-data...");
            string arcPath = Path.Combine(targetRoot, "espeak-ng-data.tar.bz2");
            try
            {
                await DownloadFileAsync(http, EspeakUrl, arcPath, ct).ConfigureAwait(false);
                await ExtractArchiveAsync(arcPath, targetRoot, ct).ConfigureAwait(false);
            }
            finally
            {
                try { if (File.Exists(arcPath)) File.Delete(arcPath); } catch { }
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

        string baseUrl = $"{PiperBaseUrl}/{fam}/{locale}/{voiceName}/{quality}/{voiceId}";
        string dest = Path.Combine(targetRoot, fam, voiceId);
        Directory.CreateDirectory(dest);

        string onnxDest = Path.Combine(dest, $"{voiceId}.onnx");
        string jsonDest = Path.Combine(dest, $"{voiceId}.onnx.json");

        status?.Report($"{voiceId}...");
        await DownloadFileAsync(http, baseUrl + ".onnx", onnxDest, ct).ConfigureAwait(false);
        await DownloadFileAsync(http, baseUrl + ".onnx.json", jsonDest, ct).ConfigureAwait(false);

        try
        {
            string cardUrl = $"{PiperBaseUrl}/{fam}/{locale}/{voiceName}/{quality}/MODEL_CARD";
            await DownloadFileAsync(http, cardUrl, Path.Combine(dest, "MODEL_CARD"), ct).ConfigureAwait(false);
        }
        catch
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
            var itemStatus = new Progress<string>(msg =>
                status?.Report($"[{i + 1}/{ids.Count}] {msg}"));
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
        using var http = CreateHttpClient();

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
                }, ct).ConfigureAwait(false);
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
        using var http = CreateHttpClient();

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
                string prefix = $"[{i + 1}/{descriptors.Count}] {model.Id}: {file.LocalFileName}";
                status?.Report(prefix + "...");

                try
                {
                    await DownloadFileWithProgressAsync(http, url, dest, pct =>
                    {
                        status?.Report(pct.HasValue ? $"{prefix} ({pct.Value:0}%)" : $"{prefix}...");
                    }, ct).ConfigureAwait(false);
                }
                catch when (file.Optional)
                {
                    // Optional metadata files (e.g. generation_config.json) may not exist on all repos.
                }
            }

            completed++;
        }

        return completed;
    }

    private static async Task DownloadFileWithProgressAsync(
        HttpClient http,
        string url,
        string destPath,
        Action<double?>? onProgress,
        CancellationToken ct)
    {
        string tmpPath = destPath + ".dl.tmp";
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            long received = 0;
            int lastReportedPct = -1;

            await using (var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var local = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                int read;
                while ((read = await remote.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    received += read;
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

            File.Move(tmpPath, destPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    private static async Task DownloadFileAsync(HttpClient http, string url, string destPath, CancellationToken ct)
    {
        string tmpPath = destPath + ".dl.tmp";
        try
        {
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            resp.EnsureSuccessStatusCode();
            await using (var remote = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
            await using (var local = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                await remote.CopyToAsync(local, 81920, ct).ConfigureAwait(false);
            }
            File.Move(tmpPath, destPath, overwrite: true);
        }
        finally
        {
            try { if (File.Exists(tmpPath)) File.Delete(tmpPath); } catch { }
        }
    }

    private static async Task ExtractArchiveAsync(string archivePath, string destDir, CancellationToken ct)
    {
        if (archivePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
        {
            ZipFile.ExtractToDirectory(archivePath, destDir, overwriteFiles: true);
            return;
        }

        if (OperatingSystem.IsWindows())
        {
            var psi = new ProcessStartInfo("tar.exe")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-xf");
            psi.ArgumentList.Add(archivePath);
            psi.ArgumentList.Add("-C");
            psi.ArgumentList.Add(destDir);

            using var proc = Process.Start(psi);
            if (proc is not null)
            {
                await proc.WaitForExitAsync(ct).ConfigureAwait(false);
                if (proc.ExitCode == 0)
                    return;
            }
        }

        using var archive = ArchiveFactory.OpenArchive(archivePath);
        foreach (var entry in archive.Entries)
        {
            if (entry.IsDirectory) continue;
            entry.WriteToDirectory(destDir, new ExtractionOptions
            {
                ExtractFullPath = true,
                Overwrite = true
            });
        }
    }
}
