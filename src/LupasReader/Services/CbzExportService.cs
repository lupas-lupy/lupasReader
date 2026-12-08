using System.IO.Compression;
using LupasReader.Models;
using LupasReader.Services.Sources;

namespace LupasReader.Services;

public sealed class CbzExportService
{
    private readonly ImageProcessingService _imgProc;

    public CbzExportService(ImageProcessingService imgProc)
    {
        _imgProc = imgProc;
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
        string ext = string.Equals(options.Format, "png", StringComparison.OrdinalIgnoreCase) ? ".png" : ".webp";

        // Calcular rutas internas únicas manteniendo exactamente la estructura de carpetas
        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var tasks = new (int Index, string OutRelPath)[total];

        for (int i = 0; i < total; i++)
        {
            string normalized = source.Pages[i].RelativePath.Replace('\\', '/');
            int dotIdx = normalized.LastIndexOf('.');
            int slashIdx = normalized.LastIndexOf('/');
            string baseName = dotIdx > slashIdx ? normalized[..dotIdx] : normalized;

            string outRel = baseName + ext;
            if (!usedNames.Add(outRel))
            {
                int n = 2;
                while (!usedNames.Add($"{baseName}_{n}{ext}")) n++;
                outRel = $"{baseName}_{n}{ext}";
            }

            tasks[i] = (i, outRel);
        }

        int threads = Math.Clamp(options.Threads, 1, Math.Max(1, Environment.ProcessorCount));
        int completed = 0;
        var zipLock = new SemaphoreSlim(1, 1);

        try
        {
            await using var outStream = new FileStream(options.OutputPath, FileMode.Create, FileAccess.Write, FileShare.None);
            using var archive = new ZipArchive(outStream, ZipArchiveMode.Create, leaveOpen: false);

            var parallelOpts = new ParallelOptions
            {
                MaxDegreeOfParallelism = threads,
                CancellationToken = ct
            };

            await Parallel.ForEachAsync(tasks, parallelOpts, async (item, token) =>
            {
                byte[]? rawBytes = await source.GetPageBytesAsync(item.Index, token).ConfigureAwait(false);
                if (rawBytes is null || rawBytes.Length == 0)
                    throw new InvalidOperationException($"No se pudo leer la página {item.Index + 1}.");

                byte[] converted = _imgProc.ProcessForExport(rawBytes, options);

                await zipLock.WaitAsync(token).ConfigureAwait(false);
                try
                {
                    var entry = archive.CreateEntry(item.OutRelPath, CompressionLevel.NoCompression);
                    await using var es = entry.Open();
                    await es.WriteAsync(converted, token).ConfigureAwait(false);
                }
                finally
                {
                    zipLock.Release();
                }

                int done = Interlocked.Increment(ref completed);
                progress?.Report((done, total));
            }).ConfigureAwait(false);
        }
        catch
        {
            // Eliminar archivo parcial si falla o se cancela
            try
            {
                if (File.Exists(options.OutputPath))
                    File.Delete(options.OutputPath);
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
