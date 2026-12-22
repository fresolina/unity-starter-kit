using System;
using System.Runtime.InteropServices;
using NUnit.Framework;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// The demo's native world (<c>lsk_plugin</c>) as the Editor loads it: the binary in the
    /// package is the one this C# code was written against, and computes what the server does.
    /// The client itself is tested in <see cref="RaceClientTests"/> and the codec in
    /// <see cref="ProtocolVectorTests"/>.
    /// </summary>
    public class NetworkTests {
        [Test]
        public void PluginMatchesTheBindings() {
            Assert.That(LskDemo.LibraryAbi(), Is.EqualTo(LskDemo.AbiVersion));
            Assert.That(LskWorldApi.Instance.Abi(), Is.EqualTo(NativeWorld.AbiVersion));
            using var world = new NativeWorld(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
            NativeWorldInfo info = world.Info;
            Assert.That(info.ProtocolVersion, Is.EqualTo((uint)NetProtocol.Version));
            Assert.That(info.TickRate, Is.EqualTo(60u));
            Assert.That(info.MaxPlayers, Is.EqualTo(16u));
            Assert.That(info.InputSize, Is.EqualTo((uint)DemoInput.Size));
            NativeWorld.CheckCompatible(LskWorldApi.Instance, info);
        }

        /// <summary>The structs crossing to Rust have its sizes (asserted there at compile time).</summary>
        [Test]
        public void StructsHaveTheSizesOfTheirRustTwins() {
            Assert.That(Marshal.SizeOf<NativeWorldInfo>(), Is.EqualTo(32), "LskWorldInfo");
            Assert.That(Marshal.SizeOf<NetworkPose>(), Is.EqualTo(32), "LskPose");
            Assert.That(Marshal.SizeOf<NetworkBody>(), Is.EqualTo(52), "LskBody");
        }

        /// <summary>
        /// The library reads and writes an input only when the span is exactly the input size, so a
        /// short span is never overrun; an empty one steps the prediction with the input unchanged.
        /// </summary>
        [Test]
        public void AnInputSpanOfTheWrongLengthIsIgnored() {
            NativeWorldApi api = LskWorldApi.Instance;
            using var world = new NativeWorld(api, ReadOnlySpan<byte>.Empty);
            using var twin = new NativeWorld(api, ReadOnlySpan<byte>.Empty);
            api.SetActive(world.Handle, 0, true);
            api.SetActive(twin.Handle, 0, true);
            byte[] held = { 40, 0, 0 };
            api.SetInput(world.Handle, 0, held);
            api.SetInput(twin.Handle, 0, held);

            byte[] wrong = { 9, 9, 9, 9 };
            api.SetInput(world.Handle, 0, wrong.AsSpan(0, 2));
            api.SetInput(world.Handle, 0, wrong);
            Assert.That(api.Predict(world.Handle, 0, wrong.AsSpan(0, 2)), Is.EqualTo(0u));
            Assert.That(api.Tick(world.Handle), Is.EqualTo(0u), "nothing stepped");

            byte[] read = { 0xEE, 0xEE, 0xEE, 0xEE };
            api.GetInput(world.Handle, 0, read.AsSpan(0, 2));
            api.GetInput(world.Handle, 0, read);
            Assert.That(read, Is.EqualTo(new byte[] { 0xEE, 0xEE, 0xEE, 0xEE }), "nothing written");
            api.GetInput(world.Handle, 0, read.AsSpan(0, DemoInput.Size));
            Assert.That(read.AsSpan(0, DemoInput.Size).ToArray(), Is.EqualTo(held));

            // Empty, whatever the pointer: a step with the input held.
            uint hash = api.Predict(world.Handle, 0, held.AsSpan(held.Length));
            api.Step(twin.Handle);
            Assert.That((api.Tick(world.Handle), hash), Is.EqualTo((1u, api.SyncHash(twin.Handle))));
        }

        /// <summary>A bug in a game's rules is an exception that says where, and the end of that world only.</summary>
        [Test]
        public void AMistakeInTheLibraryIsAnException() {
            NativeWorldApi api = LsktWorldApi.Instance;
            using var world = new NativeWorld(api, new byte[] { 0, 0, 3 });
            for (int i = 0; i < 3; i++) api.Step(world.Handle);
            var mistake = Assert.Throws<NativeWorldException>(() => api.Step(world.Handle));
            Assert.That(mistake.Message, Does.Contain("testing.rs:").And.Contain("told to fail at tick 3"));
            // It is told once, and the next world is none the worse for it.
            api.ThrowIfFailed();
            using var next = new NativeWorld(api, ReadOnlySpan<byte>.Empty);
            for (int i = 0; i < 10; i++) api.Step(next.Handle);
            Assert.That(api.Tick(next.Handle), Is.EqualTo(10u));
        }

        [Test]
        public void RefusedGameDataSaysWhy() {
            var refusal = Assert.Throws<ArgumentException>(() => new NativeWorld(LsktWorldApi.Instance, new byte[4]));
            Assert.That(refusal.Message, Does.Contain("takes 3 bytes, not 4"));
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

            using var world = new NativeWorld(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
            var bodies = new NetworkBody[world.Info.BodyCount];
            Assert.That(LskDemo.ReadBodies(world.Handle, bodies), Is.EqualTo(bodies.Length));
            // Sixteen player slots, none in use before a server says so, then the props.
            for (int i = 0; i < bodies.Length; i++) {
                Assert.That(bodies[i].Id, Is.EqualTo((uint)i));
                Assert.That(bodies[i].Has(NetworkBodyFlags.Player), Is.EqualTo(i < 16), $"body {i}");
                Assert.That(bodies[i].Has(NetworkBodyFlags.Active), Is.EqualTo(i >= 16), $"body {i}");
            }
            Assert.That(bodies.Length, Is.GreaterThan(16));

            // The world interface agrees on the poses and which bodies are in the world.
            var poses = new NetworkPose[bodies.Length];
            Assert.That(LskWorldApi.Instance.ReadPoses(world.Handle, poses), Is.EqualTo(bodies.Length));
            for (int i = 0; i < bodies.Length; i++) {
                Assert.That(poses[i].Position, Is.EqualTo(bodies[i].Position), $"body {i}");
                Assert.That(poses[i].Has(NetworkPoseFlags.Active), Is.EqualTo(bodies[i].Has(NetworkBodyFlags.Active)), $"body {i}");
            }
            // A null world is no world, not a crash.
            Assert.That(LskDemo.ReadBodies(IntPtr.Zero, bodies), Is.EqualTo(0));
        }

        [Test]
        public void ConnectingAsksTheServerAndGivesUpWhenNobodyAnswers() {
            using var client = new RaceClient(LskWorldApi.Instance, ReadOnlySpan<byte>.Empty);
            Assert.That(client.State, Is.EqualTo(NetworkState.Idle));
            client.Connect(1234);
            client.Update(0.01f);
            Assert.That(client.State, Is.EqualTo(NetworkState.Connecting));

            Assert.That(client.Outgoing.TryDequeue(out byte[] buffer, out int length), Is.True);
            Assert.That(length, Is.EqualTo(15), "a hello: type, magic, version, nonce, fingerprint of the world, an empty profile");
            Assert.That(buffer[0], Is.EqualTo(NetProtocol.Hello));

            // Six seconds of silence, in frames short enough to count in full.
            for (int i = 0; i < 60; i++) client.Update(0.1f);
            Assert.That(client.State, Is.EqualTo(NetworkState.Disconnected));
        }
    }
}
