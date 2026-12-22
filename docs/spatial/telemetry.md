# KineForge Spatial: system telemetry

Module: `apps/shared/KineForge.Telemetry` (`SystemTelemetry`, implements `ISystemTelemetry` from
`KineForge.Spatial.Contracts/Telemetry.cs`). Requirements PERF-01, PERF-03 (data side), PERF-05
(inputs) and PERF-06. Compositor timing and device batteries are not part of this module; the
Spatial host provides them from OpenVR through `IVrTelemetry`.

Windows only. Uses documented Windows APIs through the project's own P/Invoke (kernel32, pdh, dxgi,
gdi32). No third-party packages, no vendor SDKs, no drivers, no WMI.

## Sampling

- One background thread samples only between `StartAsync` and `StopAsync`. Nothing runs otherwise.
- `SampleRateHz` defaults to 1 Hz and is clamped to 0.2–10 Hz (NaN or infinity mean 1 Hz). A change
  applies right away: the wait for the next sample is recomputed.
- Every value in a snapshot is a `Measured<T>` stamped with the snapshot's monotonic timestamp
  (`MonoTime`, Stopwatch ticks). A value that was not measured is `Measured<T>.Unknown`: null value,
  timestamp 0. It is never 0.
- `Latest` keeps the last snapshot after Stop. Judge freshness by its timestamp.
- `Sampled` is raised on the sampler thread. A subscriber that throws is logged with `Trace` and does
  not stop sampling.
- The sampler thread runs at normal priority. A below-normal thread was starved for up to 17 s on a
  saturated PC during testing, and an overloaded PC is exactly when the performance panel matters.
  A sample costs 1–4 ms of CPU (see Overhead).
- Rate counters are primed at Start, so the first snapshot already has CPU and GPU utilization.

## Metrics

| Metric | Source API | Updated | Unknown when |
|---|---|---|---|
| `CpuPercent` (system) | `GetSystemTimes`: busy = (kernel + user − idle) / (kernel + user) since the previous sample | every sample | the call fails; the interval is zero or negative |
| `RamTotalBytes` | `GlobalMemoryStatusEx.ullTotalPhys` | every sample | the call fails |
| `RamUsedBytes` | `ullTotalPhys − ullAvailPhys` (same call) | every sample | the call fails |
| `Gpus[]` list | DXGI `CreateDXGIFactory1` → `EnumAdapters1` → `GetDesc1`; software adapters (Basic Render Driver) are skipped | enumerated at Start and again when `IDXGIFactory1::IsCurrent` turns false | (empty list when there is no hardware adapter) |
| `AdapterLuid` | `DXGI_ADAPTER_DESC1.AdapterLuid` as `(HighPart << 32) | LowPart` | — | — |
| `UtilizationPercent` (3D) | PDH `\GPU Engine(*)\Utilization Percentage`. For each 3D engine (`engtype_3D`) of the adapter's LUID, the process instances are summed; the busiest 3D engine is the adapter's value, capped at 100. This is how Task Manager computes "3D". | every sample | the counter set is missing (needs a WDDM 2.x driver), collection failed, or no 3D engine instance of that LUID is in the sample |
| `VramUsedBytes` | PDH `\GPU Adapter Memory(*)\Dedicated Usage` for the adapter's LUID: dedicated memory in use by all processes | every sample | the counter set is missing or has no instance for the LUID |
| `VramBudgetBytes` | `IDXGIAdapter3::QueryVideoMemoryInfo(0, LOCAL).Budget`: the OS's video memory budget for *this* process on the local segment | every sample | `IDXGIAdapter3` is unavailable, the call fails, or the budget is 0 |
| `VramTotalBytes` | `DXGI_ADAPTER_DESC1.DedicatedVideoMemory` | at enumeration | the driver reports 0 |
| `TemperatureC` | `D3DKMTQueryAdapterInfo(KMTQAITYPE_ADAPTERPERFDATA)` → `D3DKMT_ADAPTER_PERFDATA.Temperature` (tenths of °C). Documented WDDM 2.4 interface, vendor-neutral, the same data Task Manager shows. | every sample | the adapter cannot be opened by LUID, the driver rejects the query (then it is not retried until the adapters are enumerated again), or it reports 0 or more than 150 °C |
| `Processes[]` | KineForge processes by executable name (`KineForge`, `KineForge.Engine`, `KineForge.Vision`, `KineForge.Presence`, `KineForge.Spatial`) plus pids passed to `Watch` | list every 2 s, and at once after `Watch`; values every sample | — |
| `ProcessUsage.CpuPercent` | `GetProcessTimes` (kernel + user) delta ÷ (wall delta × logical processors): share of the whole machine, the same scale as Task Manager's Processes tab | every sample | the process cannot be opened (access denied, protected process) or the call fails |
| `ProcessUsage.WorkingSetBytes` | `GetProcessMemoryInfo.WorkingSetSize` | every sample | the process cannot be opened with `PROCESS_VM_READ`, or the call fails |
| `ProcessUsage.GpuDedicatedBytes` | PDH `\GPU Process Memory(*)\Dedicated Usage`, summed over the adapters the pid appears on | every sample | the counter set is missing, or it has no instance for the pid (a process that never used the GPU has none) |

### Notes on interpretation

- **VRAM total vs. budget.** `DedicatedVideoMemory` excludes memory the firmware or driver reserves:
  on the GTX 1660 Ti it reads 5966 MiB, while nvidia-smi says 6144 MiB. On an integrated GPU
  (Intel UHD 630 here) the dedicated memory is a small carve-out (128 MiB). Its local segment
  budget (7450 MiB) is shared system memory, so the budget can be larger than the total.
- **Budget is per process.** DXGI reports the budget the OS gives the *calling* process. It is a
  useful ceiling for a game, but it is not "free VRAM".
- **Temperature.** Reported only where the display driver fills WDDM adapter perf data. On this PC
  the NVIDIA driver does (41.5–42 °C at idle, matching nvidia-smi) and the Intel driver does not.
  The `gpu.temperature` capability is Available when at least one adapter reports it. Its reason
  names the adapters that do not.
- **Processes.** A pid whose process exits is removed and also dropped from the watch list, because
  its number may be reused. Each tracked process keeps an open handle, so a reused pid is never
  confused with the old process. The host is expected to `Watch` the VR game's pid, for example
  OpenVR's scene application. A process that cannot be opened is listed with an empty name and
  Unknown values, and the `processes` capability says how many.
- **Process discovery** uses `EnumProcesses` (~0.2 ms) and resolves executable names
  (`QueryFullProcessImageName`) only for pids not seen before. The name cache drops pids that
  disappear and is rebuilt every 60 s. A Toolhelp snapshot was measured at 17–23 ms of CPU per call
  on this PC (~425 processes), so it is not used.
- PDH wildcard counters are opened once per Start and reused. Instances of processes that start
  later do show up (verified with a child process that created a D3D11 device after Start). The
  formatted-array buffer is native memory that only grows.

## Capabilities

`SystemSnapshot.Capabilities` has one entry per metric family (keys in `TelemetryCapabilities`):

| Key | Available when | Otherwise |
|---|---|---|
| `cpu` | `GetSystemTimes` works | Failed with the Win32 error |
| `memory` | `GlobalMemoryStatusEx` works | Failed with the Win32 error |
| `processes` | discovery works (the reason counts processes that could not be opened) | Failed with the error |
| `gpu.adapters` | DXGI lists at least one hardware adapter | Unavailable (no hardware adapter), Failed (DXGI error) |
| `gpu.utilization` | GPU Engine instances were read | Unsupported (counter set missing), Failed (collection error), Unavailable (no instances) |
| `gpu.vram` | GPU Adapter Memory instances were read | as above |
| `gpu.processMemory` | GPU Process Memory instances were read | as above |
| `gpu.temperature` | at least one adapter reports a temperature | Unsupported, with the reason for every adapter |

The module's own `Capability` is Unavailable ("Not started" / "Stopped") outside Start/Stop, and
Available while running. It becomes Failed if a sample throws unexpectedly; the next good sample
restores it.

## Overhead

Measured on the target PC: Intel 6-core / 12-thread laptop CPU at a nominal 2592 MHz, 16 GB RAM,
GTX 1660 Ti plus UHD 630, Windows 11 26300, ~425 processes, 379 GPU Engine instances. The test was
`Overhead_at_1_and_5_Hz` (`KINEFORGE_TELEMETRY_OVERHEAD=1`), which tracks 6 processes. CPU is counted
with `QueryThreadCycleTime` on the sampler thread over 30 s, after a 5 s warm-up. While it ran,
other builds kept the machine at 44–100 % CPU, so the wall times include preemption.

| Rate | CPU per sample | Share of one core | Share of the machine | Managed allocation | Wall per sample (mean / max) |
|---|---|---|---|---|---|
| 1 Hz | 3.8 ms | 0.38 % | 0.032 % | 2.1 KB/sample | 18 ms / 216 ms |
| 5 Hz | 1.7 ms | 0.84 % | 0.070 % | 1.9 KB/sample | 2.0 ms / 14.5 ms |

- Steady-state cost is about 1.2 ms per sample: PDH collect 0.63 ms, formatting the GPU Engine array
  0.34 ms, the rest in microseconds. On top of that comes about 5 ms per 2-second discovery pass, mostly
  name lookups of new pids; the builds running during the test started many short-lived processes.
  That is why a 1 Hz sample costs more on average than a 5 Hz one.
- Warm-up (JIT, plus resolving every process name once) costs about 50 ms of CPU in the first 5 s.
- Memory: private bytes moved by about ±1–2 MiB, within the noise of the test process. The managed
  heap did not grow.
- GPU Engine instance count grows with the number of processes using the GPU, and PDH collect cost
  grows with it.

## Tests

`tests/dotnet/KineForge.Telemetry.Tests`:

- Instance-name parsing, LUID layout, malformed names.
- 3D engine aggregation, capping at 100, per-process and per-adapter memory, and Unknown when nothing
  was reported.
- CPU math edge cases, rate clamping, KineForge name matching, capability states.
- Live tests on this PC (`Category=Live`): the full snapshot is printed in the test output, checked
  against the rules (CPU, RAM and the watched test process measured; Unknown never carries a
  timestamp; every family has a capability with a reason when not available). Also covered: a
  watched pid that is not running, and a rate change while running.
- Overhead test (opt-in, above).

Cross-check at test time: GTX 1660 Ti VRAM used 177 MiB (module) vs. 175 MiB (`Get-Counter`) vs.
171 MiB (nvidia-smi). Temperature 41.6 °C vs. 41.5 °C (nvidia-smi). CPU 100 % vs. 100 %
(`\Processor(_Total)\% Processor Time`).

## Limitations

- No per-process GPU utilization. Only the adapter 3D figure is in the contract, though the engine
  counter carries per-process data.
- Utilization covers the 3D engine only. Compute, copy and video engines are not reported.
- VRAM figures are dedicated memory only. Shared GPU memory is not reported.
- Temperature depends on the driver filling WDDM perf data. Intel's driver on this PC does not.
- Processes running as another user, or protected processes (some anti-cheat), may not open:
  their values are Unknown.
- The contract comment on `ISystemTelemetry.Latest` says sampling runs "while something is
  subscribed or polling". This implementation samples while the module is started. The host
  controls that with Start/Stop.
