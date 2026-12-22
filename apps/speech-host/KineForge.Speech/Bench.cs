// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.Globalization;
using NAudio.Wave;

namespace KineForge.Speech.Worker;

/// <summary>Measures model load time, memory and real-time factor on a WAV test clip (not a microphone).
/// Prints key=value lines. For development measurements only; the serve mode never reads files.</summary>
internal static class Bench
{
    public static async Task<int> RunAsync(Args o)
    {
        var inv = CultureInfo.InvariantCulture;
        var proc = Process.GetCurrentProcess();
        void Mem(string label)
        {
            proc.Refresh();
            Console.WriteLine(string.Format(inv, "{0}.working_set_mb={1:F1}", label, proc.WorkingSet64 / 1048576.0));
            Console.WriteLine(string.Format(inv, "{0}.private_mb={1:F1}", label, proc.PrivateMemorySize64 / 1048576.0));
        }

        var audio = ReadWav(o.Wav!);
        double seconds = audio.Length / (double)SampleConvert.WhisperRate;
        Console.WriteLine(string.Format(inv, "clip_seconds={0:F2}", seconds));
        Console.WriteLine($"threads={o.Threads}");
        Console.WriteLine($"gpu_requested={o.Gpu}");
        Mem("before_load");

        using var engine = new WhisperEngine(o.Gpu, o.Threads);
        var load = engine.Load(o.Model!);
        Console.WriteLine($"runtime={WhisperEngine.LoadedRuntime}");
        Console.WriteLine(string.Format(inv, "load_ms={0:F0}", load.TotalMilliseconds));
        Mem("after_load");

        for (int r = 1; r <= o.Runs; r++)
        {
            var sw = Stopwatch.StartNew();
            var (text, lang) = await engine.TranscribeAsync(audio, o.Language, CancellationToken.None);
            sw.Stop();
            Console.WriteLine(string.Format(inv, "run{0}.ms={1:F0}", r, sw.Elapsed.TotalMilliseconds));
            Console.WriteLine(string.Format(inv, "run{0}.rtf={1:F3}", r, sw.Elapsed.TotalSeconds / seconds));
            Console.WriteLine($"run{r}.chars={text.Length}");
            if (r == 1)
            {
                Console.WriteLine($"language={lang}");
                Console.WriteLine($"text={text}");
            }
        }
        Mem("after_runs");
        proc.Refresh();
        Console.WriteLine(string.Format(inv, "peak_working_set_mb={0:F1}", proc.PeakWorkingSet64 / 1048576.0));
        return 0;
    }

    internal static float[] ReadWav(string path)
    {
        using var reader = new WaveFileReader(path);
        var wf = reader.WaveFormat;
        var bytes = new byte[reader.Length];
        int read = reader.Read(bytes, 0, bytes.Length);
        var kind = MicCapture.Classify(wf);
        int bpf = wf.BlockAlign;
        var mono = new float[read / bpf];
        SampleConvert.ToMono(bytes.AsSpan(0, read / bpf * bpf), kind, wf.Channels, mono);
        var outList = new List<float>(mono.Length * SampleConvert.WhisperRate / wf.SampleRate + 16);
        new StreamingResampler(wf.SampleRate).Process(mono, s => { foreach (var x in s) outList.Add(x); });
        return outList.ToArray();
    }
}
