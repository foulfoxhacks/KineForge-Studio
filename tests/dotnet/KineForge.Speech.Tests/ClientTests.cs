// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using KineForge.Spatial.Contracts;
using KineForge.Speech.Client;
using Xunit;
using Xunit.Abstractions;

namespace KineForge.Speech.Tests;

/// <summary>Tests that change process environment variables or start worker processes run one at a time.</summary>
[CollectionDefinition("process", DisableParallelization = true)]
public sealed class ProcessCollection;

/// <summary>Runs only when KINEFORGE_SPEECH_TEST_MODEL (a ggml model file) and KINEFORGE_SPEECH_TEST_WAV
/// (a speech clip, see apps/speech-host/tools/make-test-clip.ps1) are set. Models are never downloaded by tests.</summary>
public sealed class ModelFactAttribute : FactAttribute
{
    public ModelFactAttribute()
    {
        if (!File.Exists(Environment.GetEnvironmentVariable("KINEFORGE_SPEECH_TEST_MODEL") ?? "")
            || !File.Exists(Environment.GetEnvironmentVariable("KINEFORGE_SPEECH_TEST_WAV") ?? ""))
            Skip = "Set KINEFORGE_SPEECH_TEST_MODEL and KINEFORGE_SPEECH_TEST_WAV to run the transcription test.";
    }
}

[Collection("process")]
public sealed class ClientTests : IDisposable
{
    private static readonly MicrophoneInfo FakeMic = new("test-mic", "Test microphone", true);
    private readonly TempDir _data = new();
    private readonly string? _oldDataDir = Environment.GetEnvironmentVariable("KINEFORGE_DATA_DIR");
    private readonly ITestOutputHelper _out;

    public ClientTests(ITestOutputHelper output)
    {
        _out = output;
        // Worker logs go to the temp data folder, never to the user's real one.
        Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", _data.Path);
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", _oldDataDir);
        _data.Dispose();
    }

    private SpeechClient NewClient(int idleSeconds = 60, Func<IReadOnlyList<MicrophoneInfo>>? mics = null, string? worker = null) => new(new SpeechClientOptions
    {
        ModelsDir = Path.Combine(_data.Path, "models"),
        IdleSeconds = idleSeconds,
        MicrophoneSource = mics ?? (() => [FakeMic]),
        WorkerPath = worker,
        RestartBackoff = () => new Backoff(TimeSpan.FromMilliseconds(200), TimeSpan.FromSeconds(1), 3),
    });

    private static async Task Until(Func<bool> cond, int ms = 15000)
    {
        var sw = Stopwatch.StartNew();
        while (!cond())
        {
            if (sw.ElapsedMilliseconds > ms) throw new TimeoutException("condition not met");
            await Task.Delay(50);
        }
    }

    [Fact]
    public void Worker_is_built_next_to_the_tests()
    {
        Assert.NotNull(SpeechClient.FindWorker());
    }

    [Fact]
    public async Task Capability_explains_what_is_missing()
    {
        await using var c = NewClient(mics: () => []);
        Assert.Equal(CapabilityState.Disabled, c.Capability.State);
        await c.StartAsync(CancellationToken.None);
        Assert.Equal(CapabilityState.Unavailable, c.Capability.State);
        Assert.Contains("microphone", c.Capability.Reason);

        await using var c2 = NewClient();
        await c2.StartAsync(CancellationToken.None);
        Assert.Equal(CapabilityState.Unavailable, c2.Capability.State);
        Assert.Contains("model", c2.Capability.Reason);
        Assert.Equal(ModelCatalog.All.Count, c2.Models.Count);

        await using var c3 = NewClient(worker: Path.Combine(_data.Path, "missing", "KineForge.Speech.exe"));
        await c3.StartAsync(CancellationToken.None);
        Assert.Equal(CapabilityState.Unsupported, c3.Capability.State);
    }

    [Fact]
    public async Task Start_refuses_missing_model_and_wrong_language_without_a_worker()
    {
        await using var c = NewClient();
        await c.StartAsync(CancellationToken.None);
        var r = await c.StartAsync(new SpeechOptions("", "tiny", null, false, false), CancellationToken.None);
        Assert.Equal(CommandStatus.Unavailable, r.Status);
        Assert.Equal(r.Message, c.LastError);
        Assert.Null(c.WorkerProcessId);

        CreateFakeModel("tiny.en");
        r = await c.StartAsync(new SpeechOptions("", "tiny.en", "de-DE", false, false), CancellationToken.None);
        Assert.Equal(CommandStatus.Failed, r.Status);
        Assert.Contains("English only", r.Message);
        Assert.Null(c.WorkerProcessId);
        Assert.Equal(CommandStatus.Failed, (await c.StartAsync(new SpeechOptions("", "nope", null, false, false), CancellationToken.None)).Status);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("auto", null)]
    [InlineData(" en-US ", "en")]
    [InlineData("de_DE", "de")]
    [InlineData("ja", "ja")]
    public void Language_codes_are_normalised(string? input, string? expected) =>
        Assert.Equal(expected, SpeechClient.NormalizeLanguage(input));

    /// <summary>Right size, wrong content: the worker must reject it by hash before loading it or
    /// opening the microphone.</summary>
    private string CreateFakeModel(string id)
    {
        var m = ModelCatalog.Find(id)!;
        var dir = Path.Combine(_data.Path, "models");
        Directory.CreateDirectory(dir);
        var p = Path.Combine(dir, m.FileName);
        using (var fs = File.Create(p)) fs.SetLength(m.SizeBytes);
        return p;
    }

    [Fact]
    public async Task Worker_rejects_a_model_that_fails_its_hash()
    {
        CreateFakeModel("tiny");
        await using var c = NewClient();
        await c.StartAsync(CancellationToken.None);
        Assert.Equal(CapabilityState.Available, c.Capability.State);   // installed = right size; hash checked at use
        var states = new List<SpeechState>();
        c.StateChanged += s => { lock (states) states.Add(s); };
        var r = await c.StartAsync(new SpeechOptions("", "tiny", null, true, false), CancellationToken.None);
        Assert.Equal(CommandStatus.Failed, r.Status);
        Assert.Contains("SHA-256", r.Message);
        Assert.NotNull(c.WorkerProcessId);
        await Until(() => c.State == SpeechState.Idle);
        lock (states) Assert.DoesNotContain(SpeechState.Listening, states);   // the microphone was never opened
        Assert.False(File.Exists(Path.Combine(_data.Path, "models", "ggml-tiny.bin.verified")));
    }

    [Fact]
    public async Task Worker_exits_when_idle_and_that_is_not_a_crash()
    {
        await using var c = NewClient(idleSeconds: 1);
        await c.StartAsync(CancellationToken.None);
        Assert.True((await c.StartWorkerAsync(false, CancellationToken.None)).Succeeded);
        var pid = c.WorkerProcessId!.Value;
        _out.WriteLine($"idle worker private memory: {Process.GetProcessById(pid).PrivateMemorySize64 / 1048576.0:F1} MB");
        await Until(() => c.WorkerProcessId == null);
        await Until(() => { try { return Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { return true; } });
        Assert.NotEqual(SpeechState.Error, c.State);
        Assert.NotEqual(CapabilityState.Failed, c.Capability.State);
        Assert.Null(c.LastError);
    }

    [Fact]
    public async Task Crashed_worker_is_reported_and_restarted()
    {
        CreateFakeModel("tiny");
        await using var c = NewClient();
        await c.StartAsync(CancellationToken.None);
        var caps = new List<CapabilityState>();
        c.CapabilityChanged += cap => { lock (caps) caps.Add(cap.State); };
        Assert.True((await c.StartWorkerAsync(false, CancellationToken.None)).Succeeded);
        var first = c.WorkerProcessId!.Value;

        c.Worker!.Kill();
        await Until(() => c.WorkerProcessId is int p && p != first);
        await c.RestartTask;
        lock (caps) Assert.Contains(CapabilityState.Failed, caps);
        Assert.Contains("unexpectedly", c.LastError);
        Assert.Equal(CapabilityState.Available, c.Capability.State);
        Assert.Equal(SpeechState.Idle, c.State);

        // The restarted worker answers commands.
        var r = await c.StartAsync(new SpeechOptions("", "tiny", null, false, false), CancellationToken.None);
        Assert.Contains("SHA-256", r.Message);
    }

    [Fact]
    public async Task Module_stop_ends_the_worker()
    {
        await using var c = NewClient();
        await c.StartAsync(CancellationToken.None);
        await c.StartWorkerAsync(false, CancellationToken.None);
        var pid = c.WorkerProcessId!.Value;
        await ((ISpatialModule)c).StopAsync(CancellationToken.None);
        Assert.Null(c.WorkerProcessId);
        Assert.Equal(CapabilityState.Disabled, c.Capability.State);
        await Until(() => { try { return Process.GetProcessById(pid).HasExited; } catch (ArgumentException) { return true; } }, 5000);
    }

    [ModelFact]
    public async Task Worker_transcribes_the_test_clip()
    {
        var exe = SpeechClient.FindWorker()!;
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, UseShellExecute = false };
        foreach (var a in new[] { "--bench", "--runs", "1", "--model", Environment.GetEnvironmentVariable("KINEFORGE_SPEECH_TEST_MODEL")!, "--wav", Environment.GetEnvironmentVariable("KINEFORGE_SPEECH_TEST_WAV")! })
            psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        _out.WriteLine(output);
        Assert.Equal(0, p.ExitCode);
        var text = output.Split('\n').First(l => l.StartsWith("text=", StringComparison.Ordinal)).ToLowerInvariant();
        Assert.Contains("seven years ago", text);
        Assert.Contains("civil war", text);
    }
}
