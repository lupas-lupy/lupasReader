using System.Globalization;
using System.Text.Json;
using LupasReader.Models;
using Microsoft.Data.Sqlite;

namespace LupasReader.Data;

public sealed record EffectPresetEntry(
    long Id,
    string Name,
    ComicImageSettings Settings,
    DateTime UpdatedUtc);

public sealed class EffectPresetRepository
{
    private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = false };
    private readonly AppDatabase _db;
    private readonly object _lock = new();

    public EffectPresetRepository(AppDatabase db)
    {
        _db = db;
    }

    public List<EffectPresetEntry> GetAll()
    {
        var list = new List<EffectPresetEntry>();
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                SELECT Id, Name, SettingsJson, UpdatedUtc
                FROM EffectPresets
                ORDER BY Name COLLATE NOCASE ASC;
                """;
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                var settings = DeserializeSettings(r.GetString(2));
                var updated = DateTime.TryParse(r.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var dt)
                    ? dt : DateTime.UtcNow;
                list.Add(new EffectPresetEntry(r.GetInt64(0), r.GetString(1), settings, updated));
            }
        }
        return list;
    }

    public EffectPresetEntry Save(string name, ComicImageSettings source)
    {
        string trimmed = name.Trim();
        if (string.IsNullOrEmpty(trimmed))
            throw new ArgumentException("Preset name cannot be empty.", nameof(name));

        var sanitized = ExtractFilterPreset(source);
        string json = JsonSerializer.Serialize(sanitized, JsonOpts);
        var now = DateTime.UtcNow;
        string nowStr = now.ToString("O", CultureInfo.InvariantCulture);

        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO EffectPresets (Name, SettingsJson, UpdatedUtc)
                VALUES ($name, $json, $now)
                ON CONFLICT(Name) DO UPDATE SET
                    SettingsJson = excluded.SettingsJson,
                    UpdatedUtc   = excluded.UpdatedUtc;
                SELECT Id FROM EffectPresets WHERE Name = $name;
                """;
            cmd.Parameters.AddWithValue("$name", trimmed);
            cmd.Parameters.AddWithValue("$json", json);
            cmd.Parameters.AddWithValue("$now", nowStr);
            long id = (long)(cmd.ExecuteScalar() ?? 0L);
            return new EffectPresetEntry(id, trimmed, sanitized, now);
        }
    }

    public void Delete(long id)
    {
        lock (_lock)
        {
            using var conn = _db.CreateConnection();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "DELETE FROM EffectPresets WHERE Id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.ExecuteNonQuery();
        }
    }

    public static ComicImageSettings ExtractFilterPreset(ComicImageSettings s) => new()
    {
        Brightness = s.Brightness,
        Contrast = s.Contrast,
        Sharp = s.Sharp,
        Gamma = s.Gamma,
        BlackLevel = s.BlackLevel,
        Exposure = s.Exposure,
        TempOriginal = s.TempOriginal,
        TempIntended = s.TempIntended,
        Saturation = s.Saturation,
        AutoLevels = s.AutoLevels,
        AutoCrop = s.AutoCrop,
        WarmPaperFilter = s.WarmPaperFilter,
        GrayscaleCleanFilter = s.GrayscaleCleanFilter,
        InvertColorsFilter = s.InvertColorsFilter
    };

    private static ComicImageSettings DeserializeSettings(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<ComicImageSettings>(json, JsonOpts) ?? new ComicImageSettings();
        }
        catch
        {
            return new ComicImageSettings();
        }
    }
}
