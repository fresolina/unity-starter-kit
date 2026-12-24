using System.Collections;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Light that changes slowly (Docs/texel-linked-realtime-gi/design.md, Slow changes): it goes in steps too small to see, a bounce each,
    /// and settles once it has stopped; a lamp switched meanwhile still answers at once, and so does a door.
    /// </summary>
    public class TexelLinkedGiSlowTests {
        static readonly Vector3 s_centre = new Vector3(120f, 2f, -340f);

        TestScene _scene;
        MeshRenderer _leaf;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
        }

        [Test]
        public void ATurningSunsBounceGlidesWithIt() {
            TexelLinkedGiData data = Shed();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight sun = runtime.AddLight(Sun(0f));
            Update(runtime, 64);
            int draws = runtime.Draws, gathers = runtime.Gathers, updates = 0;
            float before = Mean(runtime.ReadIncoming()), first = before, most = 0f;
            // A twentieth of a degree an update, as the sun of a three minute day at 40 frames a second.
            for (float angle = 0f; angle < 20f; angle += 0.05f) {
                runtime.TurnLight(sun, Sun(angle));
                Update(runtime, 1);
                updates++;
                float now = Mean(runtime.ReadIncoming());
                most = Mathf.Max(most, Mathf.Abs(now - before));
                before = now;
            }
            draws = runtime.Draws - draws;
            gathers = runtime.Gathers - gathers;
            Vector3[] light = runtime.ReadIncoming();

            using TexelLinkedGiRuntime reference = Runtime(data);
            reference.AddLight(Sun(20f));
            Update(reference, 64);
            Vector3[] expected = reference.ReadIncoming();
            float mean = Mean(expected);
            TestContext.WriteLine($"{draws} drawings and {gathers} bounces in {updates} updates; the mean light from {first:F4} to {before:F4}, {mean:F4} by itself; at most {most / mean:P2} in an update");
            Assert.That(Mathf.Abs(mean / first - 1f), Is.GreaterThan(0.05f), "the light changes on the way");
            Assert.That(draws, Is.InRange(8, 13), "drawn every two degrees");
            Assert.That(gathers, Is.InRange(120, 220), "bounced every tenth of one or so");
            Assert.That(before, Is.EqualTo(mean).Within(0.02f * mean));
            Assert.That(most, Is.LessThan(0.01f * mean), "no step in it to be seen");
        }

        [UnityTest]
        public IEnumerator WhatIsLeftOfASlowChangeSettlesOnceItHasStopped() {
            TexelLinkedGiData data = Shed();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            runtime.SetSky(Sky(1f), true);
            for (int i = 0; i < 200 && (i == 0 || runtime.WorkLeft > 0); i++) {
                Update(runtime, 1);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(runtime.WorkLeft, Is.Zero, "settled");
            // Three eighths of a percent an update: every other one is a step of more than half a percent.
            int gathers = runtime.Gathers;
            float light = 1f;
            for (int i = 0; i < 100; i++) {
                light *= 0.99625f;
                runtime.SetSky(Sky(light), true);
                Update(runtime, 1);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            gathers = runtime.Gathers - gathers;
            Assert.That(gathers, Is.InRange(45, 55), "one bounce a step");
            float behind = Mean(runtime.ReadIncoming());

            int bounced = runtime.Gathers, rested = 0;
            for (int i = 0; i < 200 && runtime.WorkLeft > 0; i++) {
                rested += runtime.Gathers == bounced ? 1 : 0;
                runtime.SetSky(Sky(light), true);
                Update(runtime, 1);
                AsyncGPUReadback.WaitAllRequests();
                yield return null;
            }
            Assert.That(rested, Is.InRange(25, 40), "it rests before it bounces on");
            Assert.That(runtime.WorkLeft, Is.Zero, "settled again");
            using TexelLinkedGiRuntime reference = Runtime(data);
            reference.SetSky(Sky(light));
            Update(reference, 64);
            float expected = Mean(reference.ReadIncoming());
            Assert.That(behind, Is.EqualTo(expected).Within(0.02f * expected), "close behind while it changed");
            Assert.That(Mean(runtime.ReadIncoming()), Is.EqualTo(expected).Within(0.007f * expected), "within the step that is not taken");
        }

        [Test]
        public void ASwitchedLampAnswersAtOnceWhileTheSkyChanges() {
            TexelLinkedGiData data = Shed();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight lamp = runtime.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(1f, 1.4f, 0.4f), Color.white * 5f, 5f));
            runtime.SetColour(lamp, Vector3.zero);
            float light = 1f;
            void Step(int updates) {
                for (int i = 0; i < updates; i++) {
                    // Slower than a step an update.
                    light *= 0.999f;
                    runtime.SetSky(Sky(light), true);
                    Update(runtime, 1);
                }
            }
            Step(150);
            int gathers = runtime.Gathers;
            Step(60);
            Assert.That(runtime.Gathers - gathers, Is.InRange(8, 14), "a step every fifth or sixth update");
            runtime.SetColour(lamp, Vector3.one * 5f);
            gathers = runtime.Gathers;
            Step(12);
            Assert.That(runtime.Gathers - gathers, Is.EqualTo(12), "every update bounces for the lamp");
            using TexelLinkedGiRuntime reference = Runtime(data);
            reference.AddLight(TexelLinkedGiLights.Source.Point(s_centre + new Vector3(1f, 1.4f, 0.4f), Color.white * 5f, 5f));
            reference.SetSky(Sky(light));
            Update(reference, 64);
            float expected = Mean(reference.ReadIncoming());
            Assert.That(Mean(runtime.ReadIncoming()), Is.EqualTo(expected).Within(0.02f * expected), "its light is there");
            Step(60);
            gathers = runtime.Gathers;
            Step(60);
            Assert.That(runtime.Gathers - gathers, Is.InRange(8, 14), "and then a step now and then again");
        }

        [Test]
        public void ADoorInTheSunIsFollowedAtOnce() {
            // Under a sun on its way a shutter slides: at every move the light is that of the sun's two drawings, each with the shutter where it is.
            TexelLinkedGiData data = Shed();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight sun = runtime.AddLight(Sun(0f));
            Mesh mesh = _leaf.GetComponent<MeshFilter>().sharedMesh;
            TexelLinkedGiRuntime.Blocker blocker = runtime.AddBlocker(mesh, _leaf.localToWorldMatrix);
            float angle = 0f;
            for (int i = 0; i < 33; i++) {
                Turn();
            }
            int draws = runtime.Draws;
            // Past the drawing ahead, so that the two change places on the way.
            for (int move = 1; move <= 8; move++) {
                _leaf.transform.position += Vector3.forward * 0.2f;
                runtime.SetBlocker(blocker, mesh, _leaf.localToWorldMatrix, true);
                Turn();
                Assert.That(sun.Turning.OnItsWay, Is.True, "it goes on");
                Vector3[] direct = runtime.ReadDirect(), from = Alone(sun.Drawn.Source), to = Alone(sun.Ahead.Source);
                double apart = 0.0, all = 0.0;
                for (int t = 0; t < data.TexelCount; t++) {
                    float expected = Mathf.Lerp(from[t].x, to[t].x, sun.Summed);
                    apart += Mathf.Abs(direct[t].x - expected) * data.TexelPositions[t].w;
                    all += expected * data.TexelPositions[t].w;
                }
                Assert.That(all, Is.GreaterThan(0.0));
                Assert.That(apart / all, Is.LessThan(1e-3), $"move {move}, {sun.Summed:F2} on its way");
            }
            Assert.That(runtime.Draws - draws, Is.InRange(1, 6), "whole now and then, and most moves only where the shutter is");

            void Turn() {
                angle += 0.05f;
                runtime.TurnLight(sun, Sun(angle));
                Update(runtime, 1);
            }

            // What a sun drawn there by itself gives.
            Vector3[] Alone(TexelLinkedGiLights.Source there) {
                using TexelLinkedGiRuntime reference = Runtime(data);
                there.Colour = Color.white * 3f;
                reference.AddLight(there);
                reference.AddBlocker(mesh, _leaf.localToWorldMatrix);
                Update(reference, 1);
                return reference.ReadDirect();
            }
        }

        [Test]
        public void ADoorInTheShadeLeavesTheSunsLightAsItWas() {
            // A door anywhere in the volume is one more thing in the sun's view, and changes nothing by moving where no sun comes, as under the ground.
            TexelLinkedGiData data = Shed();
            using TexelLinkedGiRuntime with = Runtime(data), without = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight sun = with.AddLight(Sun(0f)), same = without.AddLight(Sun(0f));
            Mesh mesh = _leaf.GetComponent<MeshFilter>().sharedMesh;
            Matrix4x4 under = Matrix4x4.Translate(s_centre + new Vector3(0f, -0.4f, 0f)) * Matrix4x4.Scale(new Vector3(0.5f, 0.2f, 0.5f));
            TexelLinkedGiRuntime.Blocker blocker = with.AddBlocker(mesh, under);
            for (int i = 1; i <= 60; i++) {
                with.TurnLight(sun, Sun(0.07f * i));
                without.TurnLight(same, Sun(0.07f * i));
                // Summed anew every time, as a door's move has them summed: otherwise one may be a step behind the other.
                with.SetColour(sun, Vector3.one * (3f + 0.1f * (i % 2)));
                without.SetColour(same, Vector3.one * (3f + 0.1f * (i % 2)));
                if (i > 20 && i < 40) {
                    with.SetBlocker(blocker, mesh, Matrix4x4.Translate(Vector3.right * (0.02f * i)) * under, true);
                }
                Update(with, 1);
                Update(without, 1);
                float expected = Mean(without.ReadDirect());
                Assert.That(Mean(with.ReadDirect()), Is.EqualTo(expected).Within(1e-4f * expected), $"update {i}");
            }
        }

        [Test]
        public void ADoorBeyondTheSunsViewDoesNotKeepItFromGoingOn() {
            // It moves in the very update in which the sun first needs its light drawn ahead.
            TexelLinkedGiData data = Shed();
            using TexelLinkedGiRuntime runtime = Runtime(data);
            TexelLinkedGiRuntime.DrawnLight sun = runtime.AddLight(Sun(0f));
            Mesh mesh = _leaf.GetComponent<MeshFilter>().sharedMesh;
            Matrix4x4 beyond = Matrix4x4.Translate(Vector3.right * 500f) * _leaf.localToWorldMatrix;
            TexelLinkedGiRuntime.Blocker blocker = runtime.AddBlocker(mesh, beyond);
            Update(runtime, 3);
            int draws = runtime.Draws;
            runtime.TurnLight(sun, Sun(1f));
            runtime.SetBlocker(blocker, mesh, Matrix4x4.Translate(Vector3.up) * beyond, true);
            using var commands = new CommandBuffer();
            runtime.Record(commands);
            // Before it runs: a drawing that was never made would be added from no buffer at all, which can hang a GPU.
            Assert.That(runtime.Draws - draws, Is.EqualTo(1), "what lies ahead is drawn");
            Graphics.ExecuteCommandBuffer(commands);
            Vector3[] light = runtime.ReadDirect();
            using TexelLinkedGiRuntime reference = Runtime(data);
            reference.AddLight(Sun(1f));
            Update(reference, 1);
            float mean = Mean(reference.ReadDirect());
            Assert.That(mean, Is.GreaterThan(0f));
            Assert.That(Mean(light), Is.EqualTo(mean).Within(0.05f * mean));
        }

        // A sun that rises over the open side of the shed, so many degrees on its way.
        static TexelLinkedGiLights.Source Sun(float angle) =>
            TexelLinkedGiLights.Source.Directional(Quaternion.Euler(10f + 0.9f * angle, -70f + 0.45f * angle, 0f) * Vector3.forward, Color.white * 3f);

        static SHCoefficients Sky(float light) {
            var sky = new SphericalHarmonicsL2();
            sky.AddAmbientLight(new Color(0.4f, 0.5f, 0.7f) * light);
            sky.AddDirectionalLight(Vector3.up, new Color(0.3f, 0.4f, 0.6f) * light, 1f);
            return new SHCoefficients(sky);
        }

        // Ground with a shed on it that is open to one side, and a shutter that slides before the opening.
        TexelLinkedGiData Shed() {
            Material grey = _scene.Material(0.6f);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1f, 0f), new Vector3(0.2f, 2f, 3f), grey);
            _scene.Slab(s_centre + new Vector3(1f, 1f, -1.4f), new Vector3(2.2f, 2f, 0.2f), grey);
            _scene.Slab(s_centre + new Vector3(1f, 1f, 1.4f), new Vector3(2.2f, 2f, 0.2f), grey);
            _scene.Slab(s_centre + new Vector3(1f, 2.05f, 0f), new Vector3(2.2f, 0.1f, 3f), grey);
            _leaf = _scene.Leaf(s_centre + new Vector3(2.1f, 1f, -1.2f), new Vector3(0.05f, 1.9f, 0.8f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(9f, 4f, 9f), texelSize: 0.25f, exteriorTexelSize: 0.25f);
            return TexelLinkedGiBaker.Compute(_scene.Volume).Data;
        }

        static float Mean(Vector3[] light) {
            double sum = 0.0;
            foreach (Vector3 c in light) {
                sum += c.x;
            }
            return (float)(sum / light.Length);
        }

        static TexelLinkedGiRuntime Runtime(TexelLinkedGiData data) =>
            new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data);

        static void Update(TexelLinkedGiRuntime runtime, int updates) {
            using var commands = new CommandBuffer();
            for (int i = 0; i < updates; i++) {
                commands.Clear();
                runtime.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
            }
        }
    }
}
