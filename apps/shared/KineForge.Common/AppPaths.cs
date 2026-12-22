// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Common;

/// <summary>Locations of program and user data. Portable mode keeps everything next to the exe.</summary>
public static class AppPaths
{
    public static string ProgramDir { get; } = AppContext.BaseDirectory;

    /// <summary>Portable when "portable.flag" exists beside the executables.</summary>
    public static bool IsPortable => File.Exists(Path.Combine(ProgramDir, "portable.flag"));

    private static string? _overrideData;
    /// <summary>For tests: redirect all user data to a temporary folder.</summary>
    public static void OverrideDataDir(string? dir) => _overrideData = dir;

    public static string DataDir
    {
        get
        {
            if (_overrideData != null) return _overrideData;
            // Same precedence as dataDir() in apps/engine-host/main.cpp.
            var env = Environment.GetEnvironmentVariable("KINEFORGE_DATA_DIR");
            if (string.IsNullOrWhiteSpace(env)) env = Environment.GetEnvironmentVariable("FBS_DATA_DIR");   // pre-rename name
            if (!string.IsNullOrWhiteSpace(env)) return env;
            if (IsPortable) return Path.Combine(ProgramDir, "data");
            return DefaultDir;
        }
    }

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    public static string DefaultDir => Path.Combine(LocalAppData, "KineForge");
    /// <summary>Data folder used before the rename to KineForge. Read only, see LegacyMigration.</summary>
    public static string LegacyDefaultDir => Path.Combine(LocalAppData, "FullBodyStudio");
    public static bool IsDefaultLocation => DataDir == DefaultDir;
    public const string DatabaseName = "kineforge.db";

    public static string Logs => Ensure(Path.Combine(DataDir, "logs"));
    public static string Recordings => Ensure(Path.Combine(DataDir, "recordings"));
    public static string Backups => Ensure(Path.Combine(DataDir, "backups"));
    public static string Plugins => Ensure(Path.Combine(DataDir, "plugins"));
    public static string Database => Path.Combine(Ensure(DataDir), DatabaseName);
    public static string SettingsFile => Path.Combine(Ensure(DataDir), "settings.json");
    public static string DiscordSettingsFile => Path.Combine(Ensure(DataDir), "discord.json");
    public static string DiscordStatusFile => Path.Combine(Ensure(DataDir), "discord-status.json");
    public static string ActiveProfileFile => Path.Combine(Ensure(DataDir), "active-profile.json");

    /// <summary>Finds a sibling program (installed layout first, then the source tree build output).</summary>
    public static string? FindProgram(string fileName, params string[] devRelative)
    {
        var direct = Path.Combine(ProgramDir, fileName);
        if (File.Exists(direct)) return direct;
        foreach (var rel in devRelative)
        {
            var p = Path.GetFullPath(Path.Combine(ProgramDir, rel, fileName));
            if (File.Exists(p)) return p;
        }
        return null;
    }

    /// <summary>Finds a bundled resource folder (profiles, schemas, assets).</summary>
    public static string? FindResourceDir(string name)
    {
        var dir = new DirectoryInfo(ProgramDir);
        for (int i = 0; i < 7 && dir != null; i++, dir = dir.Parent)
        {
            var p = Path.Combine(dir.FullName, name);
            if (Directory.Exists(p)) return p;
        }
        return null;
    }

    private static string Ensure(string d) { Directory.CreateDirectory(d); return d; }
}
