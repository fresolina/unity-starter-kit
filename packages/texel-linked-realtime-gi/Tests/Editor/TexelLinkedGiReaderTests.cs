using System;
using System.Collections.Generic;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Objects without texels (Docs/texel-linked-realtime-gi/design.md, Moving objects): each takes the light of the room it
    /// stands in from the probes, from both rooms on its way through an opening, and none through a shut door. Two rooms side by
    /// side with a doorway and a door (TestScene.TwoRooms).
    /// </summary>
    public class TexelLinkedGiReaderTests {
        static readonly Vector3 s_centre = new Vector3(300f, 2f, -500f);
        const int West = 0, East = 1;

        readonly List<Object> _created = new List<Object>();
        TestScene _scene;
        TexelLinkedGiOpening _door;
        TexelLinkedGiBaker.Result _bake;

        [SetUp]
        public void SetUp() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This machine cannot run compute shaders.");
            }
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            _scene?.Dispose();
        }

        [Test]
        public void AReaderInAGlowingRoomGetsTheRoomsLight() {
            // Every surface sends 0.1 / (1 - 0.5), from every side.
            Bake(_scene.Material(0.5f, 0.1f));
            using TexelLinkedGiRuntime runtime = Runtime();
            foreach (Vector3 at in new[] { new Vector3(-1f, 1f, 0f), new Vector3(-1.8f, 0.1f, 0.8f), new Vector3(1.3f, 1.9f, -0.5f) }) {
                Vector4 light = Settled(runtime, at);
                Assert.That(light.w, Is.EqualTo(0.2f).Within(0.01f), $"its mean light at {at}");
                Assert.That(((Vector3)light).magnitude, Is.LessThan(0.02f), $"from no side more than another at {at}");
            }
        }

        [Test]
        public void ALampedRoomsLightComesFromItsLitSide() {
            // A spot on the west room's west wall: a reader in the middle receives more on its west side.
            Bake(_scene.Material(0.6f));
            using TexelLinkedGiRuntime runtime = Runtime();
            runtime.AddLight(TexelLinkedGiLights.Source.Spot(s_centre + new Vector3(-0.8f, 1f, 0f), Vector3.left, Color.white, 4f, 60f, 50f));
            Vector4 light = Settled(runtime, new Vector3(-1f, 1f, 0f));
            Assert.That(light.w, Is.GreaterThan(0f));
            Assert.That(light.x, Is.LessThan(-0.3f * light.w), "towards the lit wall");
        }

        [Test]
        public void AReaderCarriedThroughADoorChangesSmoothly() {
            Bake(_scene.Material(0.6f));
            using TexelLinkedGiRuntime runtime = Runtime();
            runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.4f, 1.6f, 0.5f), Color.white, 6f));
            TexelLinkedGiReaders readers = Readers(runtime);
            float first = Light(runtime, readers, new Vector3(-1f, 1f, 0f)).w, previous = first, last = 0f, largest = 0f;
            for (float x = -1f; x <= 1f; x += 0.02f) {
                last = Light(runtime, readers, new Vector3(x, 1f, 0f)).w;
                largest = Mathf.Max(largest, Mathf.Abs(last - previous));
                previous = last;
            }
            Assert.That(last, Is.LessThan(0.6f * first), "the far room is darker");
            TestContext.WriteLine($"lit room {first:F4}, far room {last:F4}, largest step {largest / first:P1}");
            // 2 cm a frame: a brisk walk at 72 frames a second.
            Assert.That(largest, Is.LessThan(0.05f * first));
        }

        [Test]
        public void AShutDoorKeepsTheOtherRoomsLightAndTheSkyFromAReader() {
            Bake(_scene.Material(0.6f));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(-1.4f, 1.6f, 0.5f), Color.white, 6f));
            var beside = new Vector3(0.2f, 1f, 0f);
            float open = Light(runtime, readers, beside).w;
            runtime.SetOpenness(0, 0f);
            runtime.AddBlocker(Leaf().GetComponent<MeshFilter>().sharedMesh, Leaf().transform.localToWorldMatrix);
            float shut = Light(runtime, readers, beside).w;
            Assert.That(open, Is.GreaterThan(0f));
            Assert.That(shut, Is.LessThan(0.03f * open), $"behind the shut door {shut}, through the open one {open}");
        }

        [Test]
        public void AShutFrontDoorShutsTheSkyOutOfTheProbes() {
            // The east room's outer wall has the only way out: the sky's light reaches the probes through it alone.
            Material grey = _scene.Material(0.5f);
            void Slab(float x, float y, float z, float w, float h, float d) => _scene.Slab(s_centre + new Vector3(x, y, z), new Vector3(w, h, d), grey);
            Slab(0f, -0.05f, 0f, 2.2f, 0.1f, 2.2f);
            Slab(0f, 2.05f, 0f, 2.2f, 0.1f, 2.2f);
            Slab(-1.05f, 1f, 0f, 0.1f, 2f, 2.2f);
            Slab(0f, 1f, -1.05f, 2.2f, 2f, 0.1f);
            Slab(0f, 1f, 1.05f, 2.2f, 2f, 0.1f);
            Slab(1.05f, 1f, -0.7f, 0.1f, 2f, 0.6f);
            Slab(1.05f, 1f, 0.7f, 0.1f, 2f, 0.6f);
            Slab(1.05f, 1.9f, 0f, 0.1f, 0.2f, 0.8f);
            _scene.Room("Hut", s_centre + new Vector3(0f, 1f, 0f), new Vector3(2f, 2f, 2f));
            _door = _scene.Opening(s_centre + new Vector3(1.05f, 0f, 0f), Vector3.right, new Vector2(0.8f, 1.8f), 0.1f, door: true);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(4f, 4f, 4f));
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            using TexelLinkedGiRuntime runtime = Runtime();
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(Color.white);
            runtime.SetSky(new SHCoefficients(sky));
            float open = Settled(runtime, new Vector3(0f, 1f, 0f)).w;
            runtime.SetOpenness(0, 0f);
            float shut = Settled(runtime, new Vector3(0f, 1f, 0f)).w;
            Assert.That(open, Is.GreaterThan(0.01f));
            Assert.That(shut, Is.LessThan(0.02f * open), $"shut {shut}, open {open}");
        }

        [Test]
        public void AnObjectIsFoundFollowedAndLetGo() {
            Bake(_scene.Material(0.5f, 0.1f));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            MeshRenderer ball = Ball(_scene.Material(0.5f)), other = Ball(new Material(Shader.Find("Universal Render Pipeline/Lit")));
            _created.Add(other.sharedMaterial);
            ball.transform.position = s_centre + new Vector3(-1f, 1f, 0f);
            other.transform.position = ball.transform.position;
            void Search() {
                for (int i = 0; i < 30; i++) {
                    readers.Update();
                }
            }
            Search();
            Assert.That(readers.Count, Is.EqualTo(1), "only the one with this package's shader");
            Assert.That(ball.GetShaderUserValue(), Is.EqualTo(100u));
            Assert.That(other.GetShaderUserValue(), Is.Zero);

            ball.transform.position = s_centre + new Vector3(0f, 1f, 20f);
            readers.Update();
            Assert.That(readers.Count, Is.Zero, "outdoors at once, where it keeps URP's ambient light");
            Assert.That(ball.GetShaderUserValue(), Is.Zero);
            ball.transform.position = s_centre + new Vector3(1f, 1f, 0f);
            readers.Update();
            Assert.That(ball.GetShaderUserValue(), Is.EqualTo(100u));

            Object.DestroyImmediate(ball.gameObject);
            readers.Update();
            Search();
            Assert.That(readers.Count, Is.Zero, "a destroyed object is let go");
            readers.Release();
        }

        [Test]
        public void NothingIsWorkedOutWhileNothingMoves() {
            Bake(_scene.Material(0.5f, 0.1f));
            using TexelLinkedGiRuntime runtime = Runtime();
            TexelLinkedGiReaders readers = Readers(runtime);
            MeshRenderer ball = Ball(_scene.Material(0.5f));
            ball.transform.position = s_centre + new Vector3(-1f, 1f, 0f);
            void Frames(int count) {
                using var commands = new CommandBuffer();
                for (int i = 0; i < count; i++) {
                    readers.Update();
                    commands.Clear();
                    runtime.Record(commands);
                    Graphics.ExecuteCommandBuffer(commands);
                }
            }
            runtime.SettleBounces = 10;
            runtime.Work();
            Frames(40);
            int updates = runtime.ReaderUpdates, gathers = runtime.Gathers;
            Assert.That(updates, Is.GreaterThan(0));
            Frames(40);
            Assert.That(runtime.ReaderUpdates, Is.EqualTo(updates));
            ball.transform.position += Vector3.right * 0.1f;
            Frames(1);
            Assert.That(runtime.ReaderUpdates, Is.EqualTo(updates + 1), "one that moved, at once");
            Assert.That(runtime.Gathers, Is.EqualTo(gathers), "without a bounce");
            readers.Release();
        }

        void Bake(Material material) {
            _door = _scene.TwoRooms(s_centre, material);
            _bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            Assert.That(_bake.Layout.RoomNames, Is.EqualTo(new[] { "West", "East", "Exterior" }));
        }

        TexelLinkedGiRuntime Runtime() => new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), _bake.Data);

        TexelLinkedGiReaders Readers(TexelLinkedGiRuntime runtime) => new TexelLinkedGiReaders(runtime,
            Array.ConvertAll(_bake.Layout.Boxes, b => new TexelLinkedGiView.RoomBox { Bounds = b.Bounds, Room = b.Room }), _bake.Layout.Openings,
            Array.ConvertAll(_bake.Layout.Portals, p => new Vector2Int(p.Front, p.Back)), _bake.Data.RoomCount, _scene.Volume.Bounds, _bake.Receivers, 100u);

        MeshRenderer Leaf() => _leaf != null ? _leaf : _leaf = _scene.Leaf(s_centre + new Vector3(0f, 0.9f, 0f), new Vector3(0.04f, 1.8f, 0.8f), _scene.Material(0.5f));
        MeshRenderer _leaf;

        MeshRenderer Ball(Material material) {
            GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _created.Add(ball);
            ball.transform.localScale = Vector3.one * 0.2f;
            var renderer = ball.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            return renderer;
        }

        // A reader's red light in the room its place is in, once the light has bounced 40 times.
        Vector4 Settled(TexelLinkedGiRuntime runtime, Vector3 offset) => Light(runtime, Readers(runtime), offset);

        Vector4 Light(TexelLinkedGiRuntime runtime, TexelLinkedGiReaders readers, Vector3 offset) {
            // For the doors as they stand.
            readers.Update();
            TexelLinkedGiReaders.Place place = readers.PlaceOf(s_centre + offset);
            Vector3 at = s_centre + offset;
            runtime.SetReaders(new[] { new Vector4(at.x, at.y, at.z, 0.1f), new Vector4(place.Room, place.Other, place.Share, 0f) }, 1);
            using var commands = new CommandBuffer();
            if (runtime.Gathers == 0 || runtime.WorkLeft == TexelLinkedGiRuntime.DefaultSettleBounces) {
                for (int i = 0; i < 40; i++) {
                    commands.Clear();
                    runtime.Record(commands);
                    Graphics.ExecuteCommandBuffer(commands);
                }
            } else {
                runtime.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
            }
            var light = new Vector4[TexelLinkedGiRuntime.ProbeVectors];
            runtime.ReaderLight.GetData(light, 0, 0, light.Length);
            return light[0];
        }
    }
}
