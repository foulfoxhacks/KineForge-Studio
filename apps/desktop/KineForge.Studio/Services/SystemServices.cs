// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using KineForge.Common;
using Microsoft.Win32;

namespace KineForge.Studio.Services;

/// <summary>
/// SteamVR driver registration via Valve's own vrpathreg tool (adds/removes one entry in
/// openvrpaths.vrpath). Never edits other SteamVR files.
/// </summary>
public static class SteamVrDriver
{
    public static string? RuntimePath()
    {
        try
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openvr", "openvrpaths.vrpath");
            if (!File.Exists(f)) return null;
            var j = JsonNode.Parse(File.ReadAllText(f));
            return j?["runtime"]?.AsArray().Select(n => n?.GetValue<string>()).FirstOrDefault(p => p != null && Directory.Exists(p));
        }
        catch { return null; }
    }

    public static List<string> RegisteredDrivers()
    {
        try
        {
            var f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openvr", "openvrpaths.vrpath");
            if (!File.Exists(f)) return new();
            var j = JsonNode.Parse(File.ReadAllText(f));
            return j?["external_drivers"]?.AsArray().Select(n => n?.GetValue<string>() ?? "").Where(s => s.Length > 0).ToList() ?? new();
        }
        catch { return new(); }
    }

    /// <summary>The driver folder that ships with this installation (contains driver.vrdrivermanifest).</summary>
    public static string? BundledDriverDir()
    {
        var installed = Path.Combine(AppPaths.ProgramDir, "drivers", "kineforge");
        if (File.Exists(Path.Combine(installed, "driver.vrdrivermanifest")) && File.Exists(Path.Combine(installed, "bin", "win64", "driver_kineforge.dll")))
            return installed;
        // Source checkout: the staging folder written by scripts\build-installer.ps1.
        var dev = AppPaths.FindResourceDir(Path.Combine("out", "stage", "drivers", "kineforge"));
        return dev != null && File.Exists(Path.Combine(dev, "bin", "win64", "driver_kineforge.dll")) ? dev : null;
    }

    public static bool IsRegistered(out string? path)
    {
        path = RegisteredDrivers().FirstOrDefault(d => File.Exists(Path.Combine(d, "driver.vrdrivermanifest")) &&
                                                       File.ReadAllText(Path.Combine(d, "driver.vrdrivermanifest")).Contains("\"kineforge\""));
        return path != null;
    }

    public static (bool ok, string output) Run(bool add, string driverDir)
    {
        var rt = RuntimePath();
        if (rt == null) return (false, "SteamVR is not installed (openvrpaths.vrpath has no runtime).");
        var tool = Path.Combine(rt, "bin", "win64", "vrpathreg.exe");
        if (!File.Exists(tool)) return (false, "vrpathreg.exe not found in " + rt);
        var psi = new ProcessStartInfo(tool) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(add ? "adddriver" : "removedriver");
        psi.ArgumentList.Add(driverDir);
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
        p.WaitForExit(10000);
        return (p.ExitCode == 0, o.Trim().Length > 0 ? o.Trim() : $"vrpathreg exit code {p.ExitCode}");
    }
}

/// <summary>"Start with Windows" via the per-user Run key (no admin rights, easy to undo).</summary>
public static class StartupRegistration
{
    private const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Name = "KineForge";

    public static bool IsEnabled()
    {
        using var k = Registry.CurrentUser.OpenSubKey(Key);
        return k?.GetValue(Name) is string;
    }

    public static void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(Key);
        if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\" --minimized");
        else k.DeleteValue(Name, false);
    }
}

/// <summary>GPU utilisation from Windows' "GPU Engine" performance counters (sum over engines, max per engine type).</summary>
public sealed class GpuMonitor
{
    private readonly PerformanceCounterCategory? _cat;
    public GpuMonitor()
    {
        try { if (PerformanceCounterCategory.Exists("GPU Engine")) _cat = new PerformanceCounterCategory("GPU Engine"); } catch { }
    }
    public bool Available => _cat != null;

    private Dictionary<string, CounterSample> _previous = new();
    private readonly object _gate = new();

    /// <summary>
    /// Returns the busiest engine type's utilisation in percent since the previous call, or null when
    /// unavailable or on the first call. "Utilization Percentage" is a timer counter: its raw value is
    /// accumulated busy time, so a percentage needs two samples.
    /// </summary>
    public double? Sample()
    {
        if (_cat == null) return null;
        try
        {
            var data = _cat.ReadCategory()["Utilization Percentage"];
            if (data == null) return null;
            lock (_gate)
            {
                var current = new Dictionary<string, CounterSample>();
                var byType = new Dictionary<string, double>();
                foreach (InstanceData d in data.Values)
                {
                    int i = d.InstanceName.IndexOf("engtype_", StringComparison.Ordinal);
                    if (i < 0) continue;
                    current[d.InstanceName] = d.Sample;
                    if (!_previous.TryGetValue(d.InstanceName, out var before)) continue;
                    float v = CounterSample.Calculate(before, d.Sample);
                    if (!float.IsFinite(v) || v < 0) continue;
                    string type = d.InstanceName[(i + 8)..];
                    byType[type] = byType.GetValueOrDefault(type) + v;
                }
                bool first = _previous.Count == 0;
                _previous = current;
                if (first) return null;
                return byType.Count == 0 ? 0 : Math.Clamp(byType.Values.Max(), 0, 100);
            }
        }
        catch { return null; }
    }
}

public static class DiagnosticsReport
{
    /// <summary>Zip with engine status, devices, profile, logs and system info. No camera images exist to include.</summary>
    public static async Task<string> ExportAsync(KineForge.Common.Ipc.EngineClient engine, string destination, JsonObject extra)
    {
        var staging = Path.Combine(Path.GetTempPath(), "kf_diag_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            var opts = new JsonSerializerOptions { WriteIndented = true };
            async Task Save(string cmd, string file)
            {
                var r = await engine.CallAsync(new JsonObject { ["cmd"] = cmd });
                await File.WriteAllTextAsync(Path.Combine(staging, file), r?.ToJsonString(opts) ?? "{\"engine\":\"not running\"}");
            }
            await Save("status", "engine-status.json");
            await Save("devices", "devices.json");
            await Save("getProfile", "active-profile.json");
            await Save("trackingEvents", "tracking-events.json");
            await Save("oscMonitor", "osc-monitor.json");
            var sys = new JsonObject
            {
                ["app"] = typeof(DiagnosticsReport).Assembly.GetName().Version?.ToString(),
                ["os"] = RuntimeInformation.OSDescription,
                ["arch"] = RuntimeInformation.OSArchitecture.ToString(),
                ["dotnet"] = RuntimeInformation.FrameworkDescription,
                ["cpuCount"] = Environment.ProcessorCount,
                ["portable"] = AppPaths.IsPortable,
                ["steamvrRuntime"] = SteamVrDriver.RuntimePath(),
                ["steamvrDriverRegistered"] = SteamVrDriver.IsRegistered(out _),
                ["generated"] = DateTime.UtcNow.ToString("o"),
                ["extra"] = extra,
            };
            await File.WriteAllTextAsync(Path.Combine(staging, "system.json"), sys.ToJsonString(opts));
            foreach (var log in Directory.GetFiles(AppPaths.Logs, "*.log"))
            {
                using var src = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var dst = File.Create(Path.Combine(staging, Path.GetFileName(log)));
                await src.CopyToAsync(dst);
            }
            if (File.Exists(destination)) File.Delete(destination);
            ZipFile.CreateFromDirectory(staging, destination);
            return destination;
        }
        finally { try { Directory.Delete(staging, true); } catch { } }
    }
}
