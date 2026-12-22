// SPDX-License-Identifier: Apache-2.0
using KineForge.Spatial.Contracts;
using Xunit;

namespace KineForge.Telemetry.Tests;

public class GpuCounterNameTests
{
    [Fact]
    public void Parses_engine_instance()
    {
        Assert.True(GpuCounterName.TryParse("pid_1234_luid_0x00000000_0x0000D1B5_phys_0_eng_3_engtype_3D", out var i));
        Assert.Equal(1234, i.ProcessId);
        Assert.Equal(0xD1B5L, i.Luid);
        Assert.Equal(0, i.PhysicalIndex);
        Assert.Equal(3, i.EngineIndex);
        Assert.True(i.Is3D);
    }

    [Theory]
    [InlineData("pid_8_luid_0x00000000_0x0000D1B5_phys_0_eng_1_engtype_Copy")]
    [InlineData("pid_8_luid_0x00000000_0x0000D1B5_phys_0_eng_5_engtype_VideoDecode")]
    [InlineData("pid_8_luid_0x00000000_0x0000D1B5_phys_0_eng_9_engtype_3D_extra")]
    [InlineData("pid_8_luid_0x00000000_0x0000D1B5_phys_0_eng_2_engtype_")]
    public void Other_engine_types_are_not_3D(string name)
    {
        Assert.True(GpuCounterName.TryParse(name, out var i));
        Assert.False(i.Is3D);
    }

    [Fact]
    public void Parses_process_memory_instance()
    {
        Assert.True(GpuCounterName.TryParse("pid_42_luid_0x00000001_0x000ABCDE_phys_1", out var i));
        Assert.Equal(42, i.ProcessId);
        Assert.Equal((1L << 32) | 0xABCDE, i.Luid);
        Assert.Equal(1, i.PhysicalIndex);
        Assert.Equal(GpuInstance.None, i.EngineIndex);
    }

    [Fact]
    public void Parses_adapter_memory_instance()
    {
        Assert.True(GpuCounterName.TryParse("luid_0x00000000_0x00012F5C_phys_0", out var i));
        Assert.Equal(GpuInstance.None, i.ProcessId);
        Assert.Equal(0x12F5CL, i.Luid);
    }

    [Fact]
    public void Luid_matches_dxgi_luid_layout_with_negative_high_part()
    {
        // DXGI LUID.HighPart is a signed LONG; the counter prints it as 8 hex digits.
        var luid = new Native.Dxgi.LUID { LowPart = 0x89ABCDEF, HighPart = -1 };
        Assert.True(GpuCounterName.TryParse("luid_0xFFFFFFFF_0x89ABCDEF_phys_0", out var i));
        Assert.Equal(luid.ToInt64(), i.Luid);
    }

    [Theory]
    [InlineData("")]
    [InlineData("_Total")]
    [InlineData("pid__luid_0x0_0x1_phys_0")]
    [InlineData("pid_12luid_0x0_0x1_phys_0")]
    [InlineData("pid_12_luid_0x0_phys_0")]
    [InlineData("pid_12_luid_0xZZ_0x1_phys_0")]
    [InlineData("pid_12_luid_0x0_0x1_phys_")]
    [InlineData("pid_12_luid_0x0_0x1_phys_0_eng_")]
    [InlineData("pid_12_luid_0x0_0x1_phys_0_eng_1")]
    [InlineData("pid_12_luid_0x0_0x1_phys_0garbage")]
    [InlineData("pid_99999999999_luid_0x0_0x1_phys_0")]
    public void Rejects_malformed_names(string name)
    {
        Assert.False(GpuCounterName.TryParse(name, out _));
    }
}

public class GpuCounterAggregatorTests
{
    private const string A = "luid_0x00000000_0x0000AAAA";
    private const string B = "luid_0x00000000_0x0000BBBB";
    private const long LuidA = 0xAAAA, LuidB = 0xBBBB;

    [Fact]
    public void Utilization_sums_processes_per_engine_and_takes_busiest_3D_engine()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddEngine($"pid_1_{A}_phys_0_eng_0_engtype_3D", 20);
        agg.AddEngine($"pid_2_{A}_phys_0_eng_0_engtype_3D", 15);
        agg.AddEngine($"pid_3_{A}_phys_0_eng_4_engtype_3D", 30);
        agg.AddEngine($"pid_1_{A}_phys_0_eng_1_engtype_Copy", 90);  // not 3D
        Assert.True(agg.EngineValid);
        Assert.Equal(35, agg.Utilization3D(LuidA)!.Value, 6);
    }

    [Fact]
    public void Utilization_is_capped_at_100()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddEngine($"pid_1_{A}_phys_0_eng_0_engtype_3D", 70);
        agg.AddEngine($"pid_2_{A}_phys_0_eng_0_engtype_3D", 60);
        Assert.Equal(100, agg.Utilization3D(LuidA));
    }

    [Fact]
    public void Adapter_without_3D_instances_is_unknown_not_zero()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddEngine($"pid_1_{A}_phys_0_eng_0_engtype_3D", 0);
        agg.AddEngine($"pid_1_{B}_phys_0_eng_1_engtype_Copy", 10);
        Assert.Equal(0, agg.Utilization3D(LuidA));   // measured idle
        Assert.Null(agg.Utilization3D(LuidB));       // nothing measured for the 3D engine
        Assert.Null(agg.Utilization3D(0x1234));
    }

    [Fact]
    public void Invalid_values_and_names_are_ignored()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddEngine($"pid_1_{A}_phys_0_eng_0_engtype_3D", double.NaN);
        agg.AddEngine($"pid_1_{A}_phys_0_eng_0_engtype_3D", -5);
        agg.AddEngine("garbage", 50);
        agg.AddEngine($"{A}_phys_0", 50);  // adapter-memory form has no engine
        Assert.False(agg.EngineValid);
        Assert.Null(agg.Utilization3D(LuidA));
    }

    [Fact]
    public void Process_memory_is_summed_across_adapters_and_missing_pid_is_unknown()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddProcessMemory($"pid_10_{A}_phys_0", 1000);
        agg.AddProcessMemory($"pid_10_{B}_phys_0", 500);
        agg.AddProcessMemory($"pid_11_{A}_phys_0", 0);
        agg.AddProcessMemory($"{A}_phys_0", 999);  // adapter form is not a process
        Assert.True(agg.ProcessMemoryValid);
        Assert.Equal(1500, agg.ProcessDedicated(10));
        Assert.Equal(0, agg.ProcessDedicated(11));
        Assert.Null(agg.ProcessDedicated(12));
    }

    [Fact]
    public void Adapter_memory_by_luid()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddAdapterMemory($"{A}_phys_0", 4096);
        agg.AddAdapterMemory($"pid_3_{A}_phys_0", 1);  // process form is not an adapter
        Assert.Equal(4096, agg.AdapterDedicatedUsed(LuidA));
        Assert.Null(agg.AdapterDedicatedUsed(LuidB));
    }

    [Fact]
    public void Begin_clears_previous_sample()
    {
        var agg = new GpuCounterAggregator();
        agg.Begin();
        agg.AddEngine($"pid_1_{A}_phys_0_eng_0_engtype_3D", 40);
        agg.AddProcessMemory($"pid_10_{A}_phys_0", 1000);
        agg.AddAdapterMemory($"{A}_phys_0", 4096);
        agg.Begin();
        Assert.False(agg.EngineValid || agg.ProcessMemoryValid || agg.AdapterMemoryValid);
        Assert.Null(agg.Utilization3D(LuidA));
        Assert.Null(agg.ProcessDedicated(10));
        Assert.Null(agg.AdapterDedicatedUsed(LuidA));
    }
}

public class CpuMathTests
{
    [Fact]
    public void System_percent_from_deltas()
    {
        // kernel includes idle: 1000 kernel (of which 600 idle) + 200 user => 600 busy of 1200
        Assert.Equal(50.0, CpuMath.SystemPercent(600, 1000, 200)!.Value, 6);
    }

    [Theory]
    [InlineData(0, 0, 0)]
    [InlineData(-1, 10, 10)]
    [InlineData(10, -10, 10)]
    public void System_percent_unknown_when_interval_is_invalid(long idle, long kernel, long user)
    {
        Assert.Null(CpuMath.SystemPercent(idle, kernel, user));
    }

    [Fact]
    public void System_percent_clamped_when_idle_exceeds_total()
    {
        Assert.Equal(0, CpuMath.SystemPercent(5000, 1000, 0));
    }

    [Fact]
    public void Process_percent_is_share_of_all_logical_processors()
    {
        // one full core of an 8-thread machine for one second = 12.5 %
        Assert.Equal(12.5, CpuMath.ProcessPercent(10_000_000, 10_000_000, 8)!.Value, 6);
        Assert.Null(CpuMath.ProcessPercent(100, 0, 8));
        Assert.Null(CpuMath.ProcessPercent(-1, 100, 8));
        Assert.Null(CpuMath.ProcessPercent(100, 100, 0));
    }
}

public class ModuleRuleTests
{
    [Theory]
    [InlineData(0.0, 0.2)]
    [InlineData(-5, 0.2)]
    [InlineData(0.2, 0.2)]
    [InlineData(5, 5)]
    [InlineData(10, 10)]
    [InlineData(60, 10)]
    [InlineData(double.NaN, 1)]
    [InlineData(double.PositiveInfinity, 1)]
    public void Rate_is_clamped(double requested, double expected)
    {
        Assert.Equal(expected, SystemTelemetry.ClampRate(requested));
        var t = new SystemTelemetry { SampleRateHz = requested };
        Assert.Equal(expected, t.SampleRateHz);
    }

    [Theory]
    [InlineData("KineForge.exe", true)]
    [InlineData("kineforge.engine.EXE", true)]
    [InlineData("KineForge.Vision.exe", true)]
    [InlineData("KineForge.Presence.exe", true)]
    [InlineData("KineForge.Spatial.exe", true)]
    [InlineData("KineForge.Studio.exe", false)]
    [InlineData("KineForgeX.exe", false)]
    [InlineData("vrserver.exe", false)]
    public void KineForge_process_names(string exe, bool expected)
    {
        Assert.Equal(expected, ProcessTracker.IsKineForge(exe));
    }

    [Fact]
    public void Not_started_module_has_no_snapshot_and_says_why()
    {
        var t = new SystemTelemetry();
        Assert.Null(t.Latest);
        Assert.False(t.IsRunning);
        Assert.Equal(CapabilityState.Unavailable, t.Capability.State);
        Assert.False(string.IsNullOrEmpty(t.Capability.Reason));
    }

    [Fact]
    public void Counter_capability_states()
    {
        Assert.Equal(CapabilityState.Failed, SystemTelemetry.CounterCap(null, null, null, true, "x").State);
        using var pdh = new PdhWildcardQuery();
        Assert.Equal(CapabilityState.Unsupported, SystemTelemetry.CounterCap(pdh, "missing", null, true, "x").State);
        Assert.Equal(CapabilityState.Failed, SystemTelemetry.CounterCap(pdh, null, "collect failed", true, "x").State);
        var none = SystemTelemetry.CounterCap(pdh, null, null, false, "no instances");
        Assert.Equal(CapabilityState.Unavailable, none.State);
        Assert.Equal("no instances", none.Reason);
        Assert.True(SystemTelemetry.CounterCap(pdh, null, null, true, "x").IsAvailable);
    }

    [Fact]
    public void Measured_unknown_is_not_zero()
    {
        var u = Measured<long>.Unknown;
        Assert.False(u.Known);
        Assert.Null(u.Value);
        Assert.True(u.IsStale(1e9));
    }
}
