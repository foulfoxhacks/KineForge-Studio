// SPDX-License-Identifier: Apache-2.0
using System.Buffers.Binary;
using System.IO.Compression;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using KineForge.Notifications;

namespace KineForge.Notifications.Tests;

/// <summary>Manually advanced clock for rate-limit and dedupe tests.</summary>
public sealed class ManualTime : TimeProvider
{
    private long _ticks = 1_000_000;
    private DateTimeOffset _utc = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);
    public override long TimestampFrequency => TimeSpan.TicksPerSecond;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public override DateTimeOffset GetUtcNow() => _utc;
    public void Advance(TimeSpan t) { Interlocked.Add(ref _ticks, t.Ticks); _utc += t; }
}

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kf_notif_" + Guid.NewGuid().ToString("N"));
    public TempDir() { Directory.CreateDirectory(Path); }
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

/// <summary>Builds real PNG files (8-bit RGBA, zlib-compressed scanlines).</summary>
public static class Png
{
    public static byte[] Make(int w, int h)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        var ihdr = new byte[13];
        BinaryPrimitives.WriteUInt32BigEndian(ihdr, (uint)w);
        BinaryPrimitives.WriteUInt32BigEndian(ihdr.AsSpan(4), (uint)h);
        ihdr[8] = 8; ihdr[9] = 6;
        Chunk(ms, "IHDR", ihdr);
        using (var raw = new MemoryStream())
        {
            using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
            {
                var row = new byte[1 + w * 4];
                for (int y = 0; y < h; y++) z.Write(row);
            }
            Chunk(ms, "IDAT", raw.ToArray());
        }
        Chunk(ms, "IEND", []);
        return ms.ToArray();
    }

    private static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> len = stackalloc byte[4];
        BinaryPrimitives.WriteUInt32BigEndian(len, (uint)data.Length);
        s.Write(len);
        var t = Encoding.ASCII.GetBytes(type);
        s.Write(t);
        s.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(len, PngImage.Crc32(t, data));
        s.Write(len);
    }
}

/// <summary>Minimal WebSocket client for the local API.</summary>
public sealed class ApiTestClient : IAsyncDisposable
{
    private readonly ClientWebSocket _ws = new();
    private int _next;
    public WebSocket Socket => _ws;

    public static async Task<ApiTestClient> ConnectAsync(int port, string? origin = null, string path = "/kineforge/v1")
    {
        var c = new ApiTestClient();
        if (origin != null) c._ws.Options.SetRequestHeader("Origin", origin);
        using var t = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await c._ws.ConnectAsync(new Uri($"ws://127.0.0.1:{port}{path}"), t.Token);
        return c;
    }

    public Task SendRawAsync(string text) => SendRawAsync(Encoding.UTF8.GetBytes(text));

    public async Task SendRawAsync(byte[] bytes)
    {
        using var t = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await _ws.SendAsync(bytes, WebSocketMessageType.Text, true, t.Token);
    }

    /// <summary>Sends a request and returns its response, skipping events.</summary>
    public async Task<JsonObject> CallAsync(string method, JsonObject? p = null)
    {
        var id = "r" + Interlocked.Increment(ref _next);
        var env = new JsonObject { ["version"] = 1, ["requestId"] = id, ["method"] = method };
        if (p != null) env["params"] = p;
        await SendRawAsync(env.ToJsonString());
        while (true)
        {
            var m = await ReceiveAsync() ?? throw new InvalidOperationException("connection closed");
            if (m["event"] is null) return m;
        }
    }

    /// <summary>Next message, or null when the server closed the connection.</summary>
    public async Task<JsonObject?> ReceiveAsync(TimeSpan? timeout = null)
    {
        using var t = new CancellationTokenSource(timeout ?? TimeSpan.FromSeconds(10));
        var buf = new byte[2 * 1024 * 1024];
        int len = 0;
        try
        {
            while (true)
            {
                var r = await _ws.ReceiveAsync(buf.AsMemory(len), t.Token);
                if (r.MessageType == WebSocketMessageType.Close) return null;
                len += r.Count;
                if (r.EndOfMessage) break;
            }
        }
        catch (WebSocketException) { return null; }
        return JsonNode.Parse(buf.AsSpan(0, len))!.AsObject();
    }

    /// <summary>True when the server closes the connection within the timeout.</summary>
    public async Task<bool> WaitClosedAsync()
    {
        for (int i = 0; i < 20; i++)
        {
            if (await ReceiveAsync(TimeSpan.FromSeconds(5)) is null) return true;
        }
        return false;
    }

    public async ValueTask DisposeAsync()
    {
        try { _ws.Abort(); } catch (Exception) { }
        _ws.Dispose();
        await Task.CompletedTask;
    }
}
