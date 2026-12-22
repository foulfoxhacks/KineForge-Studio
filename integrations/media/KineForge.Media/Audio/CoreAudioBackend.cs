// SPDX-License-Identifier: Apache-2.0
// Core Audio through documented COM interfaces only (MMDevice API, IAudioEndpointVolume,
// IAudioSessionManager2, IAudioSessionControl2, ISimpleAudioVolume). Changing the default endpoint
// has no documented API, so SetDefaultEndpoint reports Unsupported.
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using KineForge.Media.Audio.Interop;
using KineForge.Spatial.Contracts;

namespace KineForge.Media.Audio;

internal sealed class CoreAudioBackend : IAudioBackend
{
    // Marks volume changes made by KineForge in the system's change notifications.
    private static Guid s_eventContext = new("6E0B4B0B-2F7C-4E64-9B4C-6C2E8F2A4D11");

    private readonly object _gate = new();
    private IMMDeviceEnumerator? _enumerator;
    private NotificationSink? _sink;
    private readonly Dictionary<string, Endpoint> _endpoints = new(StringComparer.Ordinal);
    private Dictionary<string, ISimpleAudioVolume> _sessionVolumes = new(StringComparer.Ordinal);

    public event Action? Changed;

    public Capability Start()
    {
        try
        {
            var enumerator = CoreAudio.CreateEnumerator();
            var sink = new NotificationSink(() => Changed?.Invoke());
            enumerator.RegisterEndpointNotificationCallback(sink);
            lock (_gate)
            {
                _enumerator = enumerator;
                _sink = sink;
            }
            return Capability.Available;
        }
        catch (COMException ex)
        {
            return Capability.Unavailable($"Windows audio service is not available (0x{ex.HResult:X8}).");
        }
        catch (Exception ex)
        {
            return Capability.Failed($"Core Audio could not be opened: {ex.Message}");
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            foreach (var e in _endpoints.Values) e.Detach();
            _endpoints.Clear();
            _sessionVolumes = new(StringComparer.Ordinal);
            if (_enumerator is not null && _sink is not null)
            {
                try { _enumerator.UnregisterEndpointNotificationCallback(_sink); } catch { }
            }
            _enumerator = null;
            _sink = null;
        }
    }

    public void Dispose() => Stop();

    public AudioSnapshot Read()
    {
        lock (_gate)
        {
            var enumerator = _enumerator ?? throw new InvalidOperationException("Not started.");
            var endpoints = new List<AudioEndpointInfo>();
            var sessions = new List<AudioAppSession>();
            var sessionVolumes = new Dictionary<string, ISimpleAudioVolume>(StringComparer.Ordinal);
            var seen = new HashSet<string>(StringComparer.Ordinal);

            foreach (var flow in new[] { EDataFlow.eRender, EDataFlow.eCapture })
            {
                string? defaultId = null;
                if (enumerator.GetDefaultAudioEndpoint(flow, ERole.eConsole, out var def) == 0 && def is not null)
                    def.GetId(out defaultId);

                enumerator.EnumAudioEndpoints(flow, CoreAudio.DEVICE_STATE_ACTIVE, out var collection);
                collection.GetCount(out var count);
                for (uint i = 0; i < count; i++)
                {
                    try
                    {
                        collection.Item(i, out var device);
                        device.GetId(out var id);
                        seen.Add(id);
                        if (!_endpoints.TryGetValue(id, out var ep))
                        {
                            ep = new Endpoint(id, device, flow == EDataFlow.eRender ? AudioFlow.Render : AudioFlow.Capture, () => Changed?.Invoke());
                            _endpoints[id] = ep;
                        }
                        ep.Volume.GetMasterVolumeLevelScalar(out var vol);
                        ep.Volume.GetMute(out var muted);
                        endpoints.Add(new AudioEndpointInfo(id, FriendlyName(device) ?? id, ep.Flow, id == defaultId, vol, muted));
                        ep.ReadSessions(sessions, sessionVolumes);
                    }
                    catch (COMException)
                    {
                        // A device that disappears or refuses access mid-read is left out of this
                        // snapshot rather than shown with made-up values; the next refresh retries.
                    }
                }
            }

            foreach (var gone in _endpoints.Keys.Where(k => !seen.Contains(k)).ToList())
            {
                _endpoints[gone].Detach();
                _endpoints.Remove(gone);
            }
            _sessionVolumes = sessionVolumes;
            return new AudioSnapshot(endpoints, sessions);
        }
    }

    public void SetEndpointVolume(string endpointId, float volume)
    {
        lock (_gate) GetEndpoint(endpointId).Volume.SetMasterVolumeLevelScalar(volume, ref s_eventContext);
    }

    public void SetEndpointMute(string endpointId, bool muted)
    {
        lock (_gate) GetEndpoint(endpointId).Volume.SetMute(muted, ref s_eventContext);
    }

    public CommandResult SetDefaultEndpoint(string endpointId) => CommandResult.Unsupported(
        "Windows has no documented API for changing the default audio device. Change it in Windows Sound settings.");

    public void SetAppVolume(string sessionId, float volume)
    {
        lock (_gate) GetSession(sessionId).SetMasterVolume(volume, ref s_eventContext);
    }

    public void SetAppMute(string sessionId, bool muted)
    {
        lock (_gate) GetSession(sessionId).SetMute(muted, ref s_eventContext);
    }

    private Endpoint GetEndpoint(string id) =>
        _endpoints.TryGetValue(id, out var ep) ? ep : throw new KeyNotFoundException($"Audio device '{id}' is not present.");

    private ISimpleAudioVolume GetSession(string id) =>
        _sessionVolumes.TryGetValue(id, out var v) ? v : throw new KeyNotFoundException($"Audio session '{id}' is not present.");

    private static string? FriendlyName(IMMDevice device)
    {
        try
        {
            device.OpenPropertyStore(CoreAudio.STGM_READ, out var store);
            var key = CoreAudio.PKEY_Device_FriendlyName;
            store.GetValue(ref key, out var pv);
            try { return pv.AsString(); }
            finally { Ole32.PropVariantClear(ref pv); }
        }
        catch (COMException) { return null; }
    }

    /// <summary>One active endpoint: its volume interface, session manager and registered callbacks.</summary>
    private sealed class Endpoint
    {
        private readonly NotificationSink _sink;
        private IAudioSessionManager2? _sessions;

        public Endpoint(string id, IMMDevice device, AudioFlow flow, Action changed)
        {
            Id = id;
            Flow = flow;
            _sink = new NotificationSink(changed);
            Volume = CoreAudio.Activate<IAudioEndpointVolume>(device, CoreAudio.IID_IAudioEndpointVolume);
            Volume.RegisterControlChangeNotify(_sink);
            try
            {
                _sessions = CoreAudio.Activate<IAudioSessionManager2>(device, CoreAudio.IID_IAudioSessionManager2);
                // Documented requirement: enumerate once before registering for new-session notifications.
                _sessions.GetSessionEnumerator(out _);
                _sessions.RegisterSessionNotification(_sink);
            }
            catch (COMException) { _sessions = null; }
        }

        public string Id { get; }
        public AudioFlow Flow { get; }
        public IAudioEndpointVolume Volume { get; }

        public void ReadSessions(List<AudioAppSession> into, Dictionary<string, ISimpleAudioVolume> volumes)
        {
            if (_sessions is null) return;
            _sessions.GetSessionEnumerator(out var e);
            e.GetCount(out var n);
            for (var i = 0; i < n; i++)
            {
                try
                {
                    e.GetSession(i, out var control);
                    control.GetState(out var state);
                    if (state == AudioSessionState.Expired) continue;
                    control.GetSessionInstanceIdentifier(out var instanceId);
                    control.GetProcessId(out var pid);
                    var isSystem = control.IsSystemSoundsSession() == 0; // S_OK = yes, S_FALSE = no
                    var simple = (ISimpleAudioVolume)control;
                    simple.GetMasterVolume(out var vol);
                    simple.GetMute(out var muted);
                    control.GetDisplayName(out var display);
                    var processName = isSystem ? null : ProcessName((int)pid);
                    var name = Resolve(display) ?? processName ?? (isSystem ? "System sounds" : $"Process {pid}");
                    volumes[instanceId] = simple;
                    into.Add(new AudioAppSession(instanceId, Id, (int)pid, name, vol, muted, state == AudioSessionState.Active, processName));
                }
                catch (COMException) { /* session went away mid-read */ }
                // InvalidCastException (an interface the session does not offer) is deliberately not
                // caught: it is a defect or an OS change and must surface as Capability.Failed.
            }
        }

        public void Detach()
        {
            try { Volume.UnregisterControlChangeNotify(_sink); } catch { }
            try { _sessions?.UnregisterSessionNotification(_sink); } catch { }
            _sessions = null;
        }
    }

    private static string? ProcessName(int pid)
    {
        if (pid <= 0) return null;
        try
        {
            using var p = Process.GetProcessById(pid);
            return p.ProcessName;
        }
        catch { return null; }
    }

    /// <summary>Session display names may be indirect resource strings ("@%SystemRoot%\...dll,-202").</summary>
    private static string? Resolve(string? display)
    {
        if (string.IsNullOrWhiteSpace(display)) return null;
        if (!display.StartsWith('@')) return display;
        var buffer = new StringBuilder(512);
        return SHLoadIndirectString(display, buffer, (uint)buffer.Capacity, IntPtr.Zero) == 0 && buffer.Length > 0 ? buffer.ToString() : null;
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    private static extern int SHLoadIndirectString(string pszSource, StringBuilder pszOutBuf, uint cchOutBuf, IntPtr ppvReserved);

    /// <summary>Receives device, volume and new-session notifications. Callbacks only signal: Core Audio
    /// documents that callbacks must not block or call back into the API synchronously.</summary>
    [ComVisible(true)]
    [ClassInterface(ClassInterfaceType.None)]
    private sealed class NotificationSink(Action changed) : IMMNotificationClient, IAudioEndpointVolumeCallback, IAudioSessionNotification
    {
        private void Signal() { try { changed(); } catch { } }
        public void OnDeviceStateChanged(string pwstrDeviceId, uint dwNewState) => Signal();
        public void OnDeviceAdded(string pwstrDeviceId) => Signal();
        public void OnDeviceRemoved(string pwstrDeviceId) => Signal();
        public void OnDefaultDeviceChanged(EDataFlow flow, ERole role, string? pwstrDefaultDeviceId) => Signal();
        public void OnPropertyValueChanged(string pwstrDeviceId, PROPERTYKEY key) { }
        public void OnNotify(IntPtr pNotify) => Signal();
        public void OnSessionCreated(IntPtr NewSession) => Signal();
    }
}
