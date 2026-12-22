// SPDX-License-Identifier: Apache-2.0
// Drives the worker's dictation session end to end with a recorded clip in place of the microphone.
// Real whisper inference; needs KINEFORGE_SPEECH_TEST_MODEL (ggml-tiny.bin) and KINEFORGE_SPEECH_TEST_WAV.
using System.Collections.Concurrent;
using System.IO.Pipes;
using KineForge.Spatial.Contracts;
using KineForge.Speech.Worker;
using Xunit;

namespace KineForge.Speech.Tests;

[System.Runtime.Versioning.SupportedOSPlatform("windows")]
/// <summary>Plays samples in chunks at a multiple of real time, like a microphone would deliver them.</summary>
internal sealed class FakeSource : IAudioSource
{
    private readonly CancellationTokenSource _cts = new();
    public event Action<ReadOnlySpan<float>>? Samples;
    public event Action<Exception?>? Stopped;
    public bool Disposed { get; private set; }
    public volatile bool Finished;

    public FakeSource(float[] audio, double speed)
    {
        _ = Task.Run(async () =>
        {
            const int chunk = 1600;   // 100 ms
            for (int i = 0; i < audio.Length && !_cts.IsCancellationRequested; i += chunk)
            {
                Samples?.Invoke(audio.AsSpan(i, Math.Min(chunk, audio.Length - i)));
                try { await Task.Delay(TimeSpan.FromMilliseconds(100 / speed), _cts.Token); } catch (OperationCanceledException) { return; }
            }
            Finished = true;
        });
    }

    public void Fail(Exception ex) => Stopped?.Invoke(ex);

    public void Dispose()
    {
        Disposed = true;
        _cts.Cancel();
    }
}

[Collection("process")]
[System.Runtime.Versioning.SupportedOSPlatform("windows")]
public sealed class SessionTests : IAsyncLifetime
{
    private readonly Xunit.Abstractions.ITestOutputHelper _out;
    private readonly TempDir _logs = new();
    public SessionTests(Xunit.Abstractions.ITestOutputHelper output) => _out = output;

    private static readonly string? ModelPath = Environment.GetEnvironmentVariable("KINEFORGE_SPEECH_TEST_MODEL");
    private static readonly string? WavPath = Environment.GetEnvironmentVariable("KINEFORGE_SPEECH_TEST_WAV");

    private NamedPipeServerStream? _server;
    private NamedPipeClientStream? _client;
    private MessageChannel? _workerSide, _clientSide;
    private WhisperEngine? _engine;
    private readonly ConcurrentQueue<WorkerMessage> _received = new();
    private Task? _reader;
    private int _nextId;

    public async Task InitializeAsync()
    {
        var name = PipeNames.New();
        _server = new NamedPipeServerStream(name, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        _client = new NamedPipeClientStream(".", name, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await Task.WhenAll(_server.WaitForConnectionAsync(), _client.ConnectAsync());
        _workerSide = new MessageChannel(_server);
        _clientSide = new MessageChannel(_client);
        _reader = Task.Run(async () =>
        {
            try { while (await _clientSide.ReceiveAsync() is { } m) _received.Enqueue(m); }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
        });
        WorkerLog.Init(_logs.Path);
        WhisperEngine.ConfigureRuntime(false);
        _engine = new WhisperEngine(false, Args.DefaultThreads());
    }

    public async Task DisposeAsync()
    {
        foreach (var m in _received)
            _out.WriteLine($"{m.Type} id={m.Id} state={m.State} status={m.Status} final={m.Final} lang={m.Language} msg={m.Message} text={m.Text}");
        var log = Path.Combine(_logs.Path, "speech-worker.log");
        if (File.Exists(log)) _out.WriteLine(File.ReadAllText(log));
        WorkerLog.Init(null);
        _engine?.Dispose();
        if (_clientSide != null) await _clientSide.DisposeAsync();
        if (_workerSide != null) await _workerSide.DisposeAsync();
        if (_reader != null) await _reader;
        _logs.Dispose();
    }

    private SpeechSession NewSession(Func<string?, (IAudioSource?, CapabilityState, string?)> open, bool partials = true) =>
        new(_workerSide!, _engine!, partials, open);

    private async Task<WorkerMessage> Request(SpeechSession s, WorkerMessage m, int timeoutMs = 120_000)
    {
        m.Id = Interlocked.Increment(ref _nextId);
        s.Post(m);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            var hit = _received.FirstOrDefault(r => r.Type == MessageTypes.Result && r.Id == m.Id);
            if (hit != null) return hit;
            await Task.Delay(20);
        }
        throw new TimeoutException($"no result for {m.Type}");
    }

    private static WorkerMessage StartMessage(bool vad = false) => new()
    {
        Type = MessageTypes.Start,
        MicrophoneId = "test",
        ModelId = "tiny",
        ModelPath = ModelPath,
        ModelSha256 = ModelCatalog.Find("tiny")!.Sha256,
        ModelSize = ModelCatalog.Find("tiny")!.SizeBytes,
        UseVad = vad,
    };

    private List<WorkerMessage> Transcripts() => _received.Where(r => r.Type == MessageTypes.Transcript).ToList();
    private List<string?> States() => _received.Where(r => r.Type == MessageTypes.State).Select(r => r.State).ToList();

    [ModelFact]
    public async Task Dictation_gives_partials_then_a_final_transcript_and_drops_the_audio()
    {
        var clip = Bench.ReadWav(WavPath!);
        FakeSource? src = null;
        await using var s = NewSession(_ => (src = new FakeSource(clip, 2.0), CapabilityState.Available, null));
        var start = await Request(s, StartMessage(vad: true));
        Assert.Equal("Ok", start.Status);
        Assert.Equal(SpeechState.Listening, s.State);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!(src!.Finished && Transcripts().Any(m => !m.Final)) && sw.ElapsedMilliseconds < 90_000) await Task.Delay(50);
        Assert.True(s.BufferedSamples >= clip.Length - 1600);
        var stop = await Request(s, new WorkerMessage { Type = MessageTypes.Stop });
        Assert.Equal("Ok", stop.Status);

        var t = Transcripts();
        Assert.Contains(t, m => !m.Final);                       // at least one partial while listening
        var final = Assert.Single(t, m => m.Final);
        Assert.Contains("seven years ago", final.Text!.ToLowerInvariant());
        Assert.Contains("civil war", final.Text!.ToLowerInvariant());
        Assert.Equal("en", final.Language);
        Assert.Equal(["Loading", "Listening", "Transcribing", "Idle"], States());
        Assert.True(src!.Disposed);                              // microphone closed
        Assert.False(s.HasBuffer);                               // audio gone
        Assert.Equal(SpeechState.Idle, s.State);
    }

    [ModelFact]
    public async Task Cancel_discards_audio_without_a_transcript()
    {
        var clip = Bench.ReadWav(WavPath!);
        FakeSource? src = null;
        await using var s = NewSession(_ => (src = new FakeSource(clip, 1.0), CapabilityState.Available, null), partials: false);
        Assert.Equal("Ok", (await Request(s, StartMessage())).Status);
        await Task.Delay(1500);
        Assert.True(s.BufferedSamples > 0);
        Assert.Equal("Ok", (await Request(s, new WorkerMessage { Type = MessageTypes.Cancel })).Status);
        Assert.Empty(Transcripts());
        Assert.False(s.HasBuffer);
        Assert.True(src!.Disposed);
        Assert.Equal(SpeechState.Idle, s.State);
    }

    [ModelFact]
    public async Task Vad_skips_transcription_of_silence()
    {
        await using var s = NewSession(_ => (new FakeSource(new float[16000 * 3], 4.0), CapabilityState.Available, null), partials: false);
        Assert.Equal("Ok", (await Request(s, StartMessage(vad: true))).Status);
        await Task.Delay(1200);
        Assert.Equal("Ok", (await Request(s, new WorkerMessage { Type = MessageTypes.Stop })).Status);
        var final = Assert.Single(Transcripts());
        Assert.True(final.Final);
        Assert.Equal("", final.Text);
    }

    [ModelFact]
    public async Task Microphone_permission_denial_is_reported_as_such()
    {
        await using var s = NewSession(_ => (null, CapabilityState.PermissionRequired, "Windows blocks microphone access."));
        var r = await Request(s, StartMessage());
        Assert.Equal("Denied", r.Status);
        Assert.Equal("PermissionRequired", r.Capability);
        Assert.Equal(SpeechState.Idle, s.State);
        Assert.False(s.HasBuffer);
    }

    [ModelFact]
    public async Task Lost_microphone_still_transcribes_what_was_heard()
    {
        var clip = Bench.ReadWav(WavPath!);
        FakeSource? src = null;
        await using var s = NewSession(_ => (src = new FakeSource(clip, 4.0), CapabilityState.Available, null), partials: false);
        Assert.Equal("Ok", (await Request(s, StartMessage())).Status);
        await Task.Delay(2000);
        src!.Fail(new System.Runtime.InteropServices.COMException("unplugged", unchecked((int)0x88890004)));
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!Transcripts().Any(m => m.Final) && sw.ElapsedMilliseconds < 60_000) await Task.Delay(50);
        Assert.Contains("years ago", Assert.Single(Transcripts(), m => m.Final).Text!.ToLowerInvariant());
        Assert.Contains(_received, m => m.Type == MessageTypes.State && m.Message != null && m.Message.Contains("not connected"));
        while (s.State != SpeechState.Idle && sw.ElapsedMilliseconds < 60_000) await Task.Delay(50);
        Assert.False(s.HasBuffer);
    }
}
