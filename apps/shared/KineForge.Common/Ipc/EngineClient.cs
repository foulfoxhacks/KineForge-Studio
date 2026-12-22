// SPDX-License-Identifier: Apache-2.0
using System.IO.Pipes;
using System.Text;
using System.Text.Json.Nodes;

namespace KineForge.Common.Ipc;

/// <summary>
/// Control channel client: newline-delimited JSON over "\\.\pipe\KineForge.Engine.v1".
/// Requests are serialized; the connection is re-established transparently.
/// </summary>
public sealed class EngineClient : IDisposable
{
    public const string PipeName = "KineForge.Engine.v1";
    private NamedPipeClientStream? _pipe;
    private StreamReader? _reader;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private int _nextId;

    public bool Connected => _pipe?.IsConnected == true;
    public string? LastError { get; private set; }

    public async Task<JsonObject?> CallAsync(JsonObject request, int timeoutMs = 2000, CancellationToken ct = default)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            for (int attempt = 0; attempt < 2; attempt++)
            {
                try
                {
                    if (!Connected && !await ConnectAsync(400, ct).ConfigureAwait(false)) return null;
                    request["id"] = Interlocked.Increment(ref _nextId);
                    var bytes = Encoding.UTF8.GetBytes(request.ToJsonString() + "\n");
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(timeoutMs);
                    await _pipe!.WriteAsync(bytes, cts.Token).ConfigureAwait(false);
                    await _pipe.FlushAsync(cts.Token).ConfigureAwait(false);
                    var line = await _reader!.ReadLineAsync(cts.Token).ConfigureAwait(false);
                    if (line == null) { Reset(); continue; }
                    LastError = null;
                    return JsonNode.Parse(line) as JsonObject;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    LastError = "Engine did not respond in time";
                    Reset();
                    return null;
                }
                catch (IOException e)
                {
                    LastError = e.Message;
                    Reset();
                }
            }
            return null;
        }
        finally { _lock.Release(); }
    }

    public Task<JsonObject?> CallAsync(string cmd, params (string key, JsonNode? value)[] args)
    {
        var o = new JsonObject { ["cmd"] = cmd };
        foreach (var (k, v) in args) o[k] = v;
        return CallAsync(o);
    }

    private async Task<bool> ConnectAsync(int timeoutMs, CancellationToken ct)
    {
        Reset();
        try
        {
            var p = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut, PipeOptions.Asynchronous);
            await p.ConnectAsync(timeoutMs, ct).ConfigureAwait(false);
            _pipe = p;
            _reader = new StreamReader(p, Encoding.UTF8, false, 4096, leaveOpen: true);
            return true;
        }
        catch (Exception e) when (e is TimeoutException or IOException or UnauthorizedAccessException)
        {
            LastError = "Engine is not running";
            return false;
        }
    }

    private void Reset()
    {
        try { _reader?.Dispose(); } catch { }
        try { _pipe?.Dispose(); } catch { }
        _reader = null; _pipe = null;
    }

    public void Dispose() { Reset(); _lock.Dispose(); }
}
