// SPDX-License-Identifier: Apache-2.0
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using KineForge.Common;
using KineForge.Common.Model;

namespace KineForge.Studio.ViewModels;

/// <summary>Finds and manages recordings; .fbsrec files come from FullBody Studio and still play.</summary>
public static class RecordingFiles
{
    public static IEnumerable<string> List() => new[] { "*.kfrec", "*.fbsrec" }.SelectMany(p => Directory.GetFiles(AppPaths.Recordings, p))
        .OrderByDescending(File.GetLastWriteTime).Select(f => Path.GetFileName(f)!);
    public static string FullPath(string name) => Path.Combine(AppPaths.Recordings, name);
    public static void Delete(string name)
    {
        File.Delete(FullPath(name));
        File.Delete(FullPath(name) + ".json");
    }
}

public sealed record JointQuality(string Name, string Score, string Jitter, string Rotation, string Dropout, string Confidence);
public sealed record MotionEvent(double Frame, string Time, string Kind, string Text);

public sealed partial class MotionStudioViewModel : PageViewModel
{
    public MotionStudioViewModel(MainViewModel m) : base(m, "Motion Studio", Icons.Motion, "Record, replay, analyse, compare and export motion") => Refresh();

    public ObservableCollection<string> Recordings { get; } = new();
    public ObservableCollection<JointQuality> JointScores { get; } = new();
    public ObservableCollection<MotionEvent> Events { get; } = new();
    public double[] Speeds { get; } = { 0.1, 0.25, 0.5, 1, 2, 4 };
    [ObservableProperty] private string? _selected, _compareWith;
    [ObservableProperty] private JsonObject? _analysis;
    [ObservableProperty] private double _frame = 1, _frameCount = 1, _speed = 1;
    [ObservableProperty] private bool _playing, _loaded, _recording, _busy, _ghostVisible;
    [ObservableProperty] private string _summary = "Select a recording and press Open.", _comparison = "", _note = "", _position = "";
    [ObservableProperty] private MotionEvent? _selectedEvent;

    public event Action<PoseSnapshot>? PoseArrived;
    public event Action<Vector3[]?>? GhostChanged;
    private MotionClip? _ghost;
    private bool _fromEngine;
    private string? _open;

    public override void OnShown() => Refresh();
    public override void OnPose(PoseSnapshot s)
    {
        PoseArrived?.Invoke(s);
        if (_ghost is { } g && GhostVisible && Loaded)
            GhostChanged?.Invoke(g.Frames.Count == 0 ? null : g.Frames[Math.Clamp((int)Frame - 1, 0, g.Frames.Count - 1)]);
    }
    partial void OnGhostVisibleChanged(bool value) { if (!value) GhostChanged?.Invoke(null); }

    public override void OnStatus(JsonObject s)
    {
        Recording = St.B(s, "recording");
        bool active = St.B(s, "replay.active");
        if (!active) { Loaded = false; Playing = false; return; }
        if (!Loaded) return;
        _fromEngine = true;
        FrameCount = Math.Max(1, St.D(s, "replay.frames"));
        Frame = St.D(s, "replay.frame");
        Playing = !St.B(s, "replay.paused");
        _fromEngine = false;
    }

    partial void OnFrameChanged(double value)
    {
        double rate = Analysis?["rateHz"]?.GetValue<double>() ?? 90;
        Position = $"frame {value:0} / {FrameCount:0} · {value / rate:0.00} s";
        if (!_fromEngine && Loaded) _ = Main.CallAsync("replayControl", ("action", "seek"), ("frame", value));
    }
    partial void OnSpeedChanged(double value) { if (Loaded) _ = Main.CallAsync("replayControl", ("action", "speed"), ("speed", value)); }
    partial void OnSelectedEventChanged(MotionEvent? value) { if (value != null && Loaded) Frame = Math.Max(1, value.Frame); }

    [RelayCommand]
    private void Refresh()
    {
        var keep = Selected;
        Recordings.Clear();
        foreach (var f in RecordingFiles.List()) Recordings.Add(f);
        Selected = keep != null && Recordings.Contains(keep) ? keep : Recordings.FirstOrDefault();
    }

    [RelayCommand]
    private async Task ToggleRecord()
    {
        if (Recording)
        {
            var r = await Main.CallAsync("record", ("action", "stop"));
            Recording = false;
            Main.ShowToast($"Recording saved ({r?["frames"]} frames)");
            Refresh();
            Selected = Recordings.FirstOrDefault();
            return;
        }
        var file = Path.Combine(AppPaths.Recordings, DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".kfrec");
        var a = await Main.CallAsync("record", ("action", "start"), ("file", file));
        Recording = St.B(a, "ok");
        Main.ShowToast(Recording ? "Recording tracking inputs (no camera images)" : St.S(a, "error") is { Length: > 0 } e ? e : "Engine not running");
    }

    /// <summary>While recording: a live marker. Otherwise: an annotation on the current replay frame.</summary>
    [RelayCommand]
    private async Task AddNote()
    {
        if (Note.Trim().Length == 0) { Main.ShowToast("Type a note first"); return; }
        if (Recording)
        {
            var r = await Main.CallAsync("marker", ("text", Note.Trim()));
            Main.ShowToast(St.B(r, "ok") ? "Marker added" : "Not recording");
        }
        else if (Loaded && _open != null)
        {
            var path = RecordingFiles.FullPath(_open) + ".json";
            var side = File.Exists(path) ? JsonNode.Parse(await File.ReadAllTextAsync(path)) as JsonObject : null;
            side ??= new JsonObject { ["format"] = "kineforge-recording", ["version"] = 1, ["profile"] = Main.Profile.DeepClone() };
            if (side["markers"] is not JsonArray markers) side["markers"] = markers = new JsonArray();
            double rate = Analysis?["rateHz"]?.GetValue<double>() ?? 90;
            markers.Add(new JsonObject { ["t"] = Frame / rate, ["frame"] = (long)Frame, ["kind"] = "note", ["text"] = Note.Trim(), ["joint"] = "" });
            await File.WriteAllTextAsync(path, side.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            await Analyse();
        }
        else { Main.ShowToast("Start a recording or open one first"); return; }
        Note = "";
    }

    [RelayCommand]
    private async Task Open()
    {
        if (Selected == null) { Main.ShowToast("Record something first"); return; }
        var r = await Main.CallAsync("setMode", ("mode", "replay"), ("file", RecordingFiles.FullPath(Selected)));
        if (!St.B(r, "ok")) { Main.ShowToast(St.S(r, "error") is { Length: > 0 } e ? e : "Engine not running"); return; }
        await Main.CallAsync("replayControl", ("action", "pause"));
        _open = Selected; Loaded = true; Playing = false; Speed = 1;
        await Analyse();
        await Main.CallAsync("replayControl", ("action", "seek"), ("frame", 1));
    }

    [RelayCommand] private async Task PlayPause() { if (Loaded) { await Main.CallAsync("replayControl", ("action", Playing ? "pause" : "play")); Playing = !Playing; } }
    [RelayCommand] private Task StepBack() => Step(-1);
    [RelayCommand] private Task StepForward() => Step(1);
    private async Task Step(int n) { if (Loaded) await Main.CallAsync("replayControl", ("action", "step"), ("frames", n)); }
    [RelayCommand] private Task CloseReplay() { Loaded = false; return Main.SetModeAsync("stopped"); }

    /// <summary>Runs an offline tool of KineForge.Engine.exe in its own process; the live engine is not involved.</summary>
    private async Task<JsonObject> Tool(params string[] args)
    {
        var exe = Main.Engine.ExePath ?? throw new InvalidOperationException("KineForge.Engine.exe not found");
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var text = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        var r = JsonNode.Parse(text) as JsonObject ?? throw new InvalidOperationException("The analysis tool gave no answer");
        return St.B(r, "ok") ? r : throw new InvalidOperationException(St.S(r, "error"));
    }

    private async Task<JsonObject> AnalyseFile(string name)
    {
        var tmp = Path.GetTempFileName();
        try { await Tool("--analyze", RecordingFiles.FullPath(name), tmp); return (JsonObject)JsonNode.Parse(await File.ReadAllTextAsync(tmp))!; }
        finally { File.Delete(tmp); }
    }

    private async Task Guard(Func<Task> work)
    {
        if (Busy) return;
        Busy = true;
        try { await work(); }
        catch (Exception e) when (e is InvalidOperationException or IOException or JsonException or InvalidDataException or System.ComponentModel.Win32Exception) { Main.ShowToast(e.Message); }
        finally { Busy = false; }
    }

    private static string Fmt(JsonNode? n, string f = "0.0") => n == null ? "n/a" : n.GetValue<double>().ToString(f);

    [RelayCommand]
    private Task Analyse() => Guard(async () =>
    {
        if ((_open ?? Selected) is not { } name) return;
        var a = await AnalyseFile(name);
        Analysis = a;
        var q = a["quality"]!; var m = q["metrics"]!;
        Summary = $"Quality {Fmt(q["score"])} / 100" + (St.B(a, "simulated") ? " · SIMULATED INPUT" : "") + $" · {a["frames"]} frames at {Fmt(a["rateHz"])} Hz · profile {a["profile"]}\n" +
                  $"jitter {Fmt(m["positionJitterMm"], "0.00")} mm / {Fmt(m["rotationJitterDeg"], "0.00")}° · dropout {m["dropout"]!.GetValue<double>() * 100:0.0}% · foot sliding {Fmt(m["footSlidingMmPerSecond"])} mm/s · prediction error {Fmt(m["predictionErrorMm"])} mm\n" +
                  $"invalid frames {a["invalidFrames"]} · foot lock {a["footLockFrames"]![0]} / {a["footLockFrames"]![1]} frames · self-intersection {a["selfIntersectionFrames"]} frames";
        JointScores.Clear();
        foreach (var j in q["joints"]!.AsArray())
            JointScores.Add(new(j!["name"]!.ToString(), Fmt(j["score"], "0"), Fmt(j["positionJitterMm"], "0.00"), Fmt(j["rotationJitterDeg"], "0.00"), (j["dropout"]!.GetValue<double>() * 100).ToString("0.0"), (j["confidenceMean"]!.GetValue<double>() * 100).ToString("0")));
        Events.Clear();
        foreach (var e in a["events"]!.AsArray().OrderBy(e => e!["frame"]!.GetValue<double>()))
            Events.Add(new(e!["frame"]!.GetValue<double>(), $"{e["t"]!.GetValue<double>():0.00}s", e["kind"]!.ToString(), $"{e["joint"]} {e["text"]}".Trim()));
    });

    [RelayCommand]
    private Task Compare() => Guard(async () =>
    {
        if ((_open ?? Selected) is not { } a || CompareWith is not { } b) { Main.ShowToast("Choose a recording to compare with"); return; }
        var tmp = Path.GetTempFileName();
        try
        {
            var both = await Task.WhenAll(AnalyseFile(a), AnalyseFile(b));
            await Tool("--export", RecordingFiles.FullPath(b), "json", tmp);
            _ghost = MotionClip.Parse(await File.ReadAllTextAsync(tmp));
            GhostVisible = true;
            string Row(string label, string key, string f = "0.00") => $"{label,-22}{Fmt(both[0]["quality"]!["metrics"]![key], f),10}{Fmt(both[1]["quality"]!["metrics"]![key], f),10}\n";
            Comparison = $"{"",-22}{"this",10}{"ghost",10}\n{"score",-22}{Fmt(both[0]["quality"]!["score"]),10}{Fmt(both[1]["quality"]!["score"]),10}\n" +
                         Row("jitter mm", "positionJitterMm") + Row("rotation jitter °", "rotationJitterDeg") + Row("dropout", "dropout", "0.000") + Row("foot sliding mm/s", "footSlidingMmPerSecond", "0.0") + Row("prediction error mm", "predictionErrorMm", "0.0");
        }
        finally { File.Delete(tmp); }
    });

    [RelayCommand]
    private async Task Export(string format)
    {
        if ((_open ?? Selected) is not { } name) return;
        var path = await Main.PickSaveAsync("Export motion", Path.GetFileNameWithoutExtension(name) + "." + format, "*." + format);
        if (path == null) return;
        await Guard(async () => { var r = await Tool("--export", RecordingFiles.FullPath(name), format, path); Main.ShowToast($"Exported {r["frames"]} frames"); });
    }

    [RelayCommand]
    private async Task ExportReport()
    {
        if (Analysis == null) { Main.ShowToast("Open a recording first"); return; }
        var path = await Main.PickSaveAsync("Save quality report", Path.GetFileNameWithoutExtension(_open ?? Selected ?? "report") + "-quality.json", "*.json");
        if (path != null) await File.WriteAllTextAsync(path, Analysis.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
