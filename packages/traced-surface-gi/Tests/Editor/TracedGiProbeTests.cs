using System.Collections.Generic;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// Probes and probe readers (step 6 of the plan), in a closed room of 10 cm slabs. Needs a graphics device.
    /// </summary>
    sealed class TracedGiProbeTests : TracedGiTestScene {
        void ClosedRoom(Color colour) {
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f), colour);
            Box("Ceiling", new Vector3(0f, 2.55f, 0f), new Vector3(4.2f, 0.1f, 4.2f), colour);
            Box("North", new Vector3(0f, 1.25f, 2.05f), new Vector3(4.2f, 2.5f, 0.1f), colour);
            Box("South", new Vector3(0f, 1.25f, -2.05f), new Vector3(4.2f, 2.5f, 0.1f), colour);
            Box("West", new Vector3(-2.05f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f), colour);
            Box("East", new Vector3(2.05f, 1.25f, 0f), new Vector3(0.1f, 2.5f, 4f), colour);
        }

        static TracedGiRuntime Runtime(TracedGiData data) =>
            new TracedGiRuntime(Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath), data);

        static void Converge(TracedGiRuntime runtime, TracedGiLights lights) {
            for (int frame = 0; frame < 3000; frame++) {
                uint moved = lights.Update(out bool changed, out uint fresh);
                var commands = new CommandBuffer();
                runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests();
                commands.Release();
                if (frame > 0 && runtime.Converging == 0u) {
                    break;
                }
            }
            Assert.That(runtime.Converging, Is.Zero, "converged");
        }

        // Glowing with emission E and albedo a, a probe inside the room receives E / (1 - a) from every side: L0 that, L1
        // nothing. Also with a budget of a quarter of the probes (0): they are traced in turn, and the runtime does not settle
        // before every probe has had its rays.
        [TestCase(int.MaxValue)]
        [TestCase(0)]
        public void AProbeInAGlowingRoomSettlesAtItsLight(int probesPerFrame) {
            const float emission = 0.1f, albedo = 0.5f;
            float a = Mathf.LinearToGammaSpace(albedo);
            ClosedRoom(new Color(a, a, a));
            foreach (MeshRenderer renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) {
                renderer.sharedMaterial.EnableKeyword("_EMISSION");
                float e = QualitySettings.activeColorSpace == ColorSpace.Linear ? Mathf.LinearToGammaSpace(emission) : emission;
                renderer.sharedMaterial.SetColor("_EmissionColor", new Color(e, e, e));
            }
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            Assert.That(data.ProbePositions.Length, Is.GreaterThan(20));
            using TracedGiRuntime runtime = Runtime(data);
            runtime.ProbeBudget = probesPerFrame > 0 ? probesPerFrame : Mathf.Max(1, data.ProbePositions.Length / 4);
            Converge(runtime, new TracedGiLights());

            var sh = new Vector4[runtime.ProbeSHBuffer.count];
            runtime.ProbeSHBuffer.GetData(sh);
            float expected = emission / (1f - albedo);
            int inside = 0;
            for (int p = 0; p < data.ProbePositions.Length; p++) {
                Vector3 position = data.ProbePositions[p];
                if (Mathf.Abs(position.x) > 1.9f || Mathf.Abs(position.z) > 1.9f || position.y < 0.1f || position.y > 2.4f) {
                    continue;
                }
                inside++;
                Vector4 red = sh[p * 3]; // layer 0
                Assert.That(red.w, Is.EqualTo(expected).Within(expected * 0.06f), $"probe {p} at {position}: L0");
                Assert.That(((Vector3)red).magnitude, Is.LessThan(expected * 0.1f), $"probe {p} at {position}: L1");
            }
            Assert.That(inside, Is.GreaterThan(5));
        }

        // A lamp inside the room: a reader inside is lit, one just outside the wall reads nothing, though the probes around
        // it include some inside the room: a ray to each shows the wall between.
        [Test]
        public void AReaderOutsideTheWallReadsNoLightFromInside() {
            ClosedRoom(Color.white);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(0.5f, 1.5f, 0.3f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 10f;
            light.bounceIntensity = 1f;
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(6f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            runtime.SetReaders(new List<Vector3> { new Vector3(-0.7f, 1.1f, -0.4f), new Vector3(-2.6f, 1.1f, -0.4f) });
            Converge(runtime, new TracedGiLights());

            var sh = new Vector4[runtime.ReaderSH.count];
            runtime.ReaderSH.GetData(sh);
            float inside = sh[0].w, outside = sh[3].w;
            Assert.That(inside, Is.GreaterThan(0.01f), "the reader inside is lit");
            Assert.That(Mathf.Abs(outside), Is.LessThan(inside * 1e-4f), "the reader outside reads nothing from inside");
        }
    }
}
