// SPDX-License-Identifier: Apache-2.0
using System.Runtime.InteropServices;
using KineForge.Spatial.Contracts;
using NAudio.CoreAudioApi;
using NAudio.Wave;

// WasapiCapture is marked obsolete in NAudio 3.4 in favour of WasapiRecorderBuilder. It still works and is
// the API proven over NAudio 2.x; switching needs live microphone testing, which has not been done yet.
#pragma warning disable CS0618

namespace KineForge.Speech.Worker;

/// <summary>Source of 16 kHz mono audio for a dictation session.</summary>
internal interface IAudioSource : IDisposable
{
    /// <summary>Raised on the capture thread with converted 16 kHz mono samples.</summary>
    event Action<ReadOnlySpan<float>>? Samples;
    /// <summary>Raised when capture ends; the exception is set when it ended because of an error.</summary>
    event Action<Exception?>? Stopped;
}

/// <summary>WASAPI shared-mode capture converted to 16 kHz mono in memory. Created on Start, disposed on
/// Stop/Cancel; the microphone is not opened at any other time.</summary>
internal sealed class MicCapture : IAudioSource
{
    private readonly MMDevice _device;
    private readonly WasapiCapture _capture;
    private readonly StreamingResampler _resampler;
    private readonly SampleKind _kind;
    private readonly int _channels;
    private float[] _mono = new float[4096];

    public event Action<ReadOnlySpan<float>>? Samples;
    public event Action<Exception?>? Stopped;

    public string DeviceName => _device.FriendlyName;

    private MicCapture(MMDevice device)
    {
        _device = device;
        _capture = new WasapiCapture(device, true, 50);
        var wf = _capture.WaveFormat;
        _channels = wf.Channels;
        _kind = Classify(wf);
        _resampler = new StreamingResampler(wf.SampleRate);
        _capture.DataAvailable += OnData;
        _capture.RecordingStopped += (_, e) => Stopped?.Invoke(e.Exception);
    }

    private static readonly Guid IeeeFloatSubtype = new("00000003-0000-0010-8000-00aa00389b71");

    internal static SampleKind Classify(WaveFormat wf)
    {
        bool isFloat = wf.Encoding == WaveFormatEncoding.IeeeFloat
            || (wf is WaveFormatExtensible ext && ext.SubFormat == IeeeFloatSubtype);
        if (isFloat && wf.BitsPerSample == 32) return SampleKind.Float32;
        return wf.BitsPerSample switch
        {
            16 => SampleKind.Pcm16,
            24 => SampleKind.Pcm24,
            32 => SampleKind.Pcm32,
            _ => throw new NotSupportedException($"Unsupported capture format: {wf}"),
        };
    }

    /// <summary>Opens the device. Errors are translated into a capability and a user-readable message.</summary>
    public static (IAudioSource? Capture, CapabilityState Capability, string? Error) Open(string? deviceId)
    {
        MMDevice? device = null;
        try
        {
            using var en = new MMDeviceEnumerator();
            device = string.IsNullOrEmpty(deviceId) || deviceId == Microphones.DefaultId
                ? en.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console)
                : en.GetDevice(deviceId);
            if (device.State != DeviceState.Active)
            {
                device.Dispose();
                return (null, CapabilityState.Unavailable, "The selected microphone is not connected.");
            }
            var cap = new MicCapture(device);
            cap._capture.StartRecording();
            return (cap, CapabilityState.Available, null);
        }
        catch (Exception ex) when (ex is COMException or UnauthorizedAccessException or NotSupportedException or InvalidOperationException)
        {
            device?.Dispose();
            return Classify(ex);
        }
    }

    internal static (IAudioSource?, CapabilityState, string) Classify(Exception ex)
    {
        const int E_ACCESSDENIED = unchecked((int)0x80070005);
        const int E_NOTFOUND = unchecked((int)0x80070490);
        const int AUDCLNT_E_DEVICE_INVALIDATED = unchecked((int)0x88890004);
        const int AUDCLNT_E_DEVICE_IN_USE = unchecked((int)0x8889000A);
        const int E_NOTFOUND_2 = unchecked((int)0x80070002);
        return ex.HResult switch
        {
            E_ACCESSDENIED => (null, CapabilityState.PermissionRequired,
                "Windows blocks microphone access. Turn on Settings > Privacy & security > Microphone > \"Let desktop apps access your microphone\"."),
            E_NOTFOUND or E_NOTFOUND_2 or AUDCLNT_E_DEVICE_INVALIDATED => (null, CapabilityState.Unavailable, "The selected microphone is not connected."),
            AUDCLNT_E_DEVICE_IN_USE => (null, CapabilityState.Unavailable, "The microphone is in exclusive use by another application."),
            _ when ex is UnauthorizedAccessException => (null, CapabilityState.PermissionRequired, "Windows blocks microphone access."),
            _ => (null, CapabilityState.Failed, $"Could not open the microphone: {ex.Message}"),
        };
    }

    private void OnData(object? sender, WaveInEventArgs e)
    {
        if (e.BytesRecorded == 0) return;
        int bytesPerFrame = _channels * (_kind switch { SampleKind.Pcm16 => 2, SampleKind.Pcm24 => 3, _ => 4 });
        int frames = e.BytesRecorded / bytesPerFrame;
        if (_mono.Length < frames) _mono = new float[frames];
        SampleConvert.ToMono(e.BufferSpan[..(frames * bytesPerFrame)], _kind, _channels, _mono);
        var handler = Samples;
        if (handler == null) return;
        _resampler.Process(_mono.AsSpan(0, frames), s => handler(s));
        Array.Clear(_mono, 0, frames);
    }

    public void Stop()
    {
        try { _capture.StopRecording(); } catch (COMException) { } catch (InvalidOperationException) { }
    }

    public void Dispose()
    {
        Stop();
        _capture.Dispose();
        _device.Dispose();
        Array.Clear(_mono);
    }
}
