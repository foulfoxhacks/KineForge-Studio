// SPDX-License-Identifier: Apache-2.0
// One PDH query holding the GPU counter sets as wildcard counters. Opened once per Start and reused
// for every sample; the formatted-array buffer is native memory that only grows.
using KineForge.Telemetry.Native;

namespace KineForge.Telemetry;

internal sealed unsafe class PdhWildcardQuery : IDisposable
{
    public const string EnginePath = @"\GPU Engine(*)\Utilization Percentage";
    public const string ProcessMemoryPath = @"\GPU Process Memory(*)\Dedicated Usage";
    public const string AdapterMemoryPath = @"\GPU Adapter Memory(*)\Dedicated Usage";

    private nint _query;
    private nint _engine, _processMemory, _adapterMemory;
    private void* _buffer;
    private uint _bufferSize;

    /// <summary>Null when the query opened; otherwise why not.</summary>
    public string? OpenError { get; }
    public string? EngineError { get; }
    public string? ProcessMemoryError { get; }
    public string? AdapterMemoryError { get; }
    public bool IsOpen => _query != 0;

    public PdhWildcardQuery()
    {
        uint rc = Pdh.PdhOpenQuery(null, 0, out _query);
        if (rc != Pdh.ERROR_SUCCESS)
        {
            _query = 0;
            OpenError = $"PdhOpenQuery failed (0x{rc:X8})";
            return;
        }
        EngineError = Add(EnginePath, out _engine);
        ProcessMemoryError = Add(ProcessMemoryPath, out _processMemory);
        AdapterMemoryError = Add(AdapterMemoryPath, out _adapterMemory);
    }

    private string? Add(string path, out nint counter)
    {
        uint rc = Pdh.PdhAddEnglishCounter(_query, path, 0, out counter);
        if (rc == Pdh.ERROR_SUCCESS) return null;
        counter = 0;
        // PDH_CSTATUS_NO_OBJECT (0xC0000BB8) / NO_COUNTER: the GPU counter sets need a WDDM 2.x driver.
        return $"Performance counter {path} is not available (PDH 0x{rc:X8})";
    }

    public bool HasEngine => _engine != 0;
    public bool HasProcessMemory => _processMemory != 0;
    public bool HasAdapterMemory => _adapterMemory != 0;

    /// <summary>Collects all counters of the query. Returns the PDH status.</summary>
    public uint Collect() => _query == 0 ? uint.MaxValue : Pdh.PdhCollectQueryData(_query);

    public void ReadInto(GpuCounterAggregator agg)
    {
        if (_engine != 0)
            Read(_engine, Pdh.PDH_FMT_DOUBLE | Pdh.PDH_FMT_NOCAP100, agg, Kind.Engine);
        if (_processMemory != 0)
            Read(_processMemory, Pdh.PDH_FMT_LARGE, agg, Kind.ProcessMemory);
        if (_adapterMemory != 0)
            Read(_adapterMemory, Pdh.PDH_FMT_LARGE, agg, Kind.AdapterMemory);
    }

    private enum Kind { Engine, ProcessMemory, AdapterMemory }

    private void Read(nint counter, uint format, GpuCounterAggregator agg, Kind kind)
    {
        uint count = 0;
        for (int attempt = 0; attempt < 4; attempt++)
        {
            uint size = _bufferSize;
            uint rc = Pdh.PdhGetFormattedCounterArray(counter, format, ref size, out count, _buffer);
            if (rc == Pdh.PDH_MORE_DATA)
            {
                // Grow with headroom so instance churn does not reallocate every sample.
                uint newSize = Math.Max(size + size / 4, 16 * 1024);
                _buffer = System.Runtime.InteropServices.NativeMemory.Realloc(_buffer, newSize);
                _bufferSize = newSize;
                continue;
            }
            if (rc != Pdh.ERROR_SUCCESS) return; // e.g. first sample of a rate counter: no data yet
            break;
        }
        if (_buffer == null) return;

        var items = (Pdh.PDH_FMT_COUNTERVALUE_ITEM_W*)_buffer;
        for (uint i = 0; i < count; i++)
        {
            ref var item = ref items[i];
            uint status = item.FmtValue.CStatus;
            if (status != Pdh.PDH_CSTATUS_VALID_DATA && status != Pdh.PDH_CSTATUS_NEW_DATA) continue;
            var name = new ReadOnlySpan<char>(item.szName, NulLength(item.szName));
            switch (kind)
            {
                case Kind.Engine: agg.AddEngine(name, item.FmtValue.doubleValue); break;
                case Kind.ProcessMemory: agg.AddProcessMemory(name, item.FmtValue.largeValue); break;
                case Kind.AdapterMemory: agg.AddAdapterMemory(name, item.FmtValue.largeValue); break;
            }
        }
    }

    private static int NulLength(char* s)
    {
        if (s == null) return 0;
        int n = 0;
        while (n < 1024 && s[n] != '\0') n++;
        return n;
    }

    public void Dispose()
    {
        if (_query != 0) { Pdh.PdhCloseQuery(_query); _query = 0; }
        _engine = _processMemory = _adapterMemory = 0;
        if (_buffer != null) { System.Runtime.InteropServices.NativeMemory.Free(_buffer); _buffer = null; _bufferSize = 0; }
    }
}
