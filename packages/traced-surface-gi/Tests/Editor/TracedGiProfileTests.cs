using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// What the light costs (step 7 of the plan), on the Rooms sample's built data with its lamp: milliseconds per frame
    /// while it converges, frames until it settles at two budgets, the frame after the lamp moves, and GPU memory.
    /// Explicit: run with --include-explicit true. Needs the demo project's link to the samples.
    /// </summary>
    sealed class TracedGiProfileTests : TracedGiTestScene {
        const string RoomsData = "Assets/_Samples/traced-surface-gi/Rooms/Rooms/Traced GI Volume.tracedgi.bytes";

        // One frame, timed on the CPU from submitting it to a 4-byte readback after it: the GPU's time plus a little.
        static double Frame(TracedGiRuntime runtime, TracedGiLights lights, GraphicsBuffer fence) {
            uint moved = lights.Update(out bool changed, out uint fresh);
            var commands = new CommandBuffer();
            bool recorded = runtime.Record(commands, TracedGiView.Light, 0, lights.Occupied, moved, fresh, lights.Data, lights.Multipliers, default, changed);
            var watch = Stopwatch.StartNew();
            Graphics.ExecuteCommandBuffer(commands);
            AsyncGPUReadback.Request(fence, 4, 0).WaitForCompletion();
            double ms = watch.Elapsed.TotalMilliseconds;
            AsyncGPUReadback.WaitAllRequests();
            commands.Release();
            return recorded ? ms : 0.0;
        }

        [Test, Explicit]
        public void RoomsCost() {
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(RoomsData);
            if (asset == null) {
                Assert.Ignore($"{RoomsData} not found: link the samples (scripts/setup-samples-link).");
            }
            TracedGiData data = TracedGiData.FromBytes(asset.bytes);
            GameObject lamp = Track(new GameObject("Lamp"));
            lamp.transform.position = new Vector3(-2.2f, 2.1f, -0.6f);
            var light = lamp.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 9f;
            light.intensity = 3f;
            using var fence = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            var compute = Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath);
            var report = new List<string>();

            foreach (int budget in new[] { 4096, 256 }) {
                using var runtime = new TracedGiRuntime(compute, data) { Budget = budget };
                var lights = new TracedGiLights();
                var times = new List<double>();
                int frames = 0;
                for (; frames < 20000 && (frames < 2 || runtime.Converging != 0u); frames++) {
                    times.Add(Frame(runtime, lights, fence));
                }
                times.Sort();
                double settled = Frame(runtime, lights, fence);
                lamp.transform.position += new Vector3(0.8f, 0f, 0.4f);
                double moved = Frame(runtime, lights, fence);
                double after = Frame(runtime, lights, fence);
                lamp.transform.position -= new Vector3(0.8f, 0f, 0.4f);
                report.Add($"budget {budget} records ({budget * 64:N0} rays) a frame: settled after {frames} frames; " +
                    $"a converging frame {times[times.Count / 2]:F2} ms median, {times[times.Count * 9 / 10]:F2} ms at the 90th percentile; " +
                    $"a settled frame {settled:F2} ms; the frame the lamp moves {moved:F2} ms, the next {after:F2} ms; " +
                    $"{runtime.GpuBytes / 1024f / 1024f:F1} MB of GPU memory");
            }
            Debug.Log($"Traced GI, Rooms sample: {data.TexelCount:N0} texels, {data.RecordCount:N0} records, {data.ProbePositions.Length} probes, " +
                $"{data.BvhTriangles.Length / 3} triangles ({SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}). " + string.Join(" | ", report));
        }
    }
}
