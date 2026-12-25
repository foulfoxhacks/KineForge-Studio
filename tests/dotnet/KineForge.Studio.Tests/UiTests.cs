// SPDX-License-Identifier: Apache-2.0
// Renders the real windows without a display (Avalonia.Headless + Skia). Set KF_UI_SCREENSHOTS to a
// folder to keep the images, and KF_UI_ENGINE=1 to fill them from a running engine.
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Threading;
using Avalonia.VisualTree;
using KineForge.Common;
using KineForge.Common.Storage;
using KineForge.Studio;
using KineForge.Studio.ViewModels;
using KineForge.Studio.Views;
using Xunit;

[assembly: System.Runtime.Versioning.SupportedOSPlatform("windows")]

namespace KineForge.Studio.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UseSkia().WithInterFont()
        .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}

public sealed class UiTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "kf_ui_" + Guid.NewGuid().ToString("N"));
    private static readonly string? Shots = Environment.GetEnvironmentVariable("KF_UI_SCREENSHOTS");
    private static readonly bool WithEngine = Environment.GetEnvironmentVariable("KF_UI_ENGINE") == "1";
    private static readonly HeadlessUnitTestSession Session = HeadlessUnitTestSession.StartNew(typeof(HeadlessApp));

    public UiTests() { Directory.CreateDirectory(_dir); AppPaths.OverrideDataDir(_dir); }
    public void Dispose()
    {
        AppPaths.OverrideDataDir(null);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    private static async Task Settle(MainViewModel vm)
    {
        for (int i = 0; i < (WithEngine ? 12 : 2); i++)
        {
            if (WithEngine) await Task.Delay(60);
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        }
    }
    private static void Shoot(Window w, string name)
    {
        var bmp = w.CaptureRenderedFrame();
        Assert.NotNull(bmp);
        if (Shots != null) { Directory.CreateDirectory(Shots); bmp!.Save(Path.Combine(Shots, name + ".png")); }
    }

    [Fact]
    public Task EveryPageAndSetupStepRenders() => Session.Dispatch(async () =>
    {
        new AppSettings { FirstRunCompleted = true, AutoStartEngine = false }.Save(AppPaths.SettingsFile);
        var vm = new MainViewModel(Array.Empty<string>());
        var before = vm.Profile.ToJsonString();
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        w.Show();
        if (WithEngine) await vm.InitializeAsync();
        Assert.Equal(new[] { "Dashboard", "Live Tracking", "Calibration", "Profiles", "Devices", "Estimation" }, vm.Pages.Take(6).Select(p => p.Title));
        Assert.Equal(17, vm.Pages.Count);
        // Sidebar sections, each starting at its first page.
        Assert.Equal(new[] { "TRACK:Dashboard", "INPUTS:Devices", "OUTPUTS:VRChat OSC", "EXTRAS:Spatial", "APP:Diagnostics" },
            vm.Pages.Where(p => p.GroupHeader != null).Select(p => $"{p.GroupHeader}:{p.Title}"));
        Assert.True(vm.EngineOff);                           // not started: grey dot, not red
        foreach (var page in vm.Pages)
        {
            vm.SelectedPage = page;
            if (page is LiveTrackingViewModel live) { live.ShowEstimate = live.ShowContacts = live.ShowFused = true; live.SelectedJoint = 4; }
            // KF_UI_RECORDINGS: a folder of two recordings to open and compare (optional).
            if (WithEngine && page is MotionStudioViewModel ms && Environment.GetEnvironmentVariable("KF_UI_RECORDINGS") is { Length: > 0 } recordings)
            {
                foreach (var f in Directory.GetFiles(recordings)) File.Copy(f, Path.Combine(AppPaths.Recordings, Path.GetFileName(f)));
                ms.RefreshCommand.Execute(null);
                await ms.OpenCommand.ExecuteAsync(null);
                ms.CompareWith = ms.Recordings.Last();
                await ms.CompareCommand.ExecuteAsync(null);
                await Task.Delay(700);
                Assert.NotNull(ms.Analysis);
                Assert.Contains("score", ms.Comparison);
                ms.Frame = Math.Floor(ms.FrameCount / 2);
            }
            await Settle(vm);
            var texts = w.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text ?? "").ToList();
            Assert.DoesNotContain(texts, t => t.StartsWith("Missing view"));
            Assert.Contains(page.Title, texts);
            Shoot(w, "page-" + page.Title.Replace(" ", "-").ToLowerInvariant());
        }
        // Looking at pages must not change the user's settings.
        Assert.Equal(before, vm.Profile.ToJsonString());

        vm.RestartOnboardingCommand.Execute(null);
        for (int step = 0; step < 8; step++)
        {
            vm.Onboarding!.Step = step;
            await Settle(vm);
            Assert.Contains(w.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == vm.Onboarding.StepTitle);
            Shoot(w, $"setup-{step + 1}");
        }
        Assert.Equal("Not checked", vm.Onboarding!.CameraCheck);   // the guide never opens a camera on its own
        await vm.Onboarding.NextCommand.ExecuteAsync(null);
        Assert.False(vm.ShowOnboarding);
        Assert.True(AppSettings.Load(AppPaths.SettingsFile).FirstRunCompleted);
        w.Close();
        vm.Shutdown();
        return true;
    }, CancellationToken.None);

    /// <summary>Starts the real KineForge.Spatial.exe (KF_UI_SPATIAL=1; it never starts SteamVR) and drives it from the page.</summary>
    [Fact]
    public Task SpatialPageDrivesTheRealHost() => Session.Dispatch(async () =>
    {
        if (Environment.GetEnvironmentVariable("KF_UI_SPATIAL") != "1") return true;
        new AppSettings { FirstRunCompleted = true, AutoStartEngine = false }.Save(AppPaths.SettingsFile);
        var vm = new MainViewModel(Array.Empty<string>());
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 900 };
        w.Show();
        var page = vm.Pages.OfType<SpatialViewModel>().Single();
        vm.SelectedPage = page;
        await page.StartCommand.ExecuteAsync(null);
        try
        {
        for (int i = 0; i < 40 && !page.HostRunning; i++) { await Task.Delay(250); await page.RefreshAsync(); }
        Assert.True(page.HostRunning, page.Message);
        Assert.Contains("SteamVR", page.HostStatus);
        Assert.NotEmpty(page.Sources);                       // at least one display
        await page.TestNotificationCommand.ExecuteAsync(null);
        Assert.Single(page.Notifications);
        Assert.Equal("Test notification", page.Notifications[0].Title);
        page.DoNotDisturb = true;
        await Task.Delay(300);
        await page.RefreshAsync();
        Assert.True(page.DoNotDisturb);
        // Media, VRChat and dictation cards read the host's real modules.
        Assert.NotEmpty(page.MediaNow);
        Assert.NotEmpty(page.SpeechModels);                  // the model catalogue, nothing downloaded
        Assert.False(page.VrchatEnabled);                    // off by default
        page.ChatboxText = "test";
        await page.SendChatboxCommand.ExecuteAsync(null);    // refused: VRChat is off, nothing is sent
        Assert.Contains("turned off", page.Message);
        await Settle(vm);
        Shoot(w, "page-spatial-running");
        }
        finally { await page.StopCommand.ExecuteAsync(null); }
        Assert.False(page.HostRunning);
        Assert.False(vm.Spatial.Running);
        w.Close();
        vm.Shutdown();
        return true;
    }, CancellationToken.None);

    [Fact]
    public Task EditingASettingChangesOnlyThatSetting() => Session.Dispatch(() =>
    {
        new AppSettings { FirstRunCompleted = true, AutoStartEngine = false }.Save(AppPaths.SettingsFile);
        var vm = new MainViewModel(Array.Empty<string>());
        var est = vm.Pages.OfType<EstimationViewModel>().Single();
        var field = est.Groups.SelectMany(g => g.Fields).OfType<NumberField>().Single(f => f.Path == "contact.contactHeight");
        var expected = System.Text.Json.Nodes.JsonNode.Parse(vm.Profile.ToJsonString())!.AsObject();
        Json.Set(expected, "contact.contactHeight", 0.06);
        field.Value = 0.06;
        Assert.Equal(expected.ToJsonString(), vm.Profile.ToJsonString());
        vm.Shutdown();
        return true;
    }, CancellationToken.None);

    /// <summary>The dashboard turns an engine status into a headline, the right buttons and coloured checks.</summary>
    [Fact]
    public Task DashboardShowsEngineState() => Session.Dispatch(async () =>
    {
        new AppSettings { FirstRunCompleted = true, AutoStartEngine = false }.Save(AppPaths.SettingsFile);
        var vm = new MainViewModel(Array.Empty<string>());
        var w = new MainWindow { DataContext = vm, Width = 1320, Height = 840 };
        w.Show();
        var dash = vm.Pages.OfType<DashboardViewModel>().Single();
        Assert.Equal("Ready when you are", dash.HeroTitle);
        Assert.True(dash.CanStartLive && dash.CanDemo && !dash.CanStop);
        Assert.All(dash.Checks, c => Assert.Equal(Readiness.Off, c.State));

        vm.EngineOnline = true;
        dash.OnStatus(System.Text.Json.Nodes.JsonNode.Parse("""
            { "mode": "simulation", "simulated": true, "pose": "standing", "poseConfidence": 0.93, "height": 1.7, "heightSource": 0,
              "stats": { "loopHz": 90, "targetHz": 90, "estimateMsAvg": 0.009, "estimateMsMax": 0.04, "cpuPercent": 1.2, "memoryMb": 48 },
              "openvr": { "runtimeInstalled": true, "connected": true, "hmdPresent": false },
              "outputs": { "vrchatOsc": { "enabled": true, "packetsPerSecond": 540, "target": "127.0.0.1:9000", "errors": 0 },
                           "steamvr": { "enabled": false } },
              "camera": { "fresh": false } }
            """)!.AsObject());
        Assert.Equal("Demo running", dash.HeroTitle);
        Assert.True(dash.CanStop && !dash.CanDemo && dash.CanStartLive);
        Assert.Equal("90 Hz", dash.Rate);
        Assert.Equal(Readiness.Warn, dash.Headset.State);    // SteamVR running, no headset pose
        Assert.Equal(Readiness.Warn, dash.Body.State);       // 1.70 m reference
        Assert.Equal(Readiness.Good, dash.Vrchat.State);
        Assert.Equal(Readiness.Off, dash.SteamVr.State);

        dash.Body.OpenCommand.Execute(null);
        Assert.Equal("Calibration", vm.SelectedPage!.Title);
        vm.SelectedPage = dash;
        await Settle(vm);
        Shoot(w, "page-dashboard-demo");

        vm.EngineOnline = false;
        Assert.Equal("Ready when you are", dash.HeroTitle);
        Assert.Equal(Readiness.Off, dash.Headset.State);
        w.Close();
        vm.Shutdown();
        return true;
    }, CancellationToken.None);
}
