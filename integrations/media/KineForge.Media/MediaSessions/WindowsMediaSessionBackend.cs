// SPDX-License-Identifier: Apache-2.0
// Windows.Media.Control (GlobalSystemMediaTransportControlsSessionManager), documented WinRT API,
// available on Windows 10 1809+; this module targets 19041+.
using System.Diagnostics;
using System.Runtime.InteropServices;
using KineForge.Spatial.Contracts;
using Windows.ApplicationModel;
using Windows.Foundation.Metadata;
using Windows.Media.Control;
using Gsmtc = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;

namespace KineForge.Media.MediaSessions;

internal sealed class WindowsMediaSessionBackend : IMediaSessionBackend
{
    private readonly object _gate = new();
    private readonly Dictionary<Gsmtc, Tracker> _trackers = new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<string, string?> _appNames = new(StringComparer.Ordinal);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;

    public event Action? Changed;

    public async Task<Capability> StartAsync(CancellationToken ct)
    {
        if (!ApiInformation.IsTypePresent("Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager"))
            return Capability.Unsupported("This version of Windows does not provide system media sessions (Windows.Media.Control).");
        var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask(ct).ConfigureAwait(false);
        if (manager is null) return Capability.Unavailable("Windows did not return a media session manager.");
        manager.SessionsChanged += OnManagerChanged;
        manager.CurrentSessionChanged += OnManagerChanged;
        lock (_gate) _manager = manager;
        return Capability.Available;
    }

    public Task StopAsync()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager;
        lock (_gate)
        {
            manager = _manager;
            _manager = null;
            foreach (var t in _trackers.Values) t.Detach();
            _trackers.Clear();
        }
        if (manager is not null)
        {
            manager.SessionsChanged -= OnManagerChanged;
            manager.CurrentSessionChanged -= OnManagerChanged;
        }
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private void OnManagerChanged(GlobalSystemMediaTransportControlsSessionManager sender, object args) => Changed?.Invoke();

    public async Task<IReadOnlyList<RawMediaSession>> ReadAsync(CancellationToken ct)
    {
        GlobalSystemMediaTransportControlsSessionManager manager;
        lock (_gate) manager = _manager ?? throw new InvalidOperationException("Not started.");

        var sessions = manager.GetSessions();
        var current = manager.GetCurrentSession();
        var trackers = new List<Tracker>(sessions.Count);
        lock (_gate)
        {
            var seen = new HashSet<Gsmtc>(ReferenceEqualityComparer.Instance);
            foreach (var s in sessions)
            {
                seen.Add(s);
                if (!_trackers.TryGetValue(s, out var t)) _trackers[s] = t = new Tracker(s, () => Changed?.Invoke());
                trackers.Add(t);
            }
            foreach (var gone in _trackers.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _trackers[gone].Detach();
                _trackers.Remove(gone);
            }
        }

        var currentIndex = FindCurrent(current, trackers);
        var result = new List<RawMediaSession>(trackers.Count);
        for (var index = 0; index < trackers.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var t = trackers[index];
            var s = t.Session;
            string appId;
            try { appId = s.SourceAppUserModelId ?? ""; }
            catch { continue; } // session closed while we were reading
            var props = await t.GetPropertiesAsync(ct).ConfigureAwait(false);

            PlaybackState state = PlaybackState.Unknown;
            MediaControls controls = MediaControls.None;
            try
            {
                var pb = s.GetPlaybackInfo();
                if (pb is not null)
                {
                    state = Map(pb.PlaybackStatus);
                    controls = Map(pb.Controls);
                }
            }
            catch { /* unknown stays unknown */ }

            TimeSpan? position = null, duration = null;
            long stamp = 0;
            try
            {
                var tl = s.GetTimelineProperties();
                if (tl is not null) (position, duration, stamp) = ReadTimeline(tl.StartTime, tl.EndTime, tl.Position, tl.LastUpdatedTime, DateTimeOffset.UtcNow, MonoTime.Now);
            }
            catch { }

            result.Add(new RawMediaSession(s, appId, AppName(appId), props.Title, props.Artist, props.Album, props.Artwork,
                position, duration, stamp, state, controls, index == currentIndex));
        }
        return result;
    }

    /// <summary>GetCurrentSession can return a different projection wrapper than GetSessions for the same
    /// session (observed on Windows 11 26H2), so match by COM identity; if that fails, by app id when
    /// exactly one session has it. Returns -1 when there is no current session or it cannot be matched.</summary>
    private static int FindCurrent(Gsmtc? current, List<Tracker> trackers)
    {
        if (current is null) return -1;
        for (var i = 0; i < trackers.Count; i++)
            if (ReferenceEquals(trackers[i].Session, current)) return i;
        try
        {
            var id = Identity(current);
            for (var i = 0; i < trackers.Count; i++)
                if (Identity(trackers[i].Session) == id) return i;
        }
        catch { }
        try
        {
            var appId = current.SourceAppUserModelId;
            var matches = Enumerable.Range(0, trackers.Count).Where(i => trackers[i].Session.SourceAppUserModelId == appId).ToList();
            return matches.Count == 1 ? matches[0] : -1;
        }
        catch { return -1; }
    }

    /// <summary>The object's IUnknown pointer (COM identity). Only compared, never dereferenced; the
    /// objects stay alive for the duration of the comparison.</summary>
    private static nint Identity(object o)
    {
        var abi = WinRT.MarshalInspectable<object>.FromManaged(o);
        try
        {
            var iid = new Guid("00000000-0000-0000-C000-000000000046");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(abi, in iid, out var unknown));
            Marshal.Release(unknown);
            return unknown;
        }
        finally { WinRT.MarshalInspectable<object>.DisposeAbi(abi); }
    }

    /// <summary>Converts the session's timeline to contract terms. Position is relative to StartTime;
    /// the timestamp converts LastUpdatedTime (wall clock) to monotonic time once, at read time.</summary>
    internal static (TimeSpan? Position, TimeSpan? Duration, long Timestamp) ReadTimeline(
        TimeSpan start, TimeSpan end, TimeSpan position, DateTimeOffset lastUpdated, DateTimeOffset wallNow, long monoNow)
    {
        TimeSpan? duration = end > start ? end - start : null;
        // A session that reports nothing leaves all three at zero; that is "not reported", not "at 0:00".
        if (start == TimeSpan.Zero && end == TimeSpan.Zero && position == TimeSpan.Zero) return (null, null, 0);
        if (lastUpdated == default || lastUpdated.Year < 2000) return (position - start, duration, 0);
        var age = wallNow - lastUpdated;
        if (age < TimeSpan.Zero) age = TimeSpan.Zero;
        long stamp = monoNow - (long)(age.TotalSeconds * Stopwatch.Frequency);
        return (position - start, duration, stamp);
    }

    public async Task<bool> TryCommandAsync(object handle, MediaCommand command, TimeSpan seekPosition, CancellationToken ct)
    {
        var s = (Gsmtc)handle;
        switch (command)
        {
            case MediaCommand.Play: return await s.TryPlayAsync().AsTask(ct).ConfigureAwait(false);
            case MediaCommand.Pause: return await s.TryPauseAsync().AsTask(ct).ConfigureAwait(false);
            case MediaCommand.Next: return await s.TrySkipNextAsync().AsTask(ct).ConfigureAwait(false);
            case MediaCommand.Previous: return await s.TrySkipPreviousAsync().AsTask(ct).ConfigureAwait(false);
            case MediaCommand.Seek:
                var start = s.GetTimelineProperties()?.StartTime ?? TimeSpan.Zero;
                return await s.TryChangePlaybackPositionAsync((start + seekPosition).Ticks).AsTask(ct).ConfigureAwait(false);
            default: return false;
        }
    }

    private string? AppName(string appId)
    {
        if (appId.Length == 0) return null;
        lock (_gate) if (_appNames.TryGetValue(appId, out var cached)) return cached;
        string? name = null;
        try
        {
            // Resolves packaged apps and desktop apps with a registered AUMID; throws for others.
            var n = AppInfo.GetFromAppUserModelId(appId)?.DisplayInfo?.DisplayName;
            name = string.IsNullOrWhiteSpace(n) ? null : n;
        }
        catch { }
        lock (_gate) _appNames[appId] = name;
        return name;
    }

    internal static PlaybackState Map(GlobalSystemMediaTransportControlsSessionPlaybackStatus s) => s switch
    {
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => PlaybackState.Closed,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => PlaybackState.Opened,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => PlaybackState.Changing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => PlaybackState.Stopped,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => PlaybackState.Playing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => PlaybackState.Paused,
        _ => PlaybackState.Unknown,
    };

    private static MediaControls Map(GlobalSystemMediaTransportControlsSessionPlaybackControls? c)
    {
        if (c is null) return MediaControls.None;
        var m = MediaControls.None;
        if (c.IsPlayEnabled) m |= MediaControls.Play;
        if (c.IsPauseEnabled) m |= MediaControls.Pause;
        if (c.IsNextEnabled) m |= MediaControls.Next;
        if (c.IsPreviousEnabled) m |= MediaControls.Previous;
        if (c.IsPlaybackPositionEnabled) m |= MediaControls.Seek;
        if (c.IsStopEnabled) m |= MediaControls.Stop;
        return m;
    }

    private sealed record Props(string? Title, string? Artist, string? Album, byte[]? Artwork);

    /// <summary>Event subscriptions and a metadata cache for one session. Metadata (and the artwork
    /// re-encode) is fetched again only after the session raises MediaPropertiesChanged.</summary>
    private sealed class Tracker
    {
        private readonly Action _changed;
        private Props? _props;
        private int _version;

        public Tracker(Gsmtc session, Action changed)
        {
            Session = session;
            _changed = changed;
            session.MediaPropertiesChanged += OnProps;
            session.PlaybackInfoChanged += OnOther;
            session.TimelinePropertiesChanged += OnOther;
        }

        public Gsmtc Session { get; }

        public void Detach()
        {
            try
            {
                Session.MediaPropertiesChanged -= OnProps;
                Session.PlaybackInfoChanged -= OnOther;
                Session.TimelinePropertiesChanged -= OnOther;
            }
            catch { }
        }

        private void OnProps(Gsmtc s, MediaPropertiesChangedEventArgs e) { Interlocked.Increment(ref _version); _changed(); }
        private void OnOther(Gsmtc s, object e) => _changed();

        public async Task<Props> GetPropertiesAsync(CancellationToken ct)
        {
            var version = Volatile.Read(ref _version);
            var cached = _props;
            if (cached is not null && version == _cachedVersion) return cached;
            Props props;
            try
            {
                var p = await Session.TryGetMediaPropertiesAsync().AsTask(ct).ConfigureAwait(false);
                if (p is null) props = new Props(null, null, null, null);
                else
                {
                    byte[]? art = null;
                    if (p.Thumbnail is not null)
                    {
                        try
                        {
                            using var stream = await p.Thumbnail.OpenReadAsync().AsTask(ct).ConfigureAwait(false);
                            art = await ArtworkEncoder.EncodeAsync(stream, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException) { throw; }
                        catch { art = null; }
                    }
                    props = new Props(Blank(p.Title), Blank(p.Artist), Blank(p.AlbumTitle), art);
                }
            }
            catch (OperationCanceledException) { throw; }
            catch { props = new Props(null, null, null, null); version = -1; } // retry next read
            _props = props;
            _cachedVersion = version;
            return props;
        }

        private int _cachedVersion = int.MinValue;

        private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s;
    }
}
