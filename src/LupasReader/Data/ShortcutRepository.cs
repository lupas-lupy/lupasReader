using Avalonia.Input;
using LupasReader.Models;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class ShortcutRepository
{
    private readonly AppDatabase _db;

    public ShortcutRepository(AppDatabase db)
    {
        _db = db;
    }

    public Dictionary<(string ActionId, int Slot), ShortcutBinding> LoadOverrides()
    {
        var result = new Dictionary<(string ActionId, int Slot), ShortcutBinding>();
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT ActionId, Slot, Key, Modifiers FROM Shortcuts;";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                string actionId = reader.GetString(0);
                int slot = reader.GetInt32(1);
                string keyStr = reader.GetString(2);
                int modInt = reader.GetInt32(3);

                if (Enum.TryParse<Key>(keyStr, ignoreCase: true, out var key))
                {
                    var binding = new ShortcutBinding(key, (KeyModifiers)modInt).Normalized();
                    result[(actionId, slot)] = binding;
                }
            }
        }
        return result;
    }

    public void SaveOverride(ShortcutAction action, int slot, ShortcutBinding binding)
    {
        var norm = binding.Normalized();
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO Shortcuts (ActionId, Slot, Key, Modifiers)
                VALUES ($actionId, $slot, $key, $modifiers)
                ON CONFLICT(ActionId, Slot) DO UPDATE SET
                    Key = excluded.Key,
                    Modifiers = excluded.Modifiers;
                """;
            cmd.Parameters.AddWithValue("$actionId", action.ToString());
            cmd.Parameters.AddWithValue("$slot", slot);
            cmd.Parameters.AddWithValue("$key", norm.Key.ToString());
            cmd.Parameters.AddWithValue("$modifiers", (int)norm.Modifiers);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteOverride(ShortcutAction action, int slot)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Shortcuts WHERE ActionId = $actionId AND Slot = $slot;";
            cmd.Parameters.AddWithValue("$actionId", action.ToString());
            cmd.Parameters.AddWithValue("$slot", slot);
            cmd.ExecuteNonQuery();
        }
    }

    public void DeleteOverridesForAction(ShortcutAction action)
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Shortcuts WHERE ActionId = $actionId;";
            cmd.Parameters.AddWithValue("$actionId", action.ToString());
            cmd.ExecuteNonQuery();
        }
    }

    public void ApplyChanges(IReadOnlyList<(ShortcutAction Action, int Slot, ShortcutBinding? BindingOrDelete)> changes)
    {
        if (changes.Count == 0) return;
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var tx = conn.BeginTransaction();
            foreach (var (action, slot, bindingOrDelete) in changes)
            {
                if (bindingOrDelete is null)
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = "DELETE FROM Shortcuts WHERE ActionId = $actionId AND Slot = $slot;";
                    cmd.Parameters.AddWithValue("$actionId", action.ToString());
                    cmd.Parameters.AddWithValue("$slot", slot);
                    cmd.ExecuteNonQuery();
                }
                else
                {
                    var norm = bindingOrDelete.Value.Normalized();
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = """
                        INSERT INTO Shortcuts (ActionId, Slot, Key, Modifiers)
                        VALUES ($actionId, $slot, $key, $modifiers)
                        ON CONFLICT(ActionId, Slot) DO UPDATE SET
                            Key = excluded.Key,
                            Modifiers = excluded.Modifiers;
                        """;
                    cmd.Parameters.AddWithValue("$actionId", action.ToString());
                    cmd.Parameters.AddWithValue("$slot", slot);
                    cmd.Parameters.AddWithValue("$key", norm.Key.ToString());
                    cmd.Parameters.AddWithValue("$modifiers", (int)norm.Modifiers);
                    cmd.ExecuteNonQuery();
                }
            }
            tx.Commit();
        }
    }

    public void ResetAll()
    {
        lock (_db.SyncRoot)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Shortcuts;";
            cmd.ExecuteNonQuery();
        }
    }
}
