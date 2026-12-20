using System;
using NUnit.Framework;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The native plugin as the Editor loads it. The netcode's own behaviour is tested in Rust
    /// (<c>cargo test</c> in <c>server/</c>); these check that the binary in the package is the
    /// one this C# code was written against.
    /// </summary>
    public class NetworkTests {
        [Test]
        public void PluginMatchesTheBindings() {
            Assert.That(NetworkNative.lsk_abi_version(), Is.EqualTo(NetworkNative.AbiVersion));
            Assert.That(NetworkNative.lsk_tick_rate(), Is.EqualTo(60u));
        }

        /// <summary>
        /// The simulation's scripted run must give this exact hash on every platform, the server
        /// included (<c>lsk-server --selftest 600</c> prints it). A different number means the
        /// committed plugin was built from other simulation code than the server: rebuild it with
        /// <c>server/build-plugin.ps1</c>, and if the simulation was changed on purpose, update
        /// the number here and bump the protocol version.
        /// </summary>
        [Test]
        public void SimulationGivesTheSameResultAsTheServer() {
            Assert.That(NetworkClient.DeterminismCheck(600), Is.EqualTo(0xe966a844u));
        }

        [Test]
        public void ArenaAndBodiesAreDescribed() {
            NetworkBody[] arena = NetworkClient.ReadArena();
            Assert.That(arena, Is.Not.Empty);
            Assert.That(arena, Has.All.Matches<NetworkBody>(piece => piece.Has(NetworkBodyFlags.Static)));

            IntPtr client = NetworkNative.lsk_client_new();
            try {
                var bodies = new NetworkBody[NetworkNative.lsk_body_count()];
                Assert.That(NetworkNative.lsk_client_read_bodies(client, bodies, (uint)bodies.Length), Is.EqualTo((uint)bodies.Length));
                // Sixteen player slots, none in use before a server says so, then the props.
                for (int i = 0; i < bodies.Length; i++) {
                    Assert.That(bodies[i].Id, Is.EqualTo((uint)i));
                    Assert.That(bodies[i].Has(NetworkBodyFlags.Player), Is.EqualTo(i < 16), $"body {i}");
                    Assert.That(bodies[i].Has(NetworkBodyFlags.Active), Is.EqualTo(i >= 16), $"body {i}");
                }
                Assert.That(bodies.Length, Is.GreaterThan(16));
            } finally {
                NetworkNative.lsk_client_free(client);
            }
        }

        [Test]
        public void ConnectingAsksTheServerAndGivesUpWhenNobodyAnswers() {
            IntPtr client = NetworkNative.lsk_client_new();
            try {
                Assert.That((NetworkState)NetworkNative.lsk_client_state(client), Is.EqualTo(NetworkState.Idle));
                NetworkNative.lsk_client_connect(client, 1234);
                NetworkNative.lsk_client_update(client, 0.01f);
                Assert.That((NetworkState)NetworkNative.lsk_client_state(client), Is.EqualTo(NetworkState.Connecting));

                var buffer = new byte[NetworkNative.lsk_max_datagram()];
                uint length = NetworkNative.lsk_client_poll_send(client, buffer, (uint)buffer.Length);
                Assert.That(length, Is.EqualTo(15u), "a hello: type, magic, version, nonce, fingerprint of the world, an empty profile");
                Assert.That(buffer[0], Is.EqualTo(1));

                // Six seconds of silence, in frames short enough to count in full.
                for (int i = 0; i < 60; i++) NetworkNative.lsk_client_update(client, 0.1f);
                Assert.That((NetworkState)NetworkNative.lsk_client_state(client), Is.EqualTo(NetworkState.Disconnected));
            } finally {
                NetworkNative.lsk_client_free(client);
            }
        }
    }
}
