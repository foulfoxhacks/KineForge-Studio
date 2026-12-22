// SPDX-License-Identifier: Apache-2.0
// CAP-02, 03, 06, 08, 09, 10: Windows Graphics Capture of one window or display into a GPU texture.
// Frames are polled on the host's main thread (newest wins); nothing is read back to the CPU.
// Protected content stays protected: WGC returns black for it and we never try to work around that.
using System.Runtime.InteropServices;
using KineForge.Spatial.Core;
using Vortice.Direct3D11;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace KineForge.Spatial.Capture;

internal sealed unsafe class WgcCapture : IDisposable
{
    private static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    private static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    private static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");
    private static readonly Guid IID_ID3D11Texture2D = new("6F15AAF2-D208-4E89-9AB4-489535D34F9C");

    [DllImport("d3d11.dll")] private static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _ctx;
    private readonly IDirect3DDevice _winrtDevice;
    private GraphicsCaptureItem? _item;
    private Direct3D11CaptureFramePool? _pool;
    private GraphicsCaptureSession? _session;
    private SizeInt32 _poolSize;
    private ID3D11Texture2D? _texture;
    private bool _closed;

    public LiveSource Source { get; }
    public CaptureMetrics Metrics { get; } = new();
    public FramePacer Pacer { get; } = new();
    /// <summary>The latest accepted frame, owned by this object. Valid until the next Poll or Dispose.</summary>
    public ID3D11Texture2D? Texture => _texture;
    public int Width { get; private set; }
    public int Height { get; private set; }
    public long FrameCounter { get; private set; }
    /// <summary>Set when the source closed or the capture failed; the surface then shows a reselect state.</summary>
    public string? Problem { get; private set; }

    public static bool IsSupported => GraphicsCaptureSession.IsSupported();

    public WgcCapture(ID3D11Device device, LiveSource source, bool showCursor)
    {
        _device = device; _ctx = device.ImmediateContext; Source = source;
        using var dxgi = device.QueryInterface<Vortice.DXGI.IDXGIDevice>();
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi.NativePointer, out var inspectable));
        _winrtDevice = MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        Marshal.Release(inspectable);

        _item = CreateItem(source) ?? throw new InvalidOperationException("This source cannot be captured.");
        _item.Closed += (_, _) => { _closed = true; };
        _poolSize = _item.Size;
        _pool = Direct3D11CaptureFramePool.CreateFreeThreaded(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, _poolSize);
        _session = _pool.CreateCaptureSession(_item);
        _session.IsCursorCaptureEnabled = showCursor;
        _session.StartCapture();
    }

    private static GraphicsCaptureItem? CreateItem(LiveSource s)
    {
        var factory = ActivationFactory.Get("Windows.Graphics.Capture.GraphicsCaptureItem");
        IntPtr interop;
        var iidInterop = IID_IGraphicsCaptureItemInterop;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(factory.ThisPtr, in iidInterop, out interop));
        try
        {
            var iid = IID_IGraphicsCaptureItem;
            IntPtr result = IntPtr.Zero;
            void** vtbl = *(void***)interop;
            // IGraphicsCaptureItemInterop: [3] CreateForWindow, [4] CreateForMonitor.
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtbl[s.Kind == SourceKind.Display ? 4 : 3];
            int hr = fn(interop, (IntPtr)s.Handle, &iid, &result);
            if (hr < 0 || result == IntPtr.Zero) return null;
            var item = GraphicsCaptureItem.FromAbi(result);
            Marshal.Release(result);
            return item;
        }
        finally { Marshal.Release(interop); }
    }

    /// <summary>Takes the newest frame if the pacer wants one. Returns true when Texture changed.</summary>
    public bool Poll(double now, SurfaceCapture policy)
    {
        if (_pool is null || Problem is not null) return false;
        if (_closed) { Problem = "The window was closed."; return false; }
        Direct3D11CaptureFrame? newest = null;
        try
        {
            // Drain: keep only the newest frame (no queueing, no added latency).
            while (_pool.TryGetNextFrame() is { } f) { newest?.Dispose(); newest = f; Metrics.FramesArrived++; }
            if (newest is null) return false;
            if (!Pacer.Accept(now, policy)) { Metrics.FramesDropped++; return false; }

            var size = newest.ContentSize;
            if (size.Width != _poolSize.Width || size.Height != _poolSize.Height)
            {
                // CAP-04: window resized. Recreate the pool; this frame still has the old layout.
                _poolSize = size;
                _pool.Recreate(_winrtDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, size);
            }
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            using var src = TextureOf(newest.Surface);
            var d = src.Description;
            int w = Math.Min((int)d.Width, size.Width), h = Math.Min((int)d.Height, size.Height);
            if (w <= 0 || h <= 0) return false;
            if (_texture is null || Width != w || Height != h)
            {
                _texture?.Dispose();
                _texture = _device.CreateTexture2D(new Texture2DDescription
                {
                    Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1, Format = Vortice.DXGI.Format.B8G8R8A8_UNorm,
                    SampleDescription = new Vortice.DXGI.SampleDescription(1, 0), Usage = ResourceUsage.Default,
                    BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget, MiscFlags = ResourceOptionFlags.Shared,
                });
                Width = w; Height = h;
                Metrics.TextureBytes = TextureBudget.Bytes(w, h);
            }
            // Frame textures can be larger than the content (pool not yet recreated): copy the content only.
            _ctx.CopySubresourceRegion(_texture, 0, 0, 0, 0, src, 0, new Vortice.Mathematics.Box(0, 0, 0, w, h, 1));
            Metrics.CopyMs.Add(System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds);
            // SystemRelativeTime is QPC time of the frame: its age is real capture latency.
            Metrics.FrameAgeMs.Add((System.Diagnostics.Stopwatch.GetTimestamp() - newest.SystemRelativeTime.Ticks * (System.Diagnostics.Stopwatch.Frequency / (double)TimeSpan.TicksPerSecond)) * 1000.0 / System.Diagnostics.Stopwatch.Frequency);
            Metrics.FramesAccepted++;
            FrameCounter++;
            return true;
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or ObjectDisposedException)
        {
            // CAP-09: device lost, window gone, pool invalid. Stop cleanly; the surface asks to reselect.
            Metrics.Errors++; Metrics.LastError = e.Message;
            Problem = "Capture stopped: " + e.Message;
            return false;
        }
        finally { newest?.Dispose(); }
    }

    private static ID3D11Texture2D TextureOf(IDirect3DSurface surface)
    {
        var obj = ((IWinRTObject)surface).NativeObject;
        var iidAccess = IID_IDirect3DDxgiInterfaceAccess;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(obj.ThisPtr, in iidAccess, out var access));
        try
        {
            var iid = IID_ID3D11Texture2D;
            IntPtr tex = IntPtr.Zero;
            var fn = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)(*(void***)access)[3];
            Marshal.ThrowExceptionForHR(fn(access, &iid, &tex));
            return new ID3D11Texture2D(tex);
        }
        finally { Marshal.Release(access); }
    }

    public void Dispose()
    {
        try { _session?.Dispose(); } catch (Exception) { }
        try { _pool?.Dispose(); } catch (Exception) { }
        _session = null; _pool = null; _item = null;
        _texture?.Dispose(); _texture = null;
        (_winrtDevice as IDisposable)?.Dispose();
    }
}
