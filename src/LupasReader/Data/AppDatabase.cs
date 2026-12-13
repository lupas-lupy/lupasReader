using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class AppDatabase
{
    public string DatabasePath { get; }
    private readonly string _connectionString;

    public AppDatabase(string? customDbPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customDbPath))
        {
            DatabasePath = customDbPath;
        }
        else
        {
            DatabasePath = GetDefaultDatabasePath();
            Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        }

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        Initialize();
    }

    public static string GetDefaultDatabasePath()
    {
        var appData = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "LupasReader");
        return Path.Combine(appData, "lupas_reader.db");
    }

    public static void DeleteDatabaseFiles(string? dbPath = null)
    {
        var target = string.IsNullOrWhiteSpace(dbPath) ? GetDefaultDatabasePath() : dbPath;
        SqliteConnection.ClearAllPools();
        foreach (var path in new[] { target, target + "-wal", target + "-shm" })
        {
            try
            {
                if (File.Exists(path))
                    File.Delete(path);
            }
            catch { }
        }
    }

    public SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        return conn;
    }

    public double GetDatabaseSizeMb()
    {
        long totalBytes = 0;
        foreach (var path in new[] { DatabasePath, DatabasePath + "-wal", DatabasePath + "-shm" })
        {
            try
            {
                if (File.Exists(path))
                    totalBytes += new FileInfo(path).Length;
            }
            catch { }
        }
        return totalBytes / (1024.0 * 1024.0);
    }

    public void CompactDatabase()
    {
        using var conn = CreateConnection();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA wal_checkpoint(TRUNCATE); VACUUM;";
        cmd.ExecuteNonQuery();
    }

    private void Initialize()
    {
        using var conn = CreateConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = """
                PRAGMA journal_mode=WAL;

                CREATE TABLE IF NOT EXISTS Settings (
                    Key   TEXT PRIMARY KEY,
                    Value TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Library (
                    FilePath          TEXT PRIMARY KEY,
                    CurrentPage       INTEGER NOT NULL DEFAULT 0,
                    TotalPages        INTEGER NOT NULL DEFAULT 0,
                    CoverBlob         BLOB NULL,
                    ImageSettingsJson TEXT NULL,
                    MetadataJson      TEXT NULL,
                    LastOpenedUtc     TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS SessionTabs (
                    Id          INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderIndex  INTEGER NOT NULL,
                    FilePath    TEXT NOT NULL,
                    CurrentPage INTEGER NOT NULL DEFAULT 0,
                    IsActive    INTEGER NOT NULL DEFAULT 0
                );

                CREATE TABLE IF NOT EXISTS ThumbnailCache (
                    FilePath  TEXT NOT NULL,
                    PageIndex INTEGER NOT NULL,
                    ThumbBlob BLOB NOT NULL,
                    PRIMARY KEY (FilePath, PageIndex)
                );

                CREATE TABLE IF NOT EXISTS EbookBookmarks (
                    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath      TEXT NOT NULL,
                    ChapterIndex  INTEGER NOT NULL,
                    PageInChapter INTEGER NOT NULL DEFAULT 0,
                    Title         TEXT NOT NULL,
                    CreatedUtc    TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ComicBookmarks (
                    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath   TEXT NOT NULL,
                    PageIndex  INTEGER NOT NULL,
                    Title      TEXT NOT NULL,
                    CreatedUtc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS EffectPresets (
                    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name         TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    SettingsJson TEXT NOT NULL,
                    UpdatedUtc   TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS EbookHighlights (
                    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath     TEXT NOT NULL,
                    ChapterIndex INTEGER NOT NULL,
                    BlockIndex   INTEGER NOT NULL,
                    StartChar    INTEGER NOT NULL,
                    EndChar      INTEGER NOT NULL,
                    ColorHex     TEXT NOT NULL,
                    SelectedText TEXT NOT NULL,
                    Note         TEXT NOT NULL DEFAULT '',
                    CreatedUtc   TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS ExplorerCovers (
                    FilePath      TEXT PRIMARY KEY,
                    FolderPath    TEXT NOT NULL,
                    FileSize      INTEGER NOT NULL,
                    ModifiedTicks INTEGER NOT NULL,
                    CoverBlob     BLOB NOT NULL,
                    UpdatedUtc    TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_ExplorerCovers_Folder ON ExplorerCovers (FolderPath);

                CREATE TABLE IF NOT EXISTS ExplorerBookmarks (
                    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    FolderPath TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    Comment    TEXT NOT NULL DEFAULT '',
                    CreatedUtc TEXT NOT NULL
                );
                """;
            cmd.ExecuteNonQuery();
        }

        EnsureColumnExists(conn, "Library", "MetadataJson", "TEXT NULL");
    }

    private static void EnsureColumnExists(SqliteConnection conn, string table, string column, string definition)
    {
        using var check = conn.CreateCommand();
        check.CommandText = $"PRAGMA table_info({table});";
        using var reader = check.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), column, StringComparison.OrdinalIgnoreCase))
                return;
        }

        using var alter = conn.CreateCommand();
        alter.CommandText = $"ALTER TABLE {table} ADD COLUMN {column} {definition};";
        alter.ExecuteNonQuery();
    }
}
