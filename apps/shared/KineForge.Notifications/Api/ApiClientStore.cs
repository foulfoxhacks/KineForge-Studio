// SPDX-License-Identifier: Apache-2.0
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using KineForge.Spatial.Contracts;

namespace KineForge.Notifications.Api;

/// <summary>Encrypts data at rest. The default uses Windows DPAPI for the current user.</summary>
public interface ISecretProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] protectedData);
}

public sealed class DpapiProtector : ISecretProtector
{
    // Fixed application entropy: another program running as the same user must also know it.
    private static readonly byte[] Entropy = "KineForge.Spatial.LocalApi.v1"u8.ToArray();
    public byte[] Protect(byte[] plain) => ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
    public byte[] Unprotect(byte[] data) => ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
}

/// <summary>A paired client as the settings UI shows it. Never contains the token.</summary>
public sealed record PairedClient(string ClientId, string Name, IReadOnlyList<string> Scopes, DateTimeOffset Paired, DateTimeOffset? LastSeen);

/// <summary>Paired local API clients. Each client has its own random 256-bit token, shown to the client
/// once at pairing. Only a salted SHA-256 of the token is kept, and the whole file is DPAPI protected
/// (CurrentUser). Revoking removes the client; its token stops working immediately.</summary>
public sealed class ApiClientStore
{
    private sealed record Entry(string ClientId, string Name, List<string> Scopes, string Salt, string Hash,
        DateTimeOffset Paired, DateTimeOffset? LastSeen);

    private readonly string _file;
    private readonly ISecretProtector _protector;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _clients = new(StringComparer.Ordinal);

    public const string FileName = "spatial-api-clients.bin";
    public const int MaxClients = 64;

    public ApiClientStore(string dataDirectory, ISecretProtector? protector = null, TimeProvider? time = null)
    {
        _file = Path.Combine(dataDirectory, FileName);
        _protector = protector ?? new DpapiProtector();
        _time = time ?? TimeProvider.System;
        Load();
    }

    public string FilePath => _file;

    public IReadOnlyList<PairedClient> Clients
    {
        get
        {
            lock (_gate)
                return _clients.Values.Select(e => new PairedClient(e.ClientId, e.Name, e.Scopes.ToArray(), e.Paired, e.LastSeen)).ToArray();
        }
    }

    /// <summary>Adds a client and returns its token. The token is not stored and cannot be recovered.</summary>
    public (ApiClient Client, string Token) Add(string name, IEnumerable<string> scopes)
    {
        var token = Base64Url(RandomNumberGenerator.GetBytes(32));
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var salt = RandomNumberGenerator.GetBytes(16);
        var scopeList = scopes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
        lock (_gate)
        {
            if (_clients.Count >= MaxClients) throw new InvalidOperationException("too many paired clients; revoke one first");
            _clients[id] = new Entry(id, name, scopeList, Convert.ToBase64String(salt), Convert.ToBase64String(Hash(salt, token)),
                _time.GetUtcNow(), null);
            Save();
        }
        return (new ApiClient(id, name, scopeList.ToHashSet(StringComparer.Ordinal)), token);
    }

    /// <summary>Returns the client when the token matches, else null. Constant time in the token.</summary>
    public ApiClient? Verify(string clientId, string token)
    {
        lock (_gate)
        {
            if (!_clients.TryGetValue(clientId, out var e)) return null;
            var expected = Convert.FromBase64String(e.Hash);
            var actual = Hash(Convert.FromBase64String(e.Salt), token);
            if (!CryptographicOperations.FixedTimeEquals(expected, actual)) return null;
            _clients[clientId] = e with { LastSeen = _time.GetUtcNow() };
            return new ApiClient(e.ClientId, e.Name, e.Scopes.ToHashSet(StringComparer.Ordinal));
        }
    }

    public bool Contains(string clientId) { lock (_gate) return _clients.ContainsKey(clientId); }

    /// <summary>Removes a client. Returns false when it was not paired.</summary>
    public bool Revoke(string clientId)
    {
        lock (_gate)
        {
            if (!_clients.Remove(clientId)) return false;
            Save();
            return true;
        }
    }

    private static byte[] Hash(byte[] salt, string token)
    {
        var t = Encoding.UTF8.GetBytes(token);
        var buf = new byte[salt.Length + t.Length];
        salt.CopyTo(buf, 0);
        t.CopyTo(buf, salt.Length);
        return SHA256.HashData(buf);
    }

    private static string Base64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private void Load()
    {
        if (!File.Exists(_file)) return;
        var plain = _protector.Unprotect(File.ReadAllBytes(_file));   // throws if tampered or another user
        var list = JsonSerializer.Deserialize<List<Entry>>(plain) ?? new();
        foreach (var e in list.Where(e => e is not null && !string.IsNullOrEmpty(e.ClientId)).Take(MaxClients))
            _clients[e.ClientId] = e;
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        var bytes = _protector.Protect(JsonSerializer.SerializeToUtf8Bytes(_clients.Values.ToList()));
        var tmp = _file + ".tmp";
        File.WriteAllBytes(tmp, bytes);
        File.Move(tmp, _file, overwrite: true);
    }
}
