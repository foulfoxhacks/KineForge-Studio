// SPDX-License-Identifier: Apache-2.0
namespace KineForge.Notifications.Api;

/// <summary>A client asking to be paired. The UI shows it and calls
/// <see cref="LocalApiServer.ApprovePairing"/> or <see cref="LocalApiServer.DenyPairing"/>.
/// Nothing approves a pairing automatically.</summary>
public sealed class PairingRequest
{
    internal PairingRequest(string id, string clientName, IReadOnlyList<string> scopes, DateTimeOffset received)
    {
        Id = id;
        ClientName = clientName;
        RequestedScopes = scopes;
        Received = received;
    }

    public string Id { get; }
    /// <summary>Name the client gave itself. Not verified: any local program can claim any name.</summary>
    public string ClientName { get; }
    public IReadOnlyList<string> RequestedScopes { get; }
    public DateTimeOffset Received { get; }

    internal TaskCompletionSource<IReadOnlyList<string>?> Decision { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
}
