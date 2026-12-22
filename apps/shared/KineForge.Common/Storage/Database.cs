// SPDX-License-Identifier: Apache-2.0
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace KineForge.Common.Storage;

public sealed record ProfileRow(long Id, string Name, string Json, bool Builtin, DateTime Updated);
public sealed record CalibrationRow(long Id, DateTime Time, string Type, bool Ok, string Message, string Profile);
public sealed record DeviceRow(string Serial, string Joint, string Label, DateTime Updated);

/// <summary>
/// Local SQLite store: profiles, calibration history, preferences, device configurations and
/// diagnostics metadata. Schema upgrades run in order using PRAGMA user_version.
/// </summary>
public sealed class Database : IDisposable
{
    public const int SchemaVersion = 2;
    private readonly SqliteConnection _c;

    public Database(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        _c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        _c.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA foreign_keys=ON;");
        Migrate();
    }

    public int Version => Convert.ToInt32(Scalar("PRAGMA user_version"));

    private void Migrate()
    {
        int v = Version;
        if (v > SchemaVersion)
            throw new InvalidOperationException($"Database schema {v} is newer than this version supports ({SchemaVersion}).");
        using var tx = _c.BeginTransaction();
        if (v < 1)
        {
            Exec(@"CREATE TABLE IF NOT EXISTS profiles(id INTEGER PRIMARY KEY, name TEXT NOT NULL UNIQUE, json TEXT NOT NULL,
                     builtin INTEGER NOT NULL DEFAULT 0, updated TEXT NOT NULL);
                   CREATE TABLE IF NOT EXISTS calibration_history(id INTEGER PRIMARY KEY, time TEXT NOT NULL, type TEXT NOT NULL,
                     ok INTEGER NOT NULL, message TEXT NOT NULL, profile TEXT NOT NULL);
                   CREATE TABLE IF NOT EXISTS preferences(key TEXT PRIMARY KEY, value TEXT NOT NULL);
                   CREATE TABLE IF NOT EXISTS devices(serial TEXT PRIMARY KEY, joint TEXT NOT NULL, label TEXT NOT NULL DEFAULT '',
                     updated TEXT NOT NULL);", tx);
        }
        if (v < 2)
        {
            Exec(@"CREATE TABLE IF NOT EXISTS diagnostics(id INTEGER PRIMARY KEY, time TEXT NOT NULL, kind TEXT NOT NULL, json TEXT NOT NULL);
                   CREATE INDEX IF NOT EXISTS ix_diag_time ON diagnostics(time);", tx);
        }
        Exec($"PRAGMA user_version={SchemaVersion}", tx);
        tx.Commit();
    }

    // ---------------- profiles
    public IReadOnlyList<ProfileRow> Profiles()
    {
        var list = new List<ProfileRow>();
        using var cmd = Cmd("SELECT id,name,json,builtin,updated FROM profiles ORDER BY builtin DESC, name");
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new ProfileRow(r.GetInt64(0), r.GetString(1), r.GetString(2), r.GetInt64(3) != 0, DateTime.Parse(r.GetString(4)).ToUniversalTime()));
        return list;
    }

    public ProfileRow? Profile(string name) => Profiles().FirstOrDefault(p => p.Name == name);

    public void UpsertProfile(string name, string json, bool builtin = false)
    {
        using var cmd = Cmd(@"INSERT INTO profiles(name,json,builtin,updated) VALUES($n,$j,$b,$u)
                              ON CONFLICT(name) DO UPDATE SET json=$j, updated=$u");
        cmd.Parameters.AddWithValue("$n", name);
        cmd.Parameters.AddWithValue("$j", json);
        cmd.Parameters.AddWithValue("$b", builtin ? 1 : 0);
        cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public bool DeleteProfile(string name)
    {
        using var cmd = Cmd("DELETE FROM profiles WHERE name=$n AND builtin=0");
        cmd.Parameters.AddWithValue("$n", name);
        return cmd.ExecuteNonQuery() > 0;
    }

    public bool RenameProfile(string from, string to)
    {
        using var cmd = Cmd("UPDATE profiles SET name=$t, updated=$u WHERE name=$f AND builtin=0");
        cmd.Parameters.AddWithValue("$f", from);
        cmd.Parameters.AddWithValue("$t", to);
        cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
        try { return cmd.ExecuteNonQuery() > 0; }
        catch (SqliteException) { return false; }   // name taken
    }

    // ---------------- calibration history
    public void AddCalibration(string type, bool ok, string message, string profile)
    {
        using var cmd = Cmd("INSERT INTO calibration_history(time,type,ok,message,profile) VALUES($t,$y,$o,$m,$p)");
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("$y", type);
        cmd.Parameters.AddWithValue("$o", ok ? 1 : 0);
        cmd.Parameters.AddWithValue("$m", message);
        cmd.Parameters.AddWithValue("$p", profile);
        cmd.ExecuteNonQuery();
        Exec("DELETE FROM calibration_history WHERE id NOT IN (SELECT id FROM calibration_history ORDER BY id DESC LIMIT 500)");
    }

    public IReadOnlyList<CalibrationRow> CalibrationHistory(int limit = 50)
    {
        var list = new List<CalibrationRow>();
        using var cmd = Cmd("SELECT id,time,type,ok,message,profile FROM calibration_history ORDER BY id DESC LIMIT $l");
        cmd.Parameters.AddWithValue("$l", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new CalibrationRow(r.GetInt64(0), DateTime.Parse(r.GetString(1)).ToUniversalTime(), r.GetString(2), r.GetInt64(3) != 0, r.GetString(4), r.GetString(5)));
        return list;
    }

    // ---------------- preferences
    public string? Pref(string key)
    {
        using var cmd = Cmd("SELECT value FROM preferences WHERE key=$k");
        cmd.Parameters.AddWithValue("$k", key);
        return cmd.ExecuteScalar() as string;
    }

    public void SetPref(string key, string value)
    {
        using var cmd = Cmd("INSERT INTO preferences(key,value) VALUES($k,$v) ON CONFLICT(key) DO UPDATE SET value=$v");
        cmd.Parameters.AddWithValue("$k", key);
        cmd.Parameters.AddWithValue("$v", value);
        cmd.ExecuteNonQuery();
    }

    // ---------------- devices
    public void SetDevice(string serial, string joint, string label = "")
    {
        using var cmd = Cmd(@"INSERT INTO devices(serial,joint,label,updated) VALUES($s,$j,$l,$u)
                              ON CONFLICT(serial) DO UPDATE SET joint=$j, label=$l, updated=$u");
        cmd.Parameters.AddWithValue("$s", serial);
        cmd.Parameters.AddWithValue("$j", joint);
        cmd.Parameters.AddWithValue("$l", label);
        cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("o"));
        cmd.ExecuteNonQuery();
    }

    public IReadOnlyList<DeviceRow> Devices()
    {
        var list = new List<DeviceRow>();
        using var cmd = Cmd("SELECT serial,joint,label,updated FROM devices ORDER BY serial");
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add(new DeviceRow(r.GetString(0), r.GetString(1), r.GetString(2), DateTime.Parse(r.GetString(3)).ToUniversalTime()));
        return list;
    }

    // ---------------- diagnostics metadata (bounded)
    public void AddDiagnostic(string kind, JsonNode json)
    {
        using var cmd = Cmd("INSERT INTO diagnostics(time,kind,json) VALUES($t,$k,$j)");
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.ToString("o"));
        cmd.Parameters.AddWithValue("$k", kind);
        cmd.Parameters.AddWithValue("$j", json.ToJsonString());
        cmd.ExecuteNonQuery();
        Exec("DELETE FROM diagnostics WHERE id NOT IN (SELECT id FROM diagnostics ORDER BY id DESC LIMIT 2000)");
    }

    public IReadOnlyList<(DateTime time, string kind, string json)> Diagnostics(int limit = 100)
    {
        var list = new List<(DateTime, string, string)>();
        using var cmd = Cmd("SELECT time,kind,json FROM diagnostics ORDER BY id DESC LIMIT $l");
        cmd.Parameters.AddWithValue("$l", limit);
        using var r = cmd.ExecuteReader();
        while (r.Read()) list.Add((DateTime.Parse(r.GetString(0)).ToUniversalTime(), r.GetString(1), r.GetString(2)));
        return list;
    }

    /// <summary>Consistent online copy of the database (used by backups).</summary>
    public void BackupTo(string path)
    {
        using var dst = new SqliteConnection($"Data Source={path};Pooling=False");
        dst.Open();
        _c.BackupDatabase(dst);
    }

    private SqliteCommand Cmd(string sql) { var c = _c.CreateCommand(); c.CommandText = sql; return c; }
    private void Exec(string sql, SqliteTransaction? tx = null) { using var c = Cmd(sql); c.Transaction = tx; c.ExecuteNonQuery(); }
    private object? Scalar(string sql) { using var c = Cmd(sql); return c.ExecuteScalar(); }

    public void Dispose() => _c.Dispose();
}
