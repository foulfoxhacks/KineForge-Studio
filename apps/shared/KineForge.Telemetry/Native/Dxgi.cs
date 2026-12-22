// SPDX-License-Identifier: Apache-2.0
// Minimal DXGI COM access through vtable function pointers (no interop package).
// Vtable slots follow dxgi.h / dxgi1_4.h:
//   IUnknown 0-2, IDXGIObject 3-6,
//   IDXGIFactory 7-11 (EnumAdapters 7), IDXGIFactory1 12-13 (EnumAdapters1 12, IsCurrent 13)
//   IDXGIAdapter 7-9, IDXGIAdapter1 10 (GetDesc1), IDXGIAdapter2 11, IDXGIAdapter3 12-17 (QueryVideoMemoryInfo 14)
// Gdi32 D3DKMT functions are the documented WDDM user-mode thunks (d3dkmthk.h).
using System.Runtime.InteropServices;

namespace KineForge.Telemetry.Native;

internal static unsafe partial class Dxgi
{
    public const int S_OK = 0;
    public const int DXGI_ERROR_NOT_FOUND = unchecked((int)0x887A0002);
    public const uint DXGI_ADAPTER_FLAG_SOFTWARE = 2;
    public const int DXGI_MEMORY_SEGMENT_GROUP_LOCAL = 0;

    public static readonly Guid IID_IDXGIFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    public static readonly Guid IID_IDXGIAdapter3 = new("645967A4-1392-4310-A798-8053CE3E93FD");

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID
    {
        public uint LowPart;
        public int HighPart;
        public readonly long ToInt64() => ((long)HighPart << 32) | LowPart;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_ADAPTER_DESC1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public LUID AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct DXGI_QUERY_VIDEO_MEMORY_INFO
    {
        public ulong Budget;
        public ulong CurrentUsage;
        public ulong AvailableForReservation;
        public ulong CurrentReservation;
    }

    [LibraryImport("dxgi.dll")]
    public static partial int CreateDXGIFactory1(in Guid riid, out nint factory);

    private static void** Vtbl(nint obj) => *(void***)obj;

    public static uint Release(nint obj) =>
        obj == 0 ? 0 : ((delegate* unmanaged[Stdcall]<nint, uint>)Vtbl(obj)[2])(obj);

    public static int QueryInterface(nint obj, in Guid iid, out nint result)
    {
        fixed (Guid* p = &iid)
        fixed (nint* r = &result)
            return ((delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)Vtbl(obj)[0])(obj, p, r);
    }

    public static int EnumAdapters1(nint factory, uint index, out nint adapter)
    {
        fixed (nint* r = &adapter)
            return ((delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)Vtbl(factory)[12])(factory, index, r);
    }

    public static bool IsCurrent(nint factory) =>
        ((delegate* unmanaged[Stdcall]<nint, int>)Vtbl(factory)[13])(factory) != 0;

    public static int GetDesc1(nint adapter, DXGI_ADAPTER_DESC1* desc) =>
        ((delegate* unmanaged[Stdcall]<nint, DXGI_ADAPTER_DESC1*, int>)Vtbl(adapter)[10])(adapter, desc);

    public static int QueryVideoMemoryInfo(nint adapter3, uint nodeIndex, int segmentGroup, DXGI_QUERY_VIDEO_MEMORY_INFO* info) =>
        ((delegate* unmanaged[Stdcall]<nint, uint, int, DXGI_QUERY_VIDEO_MEMORY_INFO*, int>)Vtbl(adapter3)[14])(adapter3, nodeIndex, segmentGroup, info);
}

internal static unsafe partial class D3dkmt
{
    /// <summary>KMTQUERYADAPTERINFOTYPE.KMTQAITYPE_ADAPTERPERFDATA (WDDM 2.4, Windows 10 1803+). Verified on
    /// Windows 11 26300 with a GTX 1660 Ti: 61 is KMTQAITYPE_NODEPERFDATA (56-byte struct).</summary>
    public const int KMTQAITYPE_ADAPTERPERFDATA = 62;

    [StructLayout(LayoutKind.Sequential)]
    public struct D3DKMT_OPENADAPTERFROMLUID
    {
        public Dxgi.LUID AdapterLuid;
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3DKMT_CLOSEADAPTER
    {
        public uint hAdapter;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct D3DKMT_QUERYADAPTERINFO
    {
        public uint hAdapter;
        public int Type;
        public void* pPrivateDriverData;
        public uint PrivateDriverDataSize;
    }

    /// <summary>D3DKMT_ADAPTER_PERFDATA. Temperature is in tenths of a degree Celsius.</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct D3DKMT_ADAPTER_PERFDATA
    {
        public uint PhysicalAdapterIndex;
        public ulong MemoryFrequency;
        public ulong MaxMemoryFrequency;
        public ulong MaxMemoryFrequencyOC;
        public ulong MemoryBandwidth;
        public ulong PCIEBandwidth;
        public uint FanRPM;
        public uint Power;
        public uint Temperature;
        public byte PowerStateOverride;
    }

    [LibraryImport("gdi32.dll")]
    public static partial int D3DKMTOpenAdapterFromLuid(D3DKMT_OPENADAPTERFROMLUID* args);

    [LibraryImport("gdi32.dll")]
    public static partial int D3DKMTCloseAdapter(D3DKMT_CLOSEADAPTER* args);

    [LibraryImport("gdi32.dll")]
    public static partial int D3DKMTQueryAdapterInfo(D3DKMT_QUERYADAPTERINFO* args);
}
