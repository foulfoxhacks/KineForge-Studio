// SPDX-License-Identifier: Apache-2.0
// KineForge speech worker.
//   serve: KineForge.Speech --pipe NAME [--parent PID] [--gpu] [--threads N] [--idle-seconds N] [--no-partials]
//   bench: KineForge.Speech --bench --model PATH --wav PATH [--gpu] [--threads N] [--runs N] [--language xx]
// Exit codes: 0 normal (idle, client gone, shutdown), 2 bad arguments, 3 no client connected.
using System.Diagnostics;
using System.IO.Pipes;
using KineForge.Speech;
using KineForge.Speech.Worker;

var opts = Args.Parse(args);
if (opts == null)
{
    Console.Error.WriteLine("usage: KineForge.Speech --pipe NAME [--parent PID] [--gpu] [--threads N] [--idle-seconds N] [--no-partials]");
    Console.Error.WriteLine("       KineForge.Speech --bench --model PATH --wav PATH [--gpu] [--threads N] [--runs N] [--language xx]");
    return 2;
}
WhisperEngine.ConfigureRuntime(opts.Gpu);
if (opts.Bench) return await Bench.RunAsync(opts);

WorkerLog.Init(SpeechPaths.LogsDir);
WorkerLog.Info($"worker start (gpu requested: {opts.Gpu}, threads {opts.Threads}, idle {opts.IdleSeconds} s)");

using var stop = new CancellationTokenSource();
if (opts.ParentPid is int ppid)
{
    try
    {
        var parent = Process.GetProcessById(ppid);
        _ = parent.WaitForExitAsync().ContinueWith(_ => { WorkerLog.Info("parent exited"); stop.Cancel(); }, TaskScheduler.Default);
    }
    catch (ArgumentException) { WorkerLog.Info("parent not running"); return 0; }
}

var server = new NamedPipeServerStream(opts.Pipe!, PipeDirection.InOut, 1, PipeTransmissionMode.Byte,
    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
try
{
    using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
    connectTimeout.CancelAfter(TimeSpan.FromSeconds(30));
    await server.WaitForConnectionAsync(connectTimeout.Token);
}
catch (OperationCanceledException)
{
    WorkerLog.Info("no client connected");
    await server.DisposeAsync();
    return 3;
}

await using var channel = new MessageChannel(server);
using var engine = new WhisperEngine(opts.Gpu, opts.Threads);
await using var session = new SpeechSession(channel, engine, opts.Partials);
await channel.SendAsync(new WorkerMessage
{
    Type = MessageTypes.Hello, Version = WorkerMessage.ProtocolVersion, ProcessId = Environment.ProcessId,
    Runtime = opts.Gpu ? "vulkan-preferred" : "cpu",
});

var idleWatch = Task.Run(async () =>
{
    while (!stop.IsCancellationRequested)
    {
        try { await Task.Delay(1000, stop.Token); } catch (OperationCanceledException) { return; }
        if (session.State == KineForge.Spatial.Contracts.SpeechState.Idle
            && Stopwatch.GetElapsedTime(session.LastActivity).TotalSeconds >= opts.IdleSeconds)
        {
            WorkerLog.Info("idle shutdown");
            try { await channel.SendAsync(new WorkerMessage { Type = MessageTypes.Bye, Message = "idle" }); } catch (IOException) { }
            stop.Cancel();
            return;
        }
    }
});

try
{
    while (!stop.IsCancellationRequested)
    {
        var m = await channel.ReceiveAsync(stop.Token);
        if (m == null) { WorkerLog.Info("client disconnected"); break; }
        if (m.Type == MessageTypes.Shutdown)
        {
            WorkerLog.Info("shutdown requested");
            try { await channel.SendAsync(new WorkerMessage { Type = MessageTypes.Bye, Message = "shutdown" }); } catch (IOException) { }
            break;
        }
        session.Post(m);
    }
}
catch (OperationCanceledException) { }
catch (IOException) { WorkerLog.Info("pipe broken"); }
catch (InvalidDataException ex) { WorkerLog.Info($"protocol error: {ex.Message}"); }
stop.Cancel();
await idleWatch;
WorkerLog.Info("worker exit");
return 0;

internal sealed class Args
{
    public string? Pipe;
    public int? ParentPid;
    public bool Gpu;
    public int Threads = DefaultThreads();
    public int IdleSeconds = 120;
    public bool Partials = true;
    public bool Bench;
    public string? Model, Wav, Language;
    public int Runs = 3;

    /// <summary>Half the logical processors, at most 4: the VR game and pose inference need the rest.</summary>
    public static int DefaultThreads() => Math.Clamp(Environment.ProcessorCount / 2, 1, 4);

    public static Args? Parse(string[] a)
    {
        var o = new Args();
        for (int i = 0; i < a.Length; i++)
        {
            string Next() => i + 1 < a.Length ? a[++i] : throw new ArgumentException(a[i]);
            try
            {
                switch (a[i])
                {
                    case "--pipe": o.Pipe = Next(); break;
                    case "--parent": o.ParentPid = int.Parse(Next()); break;
                    case "--gpu": o.Gpu = true; break;
                    case "--threads": o.Threads = Math.Clamp(int.Parse(Next()), 1, 64); break;
                    case "--idle-seconds": o.IdleSeconds = Math.Max(1, int.Parse(Next())); break;
                    case "--no-partials": o.Partials = false; break;
                    case "--bench": o.Bench = true; break;
                    case "--model": o.Model = Next(); break;
                    case "--wav": o.Wav = Next(); break;
                    case "--runs": o.Runs = Math.Clamp(int.Parse(Next()), 1, 50); break;
                    case "--language": o.Language = Next(); break;
                    default: return null;
                }
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException or OverflowException) { return null; }
        }
        if (o.Bench) return o.Model != null && o.Wav != null ? o : null;
        return string.IsNullOrWhiteSpace(o.Pipe) ? null : o;
    }
}
