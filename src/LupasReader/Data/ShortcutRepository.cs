using Avalonia.Input;
using LupasReader.Models;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed class ShortcutRepository
{
    private readonly AppDatabase _db;
    private readonly object _lock = new();

    public ShortcutRepository(AppDatabase db)
    {
        _db = db;
    }

    public Dictionary<(string ActionId, int Slot), ShortcutBinding> LoadOverrides()
    {
        var result = new Dictionary<(string ActionId, int Slot), ShortcutBinding>();
        lock (_lock)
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
        lock (_lock)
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
        lock (_lock)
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
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Shortcuts WHERE ActionId = $actionId;";
            cmd.Parameters.AddWithValue("$actionId", action.ToString());
            cmd.ExecuteNonQuery();
        }
    }

    public void ResetAll()
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM Shortcuts;";
            cmd.ExecuteNonQuery();
        }
    }
}
