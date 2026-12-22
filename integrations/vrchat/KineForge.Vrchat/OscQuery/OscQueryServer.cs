// SPDX-License-Identifier: Apache-2.0
// Minimal OSCQuery HTTP server for KineForge's own service. It exists only so VRChat can discover
// where to send avatar data (VRChat sends to apps whose served tree contains /avatar). It listens
// on loopback, on a port the OS picks, answers GET only, and serves a fixed tree.
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace KineForge.Vrchat.OscQuery;

public sealed class OscQueryServer : IDisposable
{
    readonly TcpListener _listener;
    readonly CancellationTokenSource _cts = new();
    readonly Task _loop;
    readonly string _name;
    readonly int _oscPort;

    public int Port { get; }

    public OscQueryServer(string serviceName, int oscPort)
    {
        _name = serviceName;
        _oscPort = oscPort;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start(8);
        Port = ((IPEndPoint)_listener.LocalEndpoint).Port;
        _loop = Task.Run(AcceptLoopAsync);
    }

    public string HostInfoJson() => JsonSerializer.Serialize(new Dictionary<string, object>
    {
        ["NAME"] = _name,
        ["EXTENSIONS"] = new Dictionary<string, bool> { ["ACCESS"] = true, ["VALUE"] = false, ["DESCRIPTION"] = true },
        ["OSC_IP"] = "127.0.0.1",
        ["OSC_PORT"] = _oscPort,
        ["OSC_TRANSPORT"] = "UDP",
    });

    /// <summary>The tree: /avatar/change (VRChat sends the avatar id there) and the /avatar/parameters
    /// container, which tells VRChat that this receiver wants avatar data.</summary>
    public static string NodeJson(string path)
    {
        var change = new Dictionary<string, object> { ["FULL_PATH"] = "/avatar/change", ["TYPE"] = "s", ["ACCESS"] = 2, ["DESCRIPTION"] = "Avatar id on avatar change" };
        var parameters = new Dictionary<string, object> { ["FULL_PATH"] = "/avatar/parameters", ["ACCESS"] = 0, ["CONTENTS"] = new Dictionary<string, object>() };
        var avatar = new Dictionary<string, object> { ["FULL_PATH"] = "/avatar", ["ACCESS"] = 0, ["CONTENTS"] = new Dictionary<string, object> { ["change"] = change, ["parameters"] = parameters } };
        var root = new Dictionary<string, object> { ["FULL_PATH"] = "/", ["ACCESS"] = 0, ["CONTENTS"] = new Dictionary<string, object> { ["avatar"] = avatar } };
        object? node = path.TrimEnd('/') switch
        {
            "" => root,
            "/avatar" => avatar,
            "/avatar/change" => change,
            "/avatar/parameters" => parameters,
            _ => null,
        };
        return node is null ? "" : JsonSerializer.Serialize(node);
    }

    async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await _listener.AcceptTcpClientAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; }
            _ = Task.Run(() => HandleAsync(client));
        }
    }

    async Task HandleAsync(TcpClient client)
    {
        using var _ = client;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(_cts.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var stream = client.GetStream();
            var buffer = new byte[8192];
            int len = 0;
            while (len < buffer.Length)
            {
                int n = await stream.ReadAsync(buffer.AsMemory(len), timeout.Token).ConfigureAwait(false);
                if (n == 0) break;
                len += n;
                if (buffer.AsSpan(0, len).IndexOf("\r\n\r\n"u8) >= 0) break;
            }
            var (status, body) = Respond(Encoding.ASCII.GetString(buffer, 0, len));
            var bodyBytes = Encoding.UTF8.GetBytes(body);
            var head = $"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bodyBytes.Length}\r\nConnection: close\r\n\r\n";
            await stream.WriteAsync(Encoding.ASCII.GetBytes(head), timeout.Token).ConfigureAwait(false);
            await stream.WriteAsync(bodyBytes, timeout.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException or SocketException or ObjectDisposedException) { }
    }

    internal (string Status, string Body) Respond(string request)
    {
        int lineEnd = request.IndexOf("\r\n", StringComparison.Ordinal);
        var parts = (lineEnd < 0 ? request : request[..lineEnd]).Split(' ');
        if (parts.Length < 3 || !parts[2].StartsWith("HTTP/1.", StringComparison.Ordinal)) return ("400 Bad Request", "");
        if (parts[0] != "GET") return ("405 Method Not Allowed", "");
        var target = parts[1];
        int q = target.IndexOf('?');
        string path = Uri.UnescapeDataString(q < 0 ? target : target[..q]);
        string query = q < 0 ? "" : target[(q + 1)..];
        if (query.Split('&').Contains("HOST_INFO", StringComparer.Ordinal)) return ("200 OK", HostInfoJson());
        if (query.Length > 0) return ("204 No Content", ""); // attribute queries are not supported
        var json = NodeJson(path);
        return json.Length == 0 ? ("404 Not Found", "") : ("200 OK", json);
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        try { _loop.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _cts.Dispose();
    }
}
