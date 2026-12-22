// SPDX-License-Identifier: Apache-2.0
// KB-05..08: local dictation for the Spatial keyboard.
//  - The worker process exists only while needed: started by StartAsync, exits after IdleSeconds of idle.
//  - Nothing is recorded before StartAsync. The worker keeps audio in memory and zeroes it after use.
//  - Transcripts are delivered through TranscriptReceived only; this class never types or sends text.
//  - A worker crash is reported (State Error, Capability Failed) and the worker is restarted with bounded
//    backoff. A crashed dictation is not resumed: the user starts again.
// Events are raised on a worker-reader thread; UI subscribers marshal to their own thread.
using KineForge.Spatial.Contracts;

namespace KineForge.Speech.Client;

public sealed class SpeechClientOptions
{
    /// <summary>Path of KineForge.Speech.exe; found next to the host or in the build output when null.</summary>
    public string? WorkerPath { get; init; }
    /// <summary>Model folder; defaults to %LOCALAPPDATA%\KineForge\models (honours KINEFORGE_DATA_DIR).</summary>
    public string? ModelsDir { get; init; }
    /// <summary>The worker exits after this many idle seconds, releasing the model's memory.</summary>
    public int IdleSeconds { get; init; } = 120;
    /// <summary>Partial transcripts while listening (costs extra inference every 1.5 s).</summary>
    public bool Partials { get; init; } = true;
    /// <summary>whisper threads; null = half the logical processors, at most 4.</summary>
    public int? Threads { get; init; }
    /// <summary>Used for model downloads only.</summary>
    public HttpClient? Http { get; init; }
    public Func<Backoff> RestartBackoff { get; init; } = Backoff.Default;
    public TimeSpan ConnectTimeout { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan StartTimeout { get; init; } = TimeSpan.FromMinutes(2);
    public TimeSpan StopTimeout { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>Override for tests.</summary>
    public Func<IReadOnlyList<MicrophoneInfo>>? MicrophoneSource { get; init; }
}

public sealed class SpeechClient : ISpeechProvider
{
    public const string ModuleId = "kineforge.speech";
    private static readonly HttpClient SharedHttp = new() { Timeout = Timeout.InfiniteTimeSpan };

    private readonly SpeechClientOptions _o;
    private readonly ModelStore _store;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _sync = new();
    private readonly Backoff _backoff;
    private WorkerConnection? _worker;
    private bool _started, _disposed;
    private string? _crash;                  // set while the worker is down after a crash
    private string? _permission;             // set when Windows denied microphone access
    private bool _lastGpu;
    private CancellationTokenSource? _restartCts;
    private Task? _restartTask;
    private IReadOnlyList<MicrophoneInfo> _mics = [];
    private IReadOnlyList<SpeechModelInfo> _models = [];

    public SpeechClient(SpeechClientOptions? options = null)
    {
        _o = options ?? new SpeechClientOptions();
        _store = new ModelStore(_o.ModelsDir ?? SpeechPaths.ModelsDir, _o.Http ?? SharedHttp);
        _backoff = _o.RestartBackoff();
        _models = _store.List();
    }

    public string Id => ModuleId;
    public Capability Capability { get; private set; } = Capability.Disabled("Speech has not been started.");
    public event Action<Capability>? CapabilityChanged;
    public IReadOnlyList<MicrophoneInfo> Microphones => _mics;
    public IReadOnlyList<SpeechModelInfo> Models => _models;
    public SpeechState State { get; private set; } = SpeechState.Idle;
    public string? LastError { get; private set; }
    public event Action<SpeechState>? StateChanged;
    public event Action<Transcript>? TranscriptReceived;

    /// <summary>Worker process id while one runs (diagnostics and tests).</summary>
    public int? WorkerProcessId => _worker?.ProcessId;
    internal WorkerConnection? Worker => _worker;
    /// <summary>The worker executable, or null when it is not installed.</summary>
    public string? WorkerPath => _o.WorkerPath != null ? (IsWorker(_o.WorkerPath) ? _o.WorkerPath : null) : FindWorker();

    public static string? FindWorker()
    {
        const string exe = "KineForge.Speech.exe";
        var baseDir = AppContext.BaseDirectory;
        var direct = Path.Combine(baseDir, exe);
        if (IsWorker(direct)) return direct;
        // Source tree: out/dotnet/bin/<project>/<config>/ (UseArtifactsOutput).
        foreach (var cfg in new[] { "release", "debug" })
        {
            var p = Path.GetFullPath(Path.Combine(baseDir, "..", "..", "KineForge.Speech", cfg, exe));
            if (IsWorker(p)) return p;
        }
        return null;
    }

    /// <summary>The apphost alone is not enough (MSBuild copies a stray one next to referencing projects).</summary>
    private static bool IsWorker(string exePath) =>
        File.Exists(exePath) && File.Exists(Path.ChangeExtension(exePath, ".dll"));

    // ---- ISpatialModule ----

    public Task StartAsync(CancellationToken ct)
    {
        _started = true;
        Refresh();
        return Task.CompletedTask;
    }

    /// <summary>Module stop (the host shutting speech down): ends any dictation and the worker.</summary>
    async Task ISpatialModule.StopAsync(CancellationToken ct)
    {
        _started = false;
        StopRestarts();
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { await ShutdownWorkerAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
        SetState(SpeechState.Idle);
        SetCapability(Capability.Disabled("Speech has been stopped."));
    }

    /// <summary>Re-reads microphones and installed models and re-evaluates the capability.</summary>
    public void Refresh()
    {
        _mics = (_o.MicrophoneSource ?? Speech.Microphones.List)();
        _models = _store.List();
        SetCapability(Evaluate());
    }

    private Capability Evaluate()
    {
        if (!_started) return Capability.Disabled("Speech has not been started.");
        if (WorkerPath == null) return Capability.Unsupported("The speech worker (KineForge.Speech.exe) is not installed.");
        if (_crash != null) return Capability.Failed(_crash);
        if (_permission != null) return Capability.PermissionRequired(_permission);
        if (_mics.Count == 0) return Capability.Unavailable("No microphone is connected.");
        if (!_models.Any(m => m.Installed)) return Capability.Unavailable("No speech model is installed. Install one to use dictation.");
        return Capability.Available;
    }

    // ---- models ----

    public async Task<CommandResult> InstallModelAsync(string modelId, IProgress<double>? progress, CancellationToken ct)
    {
        var m = ModelCatalog.Find(modelId);
        if (m == null) return CommandResult.Failed($"Unknown model '{modelId}'.");
        var r = await _store.InstallAsync(m, progress, ct).ConfigureAwait(false);
        Refresh();
        return r;
    }

    public async Task<CommandResult> RemoveModelAsync(string modelId)
    {
        var m = ModelCatalog.Find(modelId);
        if (m == null) return CommandResult.Failed($"Unknown model '{modelId}'.");
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            if (State is SpeechState.Loading or SpeechState.Listening or SpeechState.Transcribing)
                return CommandResult.Denied("Stop dictation before removing a model.");
            if (_worker != null)
                await _worker.RequestAsync(new WorkerMessage { Type = MessageTypes.Unload }, TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
            var r = _store.Remove(m);
            Refresh();
            return r;
        }
        finally { _gate.Release(); }
    }

    // ---- dictation ----

    public async Task<CommandResult> StartAsync(SpeechOptions options, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_started) return CommandResult.Unavailable("Speech has not been started.");
        var m = ModelCatalog.Find(options.ModelId);
        if (m == null) return Fail(CommandResult.Failed($"Unknown model '{options.ModelId}'."));
        if (!_store.IsInstalled(m)) return Fail(CommandResult.Unavailable($"Model '{m.Id}' is not installed."));
        var lang = NormalizeLanguage(options.Language);
        if (m.EnglishOnly && lang != null && lang != "en")
            return Fail(CommandResult.Failed($"'{m.DisplayName}' understands English only. Choose a multilingual model for '{lang}'."));
        var exe = WorkerPath;
        if (exe == null) return Fail(CommandResult.Unsupported("The speech worker (KineForge.Speech.exe) is not installed."));

        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (State is SpeechState.Loading or SpeechState.Listening or SpeechState.Transcribing)
                return CommandResult.Denied("Dictation is already running.");
            StopRestarts();
            _permission = null;
            if (_crash != null) _backoff.Reset();   // an explicit start retries even after the backoff gave up
            var ensured = await EnsureWorkerAsync(options.PreferGpu, ct).ConfigureAwait(false);
            if (!ensured.Succeeded) return Fail(ensured);

            var res = await _worker!.RequestAsync(new WorkerMessage
            {
                Type = MessageTypes.Start,
                MicrophoneId = string.IsNullOrWhiteSpace(options.MicrophoneId) ? Speech.Microphones.DefaultId : options.MicrophoneId,
                ModelId = m.Id,
                ModelPath = _store.PathOf(m),
                ModelSha256 = m.Sha256,
                ModelSize = m.SizeBytes,
                Language = m.EnglishOnly ? "en" : lang,
                UseVad = options.UseVad,
            }, _o.StartTimeout, ct).ConfigureAwait(false);
            var result = ToResult(res);
            if (result.Succeeded)
            {
                LastError = null;
                _backoff.Reset();
            }
            else
            {
                if (res.Capability == nameof(CapabilityState.PermissionRequired)) _permission = result.Message;
                if (res.Capability == nameof(CapabilityState.Unavailable)) Refresh();
                Fail(result);
            }
            SetCapability(Evaluate());
            return result;
        }
        catch (OperationCanceledException)
        {
            await CancelAsync().ConfigureAwait(false);
            throw;
        }
        catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or System.ComponentModel.Win32Exception)
        {
            return Fail(CommandResult.Failed($"The speech worker could not be started: {ex.Message}"));
        }
        finally { _gate.Release(); }
    }

    /// <summary>Stops listening; the final transcript arrives through TranscriptReceived before this returns.</summary>
    public async Task<CommandResult> StopAsync(CancellationToken ct)
    {
        var w = _worker;
        if (w == null) return CommandResult.Ok;
        var res = await w.RequestAsync(new WorkerMessage { Type = MessageTypes.Stop }, _o.StopTimeout, ct).ConfigureAwait(false);
        var r = ToResult(res);
        if (!r.Succeeded) Fail(r);
        return r;
    }

    /// <summary>Stops listening or transcribing without a result; the audio is discarded.</summary>
    public async Task CancelAsync()
    {
        var w = _worker;
        if (w == null) return;
        await w.RequestAsync(new WorkerMessage { Type = MessageTypes.Cancel }, TimeSpan.FromSeconds(10), CancellationToken.None).ConfigureAwait(false);
    }

    // ---- worker lifecycle ----

    private async Task<CommandResult> EnsureWorkerAsync(bool gpu, CancellationToken ct)
    {
        if (_worker != null && _worker.Gpu == gpu) return CommandResult.Ok;
        if (_worker != null) await ShutdownWorkerAsync().ConfigureAwait(false);   // runtime change needs a new process
        _lastGpu = gpu;
        var w = await WorkerConnection.StartAsync(WorkerPath!, gpu, _o, ct).ConfigureAwait(false);
        w.Message += OnWorkerMessage;
        w.Closed += OnWorkerClosed;
        lock (_sync) _worker = w;
        _crash = null;
        return CommandResult.Ok;
    }

    private async Task ShutdownWorkerAsync()
    {
        WorkerConnection? w;
        lock (_sync) { w = _worker; _worker = null; }
        if (w == null) return;
        await w.ShutdownAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        await w.DisposeAsync().ConfigureAwait(false);
    }

    private void OnWorkerMessage(WorkerMessage m)
    {
        switch (m.Type)
        {
            case MessageTypes.State when Enum.TryParse<SpeechState>(m.State, out var s):
                SetState(s);
                break;
            case MessageTypes.Transcript:
                TranscriptReceived?.Invoke(new Transcript(m.Text ?? "", m.Final, m.Language, MonoTime.Now));
                break;
        }
    }

    private void OnWorkerClosed(WorkerConnection w, int? exitCode)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_worker, w)) return;   // an old connection we already replaced
            _worker = null;
        }
        _ = w.DisposeAsync().AsTask();
        if (w.ExpectedExit || _disposed)
        {
            if (State != SpeechState.Idle) SetState(SpeechState.Idle);
            return;
        }
        _crash = $"The speech worker stopped unexpectedly (exit code {exitCode?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "unknown"}).";
        LastError = _crash;
        SetState(SpeechState.Error);
        SetCapability(Evaluate());
        if (_started) ScheduleRestart();
    }

    private void ScheduleRestart()
    {
        StopRestarts();
        var cts = new CancellationTokenSource();
        _restartCts = cts;
        _restartTask = Task.Run(() => RestartLoopAsync(cts.Token));
    }

    private void StopRestarts()
    {
        try { _restartCts?.Cancel(); } catch (ObjectDisposedException) { }
        _restartCts = null;
    }

    private async Task RestartLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            var delay = _backoff.Next();
            if (delay == null)
            {
                _crash = $"The speech worker keeps failing ({_backoff.MaxAttempts} restarts). {LastError}";
                SetCapability(Evaluate());
                return;
            }
            try { await Task.Delay(delay.Value, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }
            if (!await _gate.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
            {
                // A user command holds the gate and will start the worker itself.
                return;
            }
            try
            {
                if (ct.IsCancellationRequested || _worker != null) return;
                await EnsureWorkerAsync(_lastGpu, ct).ConfigureAwait(false);
                SetState(SpeechState.Idle);
                SetCapability(Evaluate());
                return;
            }
            catch (Exception ex) when (ex is InvalidOperationException or InvalidDataException or IOException or OperationCanceledException or System.ComponentModel.Win32Exception)
            {
                if (ct.IsCancellationRequested) return;
                LastError = $"Restarting the speech worker failed: {ex.Message}";
            }
            finally { _gate.Release(); }
        }
    }

    /// <summary>For tests: start the worker without starting dictation.</summary>
    internal async Task<CommandResult> StartWorkerAsync(bool gpu, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try { return await EnsureWorkerAsync(gpu, ct).ConfigureAwait(false); }
        finally { _gate.Release(); }
    }

    /// <summary>For tests: wait for a pending restart attempt to finish.</summary>
    internal Task RestartTask => _restartTask ?? Task.CompletedTask;

    // ---- helpers ----

    internal static string? NormalizeLanguage(string? lang)
    {
        if (string.IsNullOrWhiteSpace(lang)) return null;
        var l = lang.Trim().ToLowerInvariant();
        if (l == "auto") return null;
        int dash = l.IndexOfAny(['-', '_']);
        return dash > 0 ? l[..dash] : l;   // "en-US" -> "en"
    }

    private static CommandResult ToResult(WorkerMessage m)
    {
        var status = Enum.TryParse<CommandStatus>(m.Status, out var s) ? s : CommandStatus.Failed;
        return status == CommandStatus.Ok ? (m.Message == null ? CommandResult.Ok : new CommandResult(CommandStatus.Ok, m.Message)) : new CommandResult(status, m.Message);
    }

    private CommandResult Fail(CommandResult r)
    {
        LastError = r.Message;
        return r;
    }

    private void SetState(SpeechState s)
    {
        if (State == s) return;
        State = s;
        StateChanged?.Invoke(s);
    }

    private void SetCapability(Capability c)
    {
        if (Capability == c) return;
        Capability = c;
        CapabilityChanged?.Invoke(c);
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        StopRestarts();
        await _gate.WaitAsync().ConfigureAwait(false);
        try { await ShutdownWorkerAsync().ConfigureAwait(false); }
        finally { _gate.Release(); }
        _restartCts?.Dispose();
    }
}
