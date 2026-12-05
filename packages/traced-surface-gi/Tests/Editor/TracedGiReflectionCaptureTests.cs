using System.Collections;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;

namespace Acurati.TracedGi.Tests {
    /// <summary>The automatic reflection probes: which are captured, when, and what is left behind. Needs a graphics device.</summary>
    sealed class TracedGiReflectionCaptureTests : TracedGiTestScene {
        ReflectionProbe Probe(string name, Vector3 position, ReflectionProbeMode mode = ReflectionProbeMode.Custom) {
            GameObject go = Track(new GameObject(name));
            go.transform.position = position;
            var probe = go.AddComponent<ReflectionProbe>();
            probe.mode = mode;
            probe.resolution = 64;
            return probe;
        }

        static void Update(TracedGiRuntime runtime, TracedGiLights lights) {
            uint moved = lights.Update(out bool changed, out uint fresh);
            var commands = new CommandBuffer();
            runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
            Graphics.ExecuteCommandBuffer(commands);
            AsyncGPUReadback.WaitAllRequests();
            commands.Release();
        }

        // The direction towards a sun at an elevation and azimuth, in degrees.
        static Vector3 Towards(float elevation, float azimuth) => Quaternion.Euler(-elevation, azimuth, 0f) * Vector3.forward;

        [TestCase(5f, 2.5f, true, TestName = "LowSunMovedALittle")]
        [TestCase(5f, 1.5f, false, TestName = "LowSunBarelyMoved")]
        [TestCase(50f, 8f, false, TestName = "HighSunMovedALittle")]
        [TestCase(50f, 22f, true, TestName = "HighSunMovedFar")]
        [TestCase(-20f, 30f, false, TestName = "SunLongSet")]
        public void ASunIsCapturedAgainSoonerTheLowerItIs(float elevation, float azimuth, bool again) {
            bool moved = TracedGiReflectionCaptures.SunMoved(Towards(elevation, 0f), Towards(elevation, azimuth),
                TracedGiReflectionCaptures.DefaultSunStep());
            Assert.That(moved, Is.EqualTo(again));
        }

        // A sun that never stops. With its moves deferred, each is solved to the coarsest level before the next, and a
        // capture is taken then; applied at once, no level is ever solved, and the capture is taken after a wait.
        [UnityTest]
        public IEnumerator ASunThatNeverStopsStillUpdatesTheProbe([Values(true, false)] bool deferred) {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(2f, 0.1f, 2f));
            Light sun = Track(new GameObject("Sun")).AddComponent<Light>();
            sun.type = LightType.Directional;
            ReflectionProbe probe = Probe("Free", new Vector3(0f, 1f, 0f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(4f, 4f, 4f))).Data;
            using var runtime = new TracedGiRuntime(Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath), data);
            runtime.DeferDirectionalMoves = deferred;
            var lights = new TracedGiLights(l => l == sun);
            var captures = new TracedGiReflectionCaptures();
            try {
                captures.Find(new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f)));
                double now = 0.0;
                for (int frame = 0; frame < 3000 && captures.Count < 3; frame++) {
                    sun.transform.rotation = Quaternion.Euler(50f, frame * 0.5f, 0f);
                    Update(runtime, lights);
                    // A tenth of a second a frame.
                    now += 0.1;
                    captures.Step(runtime, now, TracedGiReflectionCaptures.DefaultSunStep());
                    if (captures.Pending) {
                        EditorApplication.QueuePlayerLoopUpdate();
                        yield return null;
                    }
                }
                Assert.That(captures.Count, Is.GreaterThanOrEqualTo(3), $"after {runtime.Changes} changes taken");
                Assert.That(runtime.Settled, Is.False, "the sun is still moving");
                Assert.That(probe.customBakedTexture, Is.Not.Null);
            } finally {
                captures.Clear();
            }
        }
        [UnityTest]
        public IEnumerator OnlyAProbeWithoutACubemapIsCaptured() {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(2f, 0.1f, 2f));
            ReflectionProbe free = Probe("Free", new Vector3(0f, 1f, 0f));
            ReflectionProbe own = Probe("Own cubemap", new Vector3(0.5f, 1f, 0f));
            Cubemap cubemap = Track(new Cubemap(16, TextureFormat.RGBA32, false));
            own.customBakedTexture = cubemap;
            ReflectionProbe baked = Probe("Baked", new Vector3(-0.5f, 1f, 0f), ReflectionProbeMode.Baked);
            ReflectionProbe outside = Probe("Outside", new Vector3(10f, 1f, 0f));
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(4f, 4f, 4f))).Data;
            using var runtime = new TracedGiRuntime(Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath), data);
            var lights = new TracedGiLights(l => false);
            var captures = new TracedGiReflectionCaptures();
            try {
                captures.Find(new Bounds(Vector3.zero, new Vector3(4f, 4f, 4f)));
                Update(runtime, lights);
                Assert.That(runtime.Quiet, Is.False, "the sky's layers are solving");
                captures.Step(runtime, 0.0, TracedGiReflectionCaptures.DefaultSunStep());
                Assert.That(captures.Pending, Is.True);
                Assert.That(free.customBakedTexture, Is.Null, "nothing is captured while the light solves");

                for (int frame = 0; frame < 4000 && !runtime.Quiet; frame++) {
                    Update(runtime, lights);
                }
                Assert.That(runtime.Quiet, Is.True, "settled and faded in");
                for (int frame = 0; frame < 200 && captures.Count == 0; frame++) {
                    captures.Step(runtime, 0.0, TracedGiReflectionCaptures.DefaultSunStep());
                    EditorApplication.QueuePlayerLoopUpdate();
                    yield return null;
                }
                Assert.That(captures.Count, Is.EqualTo(1));
                Assert.That(captures.Rendering, Is.False);
                Assert.That(free.timeSlicingMode, Is.EqualTo(ReflectionProbeTimeSlicingMode.AllFacesAtOnce), "the probe's own again");
                Assert.That(free.customBakedTexture, Is.Not.Null);
                Assert.That(free.customBakedTexture.name, Is.EqualTo(TracedGiReflectionCaptures.TextureName));
                Assert.That(own.customBakedTexture, Is.SameAs(cubemap));
                Assert.That(baked.customBakedTexture, Is.Null);
                Assert.That(outside.customBakedTexture, Is.Null);

                captures.Step(runtime, 100.0, TracedGiReflectionCaptures.DefaultSunStep());
                Assert.That(captures.Pending, Is.False, "nothing has changed");
                captures.Invalidate();
                Assert.That(captures.Pending, Is.True);

                captures.Clear();
                Assert.That(free.customBakedTexture == null, Is.True, "the probe is as it was");
                Assert.That(own.customBakedTexture, Is.SameAs(cubemap));
            } finally {
                captures.Clear();
            }
        }
    }
}
