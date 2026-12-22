// SPDX-License-Identifier: Apache-2.0
using System.Numerics;

namespace KineForge.Common.Model;

/// <summary>Mirror of engine/skeleton/skeleton.hpp. Order and values are part of IPC v1.</summary>
public static class Skeleton
{
    public static readonly string[] JointNames =
    {
        "Head", "Neck", "UpperChest", "Chest", "Hips",
        "LeftShoulder", "LeftElbow", "LeftHand",
        "RightShoulder", "RightElbow", "RightHand",
        "LeftKnee", "LeftAnkle", "LeftFoot",
        "RightKnee", "RightAnkle", "RightFoot",
    };
    public const int JointCount = 17;
    public const int Hips = 4, Chest = 3, Head = 0;

    public static readonly int[] Parent = { 1, 2, 3, 4, -1, 2, 5, 6, 2, 8, 9, 4, 11, 12, 4, 14, 15 };

    public static readonly string[] SourceNames =
        { "None", "Estimated", "HMD", "Controller", "Tracker", "IMU", "Camera", "Fused", "Simulated", "Predicted", "Reconstructed" };

    public static readonly string[] PoseNames =
    {
        "Unknown", "Standing", "Walking", "Running", "Crouching", "Squatting", "Kneeling", "Sitting",
        "Cross-legged", "Reclining", "Lying (back)", "Lying (stomach)", "Lying (left side)", "Lying (right side)", "Custom", "Jumping"
    };

    public static readonly string[] TrackableJoints =
        { "Hips", "Chest", "UpperChest", "LeftAnkle", "RightAnkle", "LeftFoot", "RightFoot", "LeftKnee", "RightKnee", "LeftElbow", "RightElbow", "LeftShoulder", "RightShoulder", "Head" };

    public static string Source(int s) => s >= 0 && s < SourceNames.Length ? SourceNames[s] : "?";
    public static string Pose(int p) => p >= 0 && p < PoseNames.Length ? PoseNames[p] : "?";
}

public struct JointSample
{
    public Vector3 Position;
    public Quaternion Rotation;
    public float Confidence;
    public byte Source;
    public bool Valid;
}

public enum EngineState : uint { Stopped = 0, Running = 1, Simulation = 2, Replay = 3, NoInput = 4 }

[Flags]
public enum PoseFlags : uint { Simulated = 1, HmdValid = 2, Calibrated = 4, CameraActive = 8, OpenVr = 16 }

public sealed class PoseSnapshot
{
    public ulong FrameIndex;
    public ulong TimestampNs;
    public EngineState State;
    public int Pose;
    public float PoseConfidence;
    public float EngineHz;
    public float EstimateMs;
    public float PipelineLatencyMs;
    public PoseFlags Flags;
    public uint SteamVrMask;
    public ulong HeartbeatNs;
    public float OscPacketsPerSecond;
    public uint LostJoints;
    public uint DriverHeartbeat;
    public uint DriverTrackers;
    public JointSample[] Joints = new JointSample[Skeleton.JointCount];
}
