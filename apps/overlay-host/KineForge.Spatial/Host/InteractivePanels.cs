// SPDX-License-Identifier: Apache-2.0
// Clickable panels: media (MEDIA-01..04), keyboard with dictation (KB-01..08), and the VRChat status
// parameters and chatbox (VRC-02..04). Nothing is typed, sent or recorded without a button press.
using KineForge.Media.Audio;
using KineForge.Media.MediaSessions;
using KineForge.Obs;
using KineForge.Spatial.Contracts;
using KineForge.Spatial.Core;
using KineForge.Spatial.Gfx;
using KineForge.Spatial.Vr;
using KineForge.Speech.Client;
using KineForge.Vrchat;
using SkiaSharp;

namespace KineForge.Spatial.Host;

internal sealed partial class SpatialServices
{
    private sealed record Hit(SKRect Rect, string Id, Action? Act);
    private readonly Dictionary<Guid, List<Hit>> _hits = [];
    private readonly Dictionary<Guid, string?> _hover = [];

    public MediaProvider Media { get; } = new();
    public AudioMixer Mixer { get; } = new();
    public SpeechClient Speech { get; } = new();
    public VrchatOscModule? Vrchat { get; private set; }
    public ObsClient Obs { get; } = new();
    private double _goLiveArmedUntil = -1;

    // Keyboard state (one keyboard per host).
    private const int MaxComposer = 2000;
    private string _composer = "", _partial = "";
    private bool _shift, _symbols, _toChatbox, _typingShown;
    private string? _kbStatus;
    public bool KeyboardVisible { get; private set; }

    public string? InstallingModel { get; private set; }
    public double? InstallProgress { get; private set; }
    public string? InstallError { get; private set; }

    public bool BeginInstallModel(string modelId)
    {
        if (InstallingModel is not null) throw new InvalidOperationException("A model is already being installed.");
        if (Speech.Models.All(m => m.Id != modelId)) throw new KeyNotFoundException("Unknown speech model.");
        InstallingModel = modelId; InstallProgress = 0; InstallError = null;
        var progress = new Progress<double>(p => InstallProgress = p);
        _ = Task.Run(async () =>
        {
            CommandResult r;
            try { r = await Speech.InstallModelAsync(modelId, progress, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception e) when (e is IOException or HttpRequestException or InvalidOperationException) { r = CommandResult.Failed(e.Message); }
            await _host.Invoke(() =>
            {
                InstallError = r.Succeeded ? null : r.Message;
                InstallingModel = null; InstallProgress = null;
                if (r.Succeeded && _host.Settings.SpeechModel is null) { _host.Settings.SpeechModel = modelId; _host.SaveSettings(); }
                Invalidate("keyboard");
                return true;
            }).ConfigureAwait(false);
        });
        return true;
    }

    public static readonly string[] ParameterSources =
        ["KF_SpatialOpen", "KF_KeyboardOpen", "KF_WristVisible", "KF_TrackingActive", "KF_TrackingQuality", "KF_HmdBattery", "KF_LeftBattery", "KF_RightBattery"];

    private async Task StartExtrasAsync(bool vrchat, CancellationToken ct)
    {
        await Media.StartAsync(ct).ConfigureAwait(false);
        await Mixer.StartAsync(ct).ConfigureAwait(false);
        await Speech.StartAsync(ct).ConfigureAwait(false);   // lists microphones and models only; no worker, no microphone
        Speech.TranscriptReceived += t => _ = _host.Invoke(() =>
        {
            if (t.Final)
            {
                var joined = (_composer.Length > 0 && !_composer.EndsWith(' ') ? _composer + " " : _composer) + t.Text.Trim();
                _composer = joined.Length <= MaxComposer ? joined : joined[..MaxComposer];
                if (_composer.Length > 0 && char.IsHighSurrogate(_composer[^1])) _composer = _composer[..^1];   // never half an emoji
                _partial = "";
            }
            else _partial = t.Text;
            Invalidate("keyboard");
            return true;
        });
        Speech.StateChanged += st => _ = _host.Invoke(() => { Invalidate("keyboard"); return true; });
        if (vrchat) await SetVrchatAsync(true, ct).ConfigureAwait(false);
    }

    /// <summary>VRC-01..04: off until the user turns it on in Studio.</summary>
    public async Task<Capability> SetVrchatAsync(bool on, CancellationToken ct)
    {
        if (Vrchat is { } old) { Vrchat = null; await old.DisposeAsync().ConfigureAwait(false); }
        if (!on) return Capability.Disabled("VRChat integration is turned off.");
        var m = new VrchatOscModule();
        m.Mappings = ParameterSources.Select(s => new AvatarParameterMapping(s, s,
            s is "KF_TrackingQuality" or "KF_HmdBattery" or "KF_LeftBattery" or "KF_RightBattery" ? AvatarParameterType.Float : AvatarParameterType.Bool, true)).ToList();
        await m.StartAsync(ct).ConfigureAwait(false);
        Vrchat = m;
        return m.Capability;
    }

    private async Task StopExtrasAsync()
    {
        try { await Speech.CancelAsync().ConfigureAwait(false); } catch (InvalidOperationException) { }
        await Speech.DisposeAsync().ConfigureAwait(false);
        await Media.DisposeAsync().ConfigureAwait(false);
        await Mixer.DisposeAsync().ConfigureAwait(false);
        if (Vrchat is { } v) await v.DisposeAsync().ConfigureAwait(false);
        await Obs.DisposeAsync().ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ OBS password (MEDIA-05)

    private static readonly byte[] ObsEntropy = "KineForge.Spatial.Obs.v1"u8.ToArray();

    public static string ProtectSecret(string s) =>
        Convert.ToBase64String(System.Security.Cryptography.ProtectedData.Protect(System.Text.Encoding.UTF8.GetBytes(s), ObsEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser));

    public static string? UnprotectSecret(string? s)
    {
        if (string.IsNullOrEmpty(s)) return null;
        try { return System.Text.Encoding.UTF8.GetString(System.Security.Cryptography.ProtectedData.Unprotect(Convert.FromBase64String(s), ObsEntropy, System.Security.Cryptography.DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or FormatException) { return null; }
    }

    // ------------------------------------------------------------------ VRChat parameters (VRC-03)

    private void PublishParameters(VrRuntime vr)
    {
        if (Vrchat is not { } v) return;
        bool anyVisible = _host.Surfaces.Values.Any(s => s.Model.Visible && s.Model.Source.Kind != SourceKind.Panel);
        bool wrist = _host.Surfaces.Values.Any(s => s.Model.Visible && s.Model.Source.PanelId == "wrist");
        var tr = Tracking();
        v.Publish("KF_SpatialOpen", anyVisible ? 1 : 0);
        v.Publish("KF_KeyboardOpen", KeyboardVisible ? 1 : 0);
        v.Publish("KF_WristVisible", wrist ? 1 : 0);
        v.Publish("KF_TrackingActive", tr.EngineRunning && tr.State == "Tracking" ? 1 : 0);
        v.Publish("KF_TrackingQuality", tr.EngineRunning ? (float)Math.Clamp(tr.Confidence, 0, 1) : null);   // unknown is never sent
        var devs = vr.State == VrState.Ready ? vr.Devices() : [];
        v.Publish("KF_HmdBattery", devs.FirstOrDefault(d => d.Role == TrackedRole.Hmd)?.Battery.Value);
        v.Publish("KF_LeftBattery", devs.FirstOrDefault(d => d.Role == TrackedRole.LeftHand)?.Battery.Value);
        v.Publish("KF_RightBattery", devs.FirstOrDefault(d => d.Role == TrackedRole.RightHand)?.Battery.Value);
    }

    // ------------------------------------------------------------------ buttons

    private List<Hit> BeginHits(Guid id) { var l = new List<Hit>(); _hits[id] = l; return l; }

    private void Button(SKCanvas c, List<Hit> hits, Guid surface, SKRect r, string id, string label, Action? act, bool active = false, float size = 26)
    {
        bool enabled = act is not null;
        bool hover = enabled && _hover.TryGetValue(surface, out var h) && h == id;
        using (var bg = Theme.Fill(active ? Theme.Accent.WithAlpha(0x60) : hover ? Theme.SurfaceHover : Theme.Surface)) c.DrawRoundRect(r, 10, 10, bg);
        if (hover) using (var o = Theme.Stroke(Theme.Accent, 2)) c.DrawRoundRect(r, 10, 10, o);
        using var p = Theme.TextPaint(enabled ? Theme.Text : Theme.Muted, size);
        float w = p.MeasureText(label);
        c.DrawText(label, r.MidX - w / 2, r.MidY + size * 0.36f, p);
        hits.Add(new Hit(r, id, act));
    }

    private void Invalidate(string panelId)
    {
        foreach (var rt in _host.Surfaces.Values.Where(s => s.Model.Source.PanelId == panelId))
            if (_panels.TryGetValue(rt.Model.Id, out var p)) _panels[rt.Model.Id] = (p.Canvas, 0);
    }

    /// <summary>A controller ray on a panel. Returns true when a button was pressed (for haptics).</summary>
    public bool PanelPointer(SurfaceRuntime rt, float u, float v, bool pressed)
    {
        if (!_panels.TryGetValue(rt.Model.Id, out var p) || !_hits.TryGetValue(rt.Model.Id, out var hits)) return false;
        float x = u * p.Canvas.Width, y = (1 - v) * p.Canvas.Height;   // overlay v runs from the bottom
        var hit = hits.LastOrDefault(b => b.Act is not null && b.Rect.Contains(x, y));
        _hover.TryGetValue(rt.Model.Id, out var old);
        if (old != hit?.Id) { _hover[rt.Model.Id] = hit?.Id; _panels[rt.Model.Id] = (p.Canvas, 0); }
        if (!pressed || hit?.Act is null) return false;
        try { hit.Act(); }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException) { Log.Warn("Panel action failed: " + e.Message); }
        _panels[rt.Model.Id] = (p.Canvas, 0);
        return true;
    }

    public void PanelLeft(SurfaceRuntime rt)
    {
        if (_hover.TryGetValue(rt.Model.Id, out var h) && h is not null && _panels.TryGetValue(rt.Model.Id, out var p))
        { _hover[rt.Model.Id] = null; _panels[rt.Model.Id] = (p.Canvas, 0); }
    }

    // ------------------------------------------------------------------ media panel

    private double DrawMedia(SKCanvas c, PanelCanvas pc, Guid id)
    {
        var hits = BeginHits(id);
        float w = pc.Width;
        using (var bar = Theme.Fill(Theme.Accent)) c.DrawRect(0, 0, w, 6, bar);
        Theme.DrawText(c, "Media", 28, 52, 30, Theme.Text, bold: true);
        var sessions = Media.Sessions;
        var s = sessions.FirstOrDefault(x => x.Id == Media.SelectedSessionId) ?? sessions.FirstOrDefault(x => x.IsCurrent) ?? sessions.FirstOrDefault();
        if (Media.Capability.State != CapabilityState.Available && s is null)
            Theme.DrawText(c, Media.Capability.Reason ?? "Media sessions are not available.", 28, 110, 24, Theme.Muted, maxWidth: w - 56);
        else if (s is null) Theme.DrawText(c, "Nothing is playing.", 28, 110, 26, Theme.Muted);
        else
        {
            Theme.DrawText(c, s.Title ?? "Unknown title", 28, 104, 32, Theme.Text, bold: true, maxWidth: w - 56);
            Theme.DrawText(c, string.Join(" · ", new[] { s.Artist, s.AppDisplayName ?? s.AppId }.Where(x => !string.IsNullOrEmpty(x))), 28, 142, 22, Theme.Muted, maxWidth: w - 56);
            string pos = s.Position is { } ps ? $"{ps:m\\:ss}" + (s.Duration is { } d && d > TimeSpan.Zero ? $" / {d:m\\:ss}" : "") : "";
            Theme.DrawText(c, $"{s.State}{(pos.Length > 0 ? " · " + pos : "")}", 28, 176, 22, Theme.Muted);
            string sid = s.Id;
            float y = 200, bw = 150;
            Button(c, hits, id, new SKRect(28, y, 28 + bw, y + 70), "prev", "Previous", s.Controls.HasFlag(MediaControls.Previous) ? () => Run(Media.PreviousAsync(sid)) : null);
            bool playing = s.State == PlaybackState.Playing;
            Button(c, hits, id, new SKRect(28 + bw + 14, y, 28 + 2 * bw + 14, y + 70), "play", playing ? "Pause" : "Play",
                playing ? (s.Controls.HasFlag(MediaControls.Pause) ? () => Run(Media.PauseAsync(sid)) : null)
                        : (s.Controls.HasFlag(MediaControls.Play) ? () => Run(Media.PlayAsync(sid)) : null));
            Button(c, hits, id, new SKRect(28 + 2 * (bw + 14), y, 28 + 3 * bw + 28, y + 70), "next", "Next", s.Controls.HasFlag(MediaControls.Next) ? () => Run(Media.NextAsync(sid)) : null);
            if (sessions.Count > 1)
                Button(c, hits, id, new SKRect(28 + 3 * (bw + 14), y, w - 28, y + 70), "switch", $"Player {sessions.ToList().IndexOf(s) + 1}/{sessions.Count}",
                    () => { var i = sessions.ToList().IndexOf(s); Media.SelectedSessionId = sessions[(i + 1) % sessions.Count].Id; }, size: 22);
        }
        var ep = Mixer.Endpoints.FirstOrDefault(e => e.Flow == AudioFlow.Render && e.IsDefault);
        float vy = 290;
        if (ep is null) Theme.DrawText(c, "Output volume: unavailable", 28, vy + 44, 24, Theme.Muted);
        else
        {
            Theme.DrawText(c, $"{ep.Name}", 28, vy + 30, 20, Theme.Muted, maxWidth: w - 56);
            Theme.DrawText(c, ep.Muted ? "Muted" : $"{ep.Volume * 100:0}%", 28, vy + 74, 30, Theme.Text, bold: true);
            string eid = ep.Id; float vol = ep.Volume;
            Button(c, hits, id, new SKRect(200, vy + 40, 300, vy + 100), "vdown", "−", () => Run(Mixer.SetEndpointVolumeAsync(eid, Math.Clamp(vol - 0.05f, 0, 1))), size: 36);
            Button(c, hits, id, new SKRect(314, vy + 40, 414, vy + 100), "vup", "+", () => Run(Mixer.SetEndpointVolumeAsync(eid, Math.Clamp(vol + 0.05f, 0, 1))), size: 36);
            Button(c, hits, id, new SKRect(428, vy + 40, 588, vy + 100), "mute", ep.Muted ? "Unmute" : "Mute", () => Run(Mixer.SetEndpointMuteAsync(eid, !ep.Muted)), active: ep.Muted);
        }
        DrawObsRow(c, hits, id, w, 412);
        return 2;
    }

    private void DrawObsRow(SKCanvas c, List<Hit> hits, Guid id, float w, float y)
    {
        var o = Obs.Status;
        if (!o.Connected) { Theme.DrawText(c, "OBS: not connected (connect in Studio → Spatial)", 28, y + 30, 20, Theme.Muted, maxWidth: w - 56); return; }
        Theme.DrawText(c, "OBS · " + (o.CurrentScene ?? "?"), 28, y + 30, 22, Theme.Text, maxWidth: 230);
        if (o.Scenes.Count > 1)
            Button(c, hits, id, new SKRect(270, y, 400, y + 50), "obsScene", "Next scene", () =>
            {
                int i = o.Scenes.ToList().IndexOf(o.CurrentScene ?? "");
                Run(Obs.SetSceneAsync(o.Scenes[(i + 1) % o.Scenes.Count]));
            }, size: 20);
        bool rec = o.Recording == true;
        Button(c, hits, id, new SKRect(410, y, 580, y + 50), "obsRec", rec ? "● Stop recording" : "Record", o.Recording is null ? null : () => Run(Obs.SetRecordingAsync(!rec)), active: rec, size: 20);
        bool live = o.Streaming == true;
        bool armed = _host.Now < _goLiveArmedUntil;
        // Going live needs two presses within 4 seconds; stopping takes one.
        Button(c, hits, id, new SKRect(590, y, w - 28, y + 50), "obsStream", live ? "● End stream" : armed ? "Press again: go live" : "Go live",
            o.Streaming is null ? null : () =>
            {
                if (live) { Run(Obs.SetStreamingAsync(false)); return; }
                if (!armed) { _goLiveArmedUntil = _host.Now + 4; return; }
                _goLiveArmedUntil = -1;
                Run(Obs.SetStreamingAsync(true));
            }, active: live || armed, size: 20);
    }

    private void Run(Task<CommandResult> t) => _ = t.ContinueWith(r =>
    {
        var res = r.IsCompletedSuccessfully ? r.Result : CommandResult.Failed(r.Exception?.InnerException?.Message ?? "failed");
        if (!res.Succeeded) Log.Warn($"Media/VRChat command: {res.Status} {res.Message}");
        _ = _host.Invoke(() => { _kbStatus = res.Succeeded ? _kbStatus : res.Message; Invalidate("media"); Invalidate("keyboard"); return true; });
    }, TaskScheduler.Default);

    // ------------------------------------------------------------------ keyboard (KB-01..05, VRC-02)

    private static readonly string[][] Letters = [["1", "2", "3", "4", "5", "6", "7", "8", "9", "0"], ["q", "w", "e", "r", "t", "y", "u", "i", "o", "p"], ["a", "s", "d", "f", "g", "h", "j", "k", "l", "'"], ["z", "x", "c", "v", "b", "n", "m", ",", ".", "?"]];
    private static readonly string[][] Symbols = [["!", "@", "#", "$", "%", "^", "&", "*", "(", ")"], ["-", "_", "=", "+", "[", "]", "{", "}", ";", ":"], ["\"", "/", "\\", "|", "<", ">", "`", "~", "€", "£"], ["…", "°", "•", "¿", "¡", "é", "ü", "ñ", "ß", "♥"]];

    private double DrawKeyboard(SKCanvas c, PanelCanvas pc, Guid id)
    {
        var hits = BeginHits(id);
        float w = pc.Width;
        using (var bar = Theme.Fill(Theme.Accent)) c.DrawRect(0, 0, w, 6, bar);
        // Composer: text is only previewed here; Send is a separate, deliberate press (KB-04).
        var box = new SKRect(24, 22, w - 24, 112);
        using (var bg = Theme.Fill(Theme.Surface)) c.DrawRoundRect(box, 10, 10, bg);
        string shown = _composer + (_partial.Length > 0 ? " " + _partial : "");
        Theme.DrawText(c, shown.Length == 0 ? "Type or dictate, then choose where to send it" : TailFit(shown, w - 260), 40, 78, 30, shown.Length == 0 ? Theme.Muted : Theme.Text);
        if (_toChatbox)
        {
            int n = new System.Globalization.StringInfo(_composer).LengthInTextElements;
            int max = Vrchat?.ChatboxLimits.MaxCharacters ?? 144;
            Theme.DrawText(c, $"{n}/{max}", w - 150, 78, 26, n > max ? Theme.Error : Theme.Muted);
        }
        var rows = _symbols ? Symbols : Letters;
        float kw = (w - 48 - 9 * 8) / 10f, kh = 74, y = 128;
        for (int r = 0; r < rows.Length; r++)
        {
            for (int i = 0; i < rows[r].Length; i++)
            {
                string k = rows[r][i];
                string label = _shift && !_symbols ? k.ToUpperInvariant() : k;
                var rect = new SKRect(24 + i * (kw + 8), y, 24 + i * (kw + 8) + kw, y + kh);
                Button(c, hits, id, rect, "k" + r + "_" + i, label, () => { if (_composer.Length < MaxComposer) _composer += label; if (_shift) _shift = false; ChatTyping(); }, size: 30);
            }
            y += kh + 8;
        }
        // Bottom row
        float x = 24; SKRect R(float width) { var rr = new SKRect(x, y, x + width, y + kh); x += width + 8; return rr; }
        Button(c, hits, id, R(kw * 1.4f), "shift", "Shift", () => _shift = !_shift, active: _shift, size: 22);
        Button(c, hits, id, R(kw * 1.4f), "sym", _symbols ? "abc" : "?123", () => _symbols = !_symbols, size: 22);
        Button(c, hits, id, R(kw * 4.1f), "space", "space", () => { if (_composer.Length < MaxComposer) _composer += " "; ChatTyping(); }, size: 22);
        Button(c, hits, id, R(kw * 1.4f), "bksp", "⌫ Back", () => { if (_composer.Length > 0) _composer = RemoveLastElement(_composer); ChatTyping(); }, size: 22);
        Button(c, hits, id, R(w - 24 - x), "clear", "Clear", () => { _composer = _partial = ""; ChatTyping(); }, size: 22);
        y += kh + 14;

        // Actions: destination, dictation, send.
        x = 24;
        string target = _toChatbox ? "To: VRChat chatbox" : "To: active window";
        Button(c, hits, id, R(300), "dest", target, () => { _toChatbox = !_toChatbox; ChatTyping(); }, size: 22);
        bool listening = Speech.State is SpeechState.Listening or SpeechState.Loading;
        Action? mic = MicAction(listening);
        Button(c, hits, id, R(250), "mic", listening ? "● Stop dictation" : Speech.State == SpeechState.Transcribing ? "Transcribing…" : "Dictate", mic, active: listening, size: 22);
        Button(c, hits, id, R(w - 24 - x), "send", _toChatbox ? "Send to chatbox" : $"Type into {Shorten(ForegroundTitle() ?? "active window", 22)}", SendAction(), size: 22);
        y += kh + 8;
        // HUD-05/KB-07: microphone state is always visible while it is open.
        string status = listening ? "Microphone on" : _kbStatus ?? (Speech.LastError is { } se ? "Speech: " + se : "");
        Theme.DrawText(c, status, 28, y + 24, 22, listening ? Theme.Error : Theme.Muted, maxWidth: w - 56);
        return listening ? 4 : 1;
    }

    private Action? MicAction(bool listening)
    {
        if (listening) return () => { _ = Speech.StopAsync(CancellationToken.None).ContinueWith(_ => _host.Invoke(() => { Invalidate("keyboard"); return true; }), TaskScheduler.Default); };
        if (Speech.State == SpeechState.Transcribing) return null;
        var model = Speech.Models.FirstOrDefault(m => m.Id == _host.Settings.SpeechModel && m.Installed) ?? Speech.Models.FirstOrDefault(m => m.Installed);
        var mic = Speech.Microphones.FirstOrDefault(m => m.Id == _host.Settings.SpeechMicrophone) ?? Speech.Microphones.FirstOrDefault(m => m.IsDefault) ?? Speech.Microphones.FirstOrDefault();
        if (model is null) { _kbStatus = "Dictation needs a speech model: install one in Studio → Spatial."; return null; }
        if (mic is null) { _kbStatus = "No microphone found."; return null; }
        return () =>
        {
            _kbStatus = null;
            var opts = new SpeechOptions(mic.Id, model.Id, null, UseVad: false, PreferGpu: false);
            Run(Speech.StartAsync(opts, CancellationToken.None));
        };
    }

    private Action? SendAction()
    {
        if (_composer.Trim().Length == 0) return null;
        if (_toChatbox)
        {
            if (Vrchat is not { } v) { _kbStatus = "Turn on VRChat in Studio → Spatial to use the chatbox."; return null; }
            return () =>
            {
                string text = _composer;
                _ = v.SendChatboxAsync(text, playSound: true).ContinueWith(r => _host.Invoke(() =>
                {
                    var res = r.IsCompletedSuccessfully ? r.Result : CommandResult.Failed("send failed");
                    if (res.Succeeded) { if (_composer == text) _composer = ""; _kbStatus = "Sent to the VRChat chatbox."; }
                    else _kbStatus = res.Message;
                    _typingShown = false;
                    Invalidate("keyboard");
                    return true;
                }), TaskScheduler.Default);
            };
        }
        return () =>
        {
            if (_host.TypeIntoForeground(_composer, out var why)) { _composer = ""; _kbStatus = "Typed into " + (ForegroundTitle() ?? "the active window") + "."; }
            else _kbStatus = why;
        };
    }

    private void ChatTyping()
    {
        if (Vrchat is not { } v) return;
        bool typing = _toChatbox && _composer.Length > 0;
        if (typing == _typingShown) return;
        _typingShown = typing;
        _ = v.SetChatboxTypingAsync(typing);
    }

    public void SetKeyboardVisible(bool visible) { KeyboardVisible = visible; if (!visible && _typingShown) { _typingShown = false; _ = Vrchat?.SetChatboxTypingAsync(false); } }

    private static string? ForegroundTitle()
    {
        var h = Native.Win32.GetForegroundWindow();
        if (h == IntPtr.Zero) return null;
        var sb = new System.Text.StringBuilder(256);
        return Native.Win32.GetWindowTextW(h, sb, sb.Capacity) > 0 ? sb.ToString() : null;
    }

    private static string RemoveLastElement(string s)
    {
        var e = System.Globalization.StringInfo.GetTextElementEnumerator(s);
        int last = 0;
        while (e.MoveNext()) last = e.ElementIndex;
        return s[..last];   // removes a whole emoji or surrogate pair, never half of one (KB-02)
    }

    private static string TailFit(string s, float max)
    {
        using var p = Theme.TextPaint(Theme.Text, 30);
        while (s.Length > 1 && p.MeasureText(s) > max) s = s[1..];
        return s;
    }
}
