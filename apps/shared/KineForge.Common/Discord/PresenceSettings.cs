// SPDX-License-Identifier: Apache-2.0
using System.Text.Json;
using System.Text.RegularExpressions;

namespace KineForge.Common.Discord;

/// <summary>
/// Discord Rich Presence configuration (data/discord.json). KineForge's own Application ID is
/// built in; it is a public identifier, not a secret. Advanced users can opt in to their own
/// Discord application, in which case asset keys refer to art uploaded to that application.
/// </summary>
public sealed class PresenceSettings
{
    public bool Enabled { get; set; }
    /// <summary>The official KineForge Discord application. The only place this ID is defined.</summary>
    public const string OfficialApplicationId = "1584801270265548881";

    /// <summary>Optional user-owned application ID; only used when <see cref="UseCustomApplication"/> is on.</summary>
    public string ApplicationId { get; set; } = "";
    public bool UseCustomApplication { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public string EffectiveApplicationId =>
        UseCustomApplication && IsValidApplicationId(ApplicationId) ? ApplicationId : OfficialApplicationId;

    public string DetailsTemplate { get; set; } = "{state}";
    public string StateTemplate { get; set; } = "{rate} Hz";
    public string LargeImageKey { get; set; } = "";
    public string LargeImageText { get; set; } = "KineForge";
    public string SmallImageKey { get; set; } = "";
    public string SmallImageText { get; set; } = "{profile}";
    public bool ShowElapsed { get; set; } = true;
    /// <summary>Off by default: the running game is the user's to share.</summary>
    public bool ShowVrApp { get; set; }
    public bool ShowSessionInfo { get; set; } = true;
    public bool PrivacyMode { get; set; }
    public bool ShowWhenIdle { get; set; }

    private static readonly JsonSerializerOptions Opts = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static PresenceSettings Load(string path)
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<PresenceSettings>(File.ReadAllText(path), Opts) ?? new() : new(); }
        catch { return new(); }
    }

    public void Save(string path)
    {
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Opts));
        File.Move(tmp, path, true);
    }

    /// <summary>Discord application IDs are 17-20 digit snowflakes.</summary>
    public static bool IsValidApplicationId(string id) => Regex.IsMatch(id ?? "", @"^\d{17,20}$");

    /// <summary>Asset keys: lowercase letters, digits, '_' and '-', or an https URL.</summary>
    public static bool IsValidAssetKey(string key) =>
        string.IsNullOrEmpty(key) || Regex.IsMatch(key, @"^[a-z0-9_\-]{1,32}$") || (key.StartsWith("https://") && key.Length <= 256);
}

/// <summary>Values available to presence templates.</summary>
public sealed record PresenceContext(
    string Mode, string Pose, string Profile, string App, int Trackers, double RateHz, bool Simulated, bool Tracking, string State = "Idle");

public static class PresenceTemplate
{
    public static readonly string[] Variables = { "{state}", "{mode}", "{pose}", "{profile}", "{app}", "{trackers}", "{rate}" };

    public static string Render(string template, PresenceContext c, bool privacy)
    {
        string mode = c.Simulated ? "Simulation (demo)" : c.Mode;
        string s = template
            .Replace("{state}", c.State)
            .Replace("{mode}", mode)
            .Replace("{pose}", privacy ? "Tracking" : c.Pose)
            .Replace("{profile}", privacy ? "" : c.Profile)
            .Replace("{app}", privacy ? "" : c.App)
            .Replace("{trackers}", c.Trackers.ToString())
            .Replace("{rate}", Math.Round(c.RateHz).ToString());
        s = Regex.Replace(s, @"\s*·\s*(·\s*)+", " · ").Trim().Trim('·').Trim();
        // Discord requires 2..128 characters for details/state.
        if (s.Length > 128) s = s[..127] + "…";
        if (s.Length < 2) s = s.PadRight(2, ' ');
        return s;
    }
}
