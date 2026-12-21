using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using NUnit.Framework;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The C# client against the real server binary over real UDP, through a delaying, lossy
    /// transport. Explicit: it needs <c>server/target/release/lsk-server</c> built
    /// (<c>cargo build --release -p lsk-server</c>) and takes twenty seconds. Run it by hand before
    /// merging; the in-process tests are the everyday gate.
    /// </summary>
    [Explicit("Needs the release server binary and 20 s of real time")]
    public class RealServerTests {
        /// <summary>Holds datagrams back both ways (a delay with jitter) and loses some.</summary>
        sealed class DelayedTransport : INetworkTransport {
            readonly INetworkTransport _inner;
            readonly double _delay, _jitter;
            readonly float _loss;
            readonly System.Random _random = new(5);
            readonly Stopwatch _clock = Stopwatch.StartNew();
            readonly List<(double at, byte[] bytes)> _out = new(), _in = new();
            readonly byte[] _buffer = new byte[NetworkLink.UdpReceiveBuffer];

            public DelayedTransport(INetworkTransport inner, double delaySeconds, double jitterSeconds, float loss) {
                _inner = inner;
                _delay = delaySeconds;
                _jitter = jitterSeconds;
                _loss = loss;
            }

            public bool HasFailed => _inner.HasFailed;

            double When() => _clock.Elapsed.TotalSeconds + _delay / 2 + _random.NextDouble() * _jitter;

            public void Send(byte[] data, int length) {
                if (_random.NextDouble() < _loss) return;
                _out.Add((When(), data.AsSpan(0, length).ToArray()));
                Pump();
            }

            public int Receive(byte[] buffer) {
                Pump();
                int length;
                while ((length = _inner.Receive(_buffer)) > 0) {
                    if (_random.NextDouble() < _loss) continue;
                    _in.Add((When(), _buffer.AsSpan(0, length).ToArray()));
                }
                double now = _clock.Elapsed.TotalSeconds;
                for (int i = 0; i < _in.Count; i++) {
                    if (_in[i].at > now) continue;
                    byte[] bytes = _in[i].bytes;
                    _in.RemoveAt(i);
                    bytes.CopyTo(buffer, 0);
                    return bytes.Length;
                }
                return 0;
            }

            void Pump() {
                double now = _clock.Elapsed.TotalSeconds;
                for (int i = 0; i < _out.Count;) {
                    if (_out[i].at > now) {
                        i++;
                        continue;
                    }
                    _inner.Send(_out[i].bytes, _out[i].bytes.Length);
                    _out.RemoveAt(i);
                }
            }

            public void Dispose() => _inner.Dispose();
        }

        static int FreeUdpPort() {
            using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)socket.LocalEndPoint).Port;
        }

        [Test]
        public void RaceClientAgainstTheRealServer() {
            string binary = Path.GetFullPath("../server/target/release/lsk-server.exe");
            if (!File.Exists(binary)) Assert.Ignore($"{binary} is missing: cargo build --release -p lsk-server in server/");
            int port = FreeUdpPort();
            var log = new StringBuilder();
            using var server = new Process {
                StartInfo = new ProcessStartInfo(binary, $"--udp-port {port} --web-port 0") {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
                },
            };
            server.OutputDataReceived += (_, e) => {
                lock (log) log.AppendLine(e.Data);
            };
            server.ErrorDataReceived += (_, e) => {
                lock (log) log.AppendLine(e.Data);
            };
            server.Start();
            server.BeginOutputReadLine();
            server.BeginErrorReadLine();
            var links = new List<NetworkLink>();
            var races = new List<RaceClient>();
            try {
                Thread.Sleep(500);
                for (int i = 0; i < 2; i++) {
                    var race = new RaceClient(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
                    race.Connect(0xABC00 + (uint)i);
                    races.Add(race);
                    links.Add(new NetworkLink(new DelayedTransport(new UdpTransport("127.0.0.1", port), 0.1, 0.02, 0.05f)) { Race = race });
                }
                var input = new byte[DemoInput.Size];
                var clock = Stopwatch.StartNew();
                double last = 0;
                uint frame = 0;
                while (clock.Elapsed.TotalSeconds < 20) {
                    double now = clock.Elapsed.TotalSeconds;
                    float dt = (float)(now - last);
                    last = now;
                    frame++;
                    for (int i = 0; i < 2; i++) {
                        links[i].Receive();
                        HarnessInput.Busy(i, frame).CopyTo(input, 0);
                        races[i].SetInput(input);
                        races[i].Update(dt);
                        links[i].Flush();
                    }
                    Thread.Sleep(5);
                }
                for (int i = 0; i < 2; i++) {
                    NetworkStats stats = races[i].Stats;
                    TestContext.WriteLine($"client {i}: {races[i].State}, snapshots {stats.Snapshots}, corrections {stats.Corrections}, round trip {stats.RoundTripMs:0} ms, lead {stats.Lead}");
                    Assert.That(races[i].State, Is.EqualTo(NetworkState.Connected), $"client {i}");
                    Assert.That(stats.Snapshots, Is.EqualTo(1), $"client {i} was sent its world again");
                }
            } finally {
                foreach (NetworkLink link in links) link.Dispose();
                foreach (RaceClient race in races) race.Dispose();
                if (!server.HasExited) server.Kill();
                server.WaitForExit(2000);
            }
            string output;
            lock (log) output = log.ToString();
            TestContext.WriteLine(output);
            Assert.That(output, Does.Not.Contain("differed"), "the server found a client's world wrong");
            Assert.That(output, Does.Contain("Players: 2"));
        }
    }
}
