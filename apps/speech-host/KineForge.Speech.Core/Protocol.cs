// SPDX-License-Identifier: Apache-2.0
// Client <-> worker protocol: one JSON object per line over a current-user-only named pipe.
// Transcripts travel only over this pipe; neither side writes them to a log.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KineForge.Speech;

public static class MessageTypes
{
    // client -> worker
    public const string Start = "start", Stop = "stop", Cancel = "cancel", Unload = "unload", Shutdown = "shutdown", Ping = "ping";
    // worker -> client
    public const string Hello = "hello", State = "state", Transcript = "transcript", Result = "result", Bye = "bye";
}

public sealed class WorkerMessage
{
    public const int ProtocolVersion = 1;

    public string Type { get; set; } = "";
    /// <summary>Request id; a result carries the id of the request it answers.</summary>
    public int Id { get; set; }

    // start
    public string? MicrophoneId { get; set; }
    public string? ModelId { get; set; }
    public string? ModelPath { get; set; }
    public string? ModelSha256 { get; set; }
    public long ModelSize { get; set; }
    public string? Language { get; set; }
    public bool UseVad { get; set; }

    // state / result
    public string? State { get; set; }
    /// <summary>CommandStatus name for results.</summary>
    public string? Status { get; set; }
    /// <summary>CapabilityState name when a failure says something about the capability
    /// (PermissionRequired for the Windows microphone privacy switch, Unavailable for a missing device).</summary>
    public string? Capability { get; set; }
    public string? Message { get; set; }

    // transcript
    public string? Text { get; set; }
    public bool Final { get; set; }

    // hello
    public int Version { get; set; }
    public int ProcessId { get; set; }
    public string? Runtime { get; set; }
}

/// <summary>Reads and writes newline-delimited messages with a bounded line length.</summary>
public sealed class MessageChannel : IAsyncDisposable
{
    public const int MaxLineBytes = 256 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    private readonly Stream _stream;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly byte[] _buf = new byte[16 * 1024];
    private int _start, _end;

    public MessageChannel(Stream stream) => _stream = stream;

    public static byte[] Encode(WorkerMessage m)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(m, Json);
        var line = new byte[bytes.Length + 1];
        bytes.CopyTo(line, 0);
        line[^1] = (byte)'\n';
        return line;
    }

    public static WorkerMessage Decode(ReadOnlySpan<byte> line) =>
        JsonSerializer.Deserialize<WorkerMessage>(line, Json) ?? throw new InvalidDataException("Empty message.");

    public async Task SendAsync(WorkerMessage m, CancellationToken ct = default)
    {
        var line = Encode(m);
        if (line.Length > MaxLineBytes) throw new InvalidDataException("Message too large.");
        await _writeLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _stream.WriteAsync(line, ct).ConfigureAwait(false);
            await _stream.FlushAsync(ct).ConfigureAwait(false);
        }
        finally { _writeLock.Release(); }
    }

    /// <summary>Next message, or null at end of stream.</summary>
    public async Task<WorkerMessage?> ReceiveAsync(CancellationToken ct = default)
    {
        using var line = new MemoryStream();
        while (true)
        {
            if (_start == _end)
            {
                _start = 0;
                _end = await _stream.ReadAsync(_buf, ct).ConfigureAwait(false);
                if (_end == 0) return null;
            }
            int nl = Array.IndexOf(_buf, (byte)'\n', _start, _end - _start);
            int take = (nl < 0 ? _end : nl) - _start;
            if (line.Length + take > MaxLineBytes) throw new InvalidDataException("Message too large.");
            line.Write(_buf, _start, take);
            _start += take;
            if (nl >= 0)
            {
                _start++;   // skip '\n'
                if (line.Length == 0) continue;
                return Decode(line.GetBuffer().AsSpan(0, (int)line.Length));
            }
        }
    }

    public ValueTask DisposeAsync()
    {
        _writeLock.Dispose();
        return _stream.DisposeAsync();
    }
}

public static class PipeNames
{
    /// <summary>Unique per worker instance; the pipe is created with PipeOptions.CurrentUserOnly.</summary>
    public static string New() => "KineForge.Speech." + Environment.ProcessId + "." + Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
}
