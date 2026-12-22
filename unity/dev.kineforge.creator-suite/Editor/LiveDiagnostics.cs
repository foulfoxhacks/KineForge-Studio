// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using UnityEngine;

namespace KineForge.CreatorSuite
{
    /// <summary>
    /// Optional receiver of KineForge's generic OSC output (/kineforge/joint/&lt;Name&gt; with
    /// px py pz qw qx qy qz confidence, in bundles). Binds 127.0.0.1 only and only while started.
    /// </summary>
    public sealed class LiveDiagnostics : IDisposable
    {
        public static readonly string[] Joints =
        {
            "Head", "Neck", "UpperChest", "Chest", "Hips", "LeftShoulder", "LeftElbow", "LeftHand", "RightShoulder", "RightElbow", "RightHand",
            "LeftKnee", "LeftAnkle", "LeftFoot", "RightKnee", "RightAnkle", "RightFoot",
        };
        public static readonly int[] Parent = { 1, 2, 3, 4, -1, 2, 5, 6, 2, 8, 9, 4, 11, 12, 4, 14, 15 };

        public struct Joint { public Vector3 Position; public Quaternion Rotation; public float Confidence; public bool Valid; }

        private readonly object _lock = new object();
        private readonly Joint[] _joints = new Joint[Joints.Length];
        private UdpClient _udp;
        private Thread _thread;
        public int Port { get; private set; }
        public long Packets { get; private set; }
        public DateTime LastPacket { get; private set; }
        public bool Running => _udp != null;
        public string Error { get; private set; } = "";

        public bool Start(int port)
        {
            Stop();
            try
            {
                _udp = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
                Port = port; Error = "";
                _thread = new Thread(Loop) { IsBackground = true, Name = "KineForge diagnostics" };
                _thread.Start();
                return true;
            }
            catch (SocketException e) { Error = e.Message; _udp = null; return false; }
        }

        public void Stop()
        {
            var u = _udp; _udp = null;
            u?.Close();
            _thread = null;
        }

        public void Dispose() => Stop();

        private void Loop()
        {
            var any = new IPEndPoint(IPAddress.Any, 0);
            while (_udp != null)
            {
                try { Feed(_udp.Receive(ref any)); }
                catch (SocketException) { break; }
                catch (ObjectDisposedException) { break; }
            }
        }

        public Joint[] Snapshot() { lock (_lock) return (Joint[])_joints.Clone(); }

        /// <summary>Parses one OSC packet (message or bundle). Unknown addresses are ignored.</summary>
        public void Feed(byte[] data)
        {
            lock (_lock) { Parse(data, 0, data.Length); Packets++; LastPacket = DateTime.UtcNow; }
        }

        private void Parse(byte[] d, int off, int len)
        {
            if (len >= 16 && Str(d, off, len, out int p) == "#bundle")
            {
                int i = off + 16;   // "#bundle\0" + 8-byte time tag
                while (i + 4 <= off + len)
                {
                    int n = I32(d, i); i += 4;
                    if (n <= 0 || i + n > off + len) return;
                    Parse(d, i, n); i += n;
                }
                return;
            }
            string addr = Str(d, off, len, out int pos);
            const string prefix = "/kineforge/joint/";
            if (addr == null || !addr.StartsWith(prefix, StringComparison.Ordinal)) return;
            int j = Array.IndexOf(Joints, addr.Substring(prefix.Length));
            string tags = Str(d, pos, off + len - pos, out int args);
            if (j < 0 || tags != ",ffffffff" || args + 32 > off + len) return;
            var f = new float[8];
            for (int k = 0; k < 8; k++) f[k] = F32(d, args + 4 * k);
            // KineForge is right-handed with -Z forward; Unity is left-handed with +Z forward.
            _joints[j] = new Joint
            {
                Position = new Vector3(f[0], f[1], -f[2]),
                Rotation = new Quaternion(-f[4], -f[5], f[6], f[3]),
                Confidence = f[7], Valid = true,
            };
        }

        private static string Str(byte[] d, int off, int len, out int next)
        {
            int end = off;
            while (end < off + len && d[end] != 0) end++;
            next = off + ((end - off) / 4 + 1) * 4;
            return end >= off + len ? null : Encoding.ASCII.GetString(d, off, end - off);
        }
        private static int I32(byte[] d, int i) => (d[i] << 24) | (d[i + 1] << 16) | (d[i + 2] << 8) | d[i + 3];
        private static float F32(byte[] d, int i) => BitConverter.Int32BitsToSingle(I32(d, i));

        /// <summary>Encodes one joint message the way the engine does (for tests and the built-in demo).</summary>
        public static byte[] Encode(string joint, float[] v)
        {
            var b = new List<byte>();
            void S(string s) { b.AddRange(Encoding.ASCII.GetBytes(s)); b.Add(0); while (b.Count % 4 != 0) b.Add(0); }
            S("/kineforge/joint/" + joint);
            S(",ffffffff");
            foreach (var x in v) { int i = BitConverter.SingleToInt32Bits(x); b.Add((byte)(i >> 24)); b.Add((byte)(i >> 16)); b.Add((byte)(i >> 8)); b.Add((byte)i); }
            return b.ToArray();
        }

        public static byte[] Bundle(params byte[][] messages)
        {
            var b = new List<byte>(Encoding.ASCII.GetBytes("#bundle\0")) { 0, 0, 0, 0, 0, 0, 0, 1 };
            foreach (var m in messages) { int n = m.Length; b.Add((byte)(n >> 24)); b.Add((byte)(n >> 16)); b.Add((byte)(n >> 8)); b.Add((byte)n); b.AddRange(m); }
            return b.ToArray();
        }
    }
}
