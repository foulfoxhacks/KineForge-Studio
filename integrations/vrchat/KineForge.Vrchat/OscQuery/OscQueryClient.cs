// SPDX-License-Identifier: Apache-2.0
using System.Net;
using KineForge.Spatial.Contracts;

namespace KineForge.Vrchat.OscQuery;

/// <summary>HTTP client for an OSCQuery server. Note: VRChat on Windows serves OSCQuery only to
/// applications on the same machine (vrchat-community/osc wiki).</summary>
public sealed class OscQueryClient : IDisposable
{
    readonly HttpClient _http;

    public OscQueryClient(HttpMessageHandler? handler = null)
    {
        _http = handler is null ? new HttpClient(new SocketsHttpHandler { UseProxy = false }) : new HttpClient(handler);
        _http.Timeout = TimeSpan.FromSeconds(3);
        _http.MaxResponseContentBufferSize = OscQueryDocuments.MaxDocumentBytes;
    }

    static Uri BaseUri(string host, int port) =>
        new UriBuilder("http", host.Contains(':') ? $"[{host}]" : host, port).Uri;

    public async Task<OscQueryHostInfo> GetHostInfoAsync(string host, int port, CancellationToken ct)
    {
        var json = await _http.GetStringAsync(new Uri(BaseUri(host, port), "/?HOST_INFO"), ct).ConfigureAwait(false);
        return OscQueryDocuments.ParseHostInfo(json);
    }

    /// <summary>Avatar parameters from the /avatar/parameters tree; an empty result when the server
    /// has no such node (404).</summary>
    public async Task<Dictionary<string, AvatarParameterType>> GetAvatarParametersAsync(string host, int port, CancellationToken ct)
    {
        using var response = await _http.GetAsync(new Uri(BaseUri(host, port), "/avatar/parameters"), ct).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.NoContent) return new(StringComparer.Ordinal);
        response.EnsureSuccessStatusCode();
        var json = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        return OscQueryDocuments.ExtractAvatarParameters(OscQueryDocuments.ParseNode(json));
    }

    public void Dispose() => _http.Dispose();
}
