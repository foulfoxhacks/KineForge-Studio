// SPDX-License-Identifier: Apache-2.0
// SP-09: named workspaces. Atomic writes, last-known-good backup, validation, versioned schema.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace KineForge.Spatial.Core;

public enum TrackingOrigin { Standing, Seated }

public sealed class Workspace
{
    public const int CurrentSchema = 1;
    public int SchemaVersion { get; set; } = CurrentSchema;
    /// <summary>File id; empty for a new workspace, then derived from the name on first save.</summary>
    public string Id { get; set; } = "";
    public string Name { get; set; } = "Default";
    public bool Favorite { get; set; }
    public TrackingOrigin Origin { get; set; } = TrackingOrigin.Standing;
    public List<Surface> Surfaces { get; set; } = [];
    /// <summary>Runtime application keys (OpenVR app key) this workspace is chosen for (SP-10). User-approved.</summary>
    public List<string> AppKeys { get; set; } = [];
}

public sealed class WorkspaceStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
        NumberHandling = JsonNumberHandling.Strict,
    };
    private readonly string _dir;

    public WorkspaceStore(string directory) { _dir = directory; Directory.CreateDirectory(_dir); }

    public static string Slug(string name)
    {
        var s = new string(name.Trim().ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        while (s.Contains("--")) s = s.Replace("--", "-");
        return s.Length == 0 ? "workspace" : s[..Math.Min(s.Length, 48)];
    }

    private string PathFor(string id) => Path.Combine(_dir, Slug(id) + ".kfworkspace.json");

    public IReadOnlyList<Workspace> List()
    {
        var list = new List<Workspace>();
        foreach (var f in Directory.GetFiles(_dir, "*.kfworkspace.json"))
            if (TryLoadFile(f, out var w, out _)) list.Add(w!);
        return list.OrderByDescending(w => w.Favorite).ThenBy(w => w.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Loads a workspace; falls back to the last-known-good copy if the file is damaged.</summary>
    public Workspace? Load(string id, out string? problem)
    {
        var path = PathFor(id);
        if (TryLoadFile(path, out var w, out problem)) return w;
        if (TryLoadFile(path + ".bak", out w, out var bakProblem)) { problem = $"{problem}; restored the previous copy"; return w; }
        problem ??= bakProblem;
        return null;
    }

    public void Save(Workspace w)
    {
        Validate(w);
        w.Id = Slug(string.IsNullOrWhiteSpace(w.Id) ? w.Name : w.Id);
        var path = PathFor(w.Id);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, Serialize(w));
        if (File.Exists(path))
        {
            // Keep the current file as last-known-good only if it is itself valid.
            if (TryLoadFile(path, out _, out _)) File.Copy(path, path + ".bak", true);
            File.Replace(tmp, path, null);
        }
        else File.Move(tmp, path);
    }

    public bool Delete(string id)
    {
        var path = PathFor(id);
        if (!File.Exists(path)) return false;
        File.Delete(path);
        if (File.Exists(path + ".bak")) File.Delete(path + ".bak");
        return true;
    }

    public void Rename(string id, string newName)
    {
        var w = Load(id, out var problem) ?? throw new InvalidDataException(problem ?? "workspace not found");
        w.Name = newName;
        Save(w);
    }

    public static string Serialize(Workspace w) => JsonSerializer.Serialize(w, Json);

    /// <summary>Parses and validates (for import). Throws InvalidDataException with a readable message.</summary>
    public static Workspace Parse(string json)
    {
        Workspace? w;
        try { w = JsonSerializer.Deserialize<Workspace>(json, Json); }
        catch (Exception e) when (e is JsonException or ArgumentException or FormatException) { throw new InvalidDataException("Not a valid workspace: " + e.Message); }
        if (w is null) throw new InvalidDataException("Not a valid workspace");
        Validate(w);
        return w;
    }

    public static void Validate(Workspace w)
    {
        if (w.SchemaVersion < 1) throw new InvalidDataException("schemaVersion is missing");
        if (w.SchemaVersion > Workspace.CurrentSchema) throw new InvalidDataException($"made by a newer KineForge (schema {w.SchemaVersion})");
        if (string.IsNullOrWhiteSpace(w.Name) || w.Name.Length > 64) throw new InvalidDataException("name must be 1-64 characters");
        if (w.Surfaces.Count > 32) throw new InvalidDataException("at most 32 surfaces");
        if (w.Surfaces.Select(s => s.Id).Distinct().Count() != w.Surfaces.Count) throw new InvalidDataException("duplicate surface ids");
        foreach (var s in w.Surfaces)
        {
            if (!s.Local.IsFinite) throw new InvalidDataException($"surface '{s.Name}' has an invalid pose");
            if (s.Anchor.Kind == AnchorKind.Tracker && string.IsNullOrWhiteSpace(s.Anchor.TrackerSerial)) throw new InvalidDataException($"surface '{s.Name}': tracker anchor without a tracker");
            s.Clamp();
        }
    }

    private static bool TryLoadFile(string path, out Workspace? w, out string? problem)
    {
        w = null; problem = null;
        if (!File.Exists(path)) { problem = "not found"; return false; }
        try { w = Parse(File.ReadAllText(path)); return true; }
        catch (Exception e) when (e is InvalidDataException or IOException) { problem = e.Message; return false; }
    }

    /// <summary>Copy for sharing: window titles can be private, so they are removed unless asked.</summary>
    public static Workspace ForExport(Workspace w, bool keepTitles)
    {
        var copy = Parse(Serialize(w));
        if (!keepTitles)
            foreach (var s in copy.Surfaces)
                if (s.Source.Kind == SourceKind.Window) s.Source = s.Source with { TitleHint = null };
        foreach (var s in copy.Surfaces)
            if (s.Anchor.Kind == AnchorKind.Tracker) s.Anchor = Anchor.World;   // serials are local-only
        return copy;
    }
}
