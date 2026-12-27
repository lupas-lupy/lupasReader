using System.Globalization;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed record EbookBookmarkEntry(
    long Id,
    string FilePath,
    int ChapterIndex,
    int PageInChapter,
    string Title,
    DateTime CreatedUtc);

public sealed record ComicBookmarkEntry(
    long Id,
    string FilePath,
    int PageIndex,
    string Title,
    DateTime CreatedUtc);

public sealed record EbookHighlightEntry(
    long Id,
    string FilePath,
    int ChapterIndex,
    int BlockIndex,
    int StartChar,
    int EndChar,
    string ColorHex,
    string SelectedText,
    string Note,
    DateTime CreatedUtc,
    int EndBlockIndex = -1)
{
    public int EffectiveEndBlockIndex => EndBlockIndex >= BlockIndex ? EndBlockIndex : BlockIndex;
    public bool IsMultiBlock => EffectiveEndBlockIndex > BlockIndex;
}

public sealed class EbookAnnotationRepository
{
    private readonly AppDatabase _db;

    public EbookAnnotationRepository(AppDatabase db)
    {
        _db = db;
    }

    public List<EbookBookmarkEntry> GetBookmarks(string filePath)
    {
        var list = new List<EbookBookmarkEntry>();
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT Id, FilePath, ChapterIndex, PageInChapter, Title, CreatedUtc
                FROM EbookBookmarks
                WHERE FilePath = $fp {AppDatabase.PathCollation}
                ORDER BY ChapterIndex ASC, PageInChapter ASC, Id ASC;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new EbookBookmarkEntry(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetInt32(2),
                    r.GetInt32(3),
                    r.GetString(4),
                    DateTime.TryParse(r.GetString(5), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                        ? dt : DateTime.UtcNow));
            }
        }
        return list;
    }

    public EbookBookmarkEntry AddBookmark(string filePath, int chapterIndex, int pageInChapter, string title)
    {
        var now = DateTime.UtcNow;
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            string canonicalPath = AppDatabase.ResolveCanonicalLibraryPath(conn, null, filePath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO EbookBookmarks (FilePath, ChapterIndex, PageInChapter, Title, CreatedUtc)
                VALUES ($fp, $ch, $pg, $title, $now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$fp", canonicalPath);
            cmd.Parameters.AddWithValue("$ch", chapterIndex);
            cmd.Parameters.AddWithValue("$pg", pageInChapter);
            cmd.Parameters.AddWithValue("$title", title);
            cmd.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            long id = (long)(cmd.ExecuteScalar() ?? 0L);
            return new EbookBookmarkEntry(id, canonicalPath, chapterIndex, pageInChapter, title, now);
        }
    }

    public void DeleteBookmark(long id)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM EbookBookmarks WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public List<EbookHighlightEntry> GetHighlights(string filePath)
    {
        var list = new List<EbookHighlightEntry>();
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT Id, FilePath, ChapterIndex, BlockIndex, StartChar, EndChar, ColorHex, SelectedText, Note, CreatedUtc, EndBlockIndex
                FROM EbookHighlights
                WHERE FilePath = $fp {AppDatabase.PathCollation}
                ORDER BY ChapterIndex ASC, BlockIndex ASC, StartChar ASC, Id ASC;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                int blockIndex = r.GetInt32(3);
                int endBlockIndex = r.IsDBNull(10) ? -1 : r.GetInt32(10);
                if (endBlockIndex < blockIndex) endBlockIndex = blockIndex;
                list.Add(new EbookHighlightEntry(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetInt32(2),
                    blockIndex,
                    r.GetInt32(4),
                    r.GetInt32(5),
                    r.GetString(6),
                    r.GetString(7),
                    r.GetString(8),
                    DateTime.TryParse(r.GetString(9), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                        ? dt : DateTime.UtcNow,
                    endBlockIndex));
            }
        }
        return list;
    }

    public EbookHighlightEntry AddHighlight(
        string filePath,
        int chapterIndex,
        int blockIndex,
        int startChar,
        int endChar,
        string colorHex,
        string selectedText,
        string note,
        int endBlockIndex = -1)
    {
        int normalizedEndBlock = endBlockIndex >= blockIndex ? endBlockIndex : blockIndex;
        var now = DateTime.UtcNow;
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            string canonicalPath = AppDatabase.ResolveCanonicalLibraryPath(conn, null, filePath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO EbookHighlights (FilePath, ChapterIndex, BlockIndex, EndBlockIndex, StartChar, EndChar, ColorHex, SelectedText, Note, CreatedUtc)
                VALUES ($fp, $ch, $blk, $endBlk, $s, $e, $col, $txt, $note, $now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$fp", canonicalPath);
            cmd.Parameters.AddWithValue("$ch", chapterIndex);
            cmd.Parameters.AddWithValue("$blk", blockIndex);
            cmd.Parameters.AddWithValue("$endBlk", normalizedEndBlock);
            cmd.Parameters.AddWithValue("$s", startChar);
            cmd.Parameters.AddWithValue("$e", endChar);
            cmd.Parameters.AddWithValue("$col", colorHex);
            cmd.Parameters.AddWithValue("$txt", selectedText);
            cmd.Parameters.AddWithValue("$note", note);
            cmd.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            long id = (long)(cmd.ExecuteScalar() ?? 0L);
            return new EbookHighlightEntry(id, canonicalPath, chapterIndex, blockIndex, startChar, endChar, colorHex, selectedText, note, now, normalizedEndBlock);
        }
    }

    public void UpdateHighlightNote(long id, string note)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "UPDATE EbookHighlights SET Note = $note WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$note", note);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteHighlight(long id)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM EbookHighlights WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public List<ComicBookmarkEntry> GetComicBookmarks(string filePath)
    {
        var list = new List<ComicBookmarkEntry>();
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = $"""
                SELECT Id, FilePath, PageIndex, Title, CreatedUtc
                FROM ComicBookmarks
                WHERE FilePath = $fp {AppDatabase.PathCollation}
                ORDER BY PageIndex ASC, Id ASC;
                """;
            cmd.Parameters.AddWithValue("$fp", filePath);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new ComicBookmarkEntry(
                    r.GetInt64(0),
                    r.GetString(1),
                    r.GetInt32(2),
                    r.GetString(3),
                    DateTime.TryParse(r.GetString(4), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                        ? dt : DateTime.UtcNow));
            }
        }
        return list;
    }

    public ComicBookmarkEntry AddComicBookmark(string filePath, int pageIndex, string title)
    {
        var now = DateTime.UtcNow;
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            string canonicalPath = AppDatabase.ResolveCanonicalLibraryPath(conn, null, filePath);
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO ComicBookmarks (FilePath, PageIndex, Title, CreatedUtc)
                VALUES ($fp, $pi, $title, $now);
                SELECT last_insert_rowid();
                """;
            cmd.Parameters.AddWithValue("$fp", canonicalPath);
            cmd.Parameters.AddWithValue("$pi", pageIndex);
            cmd.Parameters.AddWithValue("$title", title);
            cmd.Parameters.AddWithValue("$now", now.ToString("O", CultureInfo.InvariantCulture));
            long id = (long)(cmd.ExecuteScalar() ?? 0L);
            return new ComicBookmarkEntry(id, canonicalPath, pageIndex, title, now);
        }
    }

    public void DeleteComicBookmark(long id)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM ComicBookmarks WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }
}
