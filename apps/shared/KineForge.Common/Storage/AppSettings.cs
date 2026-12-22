// SPDX-License-Identifier: Apache-2.0
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace KineForge.Common.Storage;

/// <summary>Application settings (schemas/app-settings.schema.json), versioned with migration.</summary>
public sealed class AppSettings
{
    public const int CurrentSchema = 2;
    public int SchemaVersion { get; set; } = CurrentSchema;
    public bool FirstRunCompleted { get; set; }
    public bool StartWithWindows { get; set; }
    public bool StartMinimized { get; set; }
    public bool AutoStartEngine { get; set; } = true;
    public bool StopEngineOnExit { get; set; } = true;
    public string ActiveProfile { get; set; } = "Default";
    public CameraSettings Camera { get; set; } = new();
    public bool DiscordEnabled { get; set; }
    public bool TelemetryEnabled { get; set; }   // there is no telemetry; kept false and documented
    public List<string> EnabledPlugins { get; set; } = new();
    public Dictionary<string, List<string>> PluginGrants { get; set; } = new();

    public sealed class CameraSettings
    {
        public int Index { get; set; }
        public int Width { get; set; } = 640;
        public int Height { get; set; } = 480;
        public int Fps { get; set; } = 30;
        public bool Gpu { get; set; }
        public bool Mirror { get; set; }
        public bool Preview { get; set; }
        public bool AutoStart { get; set; }
    }

    private static readonly JsonSerializerOptions Opts = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    /// <summary>v1 used "autoStart" (bool) and "cameraIndex"; v2 nests camera settings.</summary>
    public static int Migrate(JsonObject j)
    {
        int v = j["schemaVersion"]?.GetValue<int>() ?? 1;
        if (v < 2)
        {
            if (j["autoStart"] is { } a) { j["autoStartEngine"] = a.DeepClone(); j.Remove("autoStart"); }
            if (j["cameraIndex"] is { } ci)
            {
                var cam = j["camera"] as JsonObject ?? new JsonObject();
                cam["index"] = ci.DeepClone();
                j["camera"] = cam;
                j.Remove("cameraIndex");
            }
        }
        j["schemaVersion"] = CurrentSchema;
        return v;
    }

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path)) return new AppSettings();
        try
        {
            var node = JsonNode.Parse(File.ReadAllText(path)) as JsonObject;
            if (node == null) return new AppSettings();
            Migrate(node);
            return node.Deserialize<AppSettings>(Opts) ?? new AppSettings();
        }
        catch (Exception)
        {
            // Corrupt settings: keep a copy for diagnosis, start from defaults.
            try { File.Copy(path, path + ".corrupt", true); } catch { }
            return new AppSettings();
        }
    }

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, path, true);   // atomic replace
    }

    // ---------------- backup / restore of all user settings
    public static string Backup(Database db, string destinationZip)
    {
        var staging = Path.Combine(Path.GetTempPath(), "kf_backup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            db.BackupTo(Path.Combine(staging, "kineforge.db"));
            foreach (var f in new[] { AppPaths.SettingsFile, AppPaths.DiscordSettingsFile, AppPaths.ActiveProfileFile })
                if (File.Exists(f)) File.Copy(f, Path.Combine(staging, Path.GetFileName(f)));
            File.WriteAllText(Path.Combine(staging, "backup.json"),
                new JsonObject { ["format"] = "kineforge-backup", ["version"] = 1, ["created"] = DateTime.UtcNow.ToString("o") }.ToJsonString());
            if (File.Exists(destinationZip)) File.Delete(destinationZip);
            ZipFile.CreateFromDirectory(staging, destinationZip);
            return destinationZip;
        }
        finally { try { Directory.Delete(staging, true); } catch { } }
    }

    /// <summary>Validates a backup and stages it to be restored; files are replaced on the next start.</summary>
    public static void Restore(string zipPath, string dataDir)
    {
        using var zip = ZipFile.OpenRead(zipPath);
        var meta = zip.GetEntry("backup.json") ?? throw new InvalidDataException("Not a KineForge backup (backup.json missing)");
        using (var s = meta.Open())
        {
            var j = JsonNode.Parse(s);
            if (j?["format"]?.GetValue<string>() is not ("kineforge-backup" or "fullbodystudio-backup")) throw new InvalidDataException("Unknown backup format");
        }
        var allowed = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            { "kineforge.db", LegacyMigration.LegacyDatabaseName, "settings.json", "discord.json", "active-profile.json" };
        var pending = Path.Combine(dataDir, "restore-pending");
        if (Directory.Exists(pending)) Directory.Delete(pending, true);
        Directory.CreateDirectory(pending);
        foreach (var e in zip.Entries)
            if (allowed.Contains(e.FullName)) e.ExtractToFile(Path.Combine(pending, e.FullName.Equals(LegacyMigration.LegacyDatabaseName, StringComparison.OrdinalIgnoreCase) ? AppPaths.DatabaseName : e.FullName), true);   // no path traversal: names whitelisted
    }

    /// <summary>Called at startup before the database is opened.</summary>
    public static bool ApplyPendingRestore(string dataDir)
    {
        var pending = Path.Combine(dataDir, "restore-pending");
        if (!Directory.Exists(pending)) return false;
        foreach (var f in Directory.GetFiles(pending))
            File.Copy(f, Path.Combine(dataDir, Path.GetFileName(f)), true);
        foreach (var wal in new[] { "kineforge.db-wal", "kineforge.db-shm" })
        {
            var p = Path.Combine(dataDir, wal);
            if (File.Exists(p)) File.Delete(p);
        }
        Directory.Delete(pending, true);
        return true;
    }
}
