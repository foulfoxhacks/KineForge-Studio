// SPDX-License-Identifier: Apache-2.0
// Spatial page: media and volume (MEDIA-01..04), VRChat OSC (VRC-01..04) and dictation models (KB-05..08).
// Nothing is sent to VRChat, downloaded or recorded without a press on a button here or in the headset.
using System.Collections.ObjectModel;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
// OBS card (MEDIA-05) lives here too.

namespace KineForge.Studio.ViewModels;

public sealed record SpatialModelItem(string Id, string Name, string Detail, bool Installed)
{
    public bool CanInstall => !Installed;
}
public sealed record SpatialMicItem(string Id, string Name)
{
    public override string ToString() => Name;
}

public sealed partial class SpatialViewModel
{
    public static readonly Avalonia.Data.Converters.IValueConverter SavedWatermark =
        new Avalonia.Data.Converters.FuncValueConverter<bool, string>(saved => saved ? "Saved password (leave empty to use it)" : "Password (if OBS asks for one)");
    public static readonly Avalonia.Data.Converters.IValueConverter RecordLabel =
        new Avalonia.Data.Converters.FuncValueConverter<bool, string>(on => on ? "Stop recording" : "Start recording");
    public static readonly Avalonia.Data.Converters.IValueConverter StreamLabel =
        new Avalonia.Data.Converters.FuncValueConverter<bool, string>(on => on ? "End stream" : "Go live");
    private bool _syncExtras;
    private string? _mediaSession, _outputEndpoint;

    [ObservableProperty] private string _mediaNow = "", _mediaDetail = "", _playPauseLabel = "Play", _outputName = "";
    [ObservableProperty] private bool _hasMedia, _hasOutput, _outputMuted;
    [ObservableProperty] private double _outputVolume;
    [ObservableProperty] private bool _vrchatEnabled;
    [ObservableProperty] private string _vrchatState = "", _vrchatParameters = "", _chatboxText = "";
    [ObservableProperty] private string _speechState = "", _installState = "";
    [ObservableProperty] private SpatialMicItem? _selectedMicrophone;
    public ObservableCollection<SpatialModelItem> SpeechModels { get; } = [];
    public ObservableCollection<string> ObsScenes { get; } = [];
    [ObservableProperty] private bool _obsConnected, _obsRemember, _obsPasswordSaved, _obsRecording, _obsStreaming, _obsConfirmLive;
    [ObservableProperty] private string _obsState = "", _obsPassword = "", _obsPort = "4455";
    [ObservableProperty] private string? _obsScene;
    public ObservableCollection<SpatialMicItem> Microphones { get; } = [];

    public int ChatboxCount => new System.Globalization.StringInfo(ChatboxText ?? "").LengthInTextElements;
    partial void OnChatboxTextChanged(string value) => OnPropertyChanged(nameof(ChatboxCount));

    private async Task RefreshExtrasAsync()
    {
        _syncExtras = true;
        try
        {
            if (await Call("media", report: false) is JsonObject m)
            {
                var sessions = (m["sessions"] as JsonArray ?? []).OfType<JsonObject>().ToList();
                var s = sessions.FirstOrDefault(x => St.S(x, "id") == St.S(m, "selected")) ?? sessions.FirstOrDefault(x => St.B(x, "current")) ?? sessions.FirstOrDefault();
                HasMedia = s is not null;
                _mediaSession = s is null ? null : St.S(s, "id");
                MediaNow = s is null ? (St.S(m, "state") == "Available" ? "Nothing is playing." : St.S(m, "reason")) : (St.S(s, "title") is { Length: > 0 } t ? t : "Unknown title");
                MediaDetail = s is null ? "" : string.Join(" · ", new[] { St.S(s, "artist"), St.S(s, "app"), St.S(s, "state") }.Where(x => x.Length > 0));
                PlayPauseLabel = s is not null && St.S(s, "state") == "Playing" ? "Pause" : "Play";
            }
            if (await Call("audio", report: false) is JsonObject a)
            {
                var ep = (a["endpoints"] as JsonArray ?? []).OfType<JsonObject>().FirstOrDefault(e => St.S(e, "flow") == "Render" && St.B(e, "default"));
                HasOutput = ep is not null;
                _outputEndpoint = ep is null ? null : St.S(ep, "id");
                OutputName = ep is null ? (St.S(a, "reason") is { Length: > 0 } r ? r : "No output device") : St.S(ep, "name");
                if (ep is not null) { OutputVolume = Math.Round(St.D(ep, "volume") * 100); OutputMuted = St.B(ep, "muted"); }
            }
            if (await Call("vrchat.status", report: false) is JsonObject v)
            {
                VrchatEnabled = St.B(v, "enabled");
                VrchatState = !VrchatEnabled ? "Off" :
                    St.S(v, "target") is { Length: > 0 } target ? $"Sending to {target}" + (St.B(v, "isVrchat") ? "" : " (not identified as VRChat)") :
                    St.S(v, "reason");
                VrchatParameters = VrchatEnabled ? string.Join("\n", (v["mappings"] as JsonArray ?? []).Select(x => x?.GetValue<string>())) : "";
            }
            if (await Call("obs.status", report: false) is JsonObject ob)
            {
                ObsConnected = St.B(ob, "connected");
                ObsPasswordSaved = St.B(ob, "passwordSaved");
                ObsRecording = St.B(ob, "recording"); ObsStreaming = St.B(ob, "streaming");
                if (!ObsConnected) ObsPort = $"{St.D(ob, "port"):0}";
                ObsState = ObsConnected ? $"Connected (obs-websocket {St.S(ob, "version")})" + (ObsRecording ? " · recording" : "") + (ObsStreaming ? " · LIVE" : "")
                                        : St.S(ob, "problem") is { Length: > 0 } p ? p : "Not connected";
                Replace(ObsScenes, (ob["scenes"] as JsonArray ?? []).Select(x => x?.GetValue<string>() ?? ""));
                ObsScene = St.S(ob, "scene") is { Length: > 0 } sc ? sc : null;
                if (ObsStreaming) ObsConfirmLive = false;
            }
            if (await Call("speech.status", report: false) is JsonObject sp)
            {
                SpeechState = St.S(sp, "state") + (St.S(sp, "error") is { Length: > 0 } e ? " · " + e : "") +
                              (St.S(sp, "capability") != "Available" && St.S(sp, "reason") is { Length: > 0 } why ? " · " + why : "");
                InstallState = St.S(sp, "installing") is { Length: > 0 } inst ? $"Installing {inst}: {St.D(sp, "progress") * 100:0}%" :
                               St.S(sp, "installError") is { Length: > 0 } ie ? "Install failed: " + ie : "";
                string chosen = St.S(sp, "model");
                Replace(SpeechModels, (sp["models"] as JsonArray ?? []).OfType<JsonObject>().Select(x => new SpatialModelItem(St.S(x, "id"), St.S(x, "name"),
                    $"{St.S(x, "languages")} · {St.D(x, "sizeMB"):0} MB · {St.S(x, "license")}" + (St.B(x, "installed") ? (St.S(x, "id") == chosen ? " · installed, in use" : " · installed") : ""), St.B(x, "installed"))));
                Replace(Microphones, (sp["microphones"] as JsonArray ?? []).OfType<JsonObject>().Select(x => new SpatialMicItem(St.S(x, "id"), St.S(x, "name") + (St.B(x, "default") ? " (default)" : ""))));
                var micId = St.S(sp, "microphone");
                SelectedMicrophone = Microphones.FirstOrDefault(x => x.Id == micId);
            }
        }
        finally { _syncExtras = false; }
    }

    [RelayCommand] private Task MediaPlayPause() => MediaCall(PlayPauseLabel == "Pause" ? "media.pause" : "media.play");
    [RelayCommand] private Task MediaNext() => MediaCall("media.next");
    [RelayCommand] private Task MediaPrevious() => MediaCall("media.previous");

    private async Task MediaCall(string cmd)
    {
        if (_mediaSession is null) return;
        await Call(cmd, new JsonObject { ["id"] = _mediaSession });
        await RefreshAsync();
    }

    partial void OnOutputVolumeChanged(double value)
    {
        if (_syncExtras || _outputEndpoint is null) return;
        _ = Call("audio.endpointVolume", new JsonObject { ["id"] = _outputEndpoint, ["volume"] = Math.Clamp(value / 100, 0, 1) });
    }

    partial void OnOutputMutedChanged(bool value)
    {
        if (_syncExtras || _outputEndpoint is null) return;
        _ = Call("audio.endpointMute", new JsonObject { ["id"] = _outputEndpoint, ["muted"] = value });
    }

    partial void OnVrchatEnabledChanged(bool value)
    {
        if (_syncExtras) return;
        _ = SetVrchatAsync(value);
    }

    private async Task SetVrchatAsync(bool on)
    {
        var r = await Call("vrchat.enable", new JsonObject { ["on"] = on });
        if (r is JsonObject o && on && St.S(o, "state") != "Available" && St.S(o, "reason") is { Length: > 0 } why) Message = why;
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task SendChatbox()
    {
        var text = ChatboxText ?? "";
        if (text.Trim().Length == 0) { Message = "Type a message first."; return; }
        if (await Call("vrchat.chatbox", new JsonObject { ["text"] = text }) is not null) { ChatboxText = ""; Message = "Sent to the VRChat chatbox."; }
    }

    [RelayCommand]
    private async Task OpenBrowser(string mode)
    {
        Message = "Opening the browser…";
        if (await Call("browser.open", new JsonObject { ["private"] = mode == "private" }) is not null)
            Message = mode == "private" ? "Private browser added. Its data is deleted when you close it." : "Browser added. Sites ask before using your camera, microphone or downloads.";
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task ObsConnect()
    {
        if (!int.TryParse(ObsPort, out int port) || port is < 1 or > 65535) { Message = "The OBS port must be a number from 1 to 65535."; return; }
        var args = new JsonObject { ["port"] = port, ["remember"] = ObsRemember };
        if (ObsPassword.Length > 0) args["password"] = ObsPassword;
        if (await Call("obs.connect", args) is not null) { Message = "Connected to OBS."; ObsPassword = ""; }
        await RefreshAsync();
    }

    [RelayCommand] private async Task ObsDisconnect() { await Call("obs.disconnect"); await RefreshAsync(); }
    [RelayCommand] private async Task ObsForget() { await Call("obs.forget"); await RefreshAsync(); }
    [RelayCommand] private async Task ObsToggleRecord() { await Call("obs.record", new JsonObject { ["on"] = !ObsRecording }); await RefreshAsync(); }

    [RelayCommand]
    private async Task ObsToggleStream()
    {
        if (!ObsStreaming && !ObsConfirmLive) { Message = "Tick \"I want to go live\" first."; return; }
        await Call("obs.stream", new JsonObject { ["on"] = !ObsStreaming, ["confirm"] = ObsConfirmLive });
        ObsConfirmLive = false;
        await RefreshAsync();
    }

    partial void OnObsSceneChanged(string? value)
    {
        if (_syncExtras || value is null) return;
        _ = Call("obs.scene", new JsonObject { ["scene"] = value });
    }

    [RelayCommand]
    private async Task InstallModel(SpatialModelItem model)
    {
        if (await Call("speech.install", new JsonObject { ["model"] = model.Id }) is not null) Message = $"Downloading {model.Name}. It is checked against its published SHA-256 before use.";
        await RefreshAsync();
    }

    [RelayCommand]
    private async Task UseModel(SpatialModelItem model)
    {
        await Call("speech.select", new JsonObject { ["model"] = model.Id });
        await RefreshAsync();
    }

    partial void OnSelectedMicrophoneChanged(SpatialMicItem? value)
    {
        if (_syncExtras || value is null) return;
        _ = Call("speech.select", new JsonObject { ["microphone"] = value.Id });
    }
}
