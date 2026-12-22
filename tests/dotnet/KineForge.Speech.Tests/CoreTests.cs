// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Security.Cryptography;
using KineForge.Spatial.Contracts;
using Xunit;

namespace KineForge.Speech.Tests;

public sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "kf-speech-" + Guid.NewGuid().ToString("N"));
    public TempDir() => Directory.CreateDirectory(Path);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}

[Collection("process")]
public class CatalogTests
{
    [Fact]
    public void Catalog_has_tiny_base_small_in_both_language_variants()
    {
        foreach (var id in new[] { "tiny", "tiny.en", "base", "base.en", "small", "small.en" })
            Assert.NotNull(ModelCatalog.Find(id));
        Assert.Equal(ModelCatalog.All.Count, ModelCatalog.All.Select(m => m.Id).Distinct().Count());
    }

    [Fact]
    public void Entries_are_pinned_hashed_and_consistent()
    {
        foreach (var m in ModelCatalog.All)
        {
            Assert.Matches("^[0-9a-f]{64}$", m.Sha256);
            Assert.True(m.SizeBytes > 10_000_000);
            Assert.StartsWith("https://huggingface.co/ggerganov/whisper.cpp/resolve/" + ModelCatalog.Revision + "/", m.DownloadUrl);
            Assert.Equal(m.FileName.Contains(".en"), m.EnglishOnly);
            Assert.Equal(m.EnglishOnly ? "en" : "multilingual (99 languages)", m.Languages);
        }
    }

    [Fact]
    public void Model_folder_honours_KINEFORGE_DATA_DIR()
    {
        var old = Environment.GetEnvironmentVariable("KINEFORGE_DATA_DIR");
        try
        {
            Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", @"C:\kf-test-data");
            Assert.Equal(@"C:\kf-test-data\models", SpeechPaths.ModelsDir);
            Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", null);
            if (Environment.GetEnvironmentVariable("FBS_DATA_DIR") == null)
                Assert.EndsWith(@"KineForge\models", SpeechPaths.ModelsDir);
        }
        finally { Environment.SetEnvironmentVariable("KINEFORGE_DATA_DIR", old); }
    }
}

public class ModelStoreTests
{
    private sealed class BytesHandler(byte[] body, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Requests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new HttpResponseMessage(code) { Content = new ByteArrayContent(body) });
        }
    }

    private static (ModelEntry Entry, byte[] Body) Fake(int size = 300_000)
    {
        var body = new byte[size];
        new Random(42).NextBytes(body);
        var sha = Convert.ToHexStringLower(SHA256.HashData(body));
        return (new ModelEntry("fake", "Fake", "ggml-fake.bin", false, size, sha), body);
    }

    [Fact]
    public async Task Install_verifies_hash_then_model_is_usable()
    {
        using var dir = new TempDir();
        var (m, body) = Fake();
        var store = new ModelStore(dir.Path, new HttpClient(new BytesHandler(body)));
        double last = 0;
        var r = await store.InstallAsync(m, new SyncProgress(p => last = p), CancellationToken.None);
        Assert.True(r.Succeeded, r.Message);
        Assert.Equal(1.0, last);
        Assert.True(store.IsInstalled(m));
        Assert.True((await store.VerifyAsync(m, CancellationToken.None)).Succeeded);
        Assert.False(File.Exists(store.PathOf(m) + ".partial"));
    }

    [Fact]
    public async Task Wrong_hash_is_rejected_and_discarded()
    {
        using var dir = new TempDir();
        var (m, body) = Fake();
        body[1234] ^= 0xFF;
        var store = new ModelStore(dir.Path, new HttpClient(new BytesHandler(body)));
        var r = await store.InstallAsync(m, null, CancellationToken.None);
        Assert.Equal(CommandStatus.Failed, r.Status);
        Assert.Contains("SHA-256", r.Message);
        Assert.False(File.Exists(store.PathOf(m)));
        Assert.False(File.Exists(store.PathOf(m) + ".partial"));
    }

    [Fact]
    public async Task Wrong_size_and_http_errors_fail_without_leaving_files()
    {
        using var dir = new TempDir();
        var (m, body) = Fake();
        var store = new ModelStore(dir.Path, new HttpClient(new BytesHandler(body[..^10])));
        Assert.Contains("wrong size", (await store.InstallAsync(m, null, CancellationToken.None)).Message);
        store = new ModelStore(dir.Path, new HttpClient(new BytesHandler([], HttpStatusCode.NotFound)));
        Assert.Contains("HTTP 404", (await store.InstallAsync(m, null, CancellationToken.None)).Message);
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task Cancelled_download_leaves_nothing()
    {
        using var dir = new TempDir();
        var (m, body) = Fake();
        var store = new ModelStore(dir.Path, new HttpClient(new BytesHandler(body)));
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => store.InstallAsync(m, null, cts.Token));
        Assert.Empty(Directory.GetFiles(dir.Path));
    }

    [Fact]
    public async Task Changed_file_fails_verification()
    {
        using var dir = new TempDir();
        var (m, body) = Fake();
        var store = new ModelStore(dir.Path, new HttpClient(new BytesHandler(body)));
        Assert.True((await store.InstallAsync(m, null, CancellationToken.None)).Succeeded);
        body[10] ^= 0x01;
        File.WriteAllBytes(store.PathOf(m), body);                       // same size, new write time
        File.SetLastWriteTimeUtc(store.PathOf(m), DateTime.UtcNow.AddMinutes(5));
        var v = await store.VerifyAsync(m, CancellationToken.None);
        Assert.Equal(CommandStatus.Failed, v.Status);
        Assert.True(store.Remove(m).Succeeded);
        Assert.False(store.IsInstalled(m));
        Assert.Equal(CommandStatus.Unavailable, (await store.VerifyAsync(m, CancellationToken.None)).Status);
    }

    [Fact]
    public void Listing_reports_catalog_with_installed_flags()
    {
        using var dir = new TempDir();
        var list = new ModelStore(dir.Path).List();
        Assert.Equal(ModelCatalog.All.Count, list.Count);
        Assert.All(list, m => Assert.False(m.Installed));
        Assert.All(list, m => Assert.Equal("MIT", m.License));
    }

    private sealed class SyncProgress(Action<double> a) : IProgress<double>
    {
        public void Report(double value) => a(value);
    }
}

public class AudioTests
{
    [Fact]
    public void ToMono_averages_channels_for_each_sample_format()
    {
        var mono = new float[2];
        // float stereo: (0.5, -0.5), (1, 0)
        var f = new byte[16];
        BitConverter.TryWriteBytes(f.AsSpan(0), 0.5f); BitConverter.TryWriteBytes(f.AsSpan(4), -0.5f);
        BitConverter.TryWriteBytes(f.AsSpan(8), 1f); BitConverter.TryWriteBytes(f.AsSpan(12), 0f);
        Assert.Equal(2, SampleConvert.ToMono(f, SampleKind.Float32, 2, mono));
        Assert.Equal([0f, 0.5f], mono);

        var p16 = new byte[4];
        BitConverter.TryWriteBytes(p16.AsSpan(0), (short)16384); BitConverter.TryWriteBytes(p16.AsSpan(2), (short)-32768);
        SampleConvert.ToMono(p16, SampleKind.Pcm16, 1, mono);
        Assert.Equal(0.5f, mono[0]); Assert.Equal(-1f, mono[1]);

        byte[] p24 = [0x00, 0x00, 0x40, 0x00, 0x00, 0xC0];   // +0.5, -0.5
        SampleConvert.ToMono(p24, SampleKind.Pcm24, 1, mono);
        Assert.Equal(0.5f, mono[0]); Assert.Equal(-0.5f, mono[1]);
    }

    private static float[] Sine(int rate, double hz, double seconds, float amp = 0.5f) =>
        Enumerable.Range(0, (int)(rate * seconds)).Select(i => (float)(amp * Math.Sin(2 * Math.PI * hz * i / rate))).ToArray();

    private static float[] Resample(float[] input, int rate, int chunk = 441)
    {
        var r = new StreamingResampler(rate);
        var o = new List<float>();
        for (int i = 0; i < input.Length; i += chunk)
            r.Process(input.AsSpan(i, Math.Min(chunk, input.Length - i)), s => o.AddRange(s.ToArray()));
        return o.ToArray();
    }

    private static double Rms(ReadOnlySpan<float> s) { double e = 0; foreach (var x in s) e += x * x; return Math.Sqrt(e / s.Length); }

    [Theory]
    [InlineData(48000)]
    [InlineData(44100)]
    [InlineData(16000)]
    [InlineData(8000)]
    public void Resampler_keeps_duration_and_pitch(int rate)
    {
        var o = Resample(Sine(rate, 440, 2.0), rate);
        Assert.InRange(o.Length, 32000 - 80, 32000 + 2);
        // count rising zero crossings over the middle second: 440 +- 2
        int crossings = 0;
        for (int i = 8001; i < 24000; i++) if (o[i - 1] < 0 && o[i] >= 0) crossings++;
        Assert.InRange(crossings, 438, 442);
        Assert.InRange(Rms(o.AsSpan(8000, 16000)), 0.30, 0.40);   // 0.5 amplitude sine -> 0.354
    }

    [Fact]
    public void Resampler_removes_content_above_the_new_nyquist()
    {
        var o = Resample(Sine(48000, 12000, 1.0), 48000);
        Assert.True(Rms(o.AsSpan(1000, 10000)) < 0.02, "12 kHz must not alias into 16 kHz audio");
    }

    [Fact]
    public void Vad_finds_no_speech_in_silence_or_hiss()
    {
        Assert.Null(EnergyVad.FindSpeech(new float[16000 * 3]));
        var rng = new Random(1);
        var hiss = Enumerable.Range(0, 48000).Select(_ => (float)(rng.NextDouble() - 0.5) * 0.002f).ToArray();
        Assert.Null(EnergyVad.FindSpeech(hiss));
    }

    [Fact]
    public void Vad_trims_to_the_loud_part_with_padding()
    {
        var a = new float[16000 * 4];
        var tone = Sine(16000, 300, 1.0, 0.3f);
        tone.CopyTo(a, 16000 * 2);   // 2.0 s .. 3.0 s
        var r = EnergyVad.FindSpeech(a);
        Assert.NotNull(r);
        Assert.InRange(r.Value.Start, 32000 - 4800 - 480, 32000 - 4800 + 480);
        Assert.InRange(r.Value.Start + r.Value.Length, 48000 + 4800 - 480, 48000 + 4800 + 480);
    }

    [Fact]
    public void Transcript_cleanup_drops_whisper_markers_only()
    {
        Assert.Equal("", TranscriptText.Join([" [BLANK_AUDIO]", " (music)"]));
        Assert.Equal("Hello there. How are you?", TranscriptText.Join([" Hello there.", " [BLANK_AUDIO] How are you?"]));
        Assert.Equal("Привет, мир", TranscriptText.Join([" Привет, мир"]));
    }
}

public class ProtocolTests
{
    [Fact]
    public async Task Messages_round_trip_including_several_per_read()
    {
        var ms = new MemoryStream();
        var w = new MessageChannel(ms);
        await w.SendAsync(new WorkerMessage { Type = MessageTypes.Start, Id = 7, ModelId = "tiny", UseVad = true, Language = "de" });
        await w.SendAsync(new WorkerMessage { Type = MessageTypes.Transcript, Text = "Grüße 👋", Final = true });
        ms.Position = 0;
        var r = new MessageChannel(ms);
        var a = await r.ReceiveAsync();
        var b = await r.ReceiveAsync();
        Assert.Equal((MessageTypes.Start, 7, "tiny", true, "de"), (a!.Type, a.Id, a.ModelId, a.UseVad, a.Language));
        Assert.Equal(("Grüße 👋", true), (b!.Text, b.Final));
        Assert.Null(await r.ReceiveAsync());
    }

    [Fact]
    public async Task Oversized_line_is_rejected()
    {
        var big = new byte[MessageChannel.MaxLineBytes + 10];
        Array.Fill(big, (byte)'a');
        var r = new MessageChannel(new MemoryStream(big));
        await Assert.ThrowsAsync<InvalidDataException>(() => r.ReceiveAsync());
    }

    [Fact]
    public void Pipe_names_are_unique()
    {
        Assert.NotEqual(PipeNames.New(), PipeNames.New());
        Assert.StartsWith("KineForge.Speech.", PipeNames.New());
    }
}

public class BackoffTests
{
    [Fact]
    public void Backoff_doubles_caps_and_stops()
    {
        var b = new Backoff(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(5), 5);
        var delays = Enumerable.Range(0, 6).Select(_ => b.Next()).ToArray();
        Assert.Equal([1, 2, 4, 5, 5], delays.Take(5).Select(d => d!.Value.TotalSeconds));
        Assert.Null(delays[5]);
        Assert.True(b.Exhausted);
        b.Reset();
        Assert.Equal(TimeSpan.FromSeconds(1), b.Next());
    }
}

public class MicrophoneTests
{
    [Fact]
    public void Enumeration_does_not_throw_and_marks_at_most_one_default()
    {
        // Lists endpoints only; no capture stream is opened.
        var mics = Microphones.List();
        Assert.True(mics.Count(m => m.IsDefault) <= 1);
        Assert.All(mics, m => Assert.False(string.IsNullOrEmpty(m.Id)));
    }
}
