// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;
using NAudio.CoreAudioApi;

namespace KineForge.Speech;

/// <summary>Lists active WASAPI capture endpoints. Enumeration does not open a stream: nothing is recorded.</summary>
public static class Microphones
{
    /// <summary>Id that means "the Windows default communications/console microphone at start time".</summary>
    public const string DefaultId = "default";

    public static IReadOnlyList<MicrophoneInfo> List()
    {
        if (!OperatingSystem.IsWindows()) return [];
        try
        {
            using var en = new MMDeviceEnumerator();
            string? defId = null;
            if (en.TryGetDefaultAudioEndpoint(DataFlow.Capture, Role.Console, out var def))
                using (def) defId = def.ID;
            var list = new List<MicrophoneInfo>();
            foreach (var d in en.EnumerateAudioEndPoints(DataFlow.Capture, DeviceState.Active))
                using (d) list.Add(new MicrophoneInfo(d.ID, d.FriendlyName, d.ID == defId));
            return list;
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return [];   // audio service not running
        }
    }
}
