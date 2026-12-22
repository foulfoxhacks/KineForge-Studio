// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Text.Json.Nodes;
using KineForge.Common;
using KineForge.Common.Ipc;
using KineForge.Common.Storage;

namespace KineForge.Studio.Services;

/// <summary>Starts/stops KineForge.Engine.exe and exposes the control client.</summary>
public sealed class EngineService : IDisposable
{
    // Source checkout layout: out/dotnet/bin/KineForge.Studio/<cfg>/ next to out/native and out/vision.
    private static readonly string[] DevPaths = { "../../../../native" };
    public EngineClient Client { get; } = new();
    private Process? _proc;
    public bool StartedByUs => _proc is { HasExited: false };
    public string? ExePath => AppPaths.FindProgram("KineForge.Engine.exe", DevPaths);
    public string LastError { get; private set; } = "";

    public async Task<bool> EnsureRunningAsync()
    {
        if (await Client.CallAsync(new JsonObject { ["cmd"] = "ping" }) != null) return true;
        var exe = ExePath;
        if (exe == null) { LastError = "KineForge.Engine.exe not found next to the application"; return false; }
        try
        {
            _proc = Process.Start(new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)!,
            });
        }
        catch (Exception e) { LastError = "Could not start engine: " + e.Message; return false; }
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(100);
            if (await Client.CallAsync(new JsonObject { ["cmd"] = "ping" }) != null) { LastError = ""; return true; }
            if (_proc == null || _proc.HasExited) { LastError = $"Engine exited (code {_proc?.ExitCode}); see logs"; return false; }
        }
        LastError = "Engine did not answer";
        return false;
    }

    public async Task StopAsync()
    {
        await Client.CallAsync(new JsonObject { ["cmd"] = "shutdown" }, 1000);
        if (_proc != null && !_proc.WaitForExit(3000)) { try { _proc.Kill(); } catch { } }
        _proc = null;
    }

    public void Dispose() => Client.Dispose();
}

/// <summary>Runs KineForge.Vision.exe (MediaPipe) and parses its JSON status lines.</summary>
public sealed class CameraHostService : IDisposable
{
    private static readonly string[] DevPaths = { "../../../../vision/KineForge.Vision" };
    private Process? _proc;
    public bool Running => _proc is { HasExited: false };
    public string Status { get; private set; } = "Stopped";
    public event Action<JsonObject>? Message;
    public string? ExePath => AppPaths.FindProgram(Path.Combine("vision", "KineForge.Vision.exe"))
                              ?? AppPaths.FindProgram("KineForge.Vision.exe", DevPaths);

    public async Task<List<(int index, int w, int h)>> ListCamerasAsync()
    {
        var list = new List<(int, int, int)>();
        var exe = ExePath;
        if (exe == null) return list;
        var psi = new ProcessStartInfo(exe, "--list") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        string output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        foreach (var line in output.Split('\n'))
        {
            if (!line.TrimStart().StartsWith("{")) continue;
            var j = JsonNode.Parse(line);
            if (j?["event"]?.GetValue<string>() != "cameras") continue;
            foreach (var c in j["cameras"]!.AsArray())
                list.Add((c!["index"]!.GetValue<int>(), c["width"]!.GetValue<int>(), c["height"]!.GetValue<int>()));
        }
        return list;
    }

    private static string Parts(string label, JsonNode? list) => list is JsonArray { Count: > 0 } a ? label + string.Join(", ", a.Select(x => x!.ToString())) : "";

    public bool Start(AppSettings.CameraSettings s)
    {
        Stop();
        var exe = ExePath;
        if (exe == null) { Status = "Camera host not installed"; return false; }
        var args = $"--camera {s.Index} --width {s.Width} --height {s.Height} --fps {s.Fps}" +
                   (s.Gpu ? " --gpu" : "") + (s.Mirror ? " --mirror" : "") + (s.Preview ? " --preview" : "");
        var psi = new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        _proc = Process.Start(psi);
        if (_proc == null) return false;
        Status = "Starting…";
        _proc.OutputDataReceived += (_, e) =>
        {
            if (e.Data == null || !e.Data.StartsWith("{")) return;
            try
            {
                var j = (JsonObject)JsonNode.Parse(e.Data)!;
                Status = j["event"]?.GetValue<string>() switch
                {
                    "started" => $"Running ({j["width"]}×{j["height"]}, {j["delegate"]})",
                    "error" => "Error: " + j["message"],
                    "status" => $"Running · {j["fps"]} fps · light {j["lighting"]}" + (j["person"]?.GetValue<bool>() != true ? " · no person visible"
                        : (j["distance"] is { } dist ? $" · about {dist} m away" : "") + Parts(" · out of view: ", j["outside"]) + Parts(" · hidden: ", j["hidden"])),
                    "stopped" => "Stopped",
                    _ => Status,
                };
                Message?.Invoke(j);
            }
            catch { }
        };
        _proc.ErrorDataReceived += (_, _) => { };
        _proc.BeginOutputReadLine();
        _proc.BeginErrorReadLine();
        return true;
    }

    public void Stop()
    {
        if (_proc is { HasExited: false })
        {
            try { _proc.Kill(true); } catch { }
        }
        _proc = null;
        Status = "Stopped";
    }

    public void Dispose() => Stop();
}

/// <summary>Runs KineForge.Presence.exe (Rich Presence). It exits by itself when the desktop app does.</summary>
public sealed class DiscordHostService : IDisposable
{
    private static readonly string[] DevPaths = { "../../KineForge.Presence/release", "../../KineForge.Presence/debug" };
    private Process? _proc;
    public bool Running => _proc is { HasExited: false } || Process.GetProcessesByName("KineForge.Presence").Length > 0;

    public bool Start()
    {
        if (Running) return true;
        var exe = AppPaths.FindProgram("KineForge.Presence.exe", DevPaths);
        if (exe == null) return false;
        _proc = Process.Start(new ProcessStartInfo(exe, $"--parent {Environment.ProcessId}") { UseShellExecute = false, CreateNoWindow = true });
        return _proc != null;
    }

    public void Stop()
    {
        foreach (var p in Process.GetProcessesByName("KineForge.Presence"))
        {
            try { p.CloseMainWindow(); if (!p.WaitForExit(1500)) p.Kill(); } catch { }
        }
        _proc = null;
    }

    public static JsonObject? ReadStatus()
    {
        try { return File.Exists(AppPaths.DiscordStatusFile) ? JsonNode.Parse(File.ReadAllText(AppPaths.DiscordStatusFile)) as JsonObject : null; }
        catch { return null; }
    }

    public void Dispose() { }
}
