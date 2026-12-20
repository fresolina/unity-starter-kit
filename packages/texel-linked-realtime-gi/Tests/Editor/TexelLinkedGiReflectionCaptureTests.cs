using System;
using System.Collections;
using System.Collections.Generic;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>The volume's reflection probes: which are rendered, when, and what is left behind. Needs a graphics device.</summary>
    sealed class TexelLinkedGiReflectionCaptureTests {
        // Two rooms with a shut door between them: west the lamp's that changes, east one that stays as it is.
        static readonly TexelLinkedGiView.RoomBox[] s_boxes = {
            new TexelLinkedGiView.RoomBox { Bounds = new Bounds(new Vector3(-1.05f, 1f, 0f), Vector3.one * 2f), Room = 0 },
            new TexelLinkedGiView.RoomBox { Bounds = new Bounds(new Vector3(1.05f, 1f, 0f), Vector3.one * 2f), Room = 1 },
        };
        static readonly Bounds s_box = new Bounds(new Vector3(0f, 1f, 0f), new Vector3(6f, 4f, 4f));

        readonly List<Object> _created = new List<Object>();
        TestScene _scene;
        TexelLinkedGiRuntime _runtime;
        TexelLinkedGiRuntime.DrawnLight _lamp;
        TexelLinkedGiReflectionCaptures _captures;
        double _now;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
            _scene.TwoRooms(Vector3.zero, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            _runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data);
            _runtime.SetOpenness(0, 0f);
            // The door's leaf, which keeps the lamp's own light in.
            _runtime.AddBlocker(Resources.GetBuiltinResource<Mesh>("Cube.fbx"), Matrix4x4.TRS(new Vector3(0f, 0.95f, 0f), Quaternion.identity, new Vector3(0.08f, 2f, 1f)));
            _lamp = _runtime.AddLight(TexelLinkedGiLights.Source.Point(new Vector3(-1.05f, 1.5f, 0f), Color.white, 5f));
            _runtime.AddLight(TexelLinkedGiLights.Source.Point(new Vector3(1.05f, 1.5f, 0f), Color.white, 5f));
            _captures = new TexelLinkedGiReflectionCaptures(_runtime, s_boxes);
            _now = 0.0;
        }

        [TearDown]
        public void TearDown() {
            _captures.Clear();
            _runtime.Dispose();
            foreach (Object created in _created) {
                Object.DestroyImmediate(created);
            }
            _created.Clear();
            _scene.Dispose();
        }

        ReflectionProbe Probe(string name, Vector3 position, ReflectionProbeMode mode = ReflectionProbeMode.Custom) {
            var go = new GameObject(name);
            _created.Add(go);
            go.transform.position = position;
            var probe = go.AddComponent<ReflectionProbe>();
            probe.mode = mode;
            probe.resolution = 64;
            probe.renderDynamicObjects = false;
            return probe;
        }

        // Frames of a tenth of a second, with the light bounced and read back in each.
        IEnumerator Frames(int count, Func<int, float> lamp) {
            for (int frame = 0; frame < count; frame++) {
                _runtime.SetColour(_lamp, Vector3.one * lamp(frame));
                var commands = new CommandBuffer();
                _runtime.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
                commands.Release();
                AsyncGPUReadback.WaitAllRequests();
                _now += 0.1;
                _captures.Step(_now);
                EditorApplication.QueuePlayerLoopUpdate();
                yield return null;
            }
        }

        [UnityTest]
        public IEnumerator OnlyAProbeWithoutACubemapIsCaptured() {
            ReflectionProbe free = Probe("Free", new Vector3(-1f, 1f, 0f));
            ReflectionProbe own = Probe("Own cubemap", new Vector3(-0.8f, 1f, 0f));
            var cubemap = new Cubemap(16, TextureFormat.RGBA32, false);
            _created.Add(cubemap);
            own.customBakedTexture = cubemap;
            ReflectionProbe baked = Probe("Baked", new Vector3(-1.2f, 1f, 0f), ReflectionProbeMode.Baked);
            ReflectionProbe outside = Probe("Outside", new Vector3(10f, 1f, 0f));
            _captures.Find(s_box);
            _captures.Step(0.0);
            Assert.That(_captures.Rendering, Is.False, "there is no light yet");

            yield return Frames(80, _ => 1f);
            Assert.That(_captures.Count, Is.EqualTo(1), "once, as the light then stands still");
            Assert.That(free.customBakedTexture, Is.Not.Null);
            Assert.That(free.customBakedTexture.name, Is.EqualTo(TexelLinkedGiReflectionCaptures.TextureName));
            Assert.That(free.timeSlicingMode, Is.EqualTo(ReflectionProbeTimeSlicingMode.AllFacesAtOnce), "the probe's own again");
            Assert.That(free.renderDynamicObjects, Is.False, "and this");
            Assert.That(own.customBakedTexture, Is.SameAs(cubemap));
            Assert.That(baked.customBakedTexture, Is.Null);
            Assert.That(outside.customBakedTexture, Is.Null);

            _captures.Invalidate();
            yield return Frames(60, _ => 1f);
            Assert.That(_captures.Count, Is.EqualTo(2), "asked for again");

            _captures.Clear();
            Assert.That(free.customBakedTexture == null, Is.True, "the probe is as it was");
            Assert.That(own.customBakedTexture, Is.SameAs(cubemap));
        }

        [UnityTest]
        public IEnumerator AQualityLevelWithoutRealtimeProbesIsSaidOnceAndCapturesNothing() {
            ReflectionProbe probe = Probe("Free", new Vector3(-1f, 1f, 0f));
            _captures.Find(s_box);
            bool original = QualitySettings.realtimeReflectionProbes;
            try {
                QualitySettings.realtimeReflectionProbes = false;
                LogAssert.Expect(LogType.Warning, new System.Text.RegularExpressions.Regex("Realtime Reflection Probes is off"));
                yield return Frames(80, _ => 1f);
                Assert.That(_captures.Rendering, Is.False);
                Assert.That(probe.customBakedTexture, Is.Null);
                LogAssert.NoUnexpectedReceived();
                QualitySettings.realtimeReflectionProbes = true;
                yield return Frames(80, _ => 1f);
                Assert.That(_captures.Count, Is.EqualTo(1), "once it is on");
            } finally {
                QualitySettings.realtimeReflectionProbes = original;
            }
        }

        [UnityTest]
        public IEnumerator AProbeIsCapturedAgainWhenItsRoomsLightChanges() {
            ReflectionProbe changing = Probe("Changing", new Vector3(-1f, 1f, 0f));
            ReflectionProbe steady = Probe("Steady", new Vector3(1f, 1f, 0f));
            _captures.Find(s_box);
            yield return Frames(100, _ => 1f);
            Assert.That(_captures.Count, Is.EqualTo(2));
            Texture changingBefore = changing.customBakedTexture, steadyBefore = steady.customBakedTexture;

            yield return Frames(100, frame => frame % 2 == 0 ? 0.7f : 1.3f);
            Assert.That(_captures.Count, Is.EqualTo(2), "a flicker around the same mean");

            yield return Frames(100, _ => 0.4f);
            Assert.That(changing.customBakedTexture, Is.Not.SameAs(changingBefore), "dimmed");
            Assert.That(steady.customBakedTexture, Is.SameAs(steadyBefore), "the other room, behind a shut door, is as it was");
        }
    }
}
