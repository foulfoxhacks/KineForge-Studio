// SPDX-License-Identifier: Apache-2.0
using System.IO.Pipes;
using System.Text.Json.Nodes;
using KineForge.Common;
using KineForge.Common.Discord;
using KineForge.Common.Ipc;
using KineForge.Common.Model;
using KineForge.Common.Plugins;
using KineForge.Common.Storage;
using KineForge.Presence.Rpc;
using KineForge.PresenceHost;
using Xunit;

namespace KineForge.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kf_test_" + Guid.NewGuid().ToString("N"));
    public TempDir() { Directory.CreateDirectory(Path); }
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch { }
    }
}

public class DatabaseTests
{
    [Fact]
    public void CreatesSchemaAndStoresProfiles()
    {
        using var t = new TempDir();
        using var db = new Database(Path.Combine(t.Path, "a.db"));
        Assert.Equal(Database.SchemaVersion, db.Version);
        db.UpsertProfile("Default", "{\"name\":\"Default\"}", builtin: true);
        db.UpsertProfile("Mine", "{\"name\":\"Mine\"}");
        db.UpsertProfile("Mine", "{\"name\":\"Mine\",\"x\":1}");
        Assert.Equal(2, db.Profiles().Count);
        Assert.Contains("\"x\":1", db.Profile("Mine")!.Json);
        Assert.False(db.DeleteProfile("Default"));   // builtin profiles are protected
        Assert.True(db.RenameProfile("Mine", "Mine2"));
        Assert.True(db.DeleteProfile("Mine2"));
    }

    [Fact]
    public void CalibrationHistoryPreferencesDevicesDiagnostics()
    {
        using var t = new TempDir();
        using var db = new Database(Path.Combine(t.Path, "a.db"));
        db.AddCalibration("standing", true, "Height measured: 1.75 m", "Default");
        db.AddCalibration("floor", false, "No controller", "Default");
        var h = db.CalibrationHistory();
        Assert.Equal(2, h.Count);
        Assert.Equal("floor", h[0].Type);
        db.SetPref("k", "v1"); db.SetPref("k", "v2");
        Assert.Equal("v2", db.Pref("k"));
        db.SetDevice("LHR-1", "Hips", "waist");
        Assert.Equal("Hips", db.Devices().Single().Joint);
        db.AddDiagnostic("report", new JsonObject { ["a"] = 1 });
        Assert.Single(db.Diagnostics());
    }

    [Fact]
    public void ReopenKeepsDataAndRejectsNewerSchema()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "a.db");
        using (var db = new Database(path)) db.SetPref("persist", "yes");
        using (var db = new Database(path)) Assert.Equal("yes", db.Pref("persist"));
        using (var c = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={path};Pooling=False"))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "PRAGMA user_version=99";
            cmd.ExecuteNonQuery();
        }
        Assert.Throws<InvalidOperationException>(() => new Database(path));
    }
}

public class ProfileTests
{
    [Fact]
    public void MigratesV0Document()
    {
        var j = (JsonObject)JsonNode.Parse("""{"name":"Old","smoothing":0.8,"height":1.6,"oscPort":9001,"outputs":{"vrchatOsc":{"feet":false}}}""")!;
        Assert.Equal(0, ProfileDocument.Migrate(j));
        Assert.Equal(ProfileDocument.SchemaVersion, j["schemaVersion"]!.GetValue<int>());
        Assert.Equal(0.8, j["estimation"]!["smoothing"]!.GetValue<double>());
        Assert.Equal("user", j["body"]!["heightSource"]!.GetValue<string>());
        Assert.Equal(9001, j["outputs"]!["vrchatOsc"]!["port"]!.GetValue<int>());
        Assert.False(j["outputs"]!["vrchatOsc"]!["slots"]![1]!["enabled"]!.GetValue<bool>());
        Assert.Null(j["smoothing"]);
    }

    [Fact]
    public void ValidationRejectsBadValues()
    {
        Assert.Throws<InvalidDataException>(() => ProfileDocument.Load("""{"schemaVersion":2,"name":"","body":{"height":5}}"""));
        Assert.Throws<InvalidDataException>(() => ProfileDocument.Load("not json"));
        var ok = ProfileDocument.Load("""{"schemaVersion":2,"name":"Fine","body":{"height":1.8}}""");
        Assert.Equal("Fine", ProfileDocument.Name(ok));
    }

    [Fact]
    public void AllBundledProfilesLoad()
    {
        var dir = AppPaths.FindResourceDir("profiles");
        Assert.NotNull(dir);
        var files = Directory.GetFiles(dir!, "*.json");
        Assert.True(files.Length >= 8);
        foreach (var f in files) ProfileDocument.Load(File.ReadAllText(f));
    }
}

[Collection("data directory")]   // these classes redirect the process-wide data directory
public class SettingsTests
{
    [Fact]
    public void PersistsAndMigrates()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "settings.json");
        File.WriteAllText(path, """{"schemaVersion":1,"autoStart":false,"cameraIndex":2,"firstRunCompleted":true}""");
        var s = AppSettings.Load(path);
        Assert.False(s.AutoStartEngine);
        Assert.Equal(2, s.Camera.Index);
        Assert.True(s.FirstRunCompleted);
        s.ActiveProfile = "VRChat";
        s.Save(path);
        var s2 = AppSettings.Load(path);
        Assert.Equal("VRChat", s2.ActiveProfile);
        Assert.Equal(AppSettings.CurrentSchema, s2.SchemaVersion);
    }

    [Fact]
    public void CorruptFileFallsBackToDefaultsAndKeepsCopy()
    {
        using var t = new TempDir();
        var path = Path.Combine(t.Path, "settings.json");
        File.WriteAllText(path, "{ broken");
        var s = AppSettings.Load(path);
        Assert.False(s.FirstRunCompleted);
        Assert.True(File.Exists(path + ".corrupt"));
    }

    [Fact]
    public void BackupAndRestoreRoundTrip()
    {
        using var t = new TempDir();
        AppPaths.OverrideDataDir(t.Path);
        try
        {
            using (var db = new Database(AppPaths.Database))
            {
                db.UpsertProfile("Backed", "{\"name\":\"Backed\"}");
                new AppSettings { ActiveProfile = "Backed" }.Save(AppPaths.SettingsFile);
                var zip = AppSettings.Backup(db, Path.Combine(t.Path, "b.zip"));
                db.DeleteProfile("Backed");
                AppSettings.Restore(zip, t.Path);
            }
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            Assert.True(AppSettings.ApplyPendingRestore(t.Path));
            using var db2 = new Database(AppPaths.Database);
            Assert.NotNull(db2.Profile("Backed"));
            Assert.Equal("Backed", AppSettings.Load(AppPaths.SettingsFile).ActiveProfile);
        }
        finally { AppPaths.OverrideDataDir(null); }
    }

    [Fact]
    public void RestoreRejectsForeignZip()
    {
        using var t = new TempDir();
        var zip = Path.Combine(t.Path, "x.zip");
        Directory.CreateDirectory(Path.Combine(t.Path, "src"));
        File.WriteAllText(Path.Combine(t.Path, "src", "evil.txt"), "x");
        System.IO.Compression.ZipFile.CreateFromDirectory(Path.Combine(t.Path, "src"), zip);
        Assert.Throws<InvalidDataException>(() => AppSettings.Restore(zip, t.Path));
    }
}

public class DiscordTests
{
    private static readonly PresenceContext Ctx = new("Full-body tracking", "Sitting", "VRChat", "VRChat", 3, 89.6, false, true);

    [Fact]
    public void TemplatesRenderAndRespectPrivacy()
    {
        Assert.Equal("Full-body tracking · Sitting", PresenceTemplate.Render("{mode} · {pose}", Ctx, false));
        Assert.Equal("3 trackers at 90 Hz", PresenceTemplate.Render("{trackers} trackers at {rate} Hz", Ctx, false));
        var priv = PresenceTemplate.Render("{mode} · {pose} · {profile} · {app}", Ctx, true);
        Assert.DoesNotContain("Sitting", priv);
        Assert.DoesNotContain("VRChat", priv);
        Assert.Equal("Simulation (demo) · Sitting", PresenceTemplate.Render("{mode} · {pose}", Ctx with { Simulated = true }, false));
        Assert.True(PresenceTemplate.Render(new string('x', 300), Ctx, false).Length <= 128);
    }

    [Fact]
    public void ValidatesIdsAndAssetKeys()
    {
        Assert.False(PresenceSettings.IsValidApplicationId(""));
        Assert.False(PresenceSettings.IsValidApplicationId("abc"));
        Assert.True(PresenceSettings.IsValidApplicationId("123456789012345678"));
        Assert.True(PresenceSettings.IsValidAssetKey("kf_logo"));
        Assert.False(PresenceSettings.IsValidAssetKey("Bad Key!"));
    }

    [Fact]
    public void ActivityIncludesAssetsAndTimestamps()
    {
        var s = new PresenceSettings { LargeImageKey = "logo", SmallImageKey = "tracker", ShowVrApp = true };
        var a = ActivityBuilder.Build(s, Ctx, DateTimeOffset.FromUnixTimeSeconds(1000));
        Assert.Equal("logo", a["assets"]!["large_image"]!.GetValue<string>());
        Assert.Equal(1000, a["timestamps"]!["start"]!.GetValue<long>());
        Assert.Contains("in VRChat", a["details"]!.GetValue<string>());
        var p = ActivityBuilder.Build(s_with_privacy(), Ctx, DateTimeOffset.UtcNow);
        Assert.DoesNotContain("VRChat", p["details"]!.GetValue<string>());
    }
    private static PresenceSettings s_with_privacy() => new() { PrivacyMode = true, ShowVrApp = true };

    [Fact]
    public void FrameEncodingMatchesProtocol()
    {
        var f = DiscordIpcClient.EncodeFrame(DiscordIpcClient.Op.Frame, new JsonObject { ["a"] = 1 });
        Assert.Equal(1, BitConverter.ToInt32(f, 0));
        Assert.Equal(f.Length - 8, BitConverter.ToInt32(f, 4));
        Assert.Equal("{\"a\":1}", System.Text.Encoding.UTF8.GetString(f, 8, f.Length - 8));
    }

    [Fact]
    public async Task HandshakeAndReadyAgainstMockDiscord()
    {
        // A local mock of Discord's IPC server on the first free discord-ipc-N pipe name is not
        // possible without clashing with a real Discord, so the mock serves a private stream.
        var (client, server) = await ConnectedPair();
        var handshake = DiscordIpcClient.EncodeFrame(DiscordIpcClient.Op.Handshake, new JsonObject { ["v"] = 1, ["client_id"] = "123456789012345678" });
        await client.WriteAsync(handshake);
        var (op, payload) = await DiscordIpcClient.ReadFrameAsync(server, CancellationToken.None);
        Assert.Equal(DiscordIpcClient.Op.Handshake, op);
        Assert.Equal("123456789012345678", payload!["client_id"]!.GetValue<string>());
        await server.WriteAsync(DiscordIpcClient.EncodeFrame(DiscordIpcClient.Op.Frame, new JsonObject { ["evt"] = "READY", ["data"] = new JsonObject { ["user"] = new JsonObject { ["username"] = "tester" } } }));
        var (op2, ready) = await DiscordIpcClient.ReadFrameAsync(client, CancellationToken.None);
        Assert.Equal("READY", ready!["evt"]!.GetValue<string>());
        client.Dispose(); server.Dispose();
    }

    private static async Task<(Stream client, Stream server)> ConnectedPair()
    {
        var name = "kineforge-test-" + Guid.NewGuid().ToString("N");
        var server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536);
        var client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous);
        var wait = server.WaitForConnectionAsync();
        await client.ConnectAsync(2000);
        await wait;
        return (client, server);
    }
}

public class PoseReaderTests
{
    [Fact]
    public void ParsesEngineLayout()
    {
        var b = new byte[1024];
        BitConverter.GetBytes(PoseReader.Magic).CopyTo(b, 0);
        BitConverter.GetBytes(1u).CopyTo(b, 4);
        BitConverter.GetBytes(17u).CopyTo(b, 12);
        BitConverter.GetBytes(42ul).CopyTo(b, 16);
        BitConverter.GetBytes(2u).CopyTo(b, 32);   // simulation
        BitConverter.GetBytes(7u).CopyTo(b, 36);   // sitting
        BitConverter.GetBytes(90f).CopyTo(b, 44);
        BitConverter.GetBytes(1u).CopyTo(b, 56);   // simulated flag
        int o = 128 + 36 * 4;                      // hips
        float[] vals = { 0.1f, 0.9f, -0.2f, 1, 0, 0, 0, 0.75f };
        for (int i = 0; i < 8; i++) BitConverter.GetBytes(vals[i]).CopyTo(b, o + 4 * i);
        b[o + 32] = 4; b[o + 33] = 1;
        var s = new PoseSnapshot();
        Assert.True(PoseReader.Parse(b, s));
        Assert.Equal(42ul, s.FrameIndex);
        Assert.Equal(EngineState.Simulation, s.State);
        Assert.Equal("Sitting", Skeleton.Pose(s.Pose));
        Assert.True(s.Flags.HasFlag(PoseFlags.Simulated));
        var h = s.Joints[Skeleton.Hips];
        Assert.True(h.Valid);
        Assert.Equal(0.9f, h.Position.Y);
        Assert.Equal(1f, h.Rotation.W);
        Assert.Equal("Tracker", Skeleton.Source(h.Source));
        b[0] = 0;
        Assert.False(PoseReader.Parse(b, s));
    }

    [Fact]
    public void JointTablesConsistent()
    {
        Assert.Equal(Skeleton.JointCount, Skeleton.JointNames.Length);
        Assert.Equal(Skeleton.JointCount, Skeleton.Parent.Length);
        Assert.Equal(-1, Skeleton.Parent[Skeleton.Hips]);
    }
}

public class PluginTests
{
    private static string WriteManifest(string dir, string json)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "plugin.json"), json);
        return dir;
    }

    [Fact]
    public void ManifestValidation()
    {
        using var t = new TempDir();
        var good = WriteManifest(Path.Combine(t.Path, "good"), """{"schemaVersion":1,"id":"org.test.good","name":"Good","version":"1","kind":"input","entry":"good.exe","permissions":["pose.read"]}""");
        Assert.Equal("org.test.good", PluginManifest.Load(good).Id);
        var bad = WriteManifest(Path.Combine(t.Path, "bad"), """{"schemaVersion":1,"id":"X","name":"","kind":"rootkit","entry":"..\\..\\cmd.exe","permissions":["filesystem.all"]}""");
        var ex = Assert.Throws<InvalidDataException>(() => PluginManifest.Load(bad));
        Assert.Contains("entry", ex.Message);
        Assert.Contains("unknown permission", ex.Message);
        var found = PluginCatalog.Discover(t.Path);
        Assert.Equal(2, found.Count);
        Assert.Single(found, f => f.error != null);
    }

    [Fact]
    public async Task BrokerDeniesUngrantedPermissions()
    {
        var m = new PluginManifest { Id = "org.test.p", Name = "P", Kind = "input", Entry = "p.exe", Permissions = { "pose.read", "observations.submit" } };
        using var engine = new EngineClient();
        using var inst = new PluginInstance(m, new[] { "pose.read" }, engine);
        Assert.True(inst.MissingGrants(out var missing));
        Assert.Equal("observations.submit", missing.Single());
        Assert.Throws<InvalidOperationException>(() => inst.Start());
        var r = await inst.HandleAsync(new JsonObject { ["cmd"] = "submitObservation", ["joint"] = "Hips" });
        Assert.False(r["ok"]!.GetValue<bool>());
        Assert.Contains("permission denied", r["error"]!.GetValue<string>());
        var log = await inst.HandleAsync(new JsonObject { ["cmd"] = "log", ["message"] = "x" });
        Assert.False(log["ok"]!.GetValue<bool>());
        var hello = await inst.HandleAsync(new JsonObject { ["cmd"] = "hello" });
        Assert.True(hello["ok"]!.GetValue<bool>());
        Assert.Equal(2, inst.Denied);
    }
}

[Collection("data directory")]
public class KineForgeMigrationTests
{
    private static string Legacy(TempDir t)
    {
        var src = Path.Combine(t.Path, "FullBodyStudio");
        Directory.CreateDirectory(Path.Combine(src, "recordings"));
        using (var db = new Database(Path.Combine(src, LegacyMigration.LegacyDatabaseName)))
        {
            db.UpsertProfile("Mine", "{\"schemaVersion\":2,\"name\":\"Mine\",\"body\":{\"height\":1.83,\"heightSource\":\"user\"},\"estimation\":{\"smoothing\":0.7}}");
            db.AddCalibration("standing", true, "ok", "Mine");
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        File.WriteAllText(Path.Combine(src, "settings.json"), "{\"activeProfile\":\"Mine\"}");
        File.WriteAllText(Path.Combine(src, "discord.json"), "{ broken");
        File.WriteAllText(Path.Combine(src, "recordings", "a.fbsrec"), "x");
        return src;
    }
    private static Dictionary<string, string> Hashes(string dir) => Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
        .ToDictionary(f => f, f => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f))));

    [Fact]
    public void ImportsEverythingAndLeavesTheOldFolderUntouched()
    {
        using var t = new TempDir();
        var src = Legacy(t); var dst = Path.Combine(t.Path, "KineForge");
        var before = Hashes(src);
        var r = LegacyMigration.Run(src, dst);
        Assert.True(r.Ok, string.Join("; ", r.Messages));
        Assert.Equal((1, 1, 1), (r.Profiles, r.CalibrationRows, r.Recordings));
        Assert.Contains(r.Messages, m => m.Contains("discord.json"));   // reported, not hidden
        using (var db = new Database(Path.Combine(dst, AppPaths.DatabaseName)))
        {
            var j = ProfileDocument.Load(db.Profile("Mine")!.Json);
            Assert.Equal(1.83, j["body"]!["height"]!.GetValue<double>(), 3);
            Assert.Equal(0.7, j["estimation"]!["smoothing"]!.GetValue<double>(), 3);
            Assert.True(j["contact"]!["lockFeet"]!.GetValue<bool>());
        }
        Assert.Equal(before, Hashes(src));
        using var zip = System.IO.Compression.ZipFile.OpenRead(r.BackupZip!);
        Assert.Contains(zip.Entries, e => e.FullName == LegacyMigration.LegacyDatabaseName);
        Assert.True(File.Exists(LegacyMigration.ReportPath(dst)));
        Assert.Null(LegacyMigration.FindSource(dst, true));             // never runs twice
        Assert.False(Directory.Exists(Path.Combine(dst, "migration-staging")));
    }

    [Fact]
    public void DamagedDatabaseIsReportedAndNothingIsInstalled()
    {
        using var t = new TempDir();
        var src = Path.Combine(t.Path, "old"); Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, LegacyMigration.LegacyDatabaseName), "this is not a database, it is just some text that is long enough");
        var dst = Path.Combine(t.Path, "new");
        var r = LegacyMigration.Run(src, dst);
        Assert.False(r.Ok);
        Assert.Contains("could not be imported", r.Summary);
        Assert.False(File.Exists(Path.Combine(dst, AppPaths.DatabaseName)));
        Assert.True(File.Exists(Path.Combine(src, LegacyMigration.LegacyDatabaseName)));
    }

    [Fact]
    public void MigratesInPlaceForTheOldEnvironmentVariable()
    {
        using var t = new TempDir();
        var src = Legacy(t);
        Assert.Equal(src, LegacyMigration.FindSource(src, false));
        Assert.True(LegacyMigration.RunIfNeeded(src, false).Ok);
        Assert.True(File.Exists(Path.Combine(src, LegacyMigration.LegacyDatabaseName)));
        Assert.True(File.Exists(Path.Combine(src, AppPaths.DatabaseName)));
    }

    [Fact]
    public void DataDirPrefersTheNewVariable()
    {
        var (a, b) = (Environment.GetEnvironmentVariable("KINEFORGE_DATA_DIR"), Environment.GetEnvironmentVariable("FBS_DATA_DIR"));
        try
        {
            Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", null); Environment.SetEnvironmentVariable("FBS_DATA_DIR", @"C:\old");
            Assert.Equal(@"C:\old", AppPaths.DataDir);
            Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", @"C:\new");
            Assert.Equal(@"C:\new", AppPaths.DataDir);
        }
        finally { Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", a); Environment.SetEnvironmentVariable("FBS_DATA_DIR", b); }
    }
}

public class AvatarProfileTests
{
    public static JsonObject Sample(double h = 1.6) => new()
    {
        ["format"] = AvatarProfile.Format, ["schemaVersion"] = 1, ["name"] = "Fox", ["preset"] = "long-leg",
        ["measurements"] = new JsonObject
        {
            ["height"] = h, ["eyeHeight"] = 0.93 * h, ["upperArm"] = 0.186 * h, ["forearm"] = 0.146 * h, ["shoulderWidth"] = 0.259 * h, ["hipWidth"] = 0.1 * h,
            ["torso"] = 0.29 * h, ["thigh"] = 0.28 * h, ["shin"] = 0.28 * h, ["ankleHeight"] = 0.04 * h, ["footLength"] = 0.15 * h,
        },
        ["rig"] = new JsonObject { ["humanoid"] = true, ["legType"] = "plantigrade" },
        ["constraints"] = new JsonObject { ["kneeMaxFlexionDeg"] = 140 },
    };

    [Fact]
    public void RoundTripsAndAppliesWithoutTouchingTheUsersHeight()
    {
        var a = AvatarProfile.Load(Sample().ToJsonString());
        Assert.Equal(Sample().ToJsonString(), a.ToJsonString());
        var p = ProfileDocument.Load("{\"name\":\"X\",\"schemaVersion\":2,\"body\":{\"height\":1.8}}");
        var changes = AvatarProfile.Apply(a, p);
        Assert.Equal(1.8, p["body"]!["height"]!.GetValue<double>());
        Assert.Equal(1.0, p["body"]!["armScale"]!.GetValue<double>(), 3);
        Assert.Equal(0.56 / 0.491, p["body"]!["legScale"]!.GetValue<double>(), 0.001);
        Assert.Equal(140, p["constraints"]!["kneeMaxFlexionDeg"]!.GetValue<int>());
        Assert.Contains(changes, c => c.Contains("legScale"));
        Assert.Empty(ProfileDocument.Validate(p));
    }

    [Fact]
    public void RejectsForeignNewerImplausibleAndUnknownFields()
    {
        void Bad(Action<JsonObject> edit, string expect)
        {
            var j = Sample(); edit(j);
            Assert.Contains(expect, Assert.Throws<InvalidDataException>(() => AvatarProfile.Load(j.ToJsonString())).Message);
        }
        Bad(j => j["format"] = "x", "not a KineForge");
        Bad(j => j["schemaVersion"] = 9, "newer");
        Bad(j => j["measurements"]!["thigh"] = 40, "thigh");
        Bad(j => ((JsonObject)j["measurements"]!).Remove("shin"), "shin");
        Bad(j => j["userEmail"] = "a", "userEmail");
        Assert.Throws<InvalidDataException>(() => AvatarProfile.Load("[1]"));
    }

    [Fact]
    public void ExtremeProportionsAreLimitedWithAWarning()
    {
        var j = Sample(); j["measurements"]!["upperArm"] = 0.5;
        Assert.Contains(AvatarProfile.Warnings(j), w => w.Contains("armScale"));
    }
}

public class PresenceStateTests
{
    private static JsonObject S(string mode, bool hmd = true, string calib = "", bool rec = false, int lost = 0) => new()
    {
        ["ok"] = true, ["mode"] = mode, ["recording"] = rec, ["calibration"] = new JsonObject { ["active"] = calib },
        ["openvr"] = new JsonObject { ["hmdPresent"] = hmd }, ["stats"] = new JsonObject { ["lostJoints"] = lost, ["loopHz"] = 90.0 },
    };

    [Fact]
    public void ReportsAllSevenStates()
    {
        Assert.Equal("Idle", ActivityBuilder.StateFrom(null));
        Assert.Equal("Idle", ActivityBuilder.StateFrom(S("live", hmd: false)));
        Assert.Equal("Tracking active", ActivityBuilder.StateFrom(S("live")));
        Assert.Equal("Calibrating", ActivityBuilder.StateFrom(S("live", calib: "standing")));
        Assert.Equal("Recording motion", ActivityBuilder.StateFrom(S("live", rec: true)));
        Assert.Equal("Simulation", ActivityBuilder.StateFrom(S("simulation")));
        Assert.Equal("Development", ActivityBuilder.StateFrom(S("replay")));
        Assert.Equal("Troubleshooting", ActivityBuilder.StateFrom(S("live", lost: 2)));
    }

    [Fact]
    public void BuiltInApplicationIsUsedAndDefaultsRevealNothingPrivate()
    {
        var s = new PresenceSettings();
        Assert.Equal("1584801270265548881", s.EffectiveApplicationId);
        s.ApplicationId = "123456789012345678";
        Assert.Equal(PresenceSettings.OfficialApplicationId, s.EffectiveApplicationId);   // an old saved ID alone changes nothing
        s.UseCustomApplication = true;
        Assert.Equal("123456789012345678", s.EffectiveApplicationId);
        var ctx = new PresenceContext("Full-body tracking", "Sitting", "SecretAvatar", "VRChat", 3, 90, false, true, "Tracking active");
        var text = ActivityBuilder.Build(new PresenceSettings(), ctx, DateTimeOffset.UtcNow).ToJsonString();
        foreach (var hidden in new[] { "Sitting", "SecretAvatar", "VRChat" }) Assert.DoesNotContain(hidden, text);
        Assert.Contains("Tracking active", text);
    }
}

public class SkeletonContractTests
{
    [Fact]
    public void MirrorsTheEngineEnums()
    {
        var root = AppPaths.FindResourceDir("engine") ?? FindUp("engine");
        var h = File.ReadAllText(Path.Combine(root, "skeleton", "skeleton.hpp"));
        Assert.Contains("Reconstructed = 10", h);
        Assert.Equal(11, Skeleton.SourceNames.Length);
        Assert.Equal(16, Skeleton.PoseNames.Length);
        foreach (var j in Skeleton.JointNames) Assert.Contains($"\"{j}\"", h);
    }
    private static string FindUp(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, name, "skeleton", "skeleton.hpp"))) return Path.Combine(d.FullName, name);
        throw new DirectoryNotFoundException(name);
    }
}

[Collection("data directory")]
public class CrashLogTests
{
    [Fact]
    public void WritesExceptionToLogsFolderAndKeepsTheNewest()
    {
        using var t = new TempDir();
        AppPaths.OverrideDataDir(t.Path);
        try
        {
            string? path = null;
            try { throw new InvalidOperationException("boom-123"); }
            catch (Exception e) { path = CrashLog.Write(e, "unhandled"); }
            Assert.NotNull(path);
            Assert.StartsWith(Path.Combine(t.Path, "logs"), path);
            var text = File.ReadAllText(path!);
            Assert.Contains("boom-123", text);
            Assert.Contains("InvalidOperationException", text);
            Assert.Contains("Version:", text);

            for (int i = 0; i < 25; i++) { CrashLog.Write(new Exception("x" + i), "unhandled"); Thread.Sleep(2); }
            Assert.True(Directory.GetFiles(Path.Combine(t.Path, "logs"), "*-crash-*.log").Length <= 20);
        }
        finally { AppPaths.OverrideDataDir(null); }
    }
}
