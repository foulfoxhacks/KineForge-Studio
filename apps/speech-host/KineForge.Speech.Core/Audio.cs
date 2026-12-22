// SPDX-License-Identifier: Apache-2.0
// Audio conversion for whisper: any WASAPI shared-mode format -> 16 kHz mono float.
namespace KineForge.Speech;

public enum SampleKind { Float32, Pcm16, Pcm24, Pcm32 }

public static class SampleConvert
{
    public const int WhisperRate = 16000;

    /// <summary>Converts interleaved frames to mono floats by averaging the channels.</summary>
    public static int ToMono(ReadOnlySpan<byte> data, SampleKind kind, int channels, Span<float> mono)
    {
        int bytesPer = kind switch { SampleKind.Pcm16 => 2, SampleKind.Pcm24 => 3, _ => 4 };
        int frames = data.Length / (bytesPer * channels);
        if (mono.Length < frames) throw new ArgumentException("Output too small.", nameof(mono));
        float inv = 1f / channels;
        for (int f = 0; f < frames; f++)
        {
            float sum = 0;
            int o = f * bytesPer * channels;
            for (int c = 0; c < channels; c++, o += bytesPer)
                sum += kind switch
                {
                    SampleKind.Float32 => BitConverter.ToSingle(data.Slice(o, 4)),
                    SampleKind.Pcm16 => BitConverter.ToInt16(data.Slice(o, 2)) / 32768f,
                    SampleKind.Pcm24 => ((data[o] | (data[o + 1] << 8) | (data[o + 2] << 16)) << 8 >> 8) / 8388608f,
                    _ => BitConverter.ToInt32(data.Slice(o, 4)) / 2147483648f,
                };
            mono[f] = sum * inv;
        }
        return frames;
    }
}

/// <summary>Streaming resampler: windowed-sinc low-pass (when reducing the rate) followed by linear
/// interpolation. Good enough for speech recognition, cheap (about 3 M multiply-adds per second at 48 kHz).</summary>
public sealed class StreamingResampler
{
    private readonly double _step;          // input samples per output sample
    private readonly float[]? _taps;
    private readonly float[] _history;      // last taps-1 input samples for the FIR
    private readonly List<float> _filtered = new();
    private double _pos;

    public int InputRate { get; }
    public int OutputRate { get; }

    public StreamingResampler(int inputRate, int outputRate = SampleConvert.WhisperRate)
    {
        if (inputRate <= 0 || outputRate <= 0) throw new ArgumentOutOfRangeException(nameof(inputRate));
        InputRate = inputRate;
        OutputRate = outputRate;
        _step = (double)inputRate / outputRate;
        if (inputRate > outputRate)
        {
            const int n = 63;
            double fc = 0.45 * outputRate / inputRate;      // cutoff a bit under the new Nyquist
            _taps = new float[n];
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                double x = i - (n - 1) / 2.0;
                double sinc = x == 0 ? 2 * fc : Math.Sin(2 * Math.PI * fc * x) / (Math.PI * x);
                double w = 0.42 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)) + 0.08 * Math.Cos(4 * Math.PI * i / (n - 1));
                _taps[i] = (float)(sinc * w);
                sum += _taps[i];
            }
            for (int i = 0; i < n; i++) _taps[i] = (float)(_taps[i] / sum);
            _history = new float[n - 1];
        }
        else _history = [];
    }

    /// <summary>Feeds mono input; calls <paramref name="emit"/> with each block of output.</summary>
    public void Process(ReadOnlySpan<float> input, Action<ReadOnlySpan<float>> emit)
    {
        if (_taps == null)
        {
            foreach (var s in input) _filtered.Add(s);
        }
        else
        {
            int h = _history.Length;
            var work = new float[h + input.Length];
            _history.CopyTo(work, 0);
            input.CopyTo(work.AsSpan(h));
            for (int i = 0; i < input.Length; i++)
            {
                float acc = 0;
                for (int k = 0; k < _taps.Length; k++) acc += work[i + k] * _taps[k];
                _filtered.Add(acc);
            }
            work.AsSpan(work.Length - h).CopyTo(_history);
        }

        if (_step == 1.0)
        {
            emit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_filtered));
            _filtered.Clear();
            return;
        }
        var outBuf = new List<float>((int)(_filtered.Count / _step) + 2);
        while (_pos + 1 < _filtered.Count)
        {
            int i = (int)_pos;
            float frac = (float)(_pos - i);
            outBuf.Add(_filtered[i] + (_filtered[i + 1] - _filtered[i]) * frac);
            _pos += _step;
        }
        int drop = Math.Min((int)_pos, _filtered.Count);
        _filtered.RemoveRange(0, drop);
        _pos -= drop;
        if (outBuf.Count > 0) emit(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(outBuf));
    }
}

/// <summary>Energy-based voice activity detection on 16 kHz mono audio. Used to skip transcription of
/// silence (whisper tends to invent words for silence) and to trim leading and trailing silence.</summary>
public static class EnergyVad
{
    public const int FrameSamples = 480;            // 30 ms
    public const float MinSpeechDbfs = -45f;        // absolute floor for speech
    public const float AboveNoiseDb = 10f;          // and this far above the noise floor
    public const int MinSpeechFrames = 5;           // 150 ms of speech in total
    public const int PadFrames = 10;                // keep 300 ms around speech

    /// <summary>Returns the sample range that contains speech, or null when there is none.</summary>
    public static (int Start, int Length)? FindSpeech(ReadOnlySpan<float> audio)
    {
        int frames = audio.Length / FrameSamples;
        if (frames == 0) return null;
        var db = new float[frames];
        for (int f = 0; f < frames; f++)
        {
            double e = 0;
            var s = audio.Slice(f * FrameSamples, FrameSamples);
            foreach (var x in s) e += x * x;
            db[f] = (float)(10 * Math.Log10(e / FrameSamples + 1e-12));
        }
        var sorted = (float[])db.Clone();
        Array.Sort(sorted);
        float noise = sorted[frames / 10];
        float threshold = Math.Max(MinSpeechDbfs, noise + AboveNoiseDb);
        int first = -1, last = -1, count = 0;
        for (int f = 0; f < frames; f++)
        {
            if (db[f] < threshold) continue;
            count++;
            if (first < 0) first = f;
            last = f;
        }
        if (count < MinSpeechFrames) return null;
        int a = Math.Max(0, first - PadFrames) * FrameSamples;
        int b = Math.Min(audio.Length, (last + 1 + PadFrames) * FrameSamples);
        return (a, b - a);
    }
}
