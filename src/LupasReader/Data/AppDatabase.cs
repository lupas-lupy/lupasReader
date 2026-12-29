using System.Diagnostics;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class AppDatabase
{
    public string DatabasePath { get; }
    internal string ConnectionString => _connectionString;
    private readonly string _connectionString;

    internal static readonly string PathCollation = OperatingSystem.IsWindows() ? "COLLATE NOCASE" : "";
    internal static readonly string PathWhereClause = OperatingSystem.IsWindows()
        ? "WHERE FilePath = $fp COLLATE NOCASE"
        : "WHERE FilePath = $fp";

    internal static string ResolveCanonicalLibraryPath(SqliteConnection conn, SqliteTransaction? tx, string filePath)
    {
        if (!OperatingSystem.IsWindows())
            return filePath;

        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = "SELECT FilePath FROM Library WHERE FilePath = $fp COLLATE NOCASE LIMIT 1;";
        cmd.Parameters.AddWithValue("$fp", filePath);
        return cmd.ExecuteScalar() as string ?? filePath;
    }

    public AppDatabase(string? customDbPath = null)
    {
        if (!string.IsNullOrWhiteSpace(customDbPath))
        {
            DatabasePath = customDbPath;
        }
        else
        {
            DatabasePath = GetDefaultDatabasePath();
        }

        var dir = Path.GetDirectoryName(DatabasePath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Default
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"[AppDatabase] No se pudo eliminar '{path}': {ex.Message}");
            }
        }
    }

    public SqliteConnection CreateConnection()
    {
        var conn = new SqliteConnection(_connectionString);
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA busy_timeout=5000;";
        cmd.ExecuteNonQuery();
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
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"[AppDatabase] No se pudo leer el tamaño de '{path}': {ex.Message}");
            }
        }
        return totalBytes / (1024.0 * 1024.0);
    }

    public void CompactDatabase()
    {
        using var conn = CreateConnection();
        using var cmd = conn.CreateCommand();
        // DAT-02: en modo WAL el VACUUM vuelca la BD compactada al -wal; el
        // checkpoint TRUNCATE debe ir DESPUÉS para que el WAL se compacte de verdad.
        cmd.CommandText = "VACUUM; PRAGMA wal_checkpoint(TRUNCATE);";
        cmd.ExecuteNonQuery();
    }

    private void Initialize()
    {
        string bookmarkPathCollation = string.IsNullOrEmpty(PathCollation) ? "" : " " + PathCollation;
        using var conn = CreateConnection();
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = $"""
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
                    EbookSettingsJson TEXT NULL,
                    MetadataJson      TEXT NULL,
                    IsFavorite        INTEGER NOT NULL DEFAULT 0,
                    ReadingState      INTEGER NOT NULL DEFAULT 0,
                    CollectionId      INTEGER NULL,
                    LastOpenedUtc     TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS LibraryCollections (
                    Id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name               TEXT NOT NULL COLLATE NOCASE,
                    ParentCollectionId INTEGER NULL,
                    CustomCoverBlob    BLOB NULL,
                    CreatedUtc         TEXT NOT NULL,
                    UpdatedUtc         TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS LibraryTags (
                    Id   INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL UNIQUE COLLATE NOCASE
                );

                CREATE TABLE IF NOT EXISTS LibraryItemTags (
                    FilePath TEXT NOT NULL,
                    TagId    INTEGER NOT NULL,
                    PRIMARY KEY (FilePath, TagId)
                );

                CREATE INDEX IF NOT EXISTS IX_LibraryItemTags_TagId ON LibraryItemTags (TagId);

                CREATE TABLE IF NOT EXISTS SessionTabs (
                    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    OrderIndex   INTEGER NOT NULL,
                    FilePath     TEXT NOT NULL,
                    CurrentPage  INTEGER NOT NULL DEFAULT 0,
                    IsActive     INTEGER NOT NULL DEFAULT 0,
                    AddToLibrary INTEGER NOT NULL DEFAULT 1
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

                CREATE INDEX IF NOT EXISTS IX_EbookBookmarks_FilePath ON EbookBookmarks (FilePath);

                CREATE TABLE IF NOT EXISTS ComicBookmarks (
                    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath   TEXT NOT NULL,
                    PageIndex  INTEGER NOT NULL,
                    Title      TEXT NOT NULL,
                    CreatedUtc TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_ComicBookmarks_FilePath ON ComicBookmarks (FilePath);

                CREATE TABLE IF NOT EXISTS EffectPresets (
                    Id           INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name         TEXT NOT NULL UNIQUE COLLATE NOCASE,
                    SettingsJson TEXT NOT NULL,
                    UpdatedUtc   TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS EbookHighlights (
                    Id            INTEGER PRIMARY KEY AUTOINCREMENT,
                    FilePath      TEXT NOT NULL,
                    ChapterIndex  INTEGER NOT NULL,
                    BlockIndex    INTEGER NOT NULL,
                    EndBlockIndex INTEGER NOT NULL DEFAULT -1,
                    StartChar     INTEGER NOT NULL,
                    EndChar       INTEGER NOT NULL,
                    ColorHex      TEXT NOT NULL,
                    SelectedText  TEXT NOT NULL,
                    Note          TEXT NOT NULL DEFAULT '',
                    CreatedUtc    TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_EbookHighlights_FilePath ON EbookHighlights (FilePath);

                CREATE TABLE IF NOT EXISTS ExplorerCovers (
                    FilePath      TEXT PRIMARY KEY,
                    FolderPath    TEXT NOT NULL,
                    FileSize      INTEGER NOT NULL,
                    ModifiedTicks INTEGER NOT NULL,
                    CoverBlob     BLOB NOT NULL,
                    UpdatedUtc    TEXT NOT NULL
                );

                CREATE INDEX IF NOT EXISTS IX_ExplorerCovers_Folder ON ExplorerCovers (FolderPath);
                CREATE INDEX IF NOT EXISTS IX_ExplorerCovers_UpdatedUtc ON ExplorerCovers (UpdatedUtc);

                CREATE TABLE IF NOT EXISTS ExplorerBookmarks (
                    Id         INTEGER PRIMARY KEY AUTOINCREMENT,
                    FolderPath TEXT NOT NULL UNIQUE{bookmarkPathCollation},
                    Comment    TEXT NOT NULL DEFAULT '',
                    CreatedUtc TEXT NOT NULL
                );

                CREATE TABLE IF NOT EXISTS Shortcuts (
                    ActionId  TEXT NOT NULL,
                    Slot      INTEGER NOT NULL DEFAULT 0,
                    Key       TEXT NOT NULL,
                    Modifiers INTEGER NOT NULL DEFAULT 0,
                    PRIMARY KEY (ActionId, Slot)
                );
                """;
            cmd.ExecuteNonQuery();
        }

        EnsureColumnExists(conn, "Library", "MetadataJson", "TEXT NULL");
        EnsureColumnExists(conn, "Library", "EbookSettingsJson", "TEXT NULL");
        EnsureColumnExists(conn, "Library", "IsFavorite", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Library", "ReadingState", "INTEGER NOT NULL DEFAULT 0");
        EnsureColumnExists(conn, "Library", "CollectionId", "INTEGER NULL");
        EnsureColumnExists(conn, "SessionTabs", "AddToLibrary", "INTEGER NOT NULL DEFAULT 1");
        EnsureColumnExists(conn, "EbookHighlights", "EndBlockIndex", "INTEGER NOT NULL DEFAULT -1");
        MigrateLibraryCollectionsIfNeeded(conn);
        EnsurePathIndexes(conn);
    }

    private static void EnsurePathIndexes(SqliteConnection conn)
    {
        // DAT-01: índices sobre columnas AÑADIDAS por migración (CollectionId,
        // ParentCollectionId). Deben crearse sólo después de EnsureColumnExists y
        // MigrateLibraryCollectionsIfNeeded; en BDs legacy el CREATE INDEX prematuro
        // abortaba el lote DDL completo y dejaba la app sin arrancar.
        using (var migrated = conn.CreateCommand())
        {
            migrated.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_Library_CollectionId ON Library (CollectionId);
                CREATE INDEX IF NOT EXISTS IX_LibraryCollections_ParentCollectionId ON LibraryCollections (ParentCollectionId);
                """;
            migrated.ExecuteNonQuery();
        }

        using var cmd = conn.CreateCommand();
        cmd.CommandText = OperatingSystem.IsWindows()
            ? """
                CREATE INDEX IF NOT EXISTS IX_Library_FilePath_NoCase ON Library (FilePath COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS IX_LibraryItemTags_FilePath_NoCase ON LibraryItemTags (FilePath COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS IX_ThumbnailCache_FilePath_NoCase ON ThumbnailCache (FilePath COLLATE NOCASE, PageIndex);
                CREATE INDEX IF NOT EXISTS IX_EbookBookmarks_FilePath_NoCase ON EbookBookmarks (FilePath COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS IX_ComicBookmarks_FilePath_NoCase ON ComicBookmarks (FilePath COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS IX_EbookHighlights_FilePath_NoCase ON EbookHighlights (FilePath COLLATE NOCASE);
                CREATE INDEX IF NOT EXISTS IX_ExplorerCovers_FilePath_NoCase ON ExplorerCovers (FilePath COLLATE NOCASE);
                """
            : """
                CREATE INDEX IF NOT EXISTS IX_EbookBookmarks_FilePath ON EbookBookmarks (FilePath);
                CREATE INDEX IF NOT EXISTS IX_ComicBookmarks_FilePath ON ComicBookmarks (FilePath);
                CREATE INDEX IF NOT EXISTS IX_EbookHighlights_FilePath ON EbookHighlights (FilePath);
                """;
        cmd.ExecuteNonQuery();
    }

    private static void MigrateLibraryCollectionsIfNeeded(SqliteConnection conn)
    {
        string? createSql = null;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText = "SELECT sql FROM sqlite_master WHERE type='table' AND name='LibraryCollections';";
            createSql = cmd.ExecuteScalar() as string;
        }

        if (!string.IsNullOrEmpty(createSql) &&
            (createSql.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase) ||
             !createSql.Contains("ParentCollectionId", StringComparison.OrdinalIgnoreCase)))
        {
            bool hasParent = createSql.Contains("ParentCollectionId", StringComparison.OrdinalIgnoreCase);
            using var tx = conn.BeginTransaction();
            using (var cmd = conn.CreateCommand())
            {
                cmd.Transaction = tx;
                cmd.CommandText = $"""
                    CREATE TABLE LibraryCollections_new (
                        Id                 INTEGER PRIMARY KEY AUTOINCREMENT,
                        Name               TEXT NOT NULL COLLATE NOCASE,
                        ParentCollectionId INTEGER NULL,
                        CustomCoverBlob    BLOB NULL,
                        CreatedUtc         TEXT NOT NULL,
                        UpdatedUtc         TEXT NOT NULL
                    );
                    INSERT INTO LibraryCollections_new (Id, Name, ParentCollectionId, CustomCoverBlob, CreatedUtc, UpdatedUtc)
                    SELECT Id, Name, {(hasParent ? "ParentCollectionId" : "NULL")}, CustomCoverBlob, CreatedUtc, UpdatedUtc
                    FROM LibraryCollections;
                    DROP TABLE LibraryCollections;
                    ALTER TABLE LibraryCollections_new RENAME TO LibraryCollections;
                    """;
                cmd.ExecuteNonQuery();
            }
            tx.Commit();
        }

        // DAT-01/DAT-17: los índices de LibraryCollections se crean (o RECREAN tras
        // el DROP+RENAME de la migración, que los destruye) dentro de una
        // transacción, sólo cuando la tabla ya tiene su esquema final.
        using (var idxTx = conn.BeginTransaction())
        using (var idxCmd = conn.CreateCommand())
        {
            idxCmd.Transaction = idxTx;
            idxCmd.CommandText = """
                CREATE INDEX IF NOT EXISTS IX_LibraryCollections_ParentCollectionId ON LibraryCollections (ParentCollectionId);
                CREATE UNIQUE INDEX IF NOT EXISTS UX_LibraryCollections_Parent_Name
                ON LibraryCollections (COALESCE(ParentCollectionId, 0), Name COLLATE NOCASE);
                """;
            idxCmd.ExecuteNonQuery();
            idxTx.Commit();
        }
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
