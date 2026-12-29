using System.IO.Compression;
using LupasReader.Models;
using LupasReader.Services.Sources;

namespace LupasReader.Services;

public sealed class CbzExportService
{
    private readonly ImageProcessingService _imgProc;
    private readonly LogService? _log;

    public CbzExportService(ImageProcessingService imgProc, LogService? log = null)
    {
        _imgProc = imgProc;
        _log = log;
    }

    internal static string SanitizeZipEntryPath(string? relPath, string fallbackName)
    {
        if (string.IsNullOrWhiteSpace(relPath))
            return fallbackName;

        string normalized = relPath.Replace('\\', '/');
        var clean = new List<string>();
        foreach (var segment in normalized.Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            // SEC-11: eliminar caracteres de control, prefijos de unidad (C:),
            // streams NTFS (:Zone.Identifier), inválidos de nombre y puntos finales.
            var sb = new System.Text.StringBuilder(segment.Length);
            foreach (char c in segment)
            {
                if (c >= 0x20 && c != 0x7F)
                    sb.Append(c);
            }
            string s = sb.ToString().Trim();
            if (s.Length == 2 && char.IsAsciiLetter(s[0]) && s[1] == ':')
                continue;
            if (s.Length > 2 && char.IsAsciiLetter(s[0]) && s[1] == ':')
                s = s[2..];

            int colonIdx = s.IndexOf(':');
            if (colonIdx >= 0)
                s = s[..colonIdx];

            char[] chars = s.ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (chars[i] is '<' or '>' or ':' or '"' or '|' or '?' or '*')
                    chars[i] = '_';
            }
            s = new string(chars).Trim().TrimEnd('.');
            if (s is "" or "." or "..")
                continue;
            clean.Add(s);
        }
        return clean.Count > 0 ? string.Join('/', clean) : fallbackName;
    }

    public async Task ExportAsync(
        IComicSource source,
        ExportOptions options,
        IProgress<(int Current, int Total)>? progress,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(options.OutputPath))
            throw new ArgumentException("Ruta de salida inválida.", nameof(options));
        if (source.Pages.Count == 0)
            throw new InvalidOperationException("El cómic no tiene páginas.");

        int total = source.Pages.Count;
        string ext = options.Format.ToLowerInvariant() switch
        {
            "png" => ".png",
            "jpg" or "jpeg" => ".jpg",
            _ => ".webp"
        };

        // Calcular rutas internas únicas manteniendo exactamente la estructura de carpetas,
        // ignorando metadatos de macOS (__MACOSX / ._) y saneando segmentos inseguros.
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var taskList = new List<(int Index, string OutRelPath)>(total);

        for (int i = 0; i < total; i++)
        {
            string normalized = source.Pages[i].RelativePath.Replace('\\', '/');
            if (ComicSourceHelpers.IsMacOsMetadataPath(normalized))
                continue;

            string safeRel = SanitizeZipEntryPath(normalized, $"page_{i + 1:D4}");
            int dotIdx = safeRel.LastIndexOf('.');
            int slashIdx = safeRel.LastIndexOf('/');
            string baseName = dotIdx > slashIdx ? safeRel[..dotIdx] : safeRel;

            string outRel = baseName + ext;
            if (!usedNames.Add(outRel))
            {
                int n = 2;
                while (!usedNames.Add($"{baseName}_{n}{ext}")) n++;
                outRel = $"{baseName}_{n}{ext}";
            }

            taskList.Add((i, outRel));
        }

        if (taskList.Count == 0)
            throw new InvalidOperationException("El cómic no tiene páginas de imagen válidas.");

        int exportTotal = taskList.Count;
        int threads = Math.Clamp(options.Threads, 1, Math.Max(1, Environment.ProcessorCount));
        int completed = 0;
        int written = 0; // SRC-06: páginas realmente escritas en el zip
        var zipLock = new SemaphoreSlim(1, 1);
        string tmpPath = options.OutputPath + $".tmp_{Guid.NewGuid():N}";

        try
        {
            await using (var outStream = new FileStream(tmpPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var archive = new ZipArchive(outStream, ZipArchiveMode.Create, leaveOpen: false))
            {
                // Metadatos: ComicInfo.xml del origen → CBZ (EXP-02: esperar metadata asíncrona en sólidos)
                await source.WaitForMetadataAsync(ct).ConfigureAwait(false);
                var comicInfoBytes = source.GetComicInfoXmlBytes();
                if (comicInfoBytes is { Length: > 0 })
                {
                    string xmlRel = SanitizeZipEntryPath(source.ComicInfoRelativePath, "ComicInfo.xml");
                    var xmlEntry = archive.CreateEntry(xmlRel, CompressionLevel.Optimal);
                    await using var xs = xmlEntry.Open();
                    await xs.WriteAsync(comicInfoBytes, ct).ConfigureAwait(false);
                }

                var parallelOpts = new ParallelOptions
                {
                    MaxDegreeOfParallelism = threads,
                    CancellationToken = ct
                };

                await Parallel.ForEachAsync(taskList, parallelOpts, async (item, token) =>
                {
                    byte[]? rawBytes = await source.GetPageBytesAsync(item.Index, token).ConfigureAwait(false);
                    // EXP-01: sin pre-validación redundante — ProcessForExport valida
                    // cabecera + límites SEC-02 y lanza en bytes no-imagen (catch → omite).
                    if (rawBytes is null || rawBytes.Length == 0)
                    {
                        _log?.Warn("CbzExport", $"Página #{item.Index + 1} omitida (bytes de imagen inválidos)");
                        int skippedDone = Interlocked.Increment(ref completed);
                        progress?.Report((skippedDone, exportTotal));
                        return;
                    }

                    byte[] converted;
                    try
                    {
                        converted = _imgProc.ProcessForExport(rawBytes!, options, item.Index);
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        _log?.Warn("CbzExport", $"Página #{item.Index + 1} omitida al exportar CBZ", ex);
                        int failedDone = Interlocked.Increment(ref completed);
                        progress?.Report((failedDone, exportTotal));
                        return;
                    }

                    await zipLock.WaitAsync(token).ConfigureAwait(false);
                    try
                    {
                        var entry = archive.CreateEntry(item.OutRelPath, CompressionLevel.NoCompression);
                        await using var es = entry.Open();
                        await es.WriteAsync(converted, token).ConfigureAwait(false);
                        Interlocked.Increment(ref written); // SRC-06
                    }
                    finally
                    {
                        zipLock.Release();
                    }

                    int done = Interlocked.Increment(ref completed);
                    progress?.Report((done, exportTotal));
                }).ConfigureAwait(false);
            }

            // SRC-06: si todas las páginas fallaron, no sobrescribir un destino válido
            // con un CBZ vacío (Epub/Pdf ya tienen su propia verificación de kids/pages).
            if (Volatile.Read(ref written) == 0)
                throw new InvalidOperationException("No se pudo escribir ninguna página válida en el CBZ.");

            File.Move(tmpPath, options.OutputPath, overwrite: true);
        }
        catch
        {
            // Eliminar únicamente el archivo temporal; preservar cualquier destino previo.
            try
            {
                if (File.Exists(tmpPath))
                    File.Delete(tmpPath);
            }
            catch { }
            throw;
        }
        finally
        {
            zipLock.Dispose();
        }
    }
}
