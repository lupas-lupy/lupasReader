using LupasReader.Data;
using LupasReader.Services;
using Xunit;

namespace LupasReader.Tests;

/// <summary>
/// HIG-01/HIG-02: la purga de thumbnails y los pasos de shutdown ya no
/// tragan excepciones en catch {}; cada fallo queda registrado en el log
/// (o en Trace si no hay LogService).
/// </summary>
public sealed class HigShutdownLoggingTests : IDisposable
{
    private readonly string _tempDir;

    public HigShutdownLoggingTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"LupasReader_HigShutdown_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignorar bloqueos transitorios de SQLite en Windows.
        }
    }

    private (AppDatabase Db, LogService Log) CreateHarness(string dbName)
    {
        var db = new AppDatabase(Path.Combine(_tempDir, dbName));
        var settingsRepo = new SettingsRepository(db);
        var settings = settingsRepo.Load();
        settings.LogFilePath = Path.Combine(_tempDir, $"{dbName}.log");
        return (db, new LogService(settings, settingsRepo));
    }

    private sealed class ThrowingServiceProvider : IServiceProvider, IDisposable
    {
        public object? GetService(Type serviceType) => null;
        public void Dispose() => throw new InvalidOperationException("sp dispose boom");
    }

    [Fact]
    public void RunGuarded_ThrowingStep_LogsError_AndDoesNotPropagate()
    {
        var (_, log) = CreateHarness("guard.db");

        // Con log: registra y no propaga.
        App.RunGuarded("PasoA", () => throw new InvalidOperationException("boom A"), log, source: "Test");
        log.Flush();
        string content = File.ReadAllText(log.GetCurrentLogPath());
        Assert.Contains("PasoA", content);
        Assert.Contains("boom A", content);

        // Sin log: tampoco propaga (fallback Trace).
        App.RunGuarded("PasoB", () => throw new InvalidOperationException("boom B"), log: null);
    }

    [Fact]
    public void RunGuarded_SuccessfulStep_DoesNotLog()
    {
        var (_, log) = CreateHarness("ok.db");

        int calls = 0;
        App.RunGuarded("PasoC", () => calls++, log);
        log.Flush();

        Assert.Equal(1, calls);
        Assert.False(File.Exists(log.GetCurrentLogPath()));
    }

    [Fact]
    public void PurgeThumbnailCache_HappyPath_NoLog_AndLogsOnFailure()
    {
        var (db, log) = CreateHarness("purge.db");
        var repo = new ThumbnailCacheRepository(db);

        // Camino feliz: no lanza ni registra.
        App.PurgeThumbnailCache(repo, log);
        log.Flush();
        Assert.False(File.Exists(log.GetCurrentLogPath()));

        // Forzar fallo: la tabla de caché ya no existe (el repo es sealed,
        // así que romperse la tabla es la forma de ejercitar el catch).
        using (var conn = db.CreateConnection())
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "DROP TABLE ThumbnailCache;";
            cmd.ExecuteNonQuery();
        }

        App.PurgeThumbnailCache(repo, log); // no debe propagar
        log.Flush();
        Assert.Contains("PurgeOrphansNotInLibrary", File.ReadAllText(log.GetCurrentLogPath()));
    }

    [Fact]
    public void DisposeShutdownResources_FailingServiceProvider_LogsAndDoesNotThrow()
    {
        var (_, log) = CreateHarness("sp.db");

        App.DisposeShutdownResources(new ThrowingServiceProvider(), vm: null, singleInstance: null, log);

        log.Flush();
        Assert.Contains("sp dispose boom", File.ReadAllText(log.GetCurrentLogPath()));
    }
}