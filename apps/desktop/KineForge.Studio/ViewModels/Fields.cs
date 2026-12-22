// SPDX-License-Identifier: Apache-2.0
using System.Text.Json.Nodes;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace KineForge.Studio.ViewModels;

/// <summary>
/// A setting bound to a path in the active profile JSON. Changes are written into the profile
/// and pushed to the engine after a short debounce (no separate "Apply" step).
/// </summary>
public abstract partial class ProfileField : ObservableObject
{
    protected ProfileField(MainViewModel main, string path, string label, string help)
    {
        Main = main; Path = path; Label = label; Help = help;
        main.ProfileChanged += () => { _loading = true; Load(); _loading = false; };
    }
    public MainViewModel Main { get; }
    public string Path { get; }
    public string Label { get; }
    public string Help { get; }
    public bool HasHelp => Help.Length > 0;
    private bool _loading;

    public abstract void Load();
    /// <summary>First load, from constructors. Reading a value must never write it back to the profile.</summary>
    protected void Init() { _loading = true; Load(); _loading = false; }
    protected void Store(JsonNode? value)
    {
        if (_loading) return;
        Json.Set(Main.Profile, Path, value);
        Main.ScheduleSave();
    }
}

public sealed partial class NumberField : ProfileField
{
    public NumberField(MainViewModel m, string path, string label, double min, double max, double step, string unit = "", string help = "", string format = "0.00")
        : base(m, path, label, help)
    {
        Min = min; Max = max; Step = step; Unit = unit; Format = format;
        Init();
    }
    public double Min { get; }
    public double Max { get; }
    public double Step { get; }
    public string Unit { get; }
    public string Format { get; }
    public bool IsInteger => Step >= 1 && Math.Abs(Step - Math.Round(Step)) < 1e-9;
    [ObservableProperty] private double _value;
    public string Display => Value.ToString(Format) + (Unit.Length > 0 ? " " + Unit : "");
    /// <summary>Sliders for small ranges; a numeric box for things like port numbers.</summary>
    public bool UseSlider => (Max - Min) / Step <= 1000;
    public bool UseBox => !UseSlider;
    public decimal? BoxValue
    {
        get => (decimal)Value;
        set { if (value is { } v) Value = (double)v; }
    }

    public override void Load() => Value = Math.Clamp(Json.D(Main.Profile, Path, Min), Min, Max);
    partial void OnValueChanged(double value)
    {
        double v = Math.Clamp(Math.Round(value / Step) * Step, Min, Max);
        if (Math.Abs(v - value) > 1e-9) { Value = v; return; }
        OnPropertyChanged(nameof(Display));
        OnPropertyChanged(nameof(BoxValue));
        Store(IsInteger ? JsonValue.Create((int)Math.Round(v)) : JsonValue.Create(Math.Round(v, 4)));
    }
}

public sealed partial class BoolField : ProfileField
{
    public BoolField(MainViewModel m, string path, string label, string help = "") : base(m, path, label, help) => Init();
    [ObservableProperty] private bool _value;
    public override void Load() => Value = Json.B(Main.Profile, Path);
    partial void OnValueChanged(bool value) => Store(JsonValue.Create(value));
}

public sealed partial class ChoiceField : ProfileField
{
    public ChoiceField(MainViewModel m, string path, string label, string[] options, string help = "") : base(m, path, label, help)
    {
        Options = options;
        Init();
    }
    public string[] Options { get; }
    [ObservableProperty] private string? _value;
    public override void Load()
    {
        var v = Json.S(Main.Profile, Path);
        Value = Options.Contains(v) ? v : Options.FirstOrDefault();
    }
    partial void OnValueChanged(string? value) { if (value != null) Store(JsonValue.Create(value)); }
}

public sealed partial class TextField : ProfileField
{
    private readonly Func<string, string?>? _validate;
    public TextField(MainViewModel m, string path, string label, string help = "", Func<string, string?>? validate = null) : base(m, path, label, help)
    {
        _validate = validate;
        Init();
    }
    [ObservableProperty] private string _value = "";
    [ObservableProperty] private string _error = "";
    public override void Load() => Value = Json.S(Main.Profile, Path);
    partial void OnValueChanged(string value)
    {
        Error = _validate?.Invoke(value) ?? "";
        if (Error.Length == 0) Store(JsonValue.Create(value));
    }

    public static string? Host(string s) =>
        System.Net.IPAddress.TryParse(s, out _) || System.Text.RegularExpressions.Regex.IsMatch(s, @"^[A-Za-z0-9.-]{1,253}$") ? null : "Enter an IP address or host name";
}

/// <summary>A titled group of fields, rendered as one card.</summary>
public sealed class FieldGroup
{
    public FieldGroup(string title, string note, params ProfileField[] fields) { Title = title; Note = note; Fields = fields; }
    public string Title { get; }
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public ProfileField[] Fields { get; }
}

public partial class MainViewModel
{
    private DispatcherTimer? _saveTimer;
    [ObservableProperty] private string _saveState = "";

    /// <summary>Debounced save of the active profile to SQLite and the engine.</summary>
    public void ScheduleSave()
    {
        SaveState = "Saving…";
        _saveTimer ??= new DispatcherTimer(TimeSpan.FromMilliseconds(350), DispatcherPriority.Background, async (_, _) =>
        {
            _saveTimer!.Stop();
            var warnings = await SaveProfileAsync();
            SaveState = warnings.Length == 0 ? "Saved" : "Saved · " + warnings;
        });
        _saveTimer.Stop();
        _saveTimer.Start();
    }
}
