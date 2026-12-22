// SPDX-License-Identifier: Apache-2.0
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace KineForge.Plugin.Sdk;

/// <summary>
/// Connection from a plugin process to KineForge's plugin broker. The pipe name is
/// passed in the KF_PLUGIN_PIPE environment variable. Every call is permission-checked by the
/// host against what the user granted for this plugin's manifest.
/// </summary>
public sealed class PluginClient : IAsyncDisposable
{
    private readonly NamedPipeClientStream _pipe;
    private readonly StreamReader _reader;
    private readonly SemaphoreSlim _lock = new(1, 1);

    private PluginClient(NamedPipeClientStream p) { _pipe = p; _reader = new StreamReader(p, Encoding.UTF8, false, 4096, true); }

    public static async Task<PluginClient> ConnectAsync(CancellationToken ct = default)
    {
        var name = Environment.GetEnvironmentVariable("KF_PLUGIN_PIPE")
                   ?? throw new InvalidOperationException("Not started by KineForge (KF_PLUGIN_PIPE missing)");
        var p = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        await p.ConnectAsync(5000, ct);
        return new PluginClient(p);
    }

    public async Task<JsonObject> CallAsync(JsonObject req, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct);
        try
        {
            var b = Encoding.UTF8.GetBytes(req.ToJsonString() + "\n");
            await _pipe.WriteAsync(b, ct);
            var line = await _reader.ReadLineAsync(ct) ?? throw new IOException("host closed the connection");
            return JsonNode.Parse(line) as JsonObject ?? new JsonObject();
        }
        finally { _lock.Release(); }
    }

    public Task<JsonObject> HelloAsync() => CallAsync(new JsonObject { ["cmd"] = "hello" });
    public Task<JsonObject> LogAsync(string message) => CallAsync(new JsonObject { ["cmd"] = "log", ["message"] = message });
    public Task<JsonObject> ReadPoseAsync() => CallAsync(new JsonObject { ["cmd"] = "readPose" });

    /// <summary>Submit device data for a joint. Position in meters (canonical frame: right-handed,
    /// Y-up, -Z forward), rotation as (w, x, y, z). IMU sources may only send rotation.</summary>
    public Task<JsonObject> SubmitObservationAsync(string joint, float[]? position, float[]? rotation, float confidence, bool imu = false)
    {
        var o = new JsonObject { ["cmd"] = "submitObservation", ["joint"] = joint, ["confidence"] = confidence, ["source"] = imu ? "imu" : "tracker" };
        if (position != null) o["position"] = new JsonArray(position.Select(v => (JsonNode)v).ToArray());
        if (rotation != null) o["rotation"] = new JsonArray(rotation.Select(v => (JsonNode)v).ToArray());
        return CallAsync(o);
    }

    public async ValueTask DisposeAsync() { _reader.Dispose(); await _pipe.DisposeAsync(); }
}
