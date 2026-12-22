// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using Whisper.net;
using Whisper.net.LibraryLoader;

namespace KineForge.Speech.Worker;

/// <summary>One loaded whisper model. Not thread-safe: the session serialises calls.</summary>
internal sealed class WhisperEngine : IDisposable
{
    private WhisperFactory? _factory;
    public string? ModelPath { get; private set; }
    /// <summary>English-only (.en) models cannot detect languages; whisper reports a random language id.</summary>
    public bool EnglishOnly { get; private set; }
    public bool Gpu { get; }
    public int Threads { get; }

    public WhisperEngine(bool gpu, int threads)
    {
        Gpu = gpu;
        Threads = threads;
    }

    /// <summary>Selects the native runtime once per process, before the first model load.</summary>
    public static void ConfigureRuntime(bool gpu)
    {
        RuntimeOptions.RuntimeLibraryOrder = gpu
            ? [RuntimeLibrary.Vulkan, RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx]
            : [RuntimeLibrary.Cpu, RuntimeLibrary.CpuNoAvx];
    }

    public static string LoadedRuntime => RuntimeOptions.LoadedLibrary?.ToString() ?? "none";

    public bool IsLoaded(string path) => _factory != null && string.Equals(ModelPath, path, StringComparison.OrdinalIgnoreCase);

    /// <summary>Loads the model (if another one is loaded it is released first). Returns load time.</summary>
    public TimeSpan Load(string path)
    {
        if (IsLoaded(path)) return TimeSpan.Zero;
        Unload();
        var sw = Stopwatch.StartNew();
        _factory = WhisperFactory.FromPath(path, new WhisperFactoryOptions { UseGpu = Gpu });
        // Building one processor forces the context to initialise now rather than on first use.
        using (_factory.CreateBuilder().WithThreads(Threads).Build()) { }
        ModelPath = path;
        EnglishOnly = IsEnglishOnlyFile(path);
        return sw.Elapsed;
    }

    public static bool IsEnglishOnlyFile(string path) =>
        System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"\.en(-q\d_\d)?\.bin$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public void Unload()
    {
        _factory?.Dispose();
        _factory = null;
        ModelPath = null;
    }

    /// <summary>Transcribes 16 kHz mono audio. Returns the joined text and the detected/forced language.</summary>
    public async Task<(string Text, string? Language)> TranscribeAsync(ReadOnlyMemory<float> audio, string? language, CancellationToken ct)
    {
        if (_factory == null) throw new InvalidOperationException("No model loaded.");
        // whisper.cpp rejects input shorter than one second; pad with silence.
        const int minSamples = SampleConvert.WhisperRate * 11 / 10;
        if (audio.Length < minSamples)
        {
            var padded = new float[minSamples];
            audio.Span.CopyTo(padded);
            audio = padded;
        }
        if (EnglishOnly) language = "en";
        var b = _factory.CreateBuilder()
            .WithThreads(Threads)
            .WithLanguage(string.IsNullOrWhiteSpace(language) ? "auto" : language)
            .WithNoContext();
        await using var processor = b.Build();
        var parts = new List<string>();
        string? lang = language;
        await foreach (var seg in processor.ProcessAsync(audio, ct).ConfigureAwait(false))
        {
            parts.Add(seg.Text);
            if (!string.IsNullOrEmpty(seg.Language)) lang = seg.Language;
        }
        return (TranscriptText.Join(parts), lang);
    }

    public void Dispose() => Unload();
}
