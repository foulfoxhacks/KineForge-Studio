// SPDX-License-Identifier: Apache-2.0
// Starts/stops KineForge.Spatial.exe and talks to it over \\.\pipe\KineForge.Spatial.v1 (one JSON object per line).
// Spatial is optional: tracking never depends on it, and Studio never starts SteamVR for it.
using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;
using KineForge.Common;

namespace KineForge.Studio.Services;

public sealed class SpatialHostService : IDisposable
{
    public const string PipeName = "KineForge.Spatial.v1";
    private static readonly string[] DevPaths = { "../../KineForge.Spatial/release", "../../KineForge.Spatial/debug" };
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Process? _proc;
    private int _id;

    public string? ExePath => AppPaths.FindProgram("KineForge.Spatial.exe", DevPaths);
    public bool StartedByUs => _proc is { HasExited: false };
    public bool Running => StartedByUs || Process.GetProcessesByName("KineForge.Spatial").Length > 0;
    public string LastError { get; private set; } = "";

    public bool Start()
    {
        if (Running) return true;
        var exe = ExePath;
        if (exe is null) { LastError = "KineForge.Spatial.exe was not found next to KineForge."; return false; }
        try
        {
            _proc = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(exe)! });
            LastError = "";
            return _proc is not null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { LastError = "Could not start KineForge Spatial: " + e.Message; return false; }
    }

    public async Task StopAsync()
    {
        await CallAsync("shutdown", null, 1500).ConfigureAwait(false);
        if (_proc is { } p)
        {
            if (!p.WaitForExit(4000)) { try { p.Kill(); } catch (InvalidOperationException) { } }
            p.Dispose();
            _proc = null;
        }
    }

    /// <summary>Sends one command. Returns the reply object ({ok, result|error}) or null when the host does not answer.</summary>
    public async Task<JsonObject?> CallAsync(string cmd, JsonObject? args = null, int timeoutMs = 2000)
    {
        if (!await _gate.WaitAsync(timeoutMs).ConfigureAwait(false)) return null;
        try
        {
            using var cts = new CancellationTokenSource(timeoutMs);
            await using var pipe = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(Math.Min(timeoutMs, 500), cts.Token).ConfigureAwait(false);
            var req = new JsonObject { ["id"] = ++_id, ["cmd"] = cmd };
            if (args is not null) req["args"] = args;
            var bytes = Encoding.UTF8.GetBytes(req.ToJsonString() + "\n");
            await pipe.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, leaveOpen: true);
            var line = await reader.ReadLineAsync(cts.Token).ConfigureAwait(false);
            return line is null ? null : JsonNode.Parse(line) as JsonObject;
        }
        catch (Exception e) when (e is IOException or TimeoutException or OperationCanceledException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return null;
        }
        finally { _gate.Release(); }
    }

    public void Dispose() { _proc?.Dispose(); _gate.Dispose(); }
}
