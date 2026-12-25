// SPDX-License-Identifier: Apache-2.0
using Avalonia;
using KineForge.Common;
using KineForge.Common.Storage;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace KineForge.Studio;

internal static class Program
{
    /// <summary>Outcome of the one-time FullBody Studio import, shown to the user by the main window.</summary>
    public static MigrationReport Migration { get; private set; } = MigrationReport.NotNeeded;

    [STAThread]
    public static int Main(string[] args)
    {
        // Used by the installer and scripts\uninstall.ps1; no window is shown.
        if (args.Contains("--register-driver") || args.Contains("--unregister-driver"))
            return DriverCommand(args.Contains("--register-driver"));
        CrashLog.Install("studio");
        using var single = new Mutex(true, @"Local\KineForge.Desktop.Instance", out bool first);
        if (!first && !args.Contains("--allow-multiple")) return 0;   // already open
        AppSettings.ApplyPendingRestore(AppPaths.DataDir);
        Migration = LegacyMigration.RunIfNeeded(AppPaths.DataDir, AppPaths.IsDefaultLocation);
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    private static int DriverCommand(bool register)
    {
        if (register)
        {
            var dir = KineForge.Studio.Services.SteamVrDriver.BundledDriverDir();
            if (dir == null) { Console.Error.WriteLine("Driver files not found."); return 2; }
            var (ok, output) = KineForge.Studio.Services.SteamVrDriver.Run(true, dir);
            Console.WriteLine(output);
            return ok ? 0 : 1;
        }
        // Remove only registrations that point into this installation.
        int failed = 0;
        foreach (var d in KineForge.Studio.Services.SteamVrDriver.RegisteredDrivers())
        {
            var full = Path.GetFullPath(d).TrimEnd('\\') + "\\";
            if (!full.StartsWith(Path.GetFullPath(AppPaths.ProgramDir), StringComparison.OrdinalIgnoreCase)) continue;
            var (ok, output) = KineForge.Studio.Services.SteamVrDriver.Run(false, d);
            Console.WriteLine(output);
            if (!ok) failed++;
        }
        return failed == 0 ? 0 : 1;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont().LogToTrace();
}
