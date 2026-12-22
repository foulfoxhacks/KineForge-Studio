// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Speech.Worker;

/// <summary>Operational log (state changes, timings, errors). Never receives transcript text or audio.</summary>
internal static class WorkerLog
{
    private static readonly object Gate = new();
    private static string? _path;
    private const long MaxBytes = 1 << 20;

    public static void Init(string? dir)
    {
        if (dir == null) { lock (Gate) _path = null; return; }
        try
        {
            Directory.CreateDirectory(dir);
            _path = Path.Combine(dir, "speech-worker.log");
            var fi = new FileInfo(_path);
            if (fi.Exists && fi.Length > MaxBytes) File.Move(_path, _path + ".1", overwrite: true);
        }
        catch (Exception) { _path = null; }
    }

    public static void Info(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{Environment.ProcessId}] {message}{Environment.NewLine}";
        lock (Gate)
        {
            if (_path == null) return;
            try { File.AppendAllText(_path, line); } catch (IOException) { }
        }
    }
}
