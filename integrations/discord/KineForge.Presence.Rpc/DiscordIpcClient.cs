// SPDX-License-Identifier: Apache-2.0
using System.Buffers.Binary;
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace KineForge.Presence.Rpc;

/// <summary>
/// Minimal client for the documented Discord desktop RPC transport:
/// named pipe \\.\pipe\discord-ipc-{0..9}, frames = [opcode:int32 LE][length:int32 LE][UTF-8 JSON].
/// Opcodes: 0 HANDSHAKE, 1 FRAME, 2 CLOSE, 3 PING, 4 PONG.
/// </summary>
public sealed class DiscordIpcClient : IDisposable
{
    public enum Op { Handshake = 0, Frame = 1, Close = 2, Ping = 3, Pong = 4 }

    private NamedPipeClientStream? _pipe;
    private readonly string _clientId;
    public bool Connected => _pipe?.IsConnected == true && Ready;
    public bool Ready { get; private set; }
    public string? User { get; private set; }
    public string? LastError { get; private set; }
    public int PipeIndex { get; private set; } = -1;

    public DiscordIpcClient(string clientId) => _clientId = clientId;

    public async Task<bool> ConnectAsync(CancellationToken ct = default)
    {
        Dispose();
        for (int i = 0; i < 10; i++)
        {
            var p = new NamedPipeClientStream(".", $"discord-ipc-{i}", PipeDirection.InOut, PipeOptions.Asynchronous);
            try
            {
                await p.ConnectAsync(150, ct);
                _pipe = p;
                PipeIndex = i;
                break;
            }
            catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
            {
                p.Dispose();
            }
        }
        if (_pipe == null) { LastError = "Discord is not running"; return false; }
        await WriteAsync(Op.Handshake, new JsonObject { ["v"] = 1, ["client_id"] = _clientId }, ct);
        var (op, msg) = await ReadAsync(ct);
        if (op == Op.Frame && msg?["evt"]?.GetValue<string>() == "READY")
        {
            Ready = true;
            User = msg["data"]?["user"]?["username"]?.GetValue<string>();
            LastError = null;
            return true;
        }
        LastError = op == Op.Close ? "Discord rejected the handshake: " + (msg?["message"]?.GetValue<string>() ?? "invalid Application ID?")
                                   : "Unexpected handshake reply";
        Dispose();
        return false;
    }

    /// <summary>Sets (or clears, when activity is null) the presence. Returns the server reply.</summary>
    public async Task<JsonObject?> SetActivityAsync(JsonObject? activity, CancellationToken ct = default)
    {
        if (!Connected) return null;
        var frame = new JsonObject
        {
            ["cmd"] = "SET_ACTIVITY",
            ["args"] = new JsonObject { ["pid"] = Environment.ProcessId, ["activity"] = activity },
            ["nonce"] = Guid.NewGuid().ToString(),
        };
        await WriteAsync(Op.Frame, frame, ct);
        while (true)
        {
            var (op, msg) = await ReadAsync(ct);
            if (op == Op.Ping) { await WriteAsync(Op.Pong, msg ?? new JsonObject(), ct); continue; }
            if (op == Op.Close) { LastError = msg?["message"]?.GetValue<string>() ?? "Discord closed the connection"; Dispose(); return null; }
            if (msg?["evt"]?.GetValue<string>() == "ERROR") LastError = msg["data"]?["message"]?.GetValue<string>();
            return msg;
        }
    }

    public static byte[] EncodeFrame(Op op, JsonNode payload)
    {
        var body = Encoding.UTF8.GetBytes(payload.ToJsonString());
        var buf = new byte[8 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(0), (int)op);
        BinaryPrimitives.WriteInt32LittleEndian(buf.AsSpan(4), body.Length);
        body.CopyTo(buf, 8);
        return buf;
    }

    public static async Task<(Op op, JsonObject? payload)> ReadFrameAsync(Stream s, CancellationToken ct)
    {
        var header = new byte[8];
        await s.ReadExactlyAsync(header, ct);
        var op = (Op)BinaryPrimitives.ReadInt32LittleEndian(header);
        int len = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(4));
        if (len < 0 || len > 64 * 1024) throw new InvalidDataException("Discord frame too large");
        var body = new byte[len];
        await s.ReadExactlyAsync(body, ct);
        return (op, JsonNode.Parse(body) as JsonObject);
    }

    private async Task WriteAsync(Op op, JsonNode payload, CancellationToken ct)
    {
        var f = EncodeFrame(op, payload);
        await _pipe!.WriteAsync(f, ct);
        await _pipe.FlushAsync(ct);
    }

    private async Task<(Op, JsonObject?)> ReadAsync(CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(5000);
        return await ReadFrameAsync(_pipe!, cts.Token);
    }

    public void Close()
    {
        try { if (_pipe?.IsConnected == true) _pipe.Write(EncodeFrame(Op.Close, new JsonObject())); } catch { }
        Dispose();
    }

    public void Dispose()
    {
        Ready = false;
        try { _pipe?.Dispose(); } catch { }
        _pipe = null;
    }
}
