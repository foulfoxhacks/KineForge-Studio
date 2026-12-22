// SPDX-License-Identifier: Apache-2.0
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;

namespace KineForge.Common.Storage;

public sealed record MigrationReport(bool Attempted, bool Ok, string Source, string Destination, string? BackupZip,
    int Profiles, int CalibrationRows, int Recordings, IReadOnlyList<string> Messages)
{
    public static readonly MigrationReport NotNeeded = new(false, true, "", "", null, 0, 0, 0, Array.Empty<string>());
    public string Summary => !Attempted ? "No FullBody Studio data to migrate."
        : Ok ? $"Imported {Profiles} profile(s), {CalibrationRows} calibration record(s) and {Recordings} recording(s) from FullBody Studio. The original data was left untouched."
        : "FullBody Studio data could not be imported: " + string.Join("; ", Messages) + " The original data was left untouched.";
}

/// <summary>
/// One-time import of a FullBody Studio data directory (docs/migration.md).
/// Order: back up, copy to a staging folder, validate the copy, then move it into place.
/// The legacy directory is only ever read; nothing in it is changed or deleted.
/// </summary>
public static class LegacyMigration
{
    public const int FormatVersion = 1;
    public const string LegacyDatabaseName = "fullbodystudio.db";
    private static readonly string[] JsonFiles = { "settings.json", "discord.json", "active-profile.json" };
    private static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };

    /// <summary>
    /// The directory to import, or null. An explicit KINEFORGE_DATA_DIR / test override never pulls in
    /// the user's real legacy data; only the default location (or an in-place FBS_DATA_DIR) does.
    /// </summary>
    public static string? FindSource(string dataDir, bool isDefaultLocation)
    {
        if (File.Exists(Path.Combine(dataDir, AppPaths.DatabaseName))) return null;
        if (File.Exists(Path.Combine(dataDir, LegacyDatabaseName))) return dataDir;
        if (!isDefaultLocation) return null;
        var legacy = AppPaths.LegacyDefaultDir;
        return File.Exists(Path.Combine(legacy, LegacyDatabaseName)) ? legacy : null;
    }

    public static MigrationReport RunIfNeeded(string dataDir, bool isDefaultLocation)
    {
        var src = FindSource(dataDir, isDefaultLocation);
        return src == null ? MigrationReport.NotNeeded : Run(src, dataDir);
    }

    public static MigrationReport Run(string source, string dataDir)
    {
        var log = new List<string>();
        string? zip = null;
        int profiles = 0, calibrations = 0, recordings = 0;
        var staging = Path.Combine(dataDir, "migration-staging");
        try
        {
            if (!File.Exists(Path.Combine(source, LegacyDatabaseName))) throw new InvalidDataException(LegacyDatabaseName + " not found");
            Directory.CreateDirectory(Path.Combine(dataDir, "backups"));
            zip = Path.Combine(dataDir, "backups", $"fullbodystudio-before-migration-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
            BackupTo(source, dataDir, zip);

            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging);
            foreach (var suffix in new[] { "", "-wal", "-shm" })
            {
                var f = Path.Combine(source, LegacyDatabaseName + suffix);
                if (File.Exists(f)) CopyShared(f, Path.Combine(staging, AppPaths.DatabaseName + suffix));
            }
            CheckIntegrity(Path.Combine(staging, AppPaths.DatabaseName));
            using (var db = new Database(Path.Combine(staging, AppPaths.DatabaseName)))   // also upgrades the schema
            {
                foreach (var p in db.Profiles())
                {
                    try
                    {
                        var j = ProfileDocument.Load(p.Json);
                        db.UpsertProfile(p.Name, j.ToJsonString(), p.Builtin);
                        profiles++;
                    }
                    catch (InvalidDataException e) { log.Add($"Profile '{p.Name}' kept but not valid: {e.Message}"); }
                }
                calibrations = db.CalibrationHistory(int.MaxValue).Count;
            }
            foreach (var name in JsonFiles)
            {
                var f = Path.Combine(source, name);
                if (!File.Exists(f)) continue;
                try
                {
                    if (JsonNode.Parse(File.ReadAllText(f)) is not JsonObject) throw new JsonException("not a JSON object");
                    File.Copy(f, Path.Combine(staging, name));
                }
                catch (JsonException e) { log.Add($"{name} is not valid JSON and was skipped ({e.Message})"); }
            }

            // Validated: move into place. The database goes last because it marks the import as done.
            if (!SamePath(source, dataDir))
            {
                foreach (var folder in new[] { "recordings", "plugins", "backups" })
                {
                    var from = Path.Combine(source, folder);
                    if (!Directory.Exists(from)) continue;
                    int n = CopyTree(from, Path.Combine(dataDir, folder));
                    if (folder == "recordings") recordings = n;
                }
                foreach (var name in JsonFiles)
                    if (File.Exists(Path.Combine(staging, name))) File.Move(Path.Combine(staging, name), Path.Combine(dataDir, name), true);
            }
            else if (Directory.Exists(Path.Combine(source, "recordings")))
                recordings = Directory.GetFiles(Path.Combine(source, "recordings"), "*.fbsrec").Length;
            foreach (var suffix in new[] { "-wal", "-shm", "" })
            {
                var f = Path.Combine(staging, AppPaths.DatabaseName + suffix);
                if (File.Exists(f)) File.Move(f, Path.Combine(dataDir, AppPaths.DatabaseName + suffix), true);
            }
            var ok = new MigrationReport(true, true, source, dataDir, zip, profiles, calibrations, recordings, log);
            WriteReport(ok, dataDir);
            return ok;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or SqliteException or InvalidOperationException)
        {
            log.Add(e.Message);
            var failed = new MigrationReport(true, false, source, dataDir, zip, 0, 0, 0, log);
            try { WriteReport(failed, dataDir); } catch (IOException) { }
            return failed;
        }
        finally
        {
            try { if (Directory.Exists(staging)) Directory.Delete(staging, true); } catch (IOException) { }
        }
    }

    public static string ReportPath(string dataDir) => Path.Combine(dataDir, "migration.json");

    private static void WriteReport(MigrationReport r, string dataDir)
    {
        var j = new JsonObject
        {
            ["formatVersion"] = FormatVersion, ["time"] = DateTime.UtcNow.ToString("o"), ["ok"] = r.Ok,
            ["source"] = r.Source, ["backup"] = r.BackupZip, ["profiles"] = r.Profiles,
            ["calibrationRecords"] = r.CalibrationRows, ["recordings"] = r.Recordings,
            ["messages"] = new JsonArray(r.Messages.Select(m => (JsonNode)m).ToArray()),
        };
        File.WriteAllText(ReportPath(dataDir), j.ToJsonString(Pretty));
    }

    private static void BackupTo(string source, string dataDir, string zipPath)
    {
        using var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create);
        foreach (var f in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(source, f).Replace('\\', '/');
            // Logs and recordings are not altered by the import; recordings can be large and are copied as files.
            if (rel.StartsWith("logs/") || rel.StartsWith("recordings/") || rel.StartsWith("backups/") || rel.StartsWith("migration-staging/")) continue;
            var entry = zip.CreateEntry(rel, CompressionLevel.Fastest);
            using var dst = entry.Open();
            using var src = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            src.CopyTo(dst);
        }
    }

    private static void CheckIntegrity(string db)
    {
        using var c = new SqliteConnection($"Data Source={db};Pooling=False");
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "PRAGMA integrity_check";
        if (cmd.ExecuteScalar() as string != "ok") throw new InvalidDataException("the database failed its integrity check");
    }

    private static int CopyTree(string from, string to)
    {
        int n = 0;
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var dst = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            if (File.Exists(dst)) continue;   // never overwrite newer data
            CopyShared(f, dst);
            n++;
        }
        return n;
    }

    private static void CopyShared(string from, string to)
    {
        using var s = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var d = File.Create(to);
        s.CopyTo(d);
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
}
