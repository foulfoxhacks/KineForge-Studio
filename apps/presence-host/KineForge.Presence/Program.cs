// SPDX-License-Identifier: Apache-2.0
// KineForge.Presence.exe - Discord Rich Presence for KineForge.
// Independent process: reads engine status over the control pipe, renders the user's templates
// and updates presence through Discord's desktop RPC pipe. Works (idles) without Discord.
using System.Diagnostics;
using System.Text.Json.Nodes;
using KineForge.Common;
using KineForge.Common.Discord;
using KineForge.Common.Ipc;
using KineForge.Presence.Rpc;

namespace KineForge.PresenceHost;

public static class ActivityBuilder
{
    private static readonly (string proc, string name)[] KnownApps =
    {
        ("VRChat", "VRChat"), ("ChilloutVR", "ChilloutVR"), ("Resonite", "Resonite"), ("NeosVR", "NeosVR"),
        ("BeatSaber", "Beat Saber"), ("Blade & Sorcery", "Blade & Sorcery"),
    };

    public static string DetectVrApp()
    {
        foreach (var (proc, name) in KnownApps)
            if (Process.GetProcessesByName(proc).Length > 0) return name;
        return "";
    }

    /// <summary>
    /// The seven activity states shown on Discord. Order matters: what the user is actively doing
    /// (calibrating, recording) wins over the mode the engine is in.
    /// </summary>
    public static string StateFrom(JsonObject? s)
    {
        if (s == null || s["ok"]?.GetValue<bool>() != true) return "Idle";
        string mode = s["mode"]?.GetValue<string>() ?? "";
        if ((s["calibration"]?["active"]?.GetValue<string>() ?? "").Length > 0) return "Calibrating";
        if (s["recording"]?.GetValue<bool>() == true) return "Recording motion";
        if (mode == "simulation") return "Simulation";
        if (mode == "replay") return "Development";
        if (mode != "live") return "Idle";
        bool hmd = s["openvr"]?["hmdPresent"]?.GetValue<bool>() ?? false;
        if (!hmd) return "Idle";
        return (s["stats"]?["lostJoints"]?.GetValue<int>() ?? 0) > 0 ? "Troubleshooting" : "Tracking active";
    }

    /// <summary>Trackers that really exist for other programs: SteamVR driver devices, or enabled OSC slots.</summary>
    private static int TrackerCount(JsonObject s) =>
        (int)(s["outputs"]?["steamvr"]?["driverTrackers"]?.GetValue<uint>() ?? 0) is > 0 and var n ? n
            : s["outputs"]?["vrchatOsc"]?["enabled"]?.GetValue<bool>() == true ? s["outputs"]?["vrchatOsc"]?["slots"]?.GetValue<int>() ?? 0 : 0;

    public static PresenceContext ContextFrom(JsonObject? status, string app)
    {
        if (status == null || status["ok"]?.GetValue<bool>() != true)
            return new PresenceContext("Engine offline", "Idle", "", app, 0, 0, false, false);
        string mode = status["mode"]?.GetValue<string>() switch
        {
            "live" => "Full-body tracking",
            "simulation" => "Simulation",
            "replay" => "Replaying a session",
            _ => "Idle",
        };
        bool tracking = status["mode"]?.GetValue<string>() is "live" && (status["openvr"]?["hmdPresent"]?.GetValue<bool>() ?? false);
        int trackers = TrackerCount(status);
        return new PresenceContext(mode, status["pose"]?.GetValue<string>() ?? "", status["profile"]?.GetValue<string>() ?? "",
            app, trackers, status["stats"]?["loopHz"]?.GetValue<double>() ?? 0, status["simulated"]?.GetValue<bool>() ?? false, tracking, StateFrom(status));
    }

    public static JsonObject Build(PresenceSettings s, PresenceContext c, DateTimeOffset sessionStart)
    {
        var a = new JsonObject
        {
            ["details"] = PresenceTemplate.Render(s.DetailsTemplate, c, s.PrivacyMode),
            ["state"] = PresenceTemplate.Render(s.ShowSessionInfo ? s.StateTemplate : "{mode}", c, s.PrivacyMode),
        };
        if (s.ShowVrApp && !s.PrivacyMode && c.App.Length > 0)
            a["details"] = PresenceTemplate.Render(s.DetailsTemplate + " · in " + c.App, c, false);
        if (s.ShowElapsed) a["timestamps"] = new JsonObject { ["start"] = sessionStart.ToUnixTimeSeconds() };
        var assets = new JsonObject();
        if (PresenceSettings.IsValidAssetKey(s.LargeImageKey) && s.LargeImageKey.Length > 0)
        {
            assets["large_image"] = s.LargeImageKey;
            assets["large_text"] = PresenceTemplate.Render(s.LargeImageText, c, s.PrivacyMode);
        }
        if (PresenceSettings.IsValidAssetKey(s.SmallImageKey) && s.SmallImageKey.Length > 0)
        {
            assets["small_image"] = s.SmallImageKey;
            assets["small_text"] = PresenceTemplate.Render(s.SmallImageText, c, s.PrivacyMode);
        }
        if (assets.Count > 0) a["assets"] = assets;
        return a;
    }
}

public static class Program
{
    private static volatile bool _quit;

    public static async Task<int> Main(string[] args)
    {
        CrashLog.Install("presence");
        if (args.Contains("--once-preview"))
        {
            var s = PresenceSettings.Load(AppPaths.DiscordSettingsFile);
            Console.WriteLine(ActivityBuilder.Build(s, new PresenceContext("Full-body tracking", "Standing", "Default", "VRChat", 3, 90, false, true), DateTimeOffset.UtcNow).ToJsonString());
            return 0;
        }
        if (args.Contains("--verify")) return await VerifyAsync();
        using var single = new Mutex(true, @"Local\KineForge.Presence.Instance", out bool first);
        if (!first) return 2;
        Console.CancelKeyPress += (_, e) => { e.Cancel = true; _quit = true; };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => _quit = true;
        int parentPid = args.SkipWhile(a => a != "--parent").Skip(1).Select(a => int.TryParse(a, out var p) ? p : 0).FirstOrDefault();

        using var engine = new EngineClient();
        DiscordIpcClient? discord = null;
        string? lastPayload = null;
        DateTime lastUpdate = DateTime.MinValue, nextConnect = DateTime.MinValue;
        var sessionStart = DateTimeOffset.UtcNow;
        string lastMode = "", connectedId = "";

        while (!_quit)
        {
            if (parentPid > 0 && !ParentAlive(parentPid)) break;
            var settings = PresenceSettings.Load(AppPaths.DiscordSettingsFile);
            string state, error = "";
            if (!settings.Enabled) { state = "disabled"; Clear(ref discord); }
            else
            {
                if (discord != null && connectedId != settings.EffectiveApplicationId) Clear(ref discord);
                if (discord == null || !discord.Connected)
                {
                    discord?.Dispose();
                    discord = null;
                    if (DateTime.UtcNow >= nextConnect)
                    {
                        var c = new DiscordIpcClient(connectedId = settings.EffectiveApplicationId);
                        if (await c.ConnectAsync()) { discord = c; lastPayload = null; }
                        else { error = c.LastError ?? ""; c.Dispose(); nextConnect = DateTime.UtcNow.AddSeconds(15); }
                    }
                }
                if (discord != null)
                {
                    var status = await engine.CallAsync(new JsonObject { ["cmd"] = "status" });
                    var ctx = ActivityBuilder.ContextFrom(status, settings.ShowVrApp ? ActivityBuilder.DetectVrApp() : "");
                    if (ctx.State != lastMode) { sessionStart = DateTimeOffset.UtcNow; lastMode = ctx.State; }
                    bool show = ctx.State != "Idle" || settings.ShowWhenIdle;
                    var activity = show ? ActivityBuilder.Build(settings, ctx, sessionStart) : null;
                    string payload = activity?.ToJsonString() ?? "null";
                    // Discord allows ~5 updates / 20 s; we update on change, at most every 15 s.
                    if (payload != lastPayload && DateTime.UtcNow - lastUpdate > TimeSpan.FromSeconds(15))
                    {
                        var reply = await discord.SetActivityAsync(activity);
                        if (reply != null) { lastPayload = payload; lastUpdate = DateTime.UtcNow; }
                        error = discord.LastError ?? "";
                    }
                }
                state = discord?.Connected == true ? "connected" : "waiting-for-discord";
            }
            WriteStatus(state, discord?.User, error, lastPayload, lastMode);
            for (int i = 0; i < 20 && !_quit; i++) await Task.Delay(250);
        }
        if (discord?.Connected == true)
        {
            try { await discord.SetActivityAsync(null); } catch { }   // clear activity on shutdown
            discord.Close();
        }
        WriteStatus("stopped", null, "", null);
        return 0;
    }

    /// <summary>--verify: connect to the running Discord with the built-in ID, set a neutral activity, clear it.</summary>
    private static async Task<int> VerifyAsync()
    {
        using var c = new DiscordIpcClient(PresenceSettings.OfficialApplicationId);
        bool ok = await c.ConnectAsync();
        Console.WriteLine($"connect: {(ok ? "READY on discord-ipc-" + c.PipeIndex : c.LastError)}");
        if (!ok) return 1;
        var ctx = new PresenceContext("Idle", "", "", "", 0, 0, false, false, "Development");
        var set = await c.SetActivityAsync(ActivityBuilder.Build(new PresenceSettings { ShowSessionInfo = false }, ctx, DateTimeOffset.UtcNow));
        Console.WriteLine($"set: evt={set?["evt"]?.ToString() ?? "null"} application={set?["data"]?["application_id"]} name={set?["data"]?["name"]} error={c.LastError}");
        bool good = set != null && set["evt"]?.GetValue<string>() != "ERROR";
        await Task.Delay(1500);
        var cleared = await c.SetActivityAsync(null);
        Console.WriteLine($"clear: {(cleared != null && cleared["evt"]?.GetValue<string>() != "ERROR" ? "ok" : c.LastError)}");
        c.Close();
        return good ? 0 : 1;
    }

    private static void Clear(ref DiscordIpcClient? d)
    {
        if (d?.Connected == true) { try { d.SetActivityAsync(null).Wait(2000); } catch { } d.Close(); }
        d?.Dispose();
        d = null;
    }

    private static bool ParentAlive(int pid)
    {
        try { return !Process.GetProcessById(pid).HasExited; } catch { return false; }
    }

    private static void WriteStatus(string state, string? user, string error, string? payload, string trackingState = "")
    {
        try
        {
            var j = new JsonObject
            {
                ["state"] = state, ["user"] = user, ["error"] = error, ["trackingState"] = trackingState,
                ["activity"] = payload is null or "null" ? null : JsonNode.Parse(payload),
                ["updated"] = DateTime.UtcNow.ToString("o"),
            };
            var tmp = AppPaths.DiscordStatusFile + ".tmp";
            File.WriteAllText(tmp, j.ToJsonString());
            File.Move(tmp, AppPaths.DiscordStatusFile, true);
        }
        catch { }
    }
}
