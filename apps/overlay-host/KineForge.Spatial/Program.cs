// SPDX-License-Identifier: Apache-2.0
// KineForge.Spatial.exe — per-user SteamVR overlay host. Started and stopped by Studio; never starts SteamVR.
//   --check   prints what this machine supports (SteamVR, D3D11, capture) as JSON and exits.
using System.Text.Json.Nodes;
using KineForge.Spatial.Host;

namespace KineForge.Spatial;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Contains("--check")) { Console.WriteLine(Check().ToJsonString()); return 0; }
        KineForge.Common.CrashLog.Install("spatial");
        using var single = new Mutex(true, @"Local\KineForge.Spatial.Instance", out bool first);
        if (!first) { Log.Info("Another KineForge Spatial is already running for this user; exiting."); return 2; }
        using var cts = new CancellationTokenSource();
        using var host = new SpatialHost();
        host.ShutdownRequested += cts.Cancel;
        try { host.Services.StartAsync(host.Settings.LocalApiEnabled, host.Settings.LocalApiPort, cts.Token).GetAwaiter().GetResult(); }
        catch (Exception e) { Log.Error("Starting notifications/telemetry failed: " + e.Message); }
        var pipe = new ControlPipe(host);
        var pipeTask = Task.Run(() => pipe.RunAsync(cts.Token));
        Log.Info($"KineForge Spatial {typeof(Program).Assembly.GetName().Version} started");
        try { host.Run(cts.Token); }
        catch (Exception e) { Log.Error("Host stopped on an unexpected error: " + e); return 1; }
        finally
        {
            cts.Cancel();
            try { pipeTask.Wait(2000); } catch (AggregateException) { }
            try { host.Services.DisposeAsync().AsTask().Wait(3000); } catch (AggregateException) { }
            Log.Info("KineForge Spatial stopped");
        }
        return 0;
    }

    private static JsonObject Check()
    {
        var o = new JsonObject();
        try { o["steamvrInstalled"] = Valve.VR.OpenVR.IsRuntimeInstalled(); o["hmdPresent"] = Valve.VR.OpenVR.IsHmdPresent(); }
        catch (DllNotFoundException) { o["steamvrInstalled"] = false; o["error"] = "openvr_api.dll missing"; }
        try { o["windowsGraphicsCapture"] = Windows.Graphics.Capture.GraphicsCaptureSession.IsSupported(); }
        catch (Exception e) when (e is TypeLoadException or System.Runtime.InteropServices.COMException) { o["windowsGraphicsCapture"] = false; }
        try { using var g = Gfx.GraphicsDevice.Create(-1); o["d3d11Adapter"] = g.AdapterName; }
        catch (Exception e) { o["d3d11Adapter"] = null; o["d3d11Error"] = e.Message; }
        return o;
    }
}
