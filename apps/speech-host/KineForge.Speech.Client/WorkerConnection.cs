// SPDX-License-Identifier: Apache-2.0
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO.Pipes;

namespace KineForge.Speech.Client;

/// <summary>One running worker process and its pipe.</summary>
internal sealed class WorkerConnection : IAsyncDisposable
{
    private readonly Process _process;
    private readonly MessageChannel _channel;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<WorkerMessage>> _pending = new();
    private readonly CancellationTokenSource _readCts = new();
    private Task? _readLoop;
    private int _nextId;
    private int _exitSignalled;

    public bool Gpu { get; }
    public int ProcessId => _process.Id;
    /// <summary>True once the worker said goodbye or we asked it to shut down: its exit is not a crash.</summary>
    public bool ExpectedExit { get; private set; }

    public event Action<WorkerMessage>? Message;
    /// <summary>Raised once when the pipe closes. Argument: exit code if the process has exited.</summary>
    public event Action<WorkerConnection, int?>? Closed;

    private WorkerConnection(Process process, MessageChannel channel, bool gpu)
    {
        _process = process;
        _channel = channel;
        Gpu = gpu;
    }

    public static async Task<WorkerConnection> StartAsync(string exe, bool gpu, SpeechClientOptions o, CancellationToken ct)
    {
        var pipe = PipeNames.New();
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        psi.ArgumentList.Add("--pipe"); psi.ArgumentList.Add(pipe);
        psi.ArgumentList.Add("--parent"); psi.ArgumentList.Add(Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("--idle-seconds"); psi.ArgumentList.Add(o.IdleSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (o.Threads is int t) { psi.ArgumentList.Add("--threads"); psi.ArgumentList.Add(t.ToString(System.Globalization.CultureInfo.InvariantCulture)); }
        if (gpu) psi.ArgumentList.Add("--gpu");
        if (!o.Partials) psi.ArgumentList.Add("--no-partials");

        var process = Process.Start(psi) ?? throw new InvalidOperationException("The speech worker did not start.");
        var client = new NamedPipeClientStream(".", pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(o.ConnectTimeout);
            var exited = process.WaitForExitAsync(timeout.Token);
            var connect = client.ConnectAsync(timeout.Token);
            if (await Task.WhenAny(connect, exited).ConfigureAwait(false) == exited && !connect.IsCompleted)
                throw new InvalidOperationException($"The speech worker exited during start (exit code {SafeExitCode(process)}).");
            await connect.ConfigureAwait(false);

            var channel = new MessageChannel(client);
            var hello = await channel.ReceiveAsync(timeout.Token).ConfigureAwait(false);
            if (hello == null || hello.Type != MessageTypes.Hello)
                throw new InvalidDataException("The speech worker did not identify itself.");
            if (hello.Version != WorkerMessage.ProtocolVersion)
                throw new InvalidDataException($"Speech worker protocol {hello.Version}, expected {WorkerMessage.ProtocolVersion}.");
            var conn = new WorkerConnection(process, channel, gpu);
            conn._readLoop = Task.Run(conn.ReadLoopAsync);
            return conn;
        }
        catch
        {
            await client.DisposeAsync().ConfigureAwait(false);
            try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { }
            process.Dispose();
            throw;
        }
    }

    private static string SafeExitCode(Process p)
    {
        try { return p.ExitCode.ToString(System.Globalization.CultureInfo.InvariantCulture); } catch (InvalidOperationException) { return "unknown"; }
    }

    private async Task ReadLoopAsync()
    {
        try
        {
            while (true)
            {
                var m = await _channel.ReceiveAsync(_readCts.Token).ConfigureAwait(false);
                if (m == null) break;
                if (m.Type == MessageTypes.Bye) { ExpectedExit = true; continue; }
                if (m.Type == MessageTypes.Result && _pending.TryRemove(m.Id, out var tcs)) { tcs.TrySetResult(m); continue; }
                try { Message?.Invoke(m); } catch (Exception) { /* a subscriber's fault must not kill the connection */ }
            }
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or InvalidDataException or ObjectDisposedException or System.Text.Json.JsonException) { }
        SignalClosed();
    }

    private void SignalClosed()
    {
        if (Interlocked.Exchange(ref _exitSignalled, 1) != 0) return;
        foreach (var kv in _pending)
            if (_pending.TryRemove(kv.Key, out var tcs))
                tcs.TrySetResult(new WorkerMessage { Type = MessageTypes.Result, Id = kv.Key, Status = "Failed", Message = "The speech worker stopped." });
        int? code = null;
        try { if (_process.WaitForExit(2000)) code = _process.ExitCode; } catch (InvalidOperationException) { }
        Closed?.Invoke(this, code);
    }

    /// <summary>Sends a request and waits for its result (or the worker going away).</summary>
    public async Task<WorkerMessage> RequestAsync(WorkerMessage m, TimeSpan timeout, CancellationToken ct)
    {
        m.Id = Interlocked.Increment(ref _nextId);
        var tcs = new TaskCompletionSource<WorkerMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[m.Id] = tcs;
        try
        {
            await _channel.SendAsync(m, ct).ConfigureAwait(false);
        }
        catch (IOException)
        {
            _pending.TryRemove(m.Id, out _);
            return new WorkerMessage { Type = MessageTypes.Result, Id = m.Id, Status = "Failed", Message = "The speech worker is not reachable." };
        }
        try
        {
            return await tcs.Task.WaitAsync(timeout, ct).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            _pending.TryRemove(m.Id, out _);
            return new WorkerMessage { Type = MessageTypes.Result, Id = m.Id, Status = "Failed", Message = "The speech worker did not answer in time." };
        }
        catch (OperationCanceledException)
        {
            _pending.TryRemove(m.Id, out _);
            throw;
        }
    }

    /// <summary>Asks the worker to exit; kills it if it does not within the timeout.</summary>
    public async Task ShutdownAsync(TimeSpan timeout)
    {
        ExpectedExit = true;
        try { await _channel.SendAsync(new WorkerMessage { Type = MessageTypes.Shutdown }).ConfigureAwait(false); }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException) { }
        try { await _process.WaitForExitAsync().WaitAsync(timeout).ConfigureAwait(false); }
        catch (TimeoutException) { try { _process.Kill(); } catch (InvalidOperationException) { } }
    }

    /// <summary>For tests: simulate a crash.</summary>
    internal void Kill()
    {
        try { _process.Kill(); } catch (InvalidOperationException) { }
    }

    public async ValueTask DisposeAsync()
    {
        if (!_process.HasExited) await ShutdownAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false);
        _readCts.Cancel();
        if (_readLoop != null) await _readLoop.ConfigureAwait(false);
        await _channel.DisposeAsync().ConfigureAwait(false);
        _process.Dispose();
        _readCts.Dispose();
    }
}
