using System.Diagnostics;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// Times one update of every face for scenes of random boxes, on whatever GPU runs the tests. Explicit, so it
    /// only runs when asked for: it measures, it does not check. The time includes one readback to wait for the GPU.
    /// </summary>
    [Explicit("Measures the update cost; run it by hand.")]
    public class FaceCachePerformanceTests {
        const int Updates = 20;

        [TestCase(64)]
        [TestCase(256)]
        [TestCase(1024)]
        public void MeasureUpdateCost(int boxCount) {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            var compute = Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath);
            var random = new System.Random(42);
            var boxes = new GpuBox[boxCount];
            var surfaces = new PackedHalf4[boxCount];
            for (int i = 0; i < boxCount; i++) {
                Quaternion rotation = Quaternion.Euler(0f, (float)random.NextDouble() * 360f, 0f);
                var center = new Vector3(Range(random, -20f, 20f), Range(random, 0f, 10f), Range(random, -20f, 20f));
                var halfSize = new Vector3(Range(random, 0.2f, 2f), Range(random, 0.2f, 2f), Range(random, 0.2f, 2f));
                boxes[i] = GpuBox.FromAxes(center, rotation * Vector3.right, rotation * Vector3.up, rotation * Vector3.forward, halfSize);
                surfaces[i] = PackedHalf4.From(new Vector4(0.5f, 0.5f, 0.5f, 1f));
            }

            using var cache = new FaceCache(compute, boxCount);
            using var commands = new CommandBuffer();
            cache.SetBoxes(boxes, 0, boxCount);
            cache.SetSurfaces(surfaces, 0, boxCount);
            var settings = new FaceCache.Settings {
                RayGroupsPerUpdate = 1,
                FacesPerUpdate = cache.FaceCount,
                HistoryLength = 16,
                HistoryAfterChange = 4,
                RayOffset = 0.002f,
                MaxRayDistance = 1000f,
            };
            var lighting = new FaceCache.Lighting {
                SunDirection = new Vector3(0.3f, 0.8f, -0.5f).normalized,
                SunColor = Color.white,
                Sky = new SHCoefficients {
                    SHAr = new Vector4(0f, 0f, 0f, 0.5f),
                    SHAg = new Vector4(0f, 0f, 0f, 0.6f),
                    SHAb = new Vector4(0f, 0f, 0f, 0.8f),
                },
            };

            void RunUpdates(int count) {
                for (int i = 0; i < count; i++) {
                    commands.Clear();
                    cache.Update(commands, settings, lighting);
                    Graphics.ExecuteCommandBuffer(commands);
                }
                cache.Read();
            }

            RunUpdates(3); // warm up: shader compile, first-use costs
            var watch = Stopwatch.StartNew();
            RunUpdates(Updates);
            watch.Stop();

            double milliseconds = watch.Elapsed.TotalMilliseconds / Updates;
            string report = $"Simple GI: {boxCount} boxes, {cache.FaceCount} faces x 64 rays: {milliseconds:F3} ms per full update " +
                $"({SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType})";
            Debug.Log(report);
            TestContext.WriteLine(report);
        }

        static float Range(System.Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);
    }
}
