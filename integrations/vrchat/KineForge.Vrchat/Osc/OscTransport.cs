// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Net.Sockets;

namespace KineForge.Vrchat.Osc;

/// <summary>Sends encoded OSC packets. Separate from the module so tests can capture traffic.</summary>
public interface IOscSender : IDisposable
{
    Task SendAsync(byte[] packet, string host, int port, CancellationToken ct);
}

/// <summary>UDP sender. Uses an ephemeral local port chosen by the OS and never reads from it.</summary>
public sealed class UdpOscSender : IOscSender
{
    readonly Socket _socket = new(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);

    public async Task SendAsync(byte[] packet, string host, int port, CancellationToken ct)
    {
        if (!IPAddress.TryParse(host, out var ip))
        {
            var addresses = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            ip = addresses.FirstOrDefault() ?? throw new SocketException((int)SocketError.HostNotFound);
        }
        await _socket.SendToAsync(packet, SocketFlags.None, new IPEndPoint(ip, port), ct).ConfigureAwait(false);
    }

    public void Dispose() => _socket.Dispose();
}

/// <summary>Receives OSC on a loopback UDP port chosen by the OS (never 9001, which VRChat sends to
/// by default and other apps often hold). The port is advertised through OSCQuery so VRChat finds it.</summary>
public sealed class OscUdpReceiver : IDisposable
{
    readonly UdpClient _udp;
    readonly CancellationTokenSource _cts = new();
    readonly Task _loop;

    public int Port { get; }
    public event Action<OscMessage, IPEndPoint>? MessageReceived;

    public OscUdpReceiver(IPAddress bindAddress)
    {
        _udp = new UdpClient(new IPEndPoint(bindAddress, 0));
        Port = ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        _loop = Task.Run(LoopAsync);
    }

    async Task LoopAsync()
    {
        var buffer = new List<OscMessage>();
        while (!_cts.IsCancellationRequested)
        {
            UdpReceiveResult r;
            try { r = await _udp.ReceiveAsync(_cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { break; }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { continue; } // ICMP port unreachable etc.
            buffer.Clear();
            if (!OscCodec.TryDecode(r.Buffer, buffer)) continue;
            foreach (var m in buffer)
            {
                try { MessageReceived?.Invoke(m, r.RemoteEndPoint); } catch { /* a handler must not kill the receiver */ }
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _udp.Dispose();
        try { _loop.Wait(TimeSpan.FromSeconds(1)); } catch { }
        _cts.Dispose();
    }
}
