using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LupasReader.Services.Epub;

public enum AudioExportFormat
{
    Wav,
    Mp3,
    M4b
}

public sealed record AudioExportOptions(
    bool IsWholeBook,
    IReadOnlyList<int> ChapterIndices,
    AudioExportFormat Format,
    int Mp3BitrateKbps,
    int WavSampleRate,
    string OutputPath,
    bool MergeIntoSingleFile,
    bool SkipExisting,
    bool EmbedMetadataAndCover,
    string? VoiceId,
    int Rate,
    int Volume,
    int PitchPercent,
    int ParagraphPauseMs);

public sealed record AudioExportProgress(
    int CurrentChapterOrdinal,
    int TotalChapters,
    string CurrentChapterTitle,
    double ChapterPercent,
    double TotalPercent,
    int ExportedCount,
    int SkippedCount,
    string StatusText);

public sealed record AudioExportResult(
    bool Success,
    bool Cancelled,
    int ExportedCount,
    int SkippedEmptyCount,
    int SkippedExistingCount,
    string? ErrorMessage = null);

public static class FfmpegHelper
{
    private const string WindowsFfmpegZipUrl =
        "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip";

    public static string ToolsDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LupasReader",
        "tools");

    public static string? FindFfmpegPath()
    {
        string binName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "ffmpeg.exe" : "ffmpeg";

        // 1. Embedded binary resource (if compiled with Assets\Tools\ffmpeg[.exe])
        string? embedded = TryExtractEmbeddedFfmpeg(binName);
        if (!string.IsNullOrEmpty(embedded))
            return embedded;

        // 2. Local / AppData folders
        string[] candidates =
        [
            Path.Combine(AppContext.BaseDirectory, "tools", binName),
            Path.Combine(AppContext.BaseDirectory, binName),
            Path.Combine(ToolsDirectory, binName)
        ];
        foreach (var path in candidates)
        {
            if (File.Exists(path))
                return path;
        }

        // 3. System PATH
        string? pathEnv = Environment.GetEnvironmentVariable("PATH");
        if (!string.IsNullOrEmpty(pathEnv))
        {
            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                try
                {
                    var full = Path.Combine(dir.Trim(), binName);
                    if (File.Exists(full))
                        return full;
                }
                catch { }
            }
        }

        return null;
    }

    private static string? TryExtractEmbeddedFfmpeg(string binName)
    {
        try
        {
            var asm = Assembly.GetExecutingAssembly();
            string? resName = null;
            foreach (var name in asm.GetManifestResourceNames())
            {
                if (name.EndsWith("." + binName, StringComparison.OrdinalIgnoreCase))
                {
                    resName = name;
                    break;
                }
            }
            if (resName is null) return null;

            Directory.CreateDirectory(ToolsDirectory);
            string targetPath = Path.Combine(ToolsDirectory, binName);
            using var stream = asm.GetManifestResourceStream(resName);
            if (stream is null) return null;

            if (!File.Exists(targetPath) || new FileInfo(targetPath).Length != stream.Length)
            {
                using var fs = new FileStream(targetPath, FileMode.Create, FileAccess.Write, FileShare.None);
                stream.CopyTo(fs);
            }

            if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                try
                {
                    File.SetUnixFileMode(targetPath,
                        UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                        UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                        UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
                }
                catch { }
            }

            return File.Exists(targetPath) ? targetPath : null;
        }
        catch
        {
            return null;
        }
    }

    public static async Task<string?> DownloadWindowsFfmpegAsync(IProgress<double>? progress, CancellationToken ct)
    {
        if (!RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return null;

        Directory.CreateDirectory(ToolsDirectory);
        string zipPath = Path.Combine(ToolsDirectory, "ffmpeg_download.zip");
        string targetExe = Path.Combine(ToolsDirectory, "ffmpeg.exe");

        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            using var resp = await http.GetAsync(WindowsFfmpegZipUrl, HttpCompletionOption.ResponseHeadersRead, ct);
            resp.EnsureSuccessStatusCode();

            long? totalBytes = resp.Content.Headers.ContentLength;
            await using (var remote = await resp.Content.ReadAsStreamAsync(ct))
            await using (var local = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                byte[] buffer = new byte[81920];
                long readTotal = 0;
                int read;
                while ((read = await remote.ReadAsync(buffer, ct)) > 0)
                {
                    await local.WriteAsync(buffer.AsMemory(0, read), ct);
                    readTotal += read;
                    if (totalBytes is > 0)
                        progress?.Report(Math.Clamp((double)readTotal / totalBytes.Value * 100.0, 0, 95));
                }
            }

            using var archive = ZipFile.OpenRead(zipPath);
            foreach (var entry in archive.Entries)
            {
                if (entry.FullName.EndsWith("/bin/ffmpeg.exe", StringComparison.OrdinalIgnoreCase) ||
                    entry.Name.Equals("ffmpeg.exe", StringComparison.OrdinalIgnoreCase))
                {
                    entry.ExtractToFile(targetExe, overwrite: true);
                    progress?.Report(100);
                    return targetExe;
                }
            }
            return null;
        }
        finally
        {
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        }
    }
}

public static class AudioExportService
{
    public static Task<AudioExportResult> ExportAsync(
        EpubBook book,
        ITtsService tts,
        AudioExportOptions options,
        IProgress<AudioExportProgress> progress,
        CancellationToken ct)
    {
        return Task.Run(() => ExportInternal(book, tts, options, progress, ct), CancellationToken.None);
    }

    private static AudioExportResult ExportInternal(
        EpubBook book,
        ITtsService tts,
        AudioExportOptions options,
        IProgress<AudioExportProgress> progress,
        CancellationToken ct)
    {
        if (options.ChapterIndices.Count == 0)
            return new AudioExportResult(false, false, 0, 0, 0, "No chapters selected.");

        string? ffmpegPath = FfmpegHelper.FindFfmpegPath();
        if (options.Format is AudioExportFormat.Mp3 or AudioExportFormat.M4b && string.IsNullOrEmpty(ffmpegPath))
            return new AudioExportResult(false, false, 0, 0, 0, $"FFmpeg is required for {options.Format.ToString().ToUpperInvariant()} export.");
        bool effectiveSingleFile = options.Format == AudioExportFormat.M4b || (options.IsWholeBook && options.MergeIntoSingleFile);
        if (effectiveSingleFile && options.ChapterIndices.Count > 1 && string.IsNullOrEmpty(ffmpegPath))
            return new AudioExportResult(false, false, 0, 0, 0, "FFmpeg is required to merge chapters into a single file.");

        string tempRoot = Path.Combine(Path.GetTempPath(), "LupasReader_AudioExport_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        string? coverPath = null;
        if (options.EmbedMetadataAndCover && options.Format is AudioExportFormat.Mp3 or AudioExportFormat.M4b && book.CoverBytes is { Length: > 8 })
        {
            string? coverExt = DetectCoverImageExtension(book.CoverBytes);
            if (coverExt is not null)
            {
                coverPath = Path.Combine(tempRoot, "cover" + coverExt);
                try { File.WriteAllBytes(coverPath, book.CoverBytes); } catch { coverPath = null; }
            }
        }

        int total = options.ChapterIndices.Count;
        int exported = 0;
        int skippedEmpty = 0;
        int skippedExisting = 0;
        var mergedChapters = new List<(string WavPath, string Title, long DurationMs)>();

        try
        {
            if (!effectiveSingleFile)
            {
                string? outDir = options.IsWholeBook && !options.MergeIntoSingleFile
                    ? options.OutputPath
                    : Path.GetDirectoryName(options.OutputPath);
                if (!string.IsNullOrEmpty(outDir))
                    Directory.CreateDirectory(outDir);
            }
            else
            {
                string? outDir = Path.GetDirectoryName(options.OutputPath);
                if (!string.IsNullOrEmpty(outDir))
                    Directory.CreateDirectory(outDir);
            }

            string author = book.Metadata?.Writer ?? "";
            string album = string.IsNullOrWhiteSpace(book.Title) ? "Audiobook" : book.Title;

            for (int idx = 0; idx < total; idx++)
            {
                if (ct.IsCancellationRequested)
                    return new AudioExportResult(false, true, exported, skippedEmpty, skippedExisting);

                int chIndex = options.ChapterIndices[idx];
                string chTitle = chIndex >= 0 && chIndex < book.Chapters.Count
                    ? book.Chapters[chIndex].Title
                    : $"Chapter {chIndex + 1}";

                // Determine target output path for individual files
                string targetFile = options.IsWholeBook && !options.MergeIntoSingleFile
                    ? BuildChapterOutputPath(options.OutputPath, idx + 1, total, chTitle, options.Format)
                    : options.OutputPath;

                if (options.IsWholeBook && !options.MergeIntoSingleFile && options.SkipExisting && File.Exists(targetFile))
                {
                    skippedExisting++;
                    double pct = (double)(idx + 1) / total * 100.0;
                    progress.Report(new AudioExportProgress(
                        idx + 1, total, chTitle, 100, pct, exported, skippedExisting,
                        $"{chTitle} (skipped)"));
                    continue;
                }

                var paragraphs = ExtractChapterParagraphs(book, chIndex);
                if (paragraphs.Count == 0)
                {
                    skippedEmpty++;
                    double pct = (double)(idx + 1) / total * 100.0;
                    progress.Report(new AudioExportProgress(
                        idx + 1, total, chTitle, 100, pct, exported, skippedExisting,
                        $"{chTitle} (empty)"));
                    continue;
                }

                string tempWav = Path.Combine(tempRoot, $"ch_{idx:D4}.wav");
                int ordinal = idx + 1;
                bool ok = tts.SynthesizeParagraphsToWavFile(
                    paragraphs,
                    options.VoiceId,
                    options.Rate,
                    options.Volume,
                    options.PitchPercent,
                    options.ParagraphPauseMs,
                    tempWav,
                    p =>
                    {
                        double chPct = Math.Clamp(p * 100.0, 0, 100);
                        double totalPct = ((idx + p) / total) * 100.0;
                        progress.Report(new AudioExportProgress(
                            ordinal, total, chTitle, chPct, totalPct, exported, skippedExisting,
                            chTitle));
                    },
                    ct);

                if (ct.IsCancellationRequested)
                    return new AudioExportResult(false, true, exported, skippedEmpty, skippedExisting);

                if (!ok || !File.Exists(tempWav))
                {
                    skippedEmpty++;
                    continue;
                }

                if (effectiveSingleFile)
                {
                    mergedChapters.Add((tempWav, chTitle, GetWavDurationMs(tempWav)));
                    exported++;
                }
                else
                {
                    if (options.Format == AudioExportFormat.Wav)
                    {
                        FinalizeWav(tempWav, targetFile, options.WavSampleRate, ffmpegPath, ct);
                    }
                    else
                    {
                        ConvertToMp3(
                            ffmpegPath!,
                            tempWav,
                            targetFile,
                            options.Mp3BitrateKbps,
                            options.EmbedMetadataAndCover ? chTitle : null,
                            options.EmbedMetadataAndCover ? album : null,
                            options.EmbedMetadataAndCover ? author : null,
                            options.EmbedMetadataAndCover ? $"{ordinal}/{total}" : null,
                            coverPath,
                            ct);
                    }

                    try { File.Delete(tempWav); } catch { }
                    exported++;
                }
            }

            if (effectiveSingleFile)
            {
                if (ct.IsCancellationRequested)
                    return new AudioExportResult(false, true, exported, skippedEmpty, skippedExisting);

                if (mergedChapters.Count == 0)
                    return new AudioExportResult(false, false, 0, skippedEmpty, skippedExisting, "No readable text found in selected chapters.");

                progress.Report(new AudioExportProgress(total, total, album, 98, 98, exported, skippedExisting, "Finalizing..."));

                string concatList = Path.Combine(tempRoot, "concat.txt");
                using (var sw = new StreamWriter(concatList, false, new UTF8Encoding(false)))
                {
                    foreach (var ch in mergedChapters)
                        sw.WriteLine($"file '{ch.WavPath.Replace("'", "'\\''")}'");
                }

                if (options.Format == AudioExportFormat.Wav)
                {
                    MergeToWav(ffmpegPath!, concatList, options.OutputPath, options.WavSampleRate, ct);
                }
                else if (options.Format == AudioExportFormat.M4b)
                {
                    string metadataPath = Path.Combine(tempRoot, "chapters.txt");
                    var chapterMeta = new List<(string Title, long DurationMs)>(mergedChapters.Count);
                    foreach (var ch in mergedChapters)
                        chapterMeta.Add((ch.Title, ch.DurationMs));
                    string ffMeta = BuildFfMetadata(album, author, options.EmbedMetadataAndCover, chapterMeta);
                    File.WriteAllText(metadataPath, ffMeta, new UTF8Encoding(false));

                    MergeToM4b(
                        ffmpegPath!,
                        concatList,
                        metadataPath,
                        options.OutputPath,
                        options.Mp3BitrateKbps > 0 ? options.Mp3BitrateKbps : 64,
                        coverPath,
                        ct);
                }
                else
                {
                    MergeToMp3(
                        ffmpegPath!,
                        concatList,
                        options.OutputPath,
                        options.Mp3BitrateKbps,
                        options.EmbedMetadataAndCover ? album : null,
                        options.EmbedMetadataAndCover ? album : null,
                        options.EmbedMetadataAndCover ? author : null,
                        coverPath,
                        ct);
                }
            }

            progress.Report(new AudioExportProgress(total, total, "", 100, 100, exported, skippedExisting, "Done"));
            return new AudioExportResult(true, false, exported, skippedEmpty, skippedExisting);
        }
        catch (OperationCanceledException)
        {
            return new AudioExportResult(false, true, exported, skippedEmpty, skippedExisting);
        }
        catch (Exception ex)
        {
            return new AudioExportResult(false, false, exported, skippedEmpty, skippedExisting, ex.Message);
        }
        finally
        {
            try { if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, true); } catch { }
        }
    }

    private static string? DetectCoverImageExtension(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return ".jpg";
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return ".png";
        return null;
    }

    private static List<string> ExtractChapterParagraphs(EpubBook book, int chapterIndex)
    {
        var list = new List<string>();
        var blocks = book.ReadChapterBlocks(chapterIndex);
        foreach (var b in blocks)
        {
            string text = LupasReader.ViewModels.EpubReaderViewModel.ExtractPlainText(b);
            if (!string.IsNullOrWhiteSpace(text))
                list.Add(text);
        }
        return list;
    }

    private static string BuildChapterOutputPath(string dir, int ordinal, int total, string title, AudioExportFormat format)
    {
        int digits = Math.Max(2, total.ToString(CultureInfo.InvariantCulture).Length);
        string prefix = ordinal.ToString("D" + digits, CultureInfo.InvariantCulture);
        string safeTitle = SanitizeFileName(title);
        if (safeTitle.Length > 80) safeTitle = safeTitle[..80].Trim();
        string ext = format switch
        {
            AudioExportFormat.Mp3 => ".mp3",
            AudioExportFormat.M4b => ".m4b",
            _ => ".wav"
        };
        return Path.Combine(dir, $"{prefix} - {safeTitle}{ext}");
    }

    public static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "chapter";
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
            sb.Append(Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string clean = sb.ToString().Trim('.', ' ');
        return string.IsNullOrEmpty(clean) ? "chapter" : clean;
    }

    private static void FinalizeWav(string sourceWav, string destWav, int targetSampleRate, string? ffmpegPath, CancellationToken ct)
    {
        if (targetSampleRate > 0 && !string.IsNullOrEmpty(ffmpegPath))
        {
            RunFfmpeg(ffmpegPath, $"-y -i \"{sourceWav}\" -ar {targetSampleRate} -ac 1 -c:a pcm_s16le \"{destWav}\"", ct);
            return;
        }
        File.Copy(sourceWav, destWav, overwrite: true);
    }

    private static void MergeToWav(string ffmpegPath, string concatList, string destWav, int targetSampleRate, CancellationToken ct)
    {
        string arArg = targetSampleRate > 0 ? $"-ar {targetSampleRate} " : "";
        RunFfmpeg(ffmpegPath, $"-y -f concat -safe 0 -i \"{concatList}\" {arArg}-ac 1 -c:a pcm_s16le \"{destWav}\"", ct);
    }

    private static void ConvertToMp3(
        string ffmpegPath,
        string sourceWav,
        string destMp3,
        int bitrateKbps,
        string? title,
        string? album,
        string? artist,
        string? track,
        string? coverPath,
        CancellationToken ct)
    {
        var args = new StringBuilder();
        args.Append($"-y -i \"{sourceWav}\" ");
        if (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath))
            args.Append($"-i \"{coverPath}\" -map 0:a -map 1:v -c:v copy -id3v2_version 3 -metadata:s:v title=\"Album cover\" -metadata:s:v comment=\"Cover (front)\" ");
        args.Append($"-c:a libmp3lame -b:a {bitrateKbps}k ");
        AppendMetadata(args, "title", title);
        AppendMetadata(args, "album", album);
        AppendMetadata(args, "artist", artist);
        AppendMetadata(args, "track", track);
        args.Append($"\"{destMp3}\"");
        RunFfmpeg(ffmpegPath, args.ToString(), ct);
    }

    internal static long GetWavDurationMs(string wavPath)
    {
        try
        {
            using var fs = new FileStream(wavPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var br = new BinaryReader(fs);
            if (fs.Length < 44) return 0;

            string riff = Encoding.ASCII.GetString(br.ReadBytes(4));
            if (riff != "RIFF") return 0;
            br.ReadUInt32(); // file size
            string wave = Encoding.ASCII.GetString(br.ReadBytes(4));
            if (wave != "WAVE") return 0;

            uint byteRate = 0;
            long dataSize = -1;

            while (fs.Position + 8 <= fs.Length)
            {
                string chunkId = Encoding.ASCII.GetString(br.ReadBytes(4));
                uint chunkSize = br.ReadUInt32();
                long nextChunkPos = fs.Position + chunkSize + (chunkSize & 1);

                if (chunkId == "fmt " && chunkSize >= 16 && fs.Position + 16 <= fs.Length)
                {
                    br.ReadUInt16(); // audio format
                    br.ReadUInt16(); // channels
                    br.ReadUInt32(); // sample rate
                    byteRate = br.ReadUInt32();
                }
                else if (chunkId == "data")
                {
                    dataSize = chunkSize;
                }

                if (byteRate > 0 && dataSize >= 0)
                    return (long)Math.Round(dataSize * 1000.0 / byteRate);

                if (nextChunkPos > fs.Length || nextChunkPos <= fs.Position)
                    break;
                fs.Position = nextChunkPos;
            }
        }
        catch { }

        return 0;
    }

    internal static string BuildFfMetadata(
        string? title,
        string? artist,
        bool includeGlobalMetadata,
        IReadOnlyList<(string Title, long DurationMs)> chapters)
    {
        var sb = new StringBuilder();
        sb.Append(";FFMETADATA1\n");
        if (includeGlobalMetadata)
        {
            if (!string.IsNullOrWhiteSpace(title))
            {
                sb.Append("title=").Append(EscapeFfMetadataValue(title)).Append('\n');
                sb.Append("album=").Append(EscapeFfMetadataValue(title)).Append('\n');
            }
            if (!string.IsNullOrWhiteSpace(artist))
                sb.Append("artist=").Append(EscapeFfMetadataValue(artist)).Append('\n');
            sb.Append("genre=Audiobook\n");
        }

        long cursorMs = 0;
        for (int i = 0; i < chapters.Count; i++)
        {
            var (chTitle, durMs) = chapters[i];
            long start = cursorMs;
            long safeDur = durMs > 0 ? durMs : 1;
            long end = start + safeDur;
            cursorMs = end;

            sb.Append('\n');
            sb.Append("[CHAPTER]\n");
            sb.Append("TIMEBASE=1/1000\n");
            sb.Append("START=").Append(start).Append('\n');
            sb.Append("END=").Append(end).Append('\n');
            string label = string.IsNullOrWhiteSpace(chTitle) ? $"Chapter {i + 1}" : chTitle;
            sb.Append("title=").Append(EscapeFfMetadataValue(label)).Append('\n');
        }

        return sb.ToString();
    }

    private static string EscapeFfMetadataValue(string value)
    {
        var sb = new StringBuilder(value.Length + 8);
        foreach (char c in value)
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case '=': sb.Append("\\="); break;
                case ';': sb.Append("\\;"); break;
                case '#': sb.Append("\\#"); break;
                case '\r': break;
                case '\n': sb.Append("\\\n"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    internal static void MergeToM4b(
        string ffmpegPath,
        string concatList,
        string metadataPath,
        string destM4b,
        int bitrateKbps,
        string? coverPath,
        CancellationToken ct)
    {
        var args = new StringBuilder();
        args.Append($"-y -f concat -safe 0 -i \"{concatList}\" -i \"{metadataPath}\" ");
        bool hasCover = !string.IsNullOrEmpty(coverPath) && File.Exists(coverPath);
        if (hasCover)
            args.Append($"-i \"{coverPath}\" ");
        args.Append("-map 0:a ");
        if (hasCover)
            args.Append("-map 2:v ");
        args.Append("-map_metadata 1 -map_chapters 1 ");
        args.Append($"-c:a aac -b:a {bitrateKbps}k -ac 1 ");
        if (hasCover)
            args.Append("-c:v copy -disposition:v attached_pic ");
        args.Append($"-f mp4 -movflags +faststart \"{destM4b}\"");
        RunFfmpeg(ffmpegPath, args.ToString(), ct);
    }

    private static void MergeToMp3(
        string ffmpegPath,
        string concatList,
        string destMp3,
        int bitrateKbps,
        string? title,
        string? album,
        string? artist,
        string? coverPath,
        CancellationToken ct)
    {
        var args = new StringBuilder();
        args.Append($"-y -f concat -safe 0 -i \"{concatList}\" ");
        if (!string.IsNullOrEmpty(coverPath) && File.Exists(coverPath))
            args.Append($"-i \"{coverPath}\" -map 0:a -map 1:v -c:v copy -id3v2_version 3 -metadata:s:v title=\"Album cover\" -metadata:s:v comment=\"Cover (front)\" ");
        args.Append($"-c:a libmp3lame -b:a {bitrateKbps}k ");
        AppendMetadata(args, "title", title);
        AppendMetadata(args, "album", album);
        AppendMetadata(args, "artist", artist);
        AppendMetadata(args, "track", "1/1");
        args.Append($"\"{destMp3}\"");
        RunFfmpeg(ffmpegPath, args.ToString(), ct);
    }

    private static void AppendMetadata(StringBuilder sb, string key, string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return;
        string escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"");
        sb.Append($"-metadata {key}=\"{escaped}\" ");
    }

    private static void RunFfmpeg(string ffmpegPath, string arguments, CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = arguments,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardError = true,
            RedirectStandardOutput = true
        };

        using var proc = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start FFmpeg.");
        using var reg = ct.Register(() =>
        {
            try { if (!proc.HasExited) proc.Kill(entireProcessTree: true); } catch { }
        });

        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit();
        ct.ThrowIfCancellationRequested();

        if (proc.ExitCode != 0)
            throw new InvalidOperationException($"FFmpeg error ({proc.ExitCode}): {stderr.Trim()}");
    }
}
