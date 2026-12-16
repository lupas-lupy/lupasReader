using LupasReader.Models;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class SessionRepository
{
    private readonly AppDatabase _db;
    private readonly object _lock = new();

    public SessionRepository(AppDatabase db)
    {
        _db = db;
    }

    public List<SessionTabEntry> GetTabs()
    {
        var list = new List<SessionTabEntry>();
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT OrderIndex, FilePath, CurrentPage, IsActive, AddToLibrary
                FROM SessionTabs
                ORDER BY OrderIndex ASC;
                """;
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                list.Add(new SessionTabEntry
                {
                    OrderIndex = reader.GetInt32(0),
                    FilePath = reader.GetString(1),
                    CurrentPage = reader.GetInt32(2),
                    IsActive = reader.GetInt32(3) != 0,
                    AddToLibrary = reader.IsDBNull(4) || reader.GetInt32(4) != 0
                });
            }
        }
        return list;
    }

    public void SaveTabs(IReadOnlyList<SessionTabEntry> tabs)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();

            using (var del = conn.CreateCommand())
            {
                del.Transaction = tx;
                del.CommandText = "DELETE FROM SessionTabs;";
                del.ExecuteNonQuery();
            }

            if (tabs.Count > 0)
            {
                using var ins = conn.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = """
                    INSERT INTO SessionTabs (OrderIndex, FilePath, CurrentPage, IsActive, AddToLibrary)
                    VALUES ($idx, $fp, $page, $act, $addLib);
                    """;
                var pIdx = ins.Parameters.Add("$idx", SqliteType.Integer);
                var pFp = ins.Parameters.Add("$fp", SqliteType.Text);
                var pPage = ins.Parameters.Add("$page", SqliteType.Integer);
                var pAct = ins.Parameters.Add("$act", SqliteType.Integer);
                var pAddLib = ins.Parameters.Add("$addLib", SqliteType.Integer);

                for (int i = 0; i < tabs.Count; i++)
                {
                    pIdx.Value = i;
                    pFp.Value = tabs[i].FilePath;
                    pPage.Value = tabs[i].CurrentPage;
                    pAct.Value = tabs[i].IsActive ? 1 : 0;
                    pAddLib.Value = tabs[i].AddToLibrary ? 1 : 0;
                    ins.ExecuteNonQuery();
                }
            }

            tx.Commit();
        }
    }
}
