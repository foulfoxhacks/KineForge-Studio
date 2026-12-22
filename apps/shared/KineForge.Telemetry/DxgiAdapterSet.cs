// SPDX-License-Identifier: Apache-2.0
// Hardware adapters from DXGI, with their per-process video memory budget (IDXGIAdapter3) and, where
// the driver reports it through the documented WDDM 2.4 D3DKMT adapter perf data, the temperature.
using KineForge.Telemetry.Native;

namespace KineForge.Telemetry;

internal sealed unsafe class DxgiAdapterSet : IDisposable
{
    internal sealed class Adapter
    {
        public required string Name { get; init; }
        public required long Luid { get; init; }
        public required uint VendorId { get; init; }
        public required ulong DedicatedVideoMemory { get; init; }
        public nint Adapter3;          // 0 when IDXGIAdapter3 is not available
        public uint KmtHandle;         // 0 when the adapter could not be opened through D3DKMT
        public string? TemperatureError;
        public bool TemperatureUnsupported; // the driver rejected the query; not retried until re-enumeration
    }

    private nint _factory;
    private readonly List<Adapter> _adapters = new();

    public IReadOnlyList<Adapter> Adapters => _adapters;
    public string? Error { get; private set; }

    public DxgiAdapterSet() => Enumerate();

    /// <summary>True when the adapter list changed since enumeration (hot-plug, driver update).</summary>
    public bool IsStale => _factory != 0 && !Dxgi.IsCurrent(_factory);

    public void Enumerate()
    {
        ReleaseAll();
        int hr;
        try
        {
            hr = Dxgi.CreateDXGIFactory1(Dxgi.IID_IDXGIFactory1, out _factory);
        }
        catch (DllNotFoundException)
        {
            Error = "dxgi.dll is not available";
            return;
        }
        if (hr < 0 || _factory == 0)
        {
            _factory = 0;
            Error = $"CreateDXGIFactory1 failed (0x{hr:X8})";
            return;
        }
        Error = null;

        for (uint i = 0; ; i++)
        {
            hr = Dxgi.EnumAdapters1(_factory, i, out nint adapter1);
            if (hr == Dxgi.DXGI_ERROR_NOT_FOUND || hr < 0 || adapter1 == 0) break;
            try
            {
                Dxgi.DXGI_ADAPTER_DESC1 desc;
                if (Dxgi.GetDesc1(adapter1, &desc) < 0) continue;
                if ((desc.Flags & Dxgi.DXGI_ADAPTER_FLAG_SOFTWARE) != 0) continue; // Basic Render Driver
                var a = new Adapter
                {
                    Name = new string(desc.Description).TrimEnd('\0', ' '),
                    Luid = desc.AdapterLuid.ToInt64(),
                    VendorId = desc.VendorId,
                    DedicatedVideoMemory = desc.DedicatedVideoMemory,
                };
                if (Dxgi.QueryInterface(adapter1, Dxgi.IID_IDXGIAdapter3, out nint a3) >= 0) a.Adapter3 = a3;
                OpenKmt(a, desc.AdapterLuid);
                _adapters.Add(a);
            }
            finally
            {
                Dxgi.Release(adapter1);
            }
        }
    }

    private static void OpenKmt(Adapter a, Dxgi.LUID luid)
    {
        try
        {
            var open = new D3dkmt.D3DKMT_OPENADAPTERFROMLUID { AdapterLuid = luid };
            int st = D3dkmt.D3DKMTOpenAdapterFromLuid(&open);
            if (st < 0) { a.TemperatureError = $"D3DKMTOpenAdapterFromLuid failed (NTSTATUS 0x{st:X8})"; return; }
            a.KmtHandle = open.hAdapter;
        }
        catch (EntryPointNotFoundException)
        {
            a.TemperatureError = "D3DKMT is not available on this Windows version";
        }
    }

    /// <summary>The OS video memory budget for this process on the adapter's local segment, in bytes.</summary>
    public static bool TryGetBudget(Adapter a, out long budget)
    {
        budget = 0;
        if (a.Adapter3 == 0) return false;
        Dxgi.DXGI_QUERY_VIDEO_MEMORY_INFO info;
        if (Dxgi.QueryVideoMemoryInfo(a.Adapter3, 0, Dxgi.DXGI_MEMORY_SEGMENT_GROUP_LOCAL, &info) < 0) return false;
        if (info.Budget == 0 || info.Budget > long.MaxValue) return false;
        budget = (long)info.Budget;
        return true;
    }

    /// <summary>GPU temperature in deg C from D3DKMT_ADAPTER_PERFDATA, or null with a reason.
    /// A reading of 0 means the driver does not report a temperature sensor.</summary>
    public static double? TryGetTemperature(Adapter a)
    {
        if (a.KmtHandle == 0 || a.TemperatureUnsupported) return null;
        var perf = new D3dkmt.D3DKMT_ADAPTER_PERFDATA { PhysicalAdapterIndex = 0 };
        var q = new D3dkmt.D3DKMT_QUERYADAPTERINFO
        {
            hAdapter = a.KmtHandle,
            Type = D3dkmt.KMTQAITYPE_ADAPTERPERFDATA,
            pPrivateDriverData = &perf,
            PrivateDriverDataSize = (uint)sizeof(D3dkmt.D3DKMT_ADAPTER_PERFDATA),
        };
        int st = D3dkmt.D3DKMTQueryAdapterInfo(&q);
        if (st < 0)
        {
            a.TemperatureError = $"The driver does not provide WDDM adapter perf data (D3DKMTQueryAdapterInfo NTSTATUS 0x{st:X8})";
            a.TemperatureUnsupported = true;
            return null;
        }
        // Sanity range: 0 is "not reported"; anything above 150 C is not a plausible reading.
        if (perf.Temperature == 0 || perf.Temperature > 1500)
        {
            a.TemperatureError = "The driver reports no temperature in its WDDM adapter perf data";
            return null;
        }
        a.TemperatureError = null;
        return perf.Temperature / 10.0;
    }

    private void ReleaseAll()
    {
        foreach (var a in _adapters)
        {
            if (a.Adapter3 != 0) { Dxgi.Release(a.Adapter3); a.Adapter3 = 0; }
            if (a.KmtHandle != 0)
            {
                var close = new D3dkmt.D3DKMT_CLOSEADAPTER { hAdapter = a.KmtHandle };
                D3dkmt.D3DKMTCloseAdapter(&close);
                a.KmtHandle = 0;
            }
        }
        _adapters.Clear();
        if (_factory != 0) { Dxgi.Release(_factory); _factory = 0; }
    }

    public void Dispose() => ReleaseAll();
}
