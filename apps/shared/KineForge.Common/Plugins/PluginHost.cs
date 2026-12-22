// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using KineForge.Common.Ipc;
using KineForge.Common.Model;

namespace KineForge.Common.Plugins;

/// <summary>plugin.json (schemas/plugin-manifest.schema.json).</summary>
public sealed class PluginManifest
{
    public int SchemaVersion { get; set; } = 1;
    public string Id { get; set; } = "";
    public string Name { get; set; } = "";
    public string Version { get; set; } = "";
    public string Author { get; set; } = "";
    public string Description { get; set; } = "";
    public string Kind { get; set; } = "input";
    public string Entry { get; set; } = "";
    public List<string> Permissions { get; set; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public string Directory { get; set; } = "";

    public static readonly Dictionary<string, string> KnownPermissions = new()
    {
        ["pose.read"] = "Read the live skeleton (joint positions and rotations)",
        ["observations.submit"] = "Send tracking data for body joints into the engine",
        ["log.write"] = "Write messages to the KineForge log",
    };
    public static readonly string[] Kinds = { "input", "output", "estimation", "pose", "diagnostics", "ui" };

    private static readonly JsonSerializerOptions Opts = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

    public static PluginManifest Load(string pluginDir)
    {
        var path = Path.Combine(pluginDir, "plugin.json");
        var m = JsonSerializer.Deserialize<PluginManifest>(File.ReadAllText(path), Opts)
                ?? throw new InvalidDataException("Empty manifest");
        m.Directory = Path.GetFullPath(pluginDir);
        var errors = m.Validate();
        if (errors.Count > 0) throw new InvalidDataException(string.Join("; ", errors));
        return m;
    }

    public List<string> Validate()
    {
        var e = new List<string>();
        if (SchemaVersion != 1) e.Add("unsupported schemaVersion");
        if (!Regex.IsMatch(Id, @"^[a-z0-9][a-z0-9.\-]{2,63}$")) e.Add("id must be 3-64 chars of a-z 0-9 . -");
        if (string.IsNullOrWhiteSpace(Name) || Name.Length > 64) e.Add("name required (max 64)");
        if (!Kinds.Contains(Kind)) e.Add("unknown kind " + Kind);
        if (string.IsNullOrWhiteSpace(Entry) || Path.IsPathRooted(Entry) || Entry.Contains("..") || !Entry.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            e.Add("entry must be a relative .exe inside the plugin folder");
        foreach (var p in Permissions) if (!KnownPermissions.ContainsKey(p)) e.Add("unknown permission " + p);
        return e;
    }

    public string EntryPath => Path.GetFullPath(Path.Combine(Directory, Entry));
}

/// <summary>
/// Runs a plugin out of process and brokers every request through explicit, user-granted
/// permissions. Plugins never get the engine pipe or shared memory directly; they run in a
/// Job Object (memory cap, no child processes, killed with KineForge).
/// </summary>
public sealed class PluginInstance : IDisposable
{
    public PluginManifest Manifest { get; }
    public IReadOnlySet<string> Granted { get; }
    public bool Running => _proc is { HasExited: false };
    public string LastMessage { get; private set; } = "";
    public List<string> Log { get; } = new();
    public long Requests, Denied;

    private readonly EngineClient _engine;
    private readonly PoseReader _pose = new();
    private Process? _proc;
    private IntPtr _job;
    private CancellationTokenSource? _cts;
    private readonly string _pipeName = "KineForge.Plugin." + Guid.NewGuid().ToString("N");

    public PluginInstance(PluginManifest m, IEnumerable<string> grants, EngineClient engine)
    {
        Manifest = m;
        Granted = new HashSet<string>(grants);
        _engine = engine;
    }

    public bool MissingGrants(out List<string> missing)
    {
        missing = Manifest.Permissions.Where(p => !Granted.Contains(p)).ToList();
        return missing.Count > 0;
    }

    public void Start()
    {
        if (MissingGrants(out var missing)) throw new InvalidOperationException("Permissions not granted: " + string.Join(", ", missing));
        if (!File.Exists(Manifest.EntryPath)) throw new FileNotFoundException("Plugin entry not found", Manifest.EntryPath);
        _cts = new CancellationTokenSource();
        var server = new NamedPipeServerStream(_pipeName, PipeDirection.InOut, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 65536, 65536);
        var psi = new ProcessStartInfo(Manifest.EntryPath)
        {
            WorkingDirectory = Manifest.Directory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        psi.Environment["KF_PLUGIN_PIPE"] = _pipeName;
        psi.Environment["KF_PLUGIN_ID"] = Manifest.Id;
        _proc = Process.Start(psi) ?? throw new InvalidOperationException("Could not start plugin");
        _job = JobObject.CreateRestricted(256 * 1024 * 1024);
        if (_job != IntPtr.Zero) JobObject.Assign(_job, _proc.Handle);
        _proc.OutputDataReceived += (_, e) => { if (e.Data != null) AddLog("out: " + e.Data); };
        _proc.ErrorDataReceived += (_, e) => { if (e.Data != null) AddLog("err: " + e.Data); };
        _proc.BeginOutputReadLine();
        _proc.BeginErrorReadLine();
        _ = Task.Run(() => ServeAsync(server, _cts.Token));
        AddLog($"started pid {_proc.Id}");
    }

    private void AddLog(string s)
    {
        lock (Log) { Log.Add($"{DateTime.Now:HH:mm:ss} {s}"); if (Log.Count > 200) Log.RemoveAt(0); }
        LastMessage = s;
    }

    private async Task ServeAsync(NamedPipeServerStream pipe, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(10000);
            await pipe.WaitForConnectionAsync(cts.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8, false, 4096, true);
            var window = Stopwatch.StartNew();
            int inWindow = 0;
            while (!ct.IsCancellationRequested && pipe.IsConnected)
            {
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (line.Length > 16384) { AddLog("request too large - disconnected"); break; }
                if (window.ElapsedMilliseconds > 1000) { window.Restart(); inWindow = 0; }
                if (++inWindow > 300) { Interlocked.Increment(ref Denied); continue; }   // rate limit
                Interlocked.Increment(ref Requests);
                JsonObject reply;
                try { reply = await HandleAsync(JsonNode.Parse(line) as JsonObject ?? new JsonObject()); }
                catch (Exception e) { reply = new JsonObject { ["ok"] = false, ["error"] = e.Message }; }
                var bytes = Encoding.UTF8.GetBytes(reply.ToJsonString() + "\n");
                await pipe.WriteAsync(bytes, ct);
            }
        }
        catch (OperationCanceledException) { }
        catch (IOException) { }
        finally { pipe.Dispose(); }
    }

    /// <summary>Permission-checked request handling (public for tests).</summary>
    public async Task<JsonObject> HandleAsync(JsonObject req)
    {
        string cmd = req["cmd"]?.GetValue<string>() ?? "";
        JsonObject Deny(string perm)
        {
            Interlocked.Increment(ref Denied);
            AddLog($"denied '{cmd}' (needs {perm})");
            return new JsonObject { ["ok"] = false, ["error"] = "permission denied: " + perm };
        }
        switch (cmd)
        {
            case "hello":
                return new JsonObject { ["ok"] = true, ["id"] = Manifest.Id, ["granted"] = new JsonArray(Granted.Select(g => (JsonNode)g).ToArray()) };
            case "log":
                if (!Granted.Contains("log.write")) return Deny("log.write");
                AddLog("plugin: " + Truncate(req["message"]?.GetValue<string>() ?? "", 300));
                return new JsonObject { ["ok"] = true };
            case "readPose":
            {
                if (!Granted.Contains("pose.read")) return Deny("pose.read");
                var snap = new PoseSnapshot();
                if (!_pose.TryRead(snap)) return new JsonObject { ["ok"] = false, ["error"] = "engine not running" };
                var joints = new JsonArray();
                for (int i = 0; i < Skeleton.JointCount; i++)
                {
                    var j = snap.Joints[i];
                    joints.Add(new JsonObject
                    {
                        ["name"] = Skeleton.JointNames[i], ["valid"] = j.Valid, ["confidence"] = j.Confidence,
                        ["source"] = Skeleton.Source(j.Source),
                        ["position"] = new JsonArray(j.Position.X, j.Position.Y, j.Position.Z),
                        ["rotation"] = new JsonArray(j.Rotation.W, j.Rotation.X, j.Rotation.Y, j.Rotation.Z),
                    });
                }
                return new JsonObject { ["ok"] = true, ["frame"] = snap.FrameIndex, ["simulated"] = snap.Flags.HasFlag(PoseFlags.Simulated), ["joints"] = joints };
            }
            case "submitObservation":
            {
                if (!Granted.Contains("observations.submit")) return Deny("observations.submit");
                string joint = req["joint"]?.GetValue<string>() ?? "";
                if (!Skeleton.JointNames.Contains(joint)) return new JsonObject { ["ok"] = false, ["error"] = "unknown joint" };
                var fwd = new JsonObject
                {
                    ["cmd"] = "submitObservation", ["joint"] = joint,
                    ["position"] = req["position"]?.DeepClone(), ["rotation"] = req["rotation"]?.DeepClone(),
                    ["confidence"] = req["confidence"]?.DeepClone() ?? 0.8,
                    // Plugins may only claim IMU or generic-tracker sources; never HMD/controller.
                    ["source"] = req["source"]?.GetValue<string>() == "imu" ? "imu" : "tracker",
                    ["device"] = "plugin:" + Manifest.Id,
                };
                return await _engine.CallAsync(fwd) ?? new JsonObject { ["ok"] = false, ["error"] = "engine not running" };
            }
            default:
                return new JsonObject { ["ok"] = false, ["error"] = "unknown command" };
        }
    }

    private static string Truncate(string s, int n) => s.Length <= n ? s : s[..n];

    public void Stop()
    {
        _cts?.Cancel();
        try { if (_proc is { HasExited: false }) _proc.Kill(true); } catch { }
        if (_job != IntPtr.Zero) { JobObject.Close(_job); _job = IntPtr.Zero; }
        AddLog("stopped");
    }

    public void Dispose() { Stop(); _proc?.Dispose(); _pose.Dispose(); }
}

public static class PluginCatalog
{
    public static List<(PluginManifest? manifest, string dir, string? error)> Discover(string root)
    {
        var list = new List<(PluginManifest?, string, string?)>();
        if (!Directory.Exists(root)) return list;
        foreach (var dir in Directory.GetDirectories(root))
        {
            if (!File.Exists(Path.Combine(dir, "plugin.json"))) continue;
            try { list.Add((PluginManifest.Load(dir), dir, null)); }
            catch (Exception e) { list.Add((null, dir, e.Message)); }
        }
        return list;
    }
}

internal static class JobObject
{
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimit
    {
        public long PerProcessUserTimeLimit, PerJobUserTimeLimit;
        public uint LimitFlags;
        public UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize;
        public uint ActiveProcessLimit;
        public UIntPtr Affinity;
        public uint PriorityClass, SchedulingClass;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct IoCounters { public ulong a, b, c, d, e, f; }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimit
    {
        public BasicLimit Basic;
        public IoCounters Io;
        public UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed;
    }
    private const uint KillOnJobClose = 0x2000, ActiveProcess = 0x8, ProcessMemory = 0x100;

    [DllImport("kernel32", SetLastError = true)] private static extern IntPtr CreateJobObjectW(IntPtr a, string? name);
    [DllImport("kernel32", SetLastError = true)] private static extern bool SetInformationJobObject(IntPtr job, int cls, ref ExtendedLimit info, int len);
    [DllImport("kernel32", SetLastError = true)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr proc);
    [DllImport("kernel32")] private static extern bool CloseHandle(IntPtr h);

    public static IntPtr CreateRestricted(ulong memoryBytes)
    {
        var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job == IntPtr.Zero) return job;
        var info = new ExtendedLimit
        {
            Basic = new BasicLimit { LimitFlags = KillOnJobClose | ActiveProcess | ProcessMemory, ActiveProcessLimit = 1 },
            ProcessMemoryLimit = (UIntPtr)memoryBytes,
        };
        SetInformationJobObject(job, 9 /* JobObjectExtendedLimitInformation */, ref info, Marshal.SizeOf<ExtendedLimit>());
        return job;
    }
    public static bool Assign(IntPtr job, IntPtr process) => AssignProcessToJobObject(job, process);
    public static void Close(IntPtr job) => CloseHandle(job);
}
