// SPDX-License-Identifier: Apache-2.0
// MEDIA-04: audio devices and per-application volume for Spatial.
using KineForge.Spatial.Contracts;

namespace KineForge.Media.Audio;

public sealed class AudioMixer : IAudioMixer
{
    /// <summary>Per-app volume changes made by other programs raise no notification this module
    /// registers for, so the state is also re-read at this interval while running.</summary>
    public static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly IAudioBackend _backend;
    private readonly TimeSpan _poll;
    private readonly ModuleState _state = new(Capability.Unavailable("Not started."));
    private readonly object _gate = new();
    private readonly object _refreshGate = new();
    private AudioSnapshot _snapshot = AudioSnapshot.Empty;
    private Timer? _timer;
    private int _refreshQueued;
    private volatile bool _running;

    public AudioMixer() : this(new CoreAudioBackend(), PollInterval) { }

    internal AudioMixer(IAudioBackend backend, TimeSpan poll)
    {
        _backend = backend;
        _poll = poll;
        _state.Changed += c => CapabilityChanged?.Invoke(c);
    }

    public string Id => "kineforge.media.audio";
    public Capability Capability => _state.Current;
    public event Action<Capability>? CapabilityChanged;
    public event Action? Changed;

    public IReadOnlyList<AudioEndpointInfo> Endpoints { get { lock (_gate) return _snapshot.Endpoints; } }
    public IReadOnlyList<AudioAppSession> AppSessions { get { lock (_gate) return _snapshot.Sessions; } }

    public Task StartAsync(CancellationToken ct)
    {
        if (_running) return Task.CompletedTask;
        // Core Audio notification registration must happen on an MTA thread; pool threads are MTA,
        // the host's UI thread may not be.
        return Task.Run(() =>
        {
            var cap = _backend.Start();
            if (!cap.IsAvailable)
            {
                _state.Set(cap);
                return;
            }
            _running = true;
            _backend.Changed += QueueRefresh;
            _state.Set(Capability.Available);
            Refresh();
            if (_poll > TimeSpan.Zero) _timer = new Timer(_ => QueueRefresh(), null, _poll, _poll);
        }, ct);
    }

    public Task StopAsync(CancellationToken ct)
    {
        if (!_running) return Task.CompletedTask;
        return Task.Run(() =>
        {
            _running = false;
            _backend.Changed -= QueueRefresh;
            _timer?.Dispose();
            _timer = null;
            lock (_refreshGate) _backend.Stop();
            lock (_gate) _snapshot = AudioSnapshot.Empty;
            _state.Set(Capability.Unavailable("Stopped."));
            Changed?.Invoke();
        }, ct);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        _backend.Dispose();
    }

    private void QueueRefresh()
    {
        if (!_running || Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        ThreadPool.QueueUserWorkItem(_ => Refresh());
    }

    /// <summary>Reads the audio state now. Raises <see cref="Changed"/> only if something differs.</summary>
    public void Refresh()
    {
        lock (_refreshGate)
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            if (!_running) return;
            AudioSnapshot next;
            try { next = _backend.Read(); }
            catch (Exception ex)
            {
                _state.Set(Capability.Failed($"Reading audio devices failed: {ex.Message}"));
                return;
            }
            _state.Set(next.Endpoints.Count == 0
                ? Capability.Unavailable("No active audio devices.")
                : Capability.Available);
            bool changed;
            lock (_gate)
            {
                changed = !_snapshot.SameAs(next);
                _snapshot = next;
            }
            if (changed) Changed?.Invoke();
        }
    }

    public Task<CommandResult> SetEndpointVolumeAsync(string endpointId, float volume, CancellationToken ct = default) =>
        Run(ct, () => CheckVolume(volume) ?? CheckEndpoint(endpointId), () => _backend.SetEndpointVolume(endpointId, volume));

    public Task<CommandResult> SetEndpointMuteAsync(string endpointId, bool muted, CancellationToken ct = default) =>
        Run(ct, () => CheckEndpoint(endpointId), () => _backend.SetEndpointMute(endpointId, muted));

    public Task<CommandResult> SetAppVolumeAsync(string sessionId, float volume, CancellationToken ct = default) =>
        Run(ct, () => CheckVolume(volume) ?? CheckSession(sessionId), () => _backend.SetAppVolume(sessionId, volume));

    public Task<CommandResult> SetAppMuteAsync(string sessionId, bool muted, CancellationToken ct = default) =>
        Run(ct, () => CheckSession(sessionId), () => _backend.SetAppMute(sessionId, muted));

    public Task<CommandResult> SetDefaultEndpointAsync(string endpointId, CancellationToken ct = default)
    {
        if (!_running) return Task.FromResult(NotRunning());
        var bad = CheckEndpoint(endpointId);
        if (bad is not null) return Task.FromResult(bad);
        try { return Task.FromResult(_backend.SetDefaultEndpoint(endpointId)); }
        catch (Exception ex) { return Task.FromResult(CommandResult.Failed(ex.Message)); }
    }

    private Task<CommandResult> Run(CancellationToken ct, Func<CommandResult?> validate, Action action)
    {
        if (!_running) return Task.FromResult(NotRunning());
        var bad = validate();
        if (bad is not null) return Task.FromResult(bad);
        return Task.Run(() =>
        {
            try { action(); }
            catch (KeyNotFoundException ex) { return CommandResult.Unavailable(ex.Message); }
            catch (Exception ex) { return CommandResult.Failed(ex.Message); }
            Refresh();
            return CommandResult.Ok;
        }, ct);
    }

    private CommandResult NotRunning() =>
        CommandResult.Unavailable("Audio mixer is not running: " + (Capability.Reason ?? Capability.State.ToString()));

    private static CommandResult? CheckVolume(float v) =>
        float.IsFinite(v) && v >= 0f && v <= 1f ? null : CommandResult.Failed($"Volume must be between 0 and 1 (got {v}).");

    private CommandResult? CheckEndpoint(string id)
    {
        lock (_gate) return _snapshot.Endpoints.Any(e => e.Id == id) ? null : CommandResult.Unavailable($"Audio device '{id}' is not present.");
    }

    private CommandResult? CheckSession(string id)
    {
        lock (_gate) return _snapshot.Sessions.Any(s => s.Id == id) ? null : CommandResult.Unavailable($"Audio session '{id}' is not present.");
    }
}
