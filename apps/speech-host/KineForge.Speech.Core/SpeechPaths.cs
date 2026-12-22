// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Speech;

/// <summary>Where speech models and worker logs live. Same precedence as KineForge.Common.AppPaths
/// (KINEFORGE_DATA_DIR, the pre-rename FBS_DATA_DIR, portable.flag beside the program, then
/// %LOCALAPPDATA%\KineForge), repeated here so the worker does not depend on Studio's storage code.</summary>
public static class SpeechPaths
{
    private static string? _overrideData;
    /// <summary>For tests: redirect all speech data to a temporary folder.</summary>
    internal static void OverrideDataDir(string? dir) => _overrideData = dir;

    public static string DataDir
    {
        get
        {
            if (_overrideData != null) return _overrideData;
            var env = Environment.GetEnvironmentVariable("KINEFORGE_DATA_DIR");
            if (string.IsNullOrWhiteSpace(env)) env = Environment.GetEnvironmentVariable("FBS_DATA_DIR");
            if (!string.IsNullOrWhiteSpace(env)) return env;
            if (File.Exists(Path.Combine(AppContext.BaseDirectory, "portable.flag")))
                return Path.Combine(AppContext.BaseDirectory, "data");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "KineForge");
        }
    }

    public static string ModelsDir => Path.Combine(DataDir, "models");
    public static string LogsDir => Path.Combine(DataDir, "logs");
}
