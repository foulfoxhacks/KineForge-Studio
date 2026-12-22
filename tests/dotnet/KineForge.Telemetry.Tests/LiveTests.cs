// SPDX-License-Identifier: Apache-2.0
// Live tests: read the real machine and print what was actually measured. They assert only what
// every supported Windows PC must provide (CPU, RAM, the test's own process) and that anything not
// measured is Unknown with a capability that says why, so they pass on machines without a GPU too.
using System.Diagnostics;
using System.Globalization;
using System.Text;
using KineForge.Spatial.Contracts;
using Xunit;
using Xunit.Abstractions;

namespace KineForge.Telemetry.Tests;

[Trait("Category", "Live")]
public class LiveTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Samples_this_pc_and_reports_what_was_read()
    {
        await using var t = new SystemTelemetry { SampleRateHz = 4 };
        int self = Environment.ProcessId;
        t.Watch(self);
        var got = new List<SystemSnapshot>();
        t.Sampled += s => { lock (got) got.Add(s); };

        await t.StartAsync(CancellationToken.None);
        Assert.True(t.IsRunning);
        Assert.True(t.Capability.IsAvailable);
        // Wait for a few samples; generous timeout because the test PC may be busy.
        Assert.True(await WaitUntil(() => { lock (got) return got.Count >= 4; }, TimeSpan.FromSeconds(20)), "no samples");
        await t.StopAsync(CancellationToken.None);
        Assert.False(t.IsRunning);
        var s = t.Latest!;
        Assert.NotNull(s);
        output.WriteLine(Describe(s));

        // Every PC: CPU and RAM are measured with the snapshot's timestamp.
        Assert.True(s.CpuPercent.Known);
        Assert.InRange(s.CpuPercent.Value!.Value, 0, 100);
        Assert.Equal(s.Timestamp, s.CpuPercent.Timestamp);
        Assert.True(s.RamTotalBytes.Known && s.RamUsedBytes.Known);
        Assert.InRange(s.RamUsedBytes.Value!.Value, 1, s.RamTotalBytes.Value!.Value);

        // The watched test process is reported with measured CPU and working set.
        var me = Assert.Single(s.Processes, p => p.ProcessId == self);
        Assert.True(me.CpuPercent.Known);
        Assert.True(me.WorkingSetBytes.Known && me.WorkingSetBytes.Value > 0);

        // Every metric family has a capability; non-available ones say why.
        foreach (var key in TelemetryCapabilities.All)
        {
            Assert.True(s.Capabilities.TryGetValue(key, out var cap), $"missing capability {key}");
            if (!cap!.IsAvailable) Assert.False(string.IsNullOrWhiteSpace(cap.Reason), key);
        }

        // Unknown is never disguised as zero: an unknown value carries no timestamp.
        foreach (var g in s.Gpus)
        {
            Assert.False(string.IsNullOrWhiteSpace(g.AdapterName));
            foreach (var m in new[] { g.VramUsedBytes, g.VramBudgetBytes, g.VramTotalBytes })
                Assert.Equal(m.Known, m.Timestamp != 0);
            Assert.Equal(g.UtilizationPercent.Known, g.UtilizationPercent.Timestamp != 0);
            if (g.UtilizationPercent.Known) Assert.InRange(g.UtilizationPercent.Value!.Value, 0, 100);
            if (g.TemperatureC.Known) Assert.InRange(g.TemperatureC.Value!.Value, 1, 150);
        }
        if (s.Capabilities[TelemetryCapabilities.GpuTemperature].IsAvailable)
            Assert.Contains(s.Gpus, g => g.TemperatureC.Known);
        else
            Assert.All(s.Gpus, g => Assert.False(g.TemperatureC.Known));
    }

    [Fact]
    public async Task Watching_a_pid_that_is_not_running_reports_nothing_for_it()
    {
        await using var t = new SystemTelemetry { SampleRateHz = 10 };
        // Pids are multiples of 4 on Windows; an odd number can never be a live process.
        t.Watch(int.MaxValue);
        await t.StartAsync(CancellationToken.None);
        await Task.Delay(300);
        await t.StopAsync(CancellationToken.None);
        Assert.DoesNotContain(t.Latest!.Processes, p => p.ProcessId == int.MaxValue);
    }

    [Fact]
    public async Task Rate_change_applies_while_running_and_stop_halts_sampling()
    {
        await using var t = new SystemTelemetry { SampleRateHz = 0.2 };
        int count = 0;
        t.Sampled += _ => Interlocked.Increment(ref count);
        await t.StartAsync(CancellationToken.None);
        Assert.True(await WaitUntil(() => Volatile.Read(ref count) >= 1, TimeSpan.FromSeconds(10)));
        // At 0.2 Hz the next sample is 5 s away; at 10 Hz eight more take under a second.
        var sw = Stopwatch.StartNew();
        int start = Volatile.Read(ref count);
        t.SampleRateHz = 10;
        Assert.True(await WaitUntil(() => Volatile.Read(ref count) >= start + 8, TimeSpan.FromSeconds(10)));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(4), $"rate change took {sw.Elapsed}");
        await t.StopAsync(CancellationToken.None);
        int after = Volatile.Read(ref count);
        await Task.Delay(400);
        Assert.Equal(after, Volatile.Read(ref count));
    }

    /// <summary>Overhead at 1 Hz and 5 Hz. Takes about a minute, so it runs only when
    /// KINEFORGE_TELEMETRY_OVERHEAD=1 (results go to the test output).</summary>
    [Fact]
    public async Task Overhead_at_1_and_5_Hz()
    {
        if (Environment.GetEnvironmentVariable("KINEFORGE_TELEMETRY_OVERHEAD") != "1")
        {
            output.WriteLine("Skipped: set KINEFORGE_TELEMETRY_OVERHEAD=1 to measure overhead.");
            return;
        }
        // TSC rate: modern x86 CPUs count cycles at the nominal clock, which Windows records as ~MHz.
        double mhz = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "~MHz", null) is int m ? m : double.NaN;
        output.WriteLine($"{Environment.ProcessorCount} logical processors, nominal {mhz} MHz");
        int seconds = int.TryParse(Environment.GetEnvironmentVariable("KINEFORGE_TELEMETRY_SECONDS"), out int sec) ? sec : 30;
        foreach (double hz in new[] { 1.0, 5.0 })
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            using var proc = Process.GetCurrentProcess();
            proc.Refresh();
            long privBefore = proc.PrivateMemorySize64;
            long managedBefore = GC.GetTotalMemory(true);

            await using var t = new SystemTelemetry { SampleRateHz = hz };
            // Stand-ins for the five KineForge processes plus the VR game: this test host and
            // five other processes of this session.
            t.Watch(Environment.ProcessId);
            foreach (var other in Process.GetProcesses()
                         .Where(p => p.SessionId == proc.SessionId && p.Id != Environment.ProcessId)
                         .OrderBy(p => p.Id).Take(5))
                t.Watch(other.Id);
            await t.StartAsync(CancellationToken.None);
            // Warm-up: JIT and the first discovery pass (resolves every process name once).
            await Task.Delay(TimeSpan.FromSeconds(5));
            var d0 = t.Diagnostics;
            await Task.Delay(TimeSpan.FromSeconds(seconds));
            var d1 = t.Diagnostics;
            var d = d1 with
            {
                Samples = d1.Samples - d0.Samples,
                SamplerCycles = d1.SamplerCycles - d0.SamplerCycles,
                SamplerCpuTime = d1.SamplerCpuTime - d0.SamplerCpuTime,
                SamplerAllocatedBytes = d1.SamplerAllocatedBytes - d0.SamplerAllocatedBytes,
            };
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"  warm-up (first 5 s, {d0.Samples} samples): {d0.SamplerCycles / (mhz * 1000.0):F1} ms CPU, {d0.SamplerAllocatedBytes / 1024} KiB allocated"));
            proc.Refresh();
            long privRunning = proc.PrivateMemorySize64;
            long managedRunning = GC.GetTotalMemory(true);
            var s = t.Latest!;
            await t.StopAsync(CancellationToken.None);

            double cycleMs = d.SamplerCycles / (mhz * 1000.0);
            double cpuPctOfOneCore = cycleMs / (seconds * 1000.0) * 100.0;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{hz} Hz over {seconds} s: {d.Samples} samples, sampler {d.SamplerCycles / Math.Max(1, d.Samples) / 1e6:F2} Mcycles/sample " +
                $"= {cycleMs / Math.Max(1, d.Samples):F3} ms CPU/sample, {cpuPctOfOneCore:F3} % of one core " +
                $"({cpuPctOfOneCore / Environment.ProcessorCount:F4} % of the machine); GetThreadTimes {d.SamplerCpuTime.TotalMilliseconds:F1} ms total; " +
                $"wall per sample (whole run) mean {d.MeanSampleMs:F2} ms max {d.MaxSampleMs:F2} ms, " +
                $"allocated {d.SamplerAllocatedBytes / Math.Max(1, d.Samples)} B/sample, " +
                $"private bytes +{(privRunning - privBefore) / 1024} KiB, managed heap +{(managedRunning - managedBefore) / 1024} KiB, " +
                $"gpus {s.Gpus.Count}, processes {s.Processes.Count}"));
        }
    }

    private static async Task<bool> WaitUntil(Func<bool> condition, TimeSpan timeout)
    {
        var sw = Stopwatch.StartNew();
        while (!condition())
        {
            if (sw.Elapsed > timeout) return false;
            await Task.Delay(25);
        }
        return true;
    }

    internal static string Describe(SystemSnapshot s)
    {
        var sb = new StringBuilder();
        var ci = CultureInfo.InvariantCulture;
        static string F<T>(Measured<T> m, Func<T, string> f) where T : struct => m.Known ? f(m.Value!.Value) : "Unknown";
        static string Mib(long b) => (b / 1048576.0).ToString("F0", CultureInfo.InvariantCulture) + " MiB";
        sb.AppendLine(ci, $"CPU {F(s.CpuPercent, v => v.ToString("F1", ci) + " %")}, RAM {F(s.RamUsedBytes, Mib)} / {F(s.RamTotalBytes, Mib)}");
        foreach (var g in s.Gpus)
            sb.AppendLine(ci, $"GPU '{g.AdapterName}' luid 0x{g.AdapterLuid:X}: 3D {F(g.UtilizationPercent, v => v.ToString("F1", ci) + " %")}, " +
                $"VRAM used {F(g.VramUsedBytes, Mib)}, budget {F(g.VramBudgetBytes, Mib)}, total {F(g.VramTotalBytes, Mib)}, " +
                $"temp {F(g.TemperatureC, v => v.ToString("F1", ci) + " C")}");
        foreach (var p in s.Processes)
            sb.AppendLine(ci, $"Process {p.Name} ({p.ProcessId}): CPU {F(p.CpuPercent, v => v.ToString("F2", ci) + " %")}, " +
                $"WS {F(p.WorkingSetBytes, Mib)}, GPU dedicated {F(p.GpuDedicatedBytes, Mib)}");
        foreach (var (k, c) in s.Capabilities.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            sb.AppendLine(ci, $"  {k}: {c.State}{(c.Reason is null ? "" : " - " + c.Reason)}");
        return sb.ToString();
    }
}
