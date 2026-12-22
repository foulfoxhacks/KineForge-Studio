// SPDX-License-Identifier: Apache-2.0
using KineForge.Vrchat.Osc;

namespace KineForge.Vrchat.Tests;

sealed class ManualTime : TimeProvider
{
    long _ticks = 1_000_000;
    public override long TimestampFrequency => 1_000_000;
    public override long GetTimestamp() => Interlocked.Read(ref _ticks);
    public void Advance(TimeSpan by) => Interlocked.Add(ref _ticks, (long)(by.TotalSeconds * TimestampFrequency));
}

sealed class CapturingSender : IOscSender
{
    public readonly List<(OscMessage Message, string Host, int Port)> Sent = [];
    public Task SendAsync(byte[] packet, string host, int port, CancellationToken ct)
    {
        lock (Sent) foreach (var m in OscCodec.Decode(packet)) Sent.Add((m, host, port));
        return Task.CompletedTask;
    }
    public List<OscMessage> Messages { get { lock (Sent) return Sent.Select(s => s.Message).ToList(); } }
    public void Dispose() { }
}

static class Samples
{
    public static string Read(string name) => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Samples", name));
}
