// SPDX-License-Identifier: Apache-2.0
// CAP-03: one D3D11 device, created on the adapter SteamVR renders with, shared by capture and overlays.
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace KineForge.Spatial.Gfx;

internal sealed class GraphicsDevice : IDisposable
{
    public ID3D11Device Device { get; }
    public ID3D11DeviceContext Context { get; }
    public string AdapterName { get; }
    public long AdapterLuid { get; }

    private GraphicsDevice(ID3D11Device device, ID3D11DeviceContext ctx, string name, long luid)
    {
        Device = device; Context = ctx; AdapterName = name; AdapterLuid = luid;
        // Capture objects may touch the device from WinRT threads; serialize access in the driver too.
        using var mt = device.QueryInterfaceOrNull<ID3D11Multithread>();
        mt?.SetMultithreadProtected(true);
    }

    /// <summary>Creates the device on DXGI adapter <paramref name="adapterIndex"/> (from
    /// IVRSystem::GetDXGIOutputInfo), or the default adapter when it is negative.</summary>
    public static GraphicsDevice Create(int adapterIndex)
    {
        using var factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        IDXGIAdapter1? adapter = null;
        if (adapterIndex >= 0 && factory.EnumAdapters1((uint)adapterIndex, out var a).Success) adapter = a;
        adapter ??= factory.EnumAdapters1(0, out var first).Success ? first : throw new InvalidOperationException("No graphics adapter found");
        var desc = adapter.Description1;
        FeatureLevel[] levels = [FeatureLevel.Level_11_1, FeatureLevel.Level_11_0];
        var hr = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, DeviceCreationFlags.BgraSupport, levels, out ID3D11Device? device, out ID3D11DeviceContext? ctx);
        adapter.Dispose();
        if (hr.Failure || device is null || ctx is null) throw new InvalidOperationException($"Direct3D 11 device creation failed: {hr}");
        return new GraphicsDevice(device, ctx, desc.Description, (long)desc.Luid.HighPart << 32 | desc.Luid.LowPart);
    }

    /// <summary>BGRA texture that can be shown as an overlay and written by CopyResource or UpdateSubresource.</summary>
    public ID3D11Texture2D CreateOverlayTexture(int width, int height) =>
        Device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)width, Height = (uint)height, MipLevels = 1, ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget,
            CPUAccessFlags = CpuAccessFlags.None, MiscFlags = ResourceOptionFlags.Shared,
        });

    /// <summary>Copies a texture to a CPU-readable one and returns its BGRA pixels (tests and diagnostics only;
    /// the normal path never reads back).</summary>
    public byte[] ReadBack(ID3D11Texture2D tex, out int width, out int height)
    {
        var d = tex.Description;
        width = (int)d.Width; height = (int)d.Height;
        using var staging = Device.CreateTexture2D(new Texture2DDescription
        {
            Width = d.Width, Height = d.Height, MipLevels = 1, ArraySize = 1, Format = d.Format,
            SampleDescription = new SampleDescription(1, 0), Usage = ResourceUsage.Staging, CPUAccessFlags = CpuAccessFlags.Read,
        });
        Context.CopyResource(staging, tex);
        var map = Context.Map(staging, 0, MapMode.Read);
        try
        {
            var bytes = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
                System.Runtime.InteropServices.Marshal.Copy(map.DataPointer + (nint)(y * map.RowPitch), bytes, y * width * 4, width * 4);
            return bytes;
        }
        finally { Context.Unmap(staging, 0); }
    }

    public void Dispose()
    {
        Context.ClearState();
        Context.Flush();
        Context.Dispose();
        Device.Dispose();
    }
}
