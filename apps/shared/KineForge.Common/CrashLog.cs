// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;
using System.Text;

namespace KineForge.Common;

/// <summary>
/// Writes unhandled exceptions to <c>&lt;data&gt;/logs/&lt;app&gt;-crash-&lt;time&gt;.log</c> so a crash leaves
/// something to attach to a bug report (the diagnostics report includes the logs folder). Only the
/// exception, the app version and the Windows version are written: no settings or user data.
/// </summary>
public static class CrashLog
{
    private static string _app = "kineforge";
    private static int _installed;
    private const int KeepFiles = 20;

    /// <summary>Hooks AppDomain and unobserved-task exceptions for this process. Safe to call more than once.</summary>
    public static void Install(string appName)
    {
        if (Interlocked.Exchange(ref _installed, 1) == 1) return;
        _app = appName;
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write(e.ExceptionObject as Exception, e.IsTerminating ? "unhandled (terminating)" : "unhandled");
        TaskScheduler.UnobservedTaskException += (_, e) => { Write(e.Exception, "unobserved task"); e.SetObserved(); };
    }

    /// <summary>Writes one crash file. Never throws. Returns the file path, or null if it could not be written.</summary>
    public static string? Write(Exception? ex, string kind)
    {
        try
        {
            var dir = AppPaths.Logs;
            var path = Path.Combine(dir, $"{_app}-crash-{DateTime.Now:yyyyMMdd-HHmmss-fff}.log");
            var sb = new StringBuilder()
                .AppendLine($"{_app} {kind}")
                .AppendLine($"Time:    {DateTimeOffset.Now:O}")
                .AppendLine($"Version: {(System.Reflection.Assembly.GetEntryAssembly() ?? typeof(CrashLog).Assembly).GetName().Version}")
                .AppendLine($"OS:      {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})")
                .AppendLine($"Runtime: {RuntimeInformation.FrameworkDescription}")
                .AppendLine()
                .AppendLine(ex?.ToString() ?? "(no exception object)");
            File.WriteAllText(path, sb.ToString());
            Prune(dir);
            return path;
        }
        catch { return null; }
    }

    private static void Prune(string dir)
    {
        var old = new DirectoryInfo(dir).GetFiles($"{_app}-crash-*.log")
            .OrderByDescending(f => f.LastWriteTimeUtc).Skip(KeepFiles);
        foreach (var f in old) { try { f.Delete(); } catch { } }
    }
}
