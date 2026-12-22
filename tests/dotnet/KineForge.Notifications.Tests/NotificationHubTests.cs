// SPDX-License-Identifier: Apache-2.0
using KineForge.Notifications;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications.Tests;

public sealed class NotificationHubTests
{
    private readonly ManualTime _time = new();

    private NotificationHub NewHub(int history = 200, int burst = 10, string? file = null) =>
        new(new NotificationHubOptions { Time = _time, HistoryCapacity = history, RateLimitBurst = burst, HistoryFile = file });

    [Fact]
    public void AcceptedNotificationIsShownAndStored()
    {
        var hub = NewHub();
        var shown = new List<Notification>();
        hub.Show += shown.Add;
        var r = hub.Enqueue("app", "App", new NotificationRequest("Hello", "World"));
        Assert.Equal(EnqueueOutcome.Accepted, r.Outcome);
        Assert.Single(shown);
        Assert.Equal("World", shown[0].Request.Body);
        Assert.Equal(1, hub.UnreadCount);
        hub.MarkRead(r.NotificationId!);
        Assert.Equal(0, hub.UnreadCount);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("bad\u0007title")]
    [InlineData("rtl\u202Eoverride")]
    public void InvalidTitlesAreRejected(string title)
    {
        var r = NewHub().Enqueue("app", "App", new NotificationRequest(title));
        Assert.Equal(EnqueueOutcome.Rejected, r.Outcome);
    }

    [Fact]
    public void OverlongFieldsAndBadNumbersAreRejected()
    {
        var hub = NewHub();
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest(new string('x', 121))).Outcome);
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest("t", new string('x', 1001))).Outcome);
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest("t", TimeoutSeconds: double.NaN)).Outcome);
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest("t", Urgency: (Urgency)42)).Outcome);
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("", "App", new NotificationRequest("t")).Outcome);
        Assert.Empty(hub.History);
    }

    [Fact]
    public void TimeoutIsClamped()
    {
        var hub = NewHub();
        hub.Enqueue("app", "App", new NotificationRequest("t", TimeoutSeconds: 10_000));
        Assert.Equal(60, hub.History[0].Request.TimeoutSeconds);
    }

    [Fact]
    public void ValidPngIconIsAccepted()
    {
        var r = NewHub().Enqueue("app", "App", new NotificationRequest("t", IconPng: Png.Make(64, 64)));
        Assert.Equal(EnqueueOutcome.Accepted, r.Outcome);
    }

    [Fact]
    public void ImagesThatAreNotValidPngsAreRejected()
    {
        var hub = NewHub();
        var good = Png.Make(16, 16);

        var badCrc = (byte[])good.Clone();
        badCrc[20] ^= 0xFF;                                   // inside IHDR data
        var trailing = good.Concat(new byte[] { 1, 2, 3 }).ToArray();
        var truncated = good[..^5];
        var jpegish = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0, 0x10, (byte)'J', (byte)'F', (byte)'I', (byte)'F' }.Concat(new byte[100]).ToArray();
        var pathAsBytes = System.Text.Encoding.UTF8.GetBytes("C:\\Users\\someone\\icon.png");

        foreach (var img in new[] { badCrc, trailing, truncated, jpegish, pathAsBytes, Array.Empty<byte>() })
            Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest("t", IconPng: img)).Outcome);

        // Larger than Limits.MaxImageSide.
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest("t", IconPng: Png.Make(Limits.MaxImageSide + 1, 1))).Outcome);
        // Larger than Limits.MaxImageBytes.
        Assert.Equal(EnqueueOutcome.Rejected, hub.Enqueue("app", "App", new NotificationRequest("t", IconPng: new byte[Limits.MaxImageBytes + 1])).Outcome);
        Assert.Empty(hub.History);
    }

    [Fact]
    public void DuplicatesWithinWindowAreCollapsed()
    {
        var hub = NewHub();
        var a = hub.Enqueue("app", "App", new NotificationRequest("t", DedupeKey: "k"));
        var b = hub.Enqueue("app", "App", new NotificationRequest("t", DedupeKey: "k"));
        Assert.Equal(EnqueueOutcome.Duplicate, b.Outcome);
        Assert.Equal(a.NotificationId, b.NotificationId);
        // Another source may use the same key.
        Assert.Equal(EnqueueOutcome.Accepted, hub.Enqueue("other", "Other", new NotificationRequest("t", DedupeKey: "k")).Outcome);
        _time.Advance(TimeSpan.FromSeconds(31));
        Assert.Equal(EnqueueOutcome.Accepted, hub.Enqueue("app", "App", new NotificationRequest("t", DedupeKey: "k")).Outcome);
        Assert.Equal(3, hub.History.Count);
    }

    [Fact]
    public void PerSourceRateLimitAppliesAndRefills()
    {
        var hub = NewHub(burst: 3);
        for (int i = 0; i < 3; i++) Assert.Equal(EnqueueOutcome.Accepted, hub.Enqueue("app", "App", new NotificationRequest($"n{i}")).Outcome);
        Assert.Equal(EnqueueOutcome.RateLimited, hub.Enqueue("app", "App", new NotificationRequest("n3")).Outcome);
        Assert.Equal(EnqueueOutcome.Accepted, hub.Enqueue("other", "Other", new NotificationRequest("x")).Outcome);
        _time.Advance(TimeSpan.FromSeconds(2));   // 30/min = one every 2 s
        Assert.Equal(EnqueueOutcome.Accepted, hub.Enqueue("app", "App", new NotificationRequest("n4")).Outcome);
    }

    [Fact]
    public void DoNotDisturbHoldsAllButCritical()
    {
        var hub = NewHub();
        var shown = new List<Notification>();
        hub.Show += shown.Add;
        hub.DoNotDisturb = true;
        var normal = hub.Enqueue("app", "App", new NotificationRequest("quiet"));
        var high = hub.Enqueue("app", "App", new NotificationRequest("still quiet", Urgency: Urgency.High));
        var crit = hub.Enqueue("app", "App", new NotificationRequest("loud", Urgency: Urgency.Critical));
        Assert.Equal(EnqueueOutcome.Suppressed, normal.Outcome);
        Assert.Equal(EnqueueOutcome.Suppressed, high.Outcome);
        Assert.Equal(EnqueueOutcome.Accepted, crit.Outcome);
        Assert.Equal(new[] { "loud" }, shown.Select(n => n.Request.Title));
        Assert.Equal(3, hub.History.Count);   // suppressed ones are kept, unread
        Assert.Equal(3, hub.UnreadCount);
    }

    [Fact]
    public void DashboardOpenDefersNonCriticalAndFlushesByUrgency()
    {
        var hub = NewHub();
        var shown = new List<string>();
        hub.Show += n => shown.Add(n.Request.Title);
        hub.DashboardOpen = true;
        hub.Enqueue("app", "App", new NotificationRequest("low", Urgency: Urgency.Low));
        hub.Enqueue("app", "App", new NotificationRequest("normal"));
        hub.Enqueue("app", "App", new NotificationRequest("high", Urgency: Urgency.High));
        hub.Enqueue("app", "App", new NotificationRequest("crit", Urgency: Urgency.Critical));
        Assert.Equal(new[] { "crit" }, shown);
        Assert.Equal(3, hub.Pending.Count);
        hub.DashboardOpen = false;
        Assert.Equal(new[] { "crit", "high", "normal", "low" }, shown);
        Assert.Empty(hub.Pending);
    }

    [Fact]
    public void PolicyBlocksHidesBodyAndFiltersUrgency()
    {
        var hub = NewHub();
        var shown = new List<Notification>();
        hub.Show += shown.Add;
        hub.SetPolicy(new NotificationSourcePolicy("blocked", false, true, Urgency.Low));
        hub.SetPolicy(new NotificationSourcePolicy("private", true, false, Urgency.Low));
        hub.SetPolicy(new NotificationSourcePolicy("picky", true, true, Urgency.High));

        Assert.Equal(EnqueueOutcome.Suppressed, hub.Enqueue("blocked", "B", new NotificationRequest("t")).Outcome);
        Assert.Empty(hub.History);

        hub.Enqueue("private", "P", new NotificationRequest("t", "secret body"));
        Assert.Null(hub.History.Single().Request.Body);
        Assert.Null(shown.Single().Request.Body);

        Assert.Equal(EnqueueOutcome.Suppressed, hub.Enqueue("picky", "K", new NotificationRequest("t")).Outcome);
        Assert.Equal(EnqueueOutcome.Accepted, hub.Enqueue("picky", "K", new NotificationRequest("t2", Urgency: Urgency.High)).Outcome);
        Assert.Equal(2, shown.Count);
    }

    [Fact]
    public void HistoryIsBounded()
    {
        var hub = new NotificationHub(new NotificationHubOptions { Time = _time, HistoryCapacity = 5, RateLimitBurst = 100 });
        for (int i = 0; i < 12; i++) hub.Enqueue("app", "App", new NotificationRequest($"n{i}"));
        Assert.Equal(5, hub.History.Count);
        Assert.Equal("n7", hub.History[0].Request.Title);
    }

    [Fact]
    public async Task ActionsOnlyReachRegisteredHandlers()
    {
        var hub = NewHub();
        Assert.Equal(EnqueueOutcome.Rejected,
            hub.Enqueue("app", "App", new NotificationRequest("t", Actions: [new NotificationAction("Run", "cmd.exe /c calc")])).Outcome);

        Notification? got = null;
        hub.RegisterActionHandler("open-dashboard", n => { got = n; return Task.CompletedTask; });
        var r = hub.Enqueue("app", "App", new NotificationRequest("t", Actions: [new NotificationAction("Open", "open-dashboard")]));
        Assert.Equal(EnqueueOutcome.Accepted, r.Outcome);
        Assert.Equal(CommandStatus.Denied, (await hub.InvokeActionAsync(r.NotificationId!, "other")).Status);
        Assert.True((await hub.InvokeActionAsync(r.NotificationId!, "open-dashboard")).Succeeded);
        Assert.Equal(r.NotificationId, got!.Id);
        Assert.Equal(CommandStatus.Unavailable, (await hub.InvokeActionAsync("missing", "open-dashboard")).Status);
    }

    [Fact]
    public async Task HistoryPersistsWithoutIconsAndIsRevalidated()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "history.json");
        var hub = NewHub(file: file);
        await hub.StartAsync(default);
        hub.Enqueue("app", "App", new NotificationRequest("persist me", "body", IconPng: Png.Make(8, 8)));
        await hub.StopAsync(default);

        var hub2 = NewHub(file: file);
        await hub2.StartAsync(default);
        var n = Assert.Single(hub2.History);
        Assert.Equal("persist me", n.Request.Title);
        Assert.Null(n.Request.IconPng);
        Assert.True(hub2.Capability.IsAvailable);

        File.WriteAllText(file, "{ not json");
        var hub3 = NewHub(file: file);
        await hub3.StartAsync(default);
        Assert.Empty(hub3.History);
    }

    [Fact]
    public void LogsNeverContainBodies()
    {
        var log = new List<string>();
        var hub = new NotificationHub(new NotificationHubOptions { Time = _time, Log = log.Add });
        hub.Enqueue("app", "App", new NotificationRequest("t", "SECRET-BODY-TEXT"));
        hub.Enqueue("app", "App", new NotificationRequest("", "SECRET-BODY-TEXT"));
        Assert.NotEmpty(log);
        Assert.DoesNotContain(log, l => l.Contains("SECRET-BODY-TEXT"));
    }
}
