// SPDX-License-Identifier: Apache-2.0
// KB-05..08. Implemented by apps/speech-host (local whisper.cpp worker).
// Nothing is recorded or transcribed before the user starts it; raw audio is never kept.
namespace KineForge.Spatial.Contracts;

public sealed record MicrophoneInfo(string Id, string Name, bool IsDefault);

public sealed record SpeechModelInfo(
    string Id, string DisplayName, string Languages, long SizeBytes, string Sha256, string License,
    bool Installed, string? DownloadUrl);

public enum SpeechState { Idle, Loading, Listening, Transcribing, Error }

public sealed record SpeechOptions(string MicrophoneId, string ModelId, string? Language, bool UseVad, bool PreferGpu);

public sealed record Transcript(string Text, bool Final, string? Language, long Timestamp);

public interface ISpeechProvider : ISpatialModule
{
    IReadOnlyList<MicrophoneInfo> Microphones { get; }
    IReadOnlyList<SpeechModelInfo> Models { get; }
    SpeechState State { get; }
    string? LastError { get; }
    event Action<SpeechState>? StateChanged;
    event Action<Transcript>? TranscriptReceived;

    /// <summary>Downloads a model and verifies its SHA-256 before it can be used.</summary>
    Task<CommandResult> InstallModelAsync(string modelId, IProgress<double>? progress, CancellationToken ct);
    Task<CommandResult> RemoveModelAsync(string modelId);

    /// <summary>Starts listening (push-to-talk or manual). Text is only previewed; sending is the caller's
    /// explicit decision.</summary>
    Task<CommandResult> StartAsync(SpeechOptions options, CancellationToken ct);
    /// <summary>Stops listening and returns the final transcript.</summary>
    new Task<CommandResult> StopAsync(CancellationToken ct);   // stops dictation; the module itself stops through ISpatialModule.StopAsync
    Task CancelAsync();
}
