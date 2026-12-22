// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text.Json;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications;

/// <summary>In-process notification hub (NOTIF-01..04). Every request is validated and bounded;
/// nothing a source sends is trusted. Thread safe. Events are raised outside the lock.</summary>
public sealed class NotificationHub : INotificationHub
{
    public const string ModuleId = "kineforge.notifications";

    private readonly NotificationHubOptions _o;
    private readonly object _gate = new();
    private readonly List<Notification> _history = new();               // oldest first
    private readonly List<(Notification N, long Seq)> _pending = new(); // waiting while dashboard open
    private readonly Dictionary<(string Source, string Key), (string Id, long Mono)> _dedupe = new();
    private readonly Dictionary<string, TokenBucket> _buckets = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NotificationSourcePolicy> _policies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Func<Notification, Task>> _handlers = new(StringComparer.Ordinal);
    private long _seq;
    private bool _dnd, _dashboardOpen;
    private Capability _capability = Capability.Disabled("not started");

    public NotificationHub(NotificationHubOptions? options = null)
    {
        _o = options ?? new NotificationHubOptions();
        if (_o.HistoryCapacity < 1 || _o.PendingCapacity < 1) throw new ArgumentException("capacities must be at least 1");
    }

    public string Id => ModuleId;
    public Capability Capability { get { lock (_gate) return _capability; } }
    public event Action<Capability>? CapabilityChanged;
    public event Action<Notification>? Show;
    public event Action? HistoryChanged;

    // ---- lifecycle ---------------------------------------------------------------------------

    public Task StartAsync(CancellationToken ct)
    {
        Capability cap = Capability.Available;
        if (_o.HistoryFile is { } file)
        {
            try { LoadHistory(file); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                // History is a convenience: start empty, say so, keep the broken file for inspection.
                Log($"history file could not be read ({ex.GetType().Name}); starting with empty history");
            }
        }
        SetCapability(cap);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken ct)
    {
        if (_o.HistoryFile != null) SaveHistory();
        SetCapability(Capability.Disabled("stopped"));
        return Task.CompletedTask;
    }

    public async ValueTask DisposeAsync() => await StopAsync(CancellationToken.None);

    private void SetCapability(Capability c)
    {
        lock (_gate) _capability = c;
        CapabilityChanged?.Invoke(c);
    }

    // ---- enqueue -----------------------------------------------------------------------------

    public EnqueueResult Enqueue(string sourceId, string sourceName, NotificationRequest request)
    {
        if (!ValidateSource(sourceId, sourceName, out var srcError))
            return Reject(srcError);
        if (request is null) return Reject("request is missing");
        var title = (request.Title ?? "").Trim();
        if (title.Length == 0) return Reject("title is required");
        if (title.Length > _o.MaxTitleLength) return Reject($"title is longer than {_o.MaxTitleLength} characters");
        if (HasControlChars(title, allowNewlines: false)) return Reject("title contains control characters");
        var body = request.Body;
        if (body != null)
        {
            if (body.Length > _o.MaxBodyLength) return Reject($"body is longer than {_o.MaxBodyLength} characters");
            if (HasControlChars(body, allowNewlines: true)) return Reject("body contains control characters");
            if (body.Trim().Length == 0) body = null;
        }
        if (!Enum.IsDefined(request.Urgency)) return Reject("unknown urgency");
        if (!double.IsFinite(request.TimeoutSeconds)) return Reject("timeout must be a finite number");
        var timeout = Math.Clamp(request.TimeoutSeconds, _o.MinTimeoutSeconds, _o.MaxTimeoutSeconds);
        if (request.IconPng is { } icon &&
            !PngImage.TryValidate(icon, Limits.MaxImageBytes, Limits.MaxImageSide, out _, out _, out var pngError))
            return Reject("icon rejected: " + pngError);
        var dedupeKey = request.DedupeKey;
        if (dedupeKey != null && (dedupeKey.Length == 0 || dedupeKey.Length > _o.MaxDedupeKeyLength))
            return Reject($"dedupeKey must be 1..{_o.MaxDedupeKeyLength} characters");

        List<NotificationAction>? actions = null;
        if (request.Actions is { Count: > 0 } reqActions)
        {
            if (reqActions.Count > _o.MaxActions) return Reject($"at most {_o.MaxActions} actions");
            actions = new();
            foreach (var a in reqActions)
            {
                if (a is null || string.IsNullOrWhiteSpace(a.Label) || a.Label.Length > _o.MaxActionLabelLength
                    || HasControlChars(a.Label, false))
                    return Reject($"action labels must be 1..{_o.MaxActionLabelLength} printable characters");
                lock (_gate)
                    if (a.HandlerId is null || !_handlers.ContainsKey(a.HandlerId))
                        return Reject("action handler is not registered");
                actions.Add(new NotificationAction(a.Label.Trim(), a.HandlerId));
            }
        }

        Notification? toShow = null;
        EnqueueResult result;
        lock (_gate)
        {
            var policy = PolicyFor(sourceId);
            if (!policy.Allowed)
                return new EnqueueResult(EnqueueOutcome.Suppressed, null, "source is blocked by the user");

            var now = _o.Time.GetTimestamp();
            if (dedupeKey != null && _dedupe.TryGetValue((sourceId, dedupeKey), out var seen)
                && _o.Time.GetElapsedTime(seen.Mono, now) < _o.DedupeWindow
                && _history.Exists(n => n.Id == seen.Id))
                return new EnqueueResult(EnqueueOutcome.Duplicate, seen.Id, "duplicate of a recent notification");

            if (!_buckets.TryGetValue(sourceId, out var bucket))
                _buckets[sourceId] = bucket = new TokenBucket(_o.Time, _o.RateLimitBurst, _o.RateLimitPerMinute / 60.0);
            if (!bucket.TryTake())
                return new EnqueueResult(EnqueueOutcome.RateLimited, null, "too many notifications from this source");

            var clean = new NotificationRequest(title, policy.ShowBody ? body : null, request.Urgency, timeout,
                request.IconPng is null ? null : (byte[])request.IconPng.Clone(), dedupeKey, actions);
            var n = new Notification(NewId(), sourceId, sourceName.Trim(), clean, _o.Time.GetUtcNow(), now, false);
            _history.Add(n);
            while (_history.Count > _o.HistoryCapacity) DropAt(0);
            if (dedupeKey != null) _dedupe[(sourceId, dedupeKey)] = (n.Id, now);
            PruneDedupe(now);

            if (request.Urgency < policy.MinimumUrgency)
                result = new EnqueueResult(EnqueueOutcome.Suppressed, n.Id, "below the source's minimum urgency; kept in history");
            else if (_dnd && request.Urgency != Urgency.Critical)
                result = new EnqueueResult(EnqueueOutcome.Suppressed, n.Id, "do not disturb; kept in history");
            else if (_dashboardOpen && request.Urgency != Urgency.Critical)
            {
                _pending.Add((n, ++_seq));
                SortPending();
                while (_pending.Count > _o.PendingCapacity) _pending.RemoveAt(_pending.Count - 1);
                result = new EnqueueResult(EnqueueOutcome.Accepted, n.Id, "waiting until the dashboard closes");
            }
            else
            {
                toShow = n;
                result = new EnqueueResult(EnqueueOutcome.Accepted, n.Id);
            }
        }
        Log($"notification {result.Outcome} from source '{sourceId}' urgency {request.Urgency}");
        HistoryChanged?.Invoke();
        if (toShow != null) Show?.Invoke(toShow);
        return result;
    }

    private EnqueueResult Reject(string reason)
    {
        Log("notification rejected: " + reason);
        return new EnqueueResult(EnqueueOutcome.Rejected, null, reason);
    }

    private bool ValidateSource(string sourceId, string sourceName, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(sourceId) || sourceId.Length > _o.MaxSourceIdLength || HasControlChars(sourceId, false))
        { error = "invalid source id"; return false; }
        if (string.IsNullOrWhiteSpace(sourceName) || sourceName.Length > _o.MaxSourceNameLength || HasControlChars(sourceName, false))
        { error = "invalid source name"; return false; }
        return true;
    }

    internal static bool HasControlChars(string s, bool allowNewlines)
    {
        foreach (var c in s)
        {
            if (allowNewlines && (c == '\n' || c == '\t' || c == '\r')) continue;
            if (char.IsControl(c) || c is '\u2028' or '\u2029' or '\u202E' or '\u202D') return true;
        }
        return false;
    }

    private static string NewId() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12));

    private void SortPending() =>
        _pending.Sort((a, b) => b.N.Request.Urgency != a.N.Request.Urgency
            ? b.N.Request.Urgency.CompareTo(a.N.Request.Urgency)
            : a.Seq.CompareTo(b.Seq));

    private void PruneDedupe(long now)
    {
        if (_dedupe.Count < 256) return;
        foreach (var k in _dedupe.Where(kv => _o.Time.GetElapsedTime(kv.Value.Mono, now) >= _o.DedupeWindow).Select(kv => kv.Key).ToList())
            _dedupe.Remove(k);
    }

    private void DropAt(int index)
    {
        var id = _history[index].Id;
        _history.RemoveAt(index);
        _pending.RemoveAll(p => p.N.Id == id);
    }

    // ---- state -------------------------------------------------------------------------------

    public IReadOnlyList<Notification> History { get { lock (_gate) return _history.ToArray(); } }
    public int UnreadCount { get { lock (_gate) return _history.Count(n => !n.Read); } }
    /// <summary>Notifications waiting for the dashboard to close, highest urgency first.</summary>
    public IReadOnlyList<Notification> Pending { get { lock (_gate) return _pending.Select(p => p.N).ToArray(); } }

    public void MarkRead(string id)
    {
        bool changed = false;
        lock (_gate)
        {
            var i = _history.FindIndex(n => n.Id == id);
            if (i >= 0 && !_history[i].Read) { _history[i] = _history[i] with { Read = true }; changed = true; }
        }
        if (changed) HistoryChanged?.Invoke();
    }

    public void Remove(string id)
    {
        bool changed;
        lock (_gate)
        {
            var i = _history.FindIndex(n => n.Id == id);
            changed = i >= 0;
            if (changed) DropAt(i);
        }
        if (changed) HistoryChanged?.Invoke();
    }

    public void ClearAll()
    {
        lock (_gate) { _history.Clear(); _pending.Clear(); _dedupe.Clear(); }
        HistoryChanged?.Invoke();
    }

    public bool DoNotDisturb
    {
        get { lock (_gate) return _dnd; }
        set
        {
            lock (_gate)
            {
                _dnd = value;
                // Turning DND on drops what was waiting; it stays in history, unread.
                if (value) _pending.RemoveAll(p => p.N.Request.Urgency != Urgency.Critical);
            }
        }
    }

    public bool DashboardOpen
    {
        get { lock (_gate) return _dashboardOpen; }
        set
        {
            List<Notification> flush = new();
            lock (_gate)
            {
                _dashboardOpen = value;
                if (!value)
                {
                    flush.AddRange(_pending.Select(p => p.N));
                    _pending.Clear();
                }
            }
            foreach (var n in flush) Show?.Invoke(n);
        }
    }

    public void SetPolicy(NotificationSourcePolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (string.IsNullOrWhiteSpace(policy.SourceId)) throw new ArgumentException("policy needs a source id");
        if (!Enum.IsDefined(policy.MinimumUrgency)) throw new ArgumentException("unknown urgency");
        lock (_gate) _policies[policy.SourceId] = policy;
    }

    public IReadOnlyList<NotificationSourcePolicy> Policies { get { lock (_gate) return _policies.Values.ToArray(); } }

    /// <summary>The policy in force for a source (the default allows everything).</summary>
    public NotificationSourcePolicy PolicyFor(string sourceId)
    {
        lock (_gate)
            return _policies.TryGetValue(sourceId, out var p) ? p : new NotificationSourcePolicy(sourceId, true, true, Urgency.Low);
    }

    // ---- actions -----------------------------------------------------------------------------

    public void RegisterActionHandler(string handlerId, Func<Notification, Task> handler)
    {
        if (string.IsNullOrWhiteSpace(handlerId)) throw new ArgumentException("handler id is required");
        ArgumentNullException.ThrowIfNull(handler);
        lock (_gate)
        {
            if (_handlers.ContainsKey(handlerId)) throw new InvalidOperationException($"handler '{handlerId}' is already registered");
            _handlers[handlerId] = handler;
        }
    }

    public async Task<CommandResult> InvokeActionAsync(string notificationId, string handlerId)
    {
        Notification? n;
        Func<Notification, Task>? handler;
        lock (_gate)
        {
            n = _history.Find(x => x.Id == notificationId);
            if (n is null) return CommandResult.Unavailable("notification no longer exists");
            if (n.Request.Actions is null || !n.Request.Actions.Any(a => a.HandlerId == handlerId))
                return CommandResult.Denied("notification has no such action");
            if (!_handlers.TryGetValue(handlerId, out handler))
                return CommandResult.Unavailable("action handler is not registered");
        }
        try
        {
            await handler(n).ConfigureAwait(false);
            MarkRead(notificationId);
            return CommandResult.Ok;
        }
        catch (Exception ex)
        {
            Log($"action handler '{handlerId}' failed: {ex.GetType().Name}");
            return CommandResult.Failed("action failed");
        }
    }

    // ---- persistence -------------------------------------------------------------------------

    private sealed record StoredAction(string Label, string HandlerId);
    private sealed record Stored(string Id, string SourceId, string SourceName, string Title, string? Body,
        Urgency Urgency, double TimeoutSeconds, string? DedupeKey, List<StoredAction>? Actions,
        DateTimeOffset Received, bool Read);

    private static readonly JsonSerializerOptions FileJson = new(JsonSerializerDefaults.Web) { WriteIndented = false };

    /// <summary>Writes history (without icons) to <see cref="NotificationHubOptions.HistoryFile"/> atomically.</summary>
    public void SaveHistory()
    {
        if (_o.HistoryFile is not { } file) return;
        List<Stored> data;
        lock (_gate)
            data = _history.Select(n => new Stored(n.Id, n.SourceId, n.SourceName, n.Request.Title, n.Request.Body,
                n.Request.Urgency, n.Request.TimeoutSeconds, n.Request.DedupeKey,
                n.Request.Actions?.Select(a => new StoredAction(a.Label, a.HandlerId)).ToList(), n.Received, n.Read)).ToList();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            var tmp = file + ".tmp";
            File.WriteAllBytes(tmp, JsonSerializer.SerializeToUtf8Bytes(data, FileJson));
            File.Move(tmp, file, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log($"history could not be saved ({ex.GetType().Name})");
        }
    }

    private void LoadHistory(string file)
    {
        if (!File.Exists(file)) return;
        if (new FileInfo(file).Length > 16 * 1024 * 1024) { Log("history file too large; ignored"); return; }
        var data = JsonSerializer.Deserialize<List<Stored>>(File.ReadAllBytes(file), FileJson) ?? new();
        var loaded = new List<Notification>();
        foreach (var s in data.TakeLast(_o.HistoryCapacity))
        {
            // Re-validate: the file is outside our control.
            if (s is null || string.IsNullOrWhiteSpace(s.Id) || s.Id.Length > 64) continue;
            if (!ValidateSource(s.SourceId, s.SourceName, out _)) continue;
            if (string.IsNullOrWhiteSpace(s.Title) || s.Title.Length > _o.MaxTitleLength || HasControlChars(s.Title, false)) continue;
            var body = s.Body is { } b && b.Length <= _o.MaxBodyLength && !HasControlChars(b, true) ? b : null;
            if (!Enum.IsDefined(s.Urgency) || !double.IsFinite(s.TimeoutSeconds)) continue;
            var actions = s.Actions?.Where(a => a != null && !string.IsNullOrWhiteSpace(a.Label) && a.Label.Length <= _o.MaxActionLabelLength
                && !string.IsNullOrEmpty(a.HandlerId)).Take(_o.MaxActions).Select(a => new NotificationAction(a.Label, a.HandlerId)).ToList();
            var req = new NotificationRequest(s.Title, body, s.Urgency,
                Math.Clamp(s.TimeoutSeconds, _o.MinTimeoutSeconds, _o.MaxTimeoutSeconds), null, null,
                actions is { Count: > 0 } ? actions : null);
            // ReceivedMono 0 marks "not from this run": MonoTime.AgeMs treats it as infinitely old.
            loaded.Add(new Notification(s.Id, s.SourceId, s.SourceName, req, s.Received, 0, s.Read));
        }
        lock (_gate) { _history.Clear(); _history.AddRange(loaded); }
        Log($"loaded {loaded.Count} notifications from history");
    }

    private void Log(string message) => _o.Log?.Invoke("[notifications] " + message);
}
