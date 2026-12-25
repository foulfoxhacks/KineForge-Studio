// SPDX-License-Identifier: Apache-2.0
using System.Diagnostics;
using System.IO.MemoryMappedFiles;
using System.Numerics;
using KineForge.Common.Model;

namespace KineForge.Common.Ipc;

/// <summary>
/// Reads the engine's pose shared memory ("Local\KineForge.Pose.v1") with the seqlock
/// protocol documented in schemas/ipc-protocol.md. Thread-safe for a single reader.
/// </summary>
public sealed class PoseReader : IDisposable
{
    public const string MapName = @"Local\KineForge.Pose.v1";
    public const uint Magic = 0x5053464B;
    public const int Size = 1024;

    private MemoryMappedFile? _map;
    private MemoryMappedViewAccessor? _view;
    private readonly byte[] _buf = new byte[Size];
    private long _nextOpenTicks;

    public bool IsOpen => _view != null;

    private bool EnsureOpen()
    {
        if (_view != null) return true;
        if (!OperatingSystem.IsWindows()) return false;   // named shared memory is Windows-only
        if (Environment.TickCount64 < _nextOpenTicks) return false;
        _nextOpenTicks = Environment.TickCount64 + 1000;
        try
        {
            _map = MemoryMappedFile.OpenExisting(MapName, MemoryMappedFileRights.Read);
            _view = _map.CreateViewAccessor(0, Size, MemoryMappedFileAccess.Read);
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    /// <summary>Copies a consistent snapshot into <paramref name="snap"/>. False if unavailable.</summary>
    public bool TryRead(PoseSnapshot snap)
    {
        if (!EnsureOpen()) return false;
        var v = _view!;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            uint s1 = v.ReadUInt32(8);
            if ((s1 & 1) != 0) { Thread.SpinWait(20); continue; }
            Interlocked.MemoryBarrier();
            v.ReadArray(0, _buf, 0, Size);
            Interlocked.MemoryBarrier();
            uint s2 = v.ReadUInt32(8);
            if (s1 != s2) continue;
            return Parse(_buf, snap);
        }
        return false;
    }

    public static bool Parse(ReadOnlySpan<byte> b, PoseSnapshot s)
    {
        if (BitConverter.ToUInt32(b[..4]) != Magic) return false;
        if (BitConverter.ToUInt32(b.Slice(4, 4)) != 1) return false;
        int n = (int)Math.Min(BitConverter.ToUInt32(b.Slice(12, 4)), (uint)Skeleton.JointCount);
        s.FrameIndex = BitConverter.ToUInt64(b.Slice(16, 8));
        s.TimestampNs = BitConverter.ToUInt64(b.Slice(24, 8));
        s.State = (EngineState)BitConverter.ToUInt32(b.Slice(32, 4));
        s.Pose = (int)BitConverter.ToUInt32(b.Slice(36, 4));
        s.PoseConfidence = BitConverter.ToSingle(b.Slice(40, 4));
        s.EngineHz = BitConverter.ToSingle(b.Slice(44, 4));
        s.EstimateMs = BitConverter.ToSingle(b.Slice(48, 4));
        s.PipelineLatencyMs = BitConverter.ToSingle(b.Slice(52, 4));
        s.Flags = (PoseFlags)BitConverter.ToUInt32(b.Slice(56, 4));
        s.SteamVrMask = BitConverter.ToUInt32(b.Slice(60, 4));
        s.HeartbeatNs = BitConverter.ToUInt64(b.Slice(64, 8));
        s.OscPacketsPerSecond = BitConverter.ToSingle(b.Slice(72, 4));
        s.LostJoints = BitConverter.ToUInt32(b.Slice(76, 4));
        s.DriverHeartbeat = BitConverter.ToUInt32(b.Slice(80, 4));
        s.DriverTrackers = BitConverter.ToUInt32(b.Slice(84, 4));
        for (int j = 0; j < n; j++)
        {
            var r = b.Slice(128 + 36 * j, 36);
            ref var js = ref s.Joints[j];
            js.Position = new Vector3(F(r, 0), F(r, 4), F(r, 8));
            js.Rotation = new Quaternion(F(r, 16), F(r, 20), F(r, 24), F(r, 12));   // (x,y,z,w)
            js.Confidence = F(r, 28);
            js.Source = r[32];
            js.Valid = r[33] != 0;
        }
        return true;
    }

    private static float F(ReadOnlySpan<byte> r, int o) => BitConverter.ToSingle(r.Slice(o, 4));

    /// <summary>Engine heartbeat age, using the same QueryPerformanceCounter clock as the engine.</summary>
    public static double AgeMs(ulong ns)
    {
        if (ns == 0) return double.PositiveInfinity;
        long ts = Stopwatch.GetTimestamp();
        double nowNs = (double)(ts / Stopwatch.Frequency) * 1e9 + (double)(ts % Stopwatch.Frequency) * 1e9 / Stopwatch.Frequency;
        return (nowNs - ns) / 1e6;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _map?.Dispose();
        _view = null; _map = null;
    }
}
