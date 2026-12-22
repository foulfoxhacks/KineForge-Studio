// SPDX-License-Identifier: Apache-2.0
// MEDIA-01..03: Windows media sessions for Spatial. Reads what the system reports and nothing else:
// a field the session does not provide stays null, a command the session does not enable returns
// Unsupported, a command the session rejects returns Failed.
using System.Runtime.CompilerServices;
using KineForge.Spatial.Contracts;

namespace KineForge.Media.MediaSessions;

public sealed class MediaProvider : IMediaProvider
{
    private readonly IMediaSessionBackend _backend;
    private readonly ModuleState _state = new(Capability.Unavailable("Not started."));
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refreshLock = new(1, 1);
    // Handle -> id, so an id stays the same for as long as the backend hands back the same session object.
    private readonly ConditionalWeakTable<object, string> _idsByHandle = new();
    private Dictionary<string, object> _handlesById = new(StringComparer.Ordinal);
    private IReadOnlyList<MediaSessionInfo> _sessions = [];
    private string? _selected;
    private CancellationTokenSource? _runCts;
    private int _refreshPending;
    private bool _started;

    public MediaProvider() : this(new WindowsMediaSessionBackend()) { }

    internal MediaProvider(IMediaSessionBackend backend)
    {
        _backend = backend;
        _state.Changed += c => CapabilityChanged?.Invoke(c);
    }

    public string Id => "kineforge.media.sessions";
    public Capability Capability => _state.Current;
    public event Action<Capability>? CapabilityChanged;
    public event Action? SessionsChanged;

    public IReadOnlyList<MediaSessionInfo> Sessions { get { lock (_gate) return _sessions; } }

    /// <summary>The user's choice. Windows changing its current session never changes this; only the
    /// user (setting it, or setting null to follow Windows) does. The selection is kept while its
    /// session is absent so it is picked again when the app comes back.</summary>
    public string? SelectedSessionId
    {
        get { lock (_gate) return _selected; }
        set
        {
            lock (_gate)
            {
                if (_selected == value) return;
                _selected = value;
            }
            SessionsChanged?.Invoke();
        }
    }

    /// <summary>The session controls should act on: the selected one when it exists, otherwise Windows'
    /// current session, otherwise null. Not part of the contract; a convenience for the host.</summary>
    public MediaSessionInfo? EffectiveSession
    {
        get
        {
            lock (_gate)
            {
                if (_selected is not null)
                {
                    var picked = _sessions.FirstOrDefault(s => s.Id == _selected);
                    if (picked is not null) return picked;
                }
                return _sessions.FirstOrDefault(s => s.IsCurrent);
            }
        }
    }

    public async Task StartAsync(CancellationToken ct)
    {
        if (_started) return;
        Capability cap;
        try { cap = await _backend.StartAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { cap = Capability.Failed($"Windows media sessions could not be opened: {ex.Message}"); }
        if (!cap.IsAvailable)
        {
            _state.Set(cap);
            return;
        }
        _started = true;
        _runCts = new CancellationTokenSource();
        _backend.Changed += OnBackendChanged;
        _state.Set(Capability.Available);
        await RefreshAsync(ct).ConfigureAwait(false);
    }

    public async Task StopAsync(CancellationToken ct)
    {
        if (!_started) return;
        _started = false;
        _backend.Changed -= OnBackendChanged;
        _runCts?.Cancel();
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            await _backend.StopAsync().ConfigureAwait(false);
            lock (_gate)
            {
                _sessions = [];
                _handlesById = new(StringComparer.Ordinal);
            }
        }
        finally { _refreshLock.Release(); }
        _runCts?.Dispose();
        _runCts = null;
        _state.Set(Capability.Unavailable("Stopped."));
        SessionsChanged?.Invoke();
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync(CancellationToken.None).ConfigureAwait(false);
        await _backend.DisposeAsync().ConfigureAwait(false);
    }

    private void OnBackendChanged()
    {
        // Coalesce bursts of system events into one refresh at a time.
        if (Interlocked.Exchange(ref _refreshPending, 1) == 1) return;
        var token = _runCts?.Token ?? CancellationToken.None;
        _ = Task.Run(async () =>
        {
            try { await RefreshAsync(token).ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }, token);
    }

    /// <summary>Reads all sessions again. Called on system events; the host may also call it.</summary>
    public async Task RefreshAsync(CancellationToken ct)
    {
        await _refreshLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            Interlocked.Exchange(ref _refreshPending, 0);
            if (!_started) return;
            IReadOnlyList<RawMediaSession> raw;
            try { raw = await _backend.ReadAsync(ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                _state.Set(Capability.Failed($"Reading media sessions failed: {ex.Message}"));
                return;
            }
            _state.Set(Capability.Available);
            Apply(raw);
        }
        finally { _refreshLock.Release(); }
    }

    private void Apply(IReadOnlyList<RawMediaSession> raw)
    {
        var used = new HashSet<string>(StringComparer.Ordinal);
        var handles = new Dictionary<string, object>(StringComparer.Ordinal);
        var list = new List<MediaSessionInfo>(raw.Count);
        // First pass keeps ids for handles we have seen; second pass assigns ids to new handles.
        var ids = new string?[raw.Count];
        for (var i = 0; i < raw.Count; i++)
            if (_idsByHandle.TryGetValue(raw[i].Handle, out var known) && used.Add(known)) ids[i] = known;
        for (var i = 0; i < raw.Count; i++)
        {
            if (ids[i] is not null) continue;
            var id = raw[i].AppId;
            for (var n = 2; !used.Add(id); n++) id = $"{raw[i].AppId}#{n}";
            ids[i] = id;
            _idsByHandle.AddOrUpdate(raw[i].Handle, id);
        }
        for (var i = 0; i < raw.Count; i++)
        {
            var r = raw[i];
            handles[ids[i]!] = r.Handle;
            list.Add(new MediaSessionInfo(ids[i]!, r.AppId, r.AppDisplayName, r.Title, r.Artist, r.Album, r.ArtworkPng,
                r.Position, r.Duration, r.TimelineTimestamp, r.State, r.Controls, r.IsCurrent));
        }
        lock (_gate)
        {
            _sessions = list;
            _handlesById = handles;
        }
        SessionsChanged?.Invoke();
    }

    public Task<CommandResult> PlayAsync(string sessionId, CancellationToken ct = default) =>
        RunAsync(sessionId, MediaCommand.Play, MediaControls.Play, TimeSpan.Zero, ct);
    public Task<CommandResult> PauseAsync(string sessionId, CancellationToken ct = default) =>
        RunAsync(sessionId, MediaCommand.Pause, MediaControls.Pause, TimeSpan.Zero, ct);
    public Task<CommandResult> NextAsync(string sessionId, CancellationToken ct = default) =>
        RunAsync(sessionId, MediaCommand.Next, MediaControls.Next, TimeSpan.Zero, ct);
    public Task<CommandResult> PreviousAsync(string sessionId, CancellationToken ct = default) =>
        RunAsync(sessionId, MediaCommand.Previous, MediaControls.Previous, TimeSpan.Zero, ct);

    public Task<CommandResult> SeekAsync(string sessionId, TimeSpan position, CancellationToken ct = default)
    {
        if (position < TimeSpan.Zero) return Task.FromResult(CommandResult.Failed("Seek position must not be negative."));
        return RunAsync(sessionId, MediaCommand.Seek, MediaControls.Seek, position, ct);
    }

    private async Task<CommandResult> RunAsync(string sessionId, MediaCommand command, MediaControls needed, TimeSpan seek, CancellationToken ct)
    {
        if (!_started) return CommandResult.Unavailable("Media sessions are not running: " + (Capability.Reason ?? Capability.State.ToString()));
        object? handle;
        MediaSessionInfo? info;
        lock (_gate)
        {
            _handlesById.TryGetValue(sessionId, out handle);
            info = _sessions.FirstOrDefault(s => s.Id == sessionId);
        }
        if (handle is null || info is null) return CommandResult.Unavailable($"No media session '{sessionId}'.");
        if ((info.Controls & needed) == 0)
            return CommandResult.Unsupported($"{info.AppDisplayName ?? info.AppId} does not offer {command} right now.");
        bool ok;
        try { ok = await _backend.TryCommandAsync(handle, command, seek, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return CommandResult.Failed($"{command} failed: {ex.Message}"); }
        return ok ? CommandResult.Ok : CommandResult.Failed($"{info.AppDisplayName ?? info.AppId} rejected {command}.");
    }
}
