// SPDX-License-Identifier: Apache-2.0
// Small rolling log in the KineForge logs folder. No window titles or input content are logged.
using KineForge.Common;

namespace KineForge.Spatial.Host;

internal static class Log
{
    private static readonly Lock Gate = new();
    private static string? _path;

    private static string PathNow
    {
        get
        {
            if (_path is not null) return _path;
            _path = System.IO.Path.Combine(AppPaths.Logs, "spatial.log");
            try { if (File.Exists(_path) && new FileInfo(_path).Length > 2_000_000) File.Move(_path, _path + ".1", true); } catch (IOException) { }
            return _path;
        }
    }

    public static void Info(string m) => Write("INFO", m);
    public static void Warn(string m) => Write("WARN", m);
    public static void Error(string m) => Write("ERROR", m);

    private static void Write(string level, string m)
    {
        lock (Gate)
        {
            try { File.AppendAllText(PathNow, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {level} {m}{Environment.NewLine}"); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
