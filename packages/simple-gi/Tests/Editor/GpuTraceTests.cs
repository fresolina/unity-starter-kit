using System.Runtime.InteropServices;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.SimpleGi.Tests {
    /// <summary>
    /// Traces the same rays with the compute shader's SgTraceRay and with <see cref="BoxRay.Trace"/>, and
    /// checks that both find the same box, face and distance.
    /// </summary>
    public class GpuTraceTests {
        [StructLayout(LayoutKind.Sequential)]
        struct TestRay {
            public Vector4 OriginAndTMax;
            public Vector4 Direction;
        }

        const int BoxCount = 48;
        const int RayCount = 8192;

        [Test]
        public void GpuTraceMatchesTheCpuReference() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            ComputeShader compute = Resources.Load<ComputeShader>(FaceCache.ComputeResourcePath);
            Assert.That(compute, Is.Not.Null, "the compute shader is missing from Resources");

            var random = new System.Random(1234);
            GpuBox[] boxes = RandomBoxes(random);
            TestRay[] rays = RandomRays(random, boxes);
            Vector4[] gpuHits = TraceOnGpu(compute, boxes, rays);

            int mismatches = 0;
            int ties = 0;
            string firstMismatch = null;
            for (int i = 0; i < RayCount; i++) {
                Vector3 origin = rays[i].OriginAndTMax;
                float tMax = rays[i].OriginAndTMax.w;
                BoxRay.Trace(boxes, BoxCount, origin, rays[i].Direction, tMax, out float t, out int box, out int face);
                float gpuT = gpuHits[i].x;
                int gpuBox = Mathf.RoundToInt(gpuHits[i].y);
                int gpuFace = Mathf.RoundToInt(gpuHits[i].z);
                float tolerance = 1e-4f * (1f + Mathf.Abs(t));
                bool sameDistance = Mathf.Abs(gpuT - t) <= tolerance;
                if (box == gpuBox && (box < 0 || face == gpuFace) && sameDistance) {
                    continue;
                }
                // Two boxes (or two faces at an edge) at the same distance: rounding may pick either.
                if (sameDistance) {
                    ties++;
                    continue;
                }
                mismatches++;
                firstMismatch ??= $"ray {i}: CPU box {box} face {face} t {t}, GPU box {gpuBox} face {gpuFace} t {gpuT}";
            }

            Assert.That(mismatches, Is.Zero, firstMismatch);
            Assert.That(ties, Is.LessThan(RayCount / 100), "too many rays hit two things at the same distance");
        }

        static GpuBox[] RandomBoxes(System.Random random) {
            var boxes = new GpuBox[BoxCount];
            for (int i = 0; i < BoxCount; i++) {
                Quaternion rotation = Quaternion.Euler(Range(random, 0f, 360f), Range(random, 0f, 360f), Range(random, 0f, 360f));
                var center = new Vector3(Range(random, -10f, 10f), Range(random, -10f, 10f), Range(random, -10f, 10f));
                var halfSize = new Vector3(Range(random, 0.05f, 2f), Range(random, 0.05f, 2f), Range(random, 0.05f, 2f));
                boxes[i] = GpuBox.FromAxes(center, rotation * Vector3.right, rotation * Vector3.up, rotation * Vector3.forward, halfSize);
                if (i % 11 == 0) {
                    boxes[i].HalfSize.w = 0f; // switched off: must be skipped by both
                }
            }
            return boxes;
        }

        static TestRay[] RandomRays(System.Random random, GpuBox[] boxes) {
            var rays = new TestRay[RayCount];
            for (int i = 0; i < RayCount; i++) {
                var origin = new Vector3(Range(random, -12f, 12f), Range(random, -12f, 12f), Range(random, -12f, 12f));
                // Most rays aim at a box, so most of them hit something; some go anywhere.
                Vector3 target = i % 4 == 0
                    ? origin + new Vector3(Range(random, -1f, 1f), Range(random, -1f, 1f), Range(random, -1f, 1f))
                    : boxes[random.Next(BoxCount)].Center + new Vector3(Range(random, -1f, 1f), Range(random, -1f, 1f), Range(random, -1f, 1f));
                Vector3 direction = (target - origin).normalized;
                if (direction == Vector3.zero) {
                    direction = Vector3.up;
                }
                float tMax = i % 8 == 0 ? Range(random, 1f, 10f) : 1000f;
                rays[i] = new TestRay {
                    OriginAndTMax = new Vector4(origin.x, origin.y, origin.z, tMax),
                    Direction = direction,
                };
            }
            return rays;
        }

        static Vector4[] TraceOnGpu(ComputeShader compute, GpuBox[] boxes, TestRay[] rays) {
            int kernel = compute.FindKernel("CSTraceTest");
            var boxBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, BoxCount, GpuBox.Stride);
            var rayBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, RayCount, Marshal.SizeOf<TestRay>());
            var hitBuffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, RayCount, 16);
            // Closed boxes only, as BoxRay mirrors: a cache with no open box supplies the texel and coverage buffers.
            using var closed = new FaceCache(compute, BoxCount);
            try {
                boxBuffer.SetData(boxes);
                rayBuffer.SetData(rays);
                compute.SetBuffer(kernel, "_SgBoxes", boxBuffer);
                compute.SetBuffer(kernel, "_SgBoxTexels", closed.BoxTexelBuffer);
                compute.SetBuffer(kernel, "_SgBoxCoverage", closed.CoverageBuffer);
                compute.SetBuffer(kernel, "_SgTestRays", rayBuffer);
                compute.SetBuffer(kernel, "_SgTestHits", hitBuffer);
                compute.SetInt("_SgBoxCount", BoxCount);
                compute.SetInt("_SgTestRayCount", RayCount);
                compute.Dispatch(kernel, (RayCount + FaceCache.GroupSize - 1) / FaceCache.GroupSize, 1, 1);
                var hits = new Vector4[RayCount];
                hitBuffer.GetData(hits);
                return hits;
            } finally {
                boxBuffer.Release();
                rayBuffer.Release();
                hitBuffer.Release();
            }
        }

        static float Range(System.Random random, float min, float max) => min + (float)random.NextDouble() * (max - min);
    }
}
