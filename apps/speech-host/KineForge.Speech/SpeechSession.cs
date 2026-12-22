// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Threading.Channels;
using KineForge.Spatial.Contracts;

namespace KineForge.Speech.Worker;

/// <summary>Runs the client's commands in order. Audio exists only between start and stop/cancel, only in
/// memory, and is zeroed as soon as it has been transcribed or cancelled.</summary>
internal sealed class SpeechSession : IAsyncDisposable
{
    public const int MaxSeconds = 120;
    private const int PartialIntervalMs = 1500;
    private const int PartialMaxSeconds = 30;

    private readonly MessageChannel _ch;
    private readonly WhisperEngine _engine;
    private readonly bool _partials;
    private readonly Channel<WorkerMessage> _queue = Channel.CreateUnbounded<WorkerMessage>(new() { SingleReader = true });
    private readonly SemaphoreSlim _infer = new(1, 1);
    private readonly object _audioLock = new();
    private readonly Task _loop;

    private CancellationTokenSource? _sessionCts;
    private readonly Func<string?, (IAudioSource? Source, CapabilityState Capability, string? Error)> _openSource;
    private IAudioSource? _mic;
    private float[]? _audio;
    private int _count;
    private bool _full;
    private string? _language;
    private bool _vad;
    private Task? _partialTask;
    private CancellationTokenSource? _partialCts;

    public SpeechState State { get; private set; } = SpeechState.Idle;
    public long LastActivity { get; private set; } = Stopwatch.GetTimestamp();

    /// <summary>Samples currently held in memory (0 outside a dictation). For tests and diagnostics.</summary>
    internal int BufferedSamples { get { lock (_audioLock) return _audio == null ? 0 : _count; } }
    internal bool HasBuffer { get { lock (_audioLock) return _audio != null; } }

    public SpeechSession(MessageChannel ch, WhisperEngine engine, bool partials,
        Func<string?, (IAudioSource?, CapabilityState, string?)>? openSource = null)
    {
        _openSource = openSource ?? MicCapture.Open;
        _ch = ch;
        _engine = engine;
        _partials = partials;
        _loop = Task.Run(RunAsync);
    }

    /// <summary>Called by the pipe reader. Cancel acts immediately; everything else is queued in order.</summary>
    public void Post(WorkerMessage m)
    {
        LastActivity = Stopwatch.GetTimestamp();
        if (m.Type == MessageTypes.Cancel)
        {
            try { _sessionCts?.Cancel(); } catch (ObjectDisposedException) { }
        }
        _queue.Writer.TryWrite(m);
    }

    private async Task RunAsync()
    {
        await foreach (var m in _queue.Reader.ReadAllAsync().ConfigureAwait(false))
        {
            try
            {
                switch (m.Type)
                {
                    case MessageTypes.Start: await StartAsync(m).ConfigureAwait(false); break;
                    case MessageTypes.Stop: await StopAsync(m.Id, m.Message).ConfigureAwait(false); break;
                    case MessageTypes.Cancel: await CancelAsync(m.Id).ConfigureAwait(false); break;
                    case MessageTypes.Unload:
                        if (_mic == null) _engine.Unload();
                        await ResultAsync(m.Id, CommandStatus.Ok).ConfigureAwait(false);
                        break;
                    case MessageTypes.Ping: await ResultAsync(m.Id, CommandStatus.Ok).ConfigureAwait(false); break;
                    default: await ResultAsync(m.Id, CommandStatus.Unsupported, $"Unknown command '{m.Type}'.").ConfigureAwait(false); break;
                }
            }
            catch (IOException) { return; }                 // pipe gone; Program exits
            catch (Exception ex)
            {
                WorkerLog.Info($"command {m.Type} failed: {ex.GetType().Name}: {ex.Message}");
                Discard();
                await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
                await ResultAsync(m.Id, CommandStatus.Failed, ex.Message).ConfigureAwait(false);
            }
            LastActivity = Stopwatch.GetTimestamp();
        }
    }

    private async Task StartAsync(WorkerMessage m)
    {
        if (_mic != null) { await ResultAsync(m.Id, CommandStatus.Denied, "Already listening.").ConfigureAwait(false); return; }
        if (string.IsNullOrEmpty(m.ModelPath) || string.IsNullOrEmpty(m.ModelSha256))
        { await ResultAsync(m.Id, CommandStatus.Failed, "No model given.").ConfigureAwait(false); return; }

        _sessionCts?.Dispose();
        _sessionCts = new CancellationTokenSource();
        var ct = _sessionCts.Token;
        _language = m.Language;
        _vad = m.UseVad;
        await SetStateAsync(SpeechState.Loading).ConfigureAwait(false);

        var entry = new ModelEntry(m.ModelId ?? "model", m.ModelId ?? "model", Path.GetFileName(m.ModelPath), false, m.ModelSize, m.ModelSha256);
        var store = new ModelStore(Path.GetDirectoryName(m.ModelPath)!);
        CommandResult verified;
        try { verified = await store.VerifyAsync(entry, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { await AbortStartAsync(m.Id, "Cancelled.").ConfigureAwait(false); return; }
        if (!verified.Succeeded)
        {
            await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
            await ResultAsync(m.Id, verified.Status, verified.Message).ConfigureAwait(false);
            return;
        }

        if (!_engine.IsLoaded(m.ModelPath))
        {
            try
            {
                var t = await Task.Run(() => _engine.Load(m.ModelPath), CancellationToken.None).ConfigureAwait(false);
                WorkerLog.Info($"model {m.ModelId} loaded in {t.TotalMilliseconds:F0} ms (runtime {WhisperEngine.LoadedRuntime}, threads {_engine.Threads})");
            }
            catch (Exception ex)
            {
                WorkerLog.Info($"model load failed: {ex.GetType().Name}: {ex.Message}");
                await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
                await ResultAsync(m.Id, CommandStatus.Failed, $"Could not load the speech model: {ex.Message}", nameof(CapabilityState.Failed)).ConfigureAwait(false);
                return;
            }
        }
        if (ct.IsCancellationRequested) { await AbortStartAsync(m.Id, "Cancelled.").ConfigureAwait(false); return; }

        // Nothing is captured before this point.
        var (mic, cap, error) = _openSource(m.MicrophoneId);
        if (mic == null)
        {
            WorkerLog.Info($"microphone open failed: {cap}");
            await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
            var status = cap == CapabilityState.PermissionRequired ? CommandStatus.Denied
                : cap == CapabilityState.Unavailable ? CommandStatus.Unavailable : CommandStatus.Failed;
            await ResultAsync(m.Id, status, error, cap.ToString()).ConfigureAwait(false);
            return;
        }
        lock (_audioLock)
        {
            _audio = new float[MaxSeconds * SampleConvert.WhisperRate];
            _count = 0;
            _full = false;
        }
        _mic = mic;
        mic.Samples += Append;
        mic.Stopped += ex =>
        {
            if (ex != null) Post(new WorkerMessage { Type = MessageTypes.Stop, Id = 0, Message = MicCapture.Classify(ex).Item3 });
        };
        WorkerLog.Info("listening started");
        await SetStateAsync(SpeechState.Listening).ConfigureAwait(false);
        await ResultAsync(m.Id, CommandStatus.Ok, $"runtime={WhisperEngine.LoadedRuntime}").ConfigureAwait(false);

        if (_partials)
        {
            _partialCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            _partialTask = Task.Run(() => PartialLoopAsync(_partialCts.Token));
        }
    }

    private async Task AbortStartAsync(int id, string message)
    {
        await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
        await ResultAsync(id, CommandStatus.Failed, message).ConfigureAwait(false);
    }

    private void Append(ReadOnlySpan<float> s)
    {
        bool reachedEnd = false;
        lock (_audioLock)
        {
            if (_audio == null || _full) return;
            int n = Math.Min(s.Length, _audio.Length - _count);
            s[..n].CopyTo(_audio.AsSpan(_count));
            _count += n;
            if (_count >= _audio.Length) { _full = true; reachedEnd = true; }
        }
        if (reachedEnd)
            Post(new WorkerMessage { Type = MessageTypes.Stop, Id = 0, Message = $"Reached the {MaxSeconds} s limit." });
    }

    private float[]? Snapshot(out int count)
    {
        lock (_audioLock)
        {
            count = _count;
            if (_audio == null || count == 0) return null;
            var copy = new float[count];
            Array.Copy(_audio, copy, count);
            return copy;
        }
    }

    private async Task PartialLoopAsync(CancellationToken ct)
    {
        int last = 0;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(PartialIntervalMs, ct).ConfigureAwait(false);
                int now;
                lock (_audioLock) now = _count;
                if (now - last < SampleConvert.WhisperRate || now > PartialMaxSeconds * SampleConvert.WhisperRate) continue;
                var copy = Snapshot(out now);
                if (copy == null) continue;
                last = now;
                try
                {
                    if (_vad && EnergyVad.FindSpeech(copy) == null) continue;
                    await _infer.WaitAsync(ct).ConfigureAwait(false);
                    try
                    {
                        var (text, lang) = await _engine.TranscribeAsync(copy, _language, ct).ConfigureAwait(false);
                        if (!ct.IsCancellationRequested && text.Length > 0)
                            await _ch.SendAsync(new WorkerMessage { Type = MessageTypes.Transcript, Text = text, Final = false, Language = lang }, ct).ConfigureAwait(false);
                    }
                    finally { _infer.Release(); }
                }
                finally { Array.Clear(copy); }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { WorkerLog.Info($"partial transcription failed: {ex.GetType().Name}"); }
    }

    private async Task StopPartialsAsync()
    {
        try { _partialCts?.Cancel(); } catch (ObjectDisposedException) { }
        if (_partialTask != null) await _partialTask.ConfigureAwait(false);
        _partialTask = null;
        _partialCts?.Dispose();
        _partialCts = null;
    }

    private async Task StopAsync(int id, string? reason)
    {
        if (_mic == null)
        {
            if (id != 0) await ResultAsync(id, CommandStatus.Ok, "Not listening.").ConfigureAwait(false);
            return;
        }
        var ct = _sessionCts?.Token ?? CancellationToken.None;
        _mic.Dispose();
        _mic = null;
        await StopPartialsAsync().ConfigureAwait(false);
        if (reason != null) WorkerLog.Info($"capture ended: {reason}");
        await SetStateAsync(SpeechState.Transcribing, reason).ConfigureAwait(false);

        var audio = Snapshot(out int count);
        lock (_audioLock) { if (_audio != null) Array.Clear(_audio); _audio = null; _count = 0; }
        try
        {
            string text = "";
            string? lang = _language;
            if (audio != null)
            {
                ReadOnlyMemory<float> span = audio;
                bool speech = true;
                if (_vad)
                {
                    var r = EnergyVad.FindSpeech(audio);
                    if (r == null) speech = false;
                    else span = audio.AsMemory(r.Value.Start, r.Value.Length);
                }
                if (speech)
                {
                    var sw = Stopwatch.StartNew();
                    await _infer.WaitAsync(ct).ConfigureAwait(false);
                    try { (text, lang) = await _engine.TranscribeAsync(span, _language, ct).ConfigureAwait(false); }
                    finally { _infer.Release(); }
                    WorkerLog.Info($"final transcription of {span.Length / (double)SampleConvert.WhisperRate:F1} s audio took {sw.ElapsedMilliseconds} ms");
                }
            }
            await _ch.SendAsync(new WorkerMessage { Type = MessageTypes.Transcript, Text = text, Final = true, Language = lang }).ConfigureAwait(false);
            await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
            if (id != 0) await ResultAsync(id, CommandStatus.Ok).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
            if (id != 0) await ResultAsync(id, CommandStatus.Failed, "Cancelled.").ConfigureAwait(false);
        }
        finally
        {
            if (audio != null) Array.Clear(audio);
        }
    }

    private async Task CancelAsync(int id)
    {
        bool wasActive = _mic != null;
        Discard();
        await StopPartialsAsync().ConfigureAwait(false);
        if (wasActive) WorkerLog.Info("listening cancelled; audio discarded");
        await SetStateAsync(SpeechState.Idle).ConfigureAwait(false);
        await ResultAsync(id, CommandStatus.Ok).ConfigureAwait(false);
    }

    /// <summary>Closes the microphone and zeroes the buffer without transcribing.</summary>
    private void Discard()
    {
        _mic?.Dispose();
        _mic = null;
        lock (_audioLock)
        {
            if (_audio != null) Array.Clear(_audio);
            _audio = null;
            _count = 0;
        }
    }

    private async Task SetStateAsync(SpeechState s, string? message = null)
    {
        State = s;
        LastActivity = Stopwatch.GetTimestamp();
        await _ch.SendAsync(new WorkerMessage { Type = MessageTypes.State, State = s.ToString(), Message = message }).ConfigureAwait(false);
    }

    private Task ResultAsync(int id, CommandStatus status, string? message = null, string? capability = null) =>
        _ch.SendAsync(new WorkerMessage { Type = MessageTypes.Result, Id = id, Status = status.ToString(), Message = message, Capability = capability });

    public async ValueTask DisposeAsync()
    {
        try { _sessionCts?.Cancel(); } catch (ObjectDisposedException) { }
        _queue.Writer.TryComplete();
        Discard();
        try { await StopPartialsAsync().ConfigureAwait(false); } catch { }
        try { await _loop.ConfigureAwait(false); } catch { }
        _sessionCts?.Dispose();
    }
}
