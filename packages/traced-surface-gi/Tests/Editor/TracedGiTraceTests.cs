using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Acurati.TracedGi.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Acurati.TracedGi.Tests {
    /// <summary>
    /// Rays on the GPU (TracedGiTrace.hlsl, step 2 of the plan) against the CPU's reference, TriangleBvh, over the same
    /// triangles: the same nearest hit, the same face, the same answer to "anything in the way". Needs a graphics device.
    /// </summary>
    sealed class TracedGiTraceTests : TracedGiTestScene {
        const int GroupSize = 64;

        struct Ray {
            public Vector3 Origin;
            public Vector3 Direction;
            public float TMax;
        }

        static ComputeShader TraceShader() {
            var compute = Resources.Load<ComputeShader>("TracedGiTests/TraceRays");
            Assert.That(compute, Is.Not.Null, "TracedGiTests/TraceRays");
            return compute;
        }

        static TracedGiRuntime Runtime(TracedGiData data) =>
            new TracedGiRuntime(Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath), data);

        // The CPU's hierarchy over the GPU's triangles, in the GPU's order, so their indices agree.
        static TriangleBvh Reference(TracedGiData data) {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            for (int t = 0; t < data.BvhTriangles.Length / 3; t++) {
                Vector3 a = data.BvhTriangles[t * 3];
                vertices.Add(a);
                vertices.Add(a + (Vector3)data.BvhTriangles[t * 3 + 1]);
                vertices.Add(a + (Vector3)data.BvhTriangles[t * 3 + 2]);
                indices.Add(t * 3);
                indices.Add(t * 3 + 1);
                indices.Add(t * 3 + 2);
            }
            return new TriangleBvh(vertices, indices);
        }

        // Rays from every texel's sample points into its hemisphere, and some from anywhere in the volume in any
        // direction, some of them short.
        static List<Ray> Rays(TracedGiData data, int perPoint, int random) {
            var rays = new List<Ray>();
            var rng = new System.Random(7);
            float Next() => (float)rng.NextDouble();
            for (int t = 0; t < data.TexelCount; t++) {
                for (int s = 0; s < data.TexelSampleCount[t]; s++) {
                    Vector3 p = data.SamplePositions[t * 4 + s], n = data.SampleNormals[t * 4 + s];
                    for (int r = 0; r < perPoint; r++) {
                        Vector3 d = RandomDirection(Next);
                        rays.Add(new Ray { Origin = TracedGiBuilder.OffsetRayOrigin(p, n), Direction = Vector3.Dot(d, n) < 0f ? -d : d, TMax = 1e4f });
                    }
                }
            }
            for (int r = 0; r < random; r++) {
                var origin = new Vector3(Next() * 9f - 4.5f, Next() * 3f - 0.2f, Next() * 5f - 2.5f);
                rays.Add(new Ray { Origin = origin, Direction = RandomDirection(Next), TMax = r % 3 == 0 ? 0.5f : 1e4f });
            }
            return rays;
        }

        static Vector3 RandomDirection(System.Func<float> next) {
            float z = next() * 2f - 1f, phi = next() * 2f * Mathf.PI, r = Mathf.Sqrt(1f - z * z);
            return new Vector3(r * Mathf.Cos(phi), r * Mathf.Sin(phi), z);
        }

        static Vector4[] Trace(TracedGiRuntime runtime, ComputeShader compute, string kernelName, List<Ray> rays) {
            int kernel = compute.FindKernel(kernelName);
            using var origins = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rays.Count, 16);
            using var directions = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rays.Count, 16);
            using var results = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rays.Count, 16);
            origins.SetData(rays.Select(r => new Vector4(r.Origin.x, r.Origin.y, r.Origin.z, r.TMax)).ToArray());
            directions.SetData(rays.Select(r => (Vector4)r.Direction).ToArray());
            var commands = new CommandBuffer();
            runtime.BindTrace(commands, compute, kernel);
            commands.SetComputeBufferParam(compute, kernel, "_RayOrigins", origins);
            commands.SetComputeBufferParam(compute, kernel, "_RayDirections", directions);
            commands.SetComputeBufferParam(compute, kernel, "_Results", results);
            commands.SetComputeIntParam(compute, "_RayCount", rays.Count);
            commands.DispatchCompute(compute, kernel, (rays.Count + GroupSize - 1) / GroupSize, 1, 1);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            var output = new Vector4[rays.Count];
            results.GetData(output);
            return output;
        }

        [Test]
        public void NearestHitsMatchTheCpu() {
            TwoRooms();
            Box("Table", new Vector3(-2f, 0.75f, 0.5f), new Vector3(1.2f, 0.05f, 0.8f));
            Box("Ball", new Vector3(2f, 0.5f, 0f), Vector3.one * 0.6f, shape: PrimitiveType.Sphere);
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 6f, 6f))).Data;
            TriangleBvh reference = Reference(data);
            List<Ray> rays = Rays(data, 2, 2000);
            using TracedGiRuntime runtime = Runtime(data);
            Vector4[] gpu = Trace(runtime, TraceShader(), "Nearest", rays);

            int hits = 0, differ = 0;
            for (int r = 0; r < rays.Count; r++) {
                bool cpuHit = reference.Trace(rays[r].Origin, rays[r].Direction, 0f, rays[r].TMax, out TriangleBvh.Hit hit);
                bool gpuHit = gpu[r].w > 0.5f;
                if (cpuHit != gpuHit) {
                    // A ray grazing an edge shared by two triangles may hit one, the other or neither, by float rounding.
                    differ++;
                    continue;
                }
                if (!cpuHit) {
                    continue;
                }
                hits++;
                Assert.That(gpu[r].y, Is.EqualTo(hit.T).Within(1e-4f + hit.T * 1e-4f), $"ray {r}'s distance");
                int gpuTriangle = System.BitConverter.SingleToInt32Bits(gpu[r].x);
                if (gpuTriangle != hit.Triangle) {
                    differ++; // two triangles at the same distance: an edge
                    continue;
                }
                Assert.That(gpu[r].z > 0.5f, Is.EqualTo(hit.BackFace), $"ray {r}'s face");
            }
            // Rays from the rooms' outer faces (the roof's top, the walls' outsides) escape: about 40 % miss.
            Assert.That(hits, Is.GreaterThan(rays.Count / 3), "rays from inside the rooms hit something");
            Assert.That(differ, Is.LessThan(rays.Count / 1000 + 2), $"{differ} of {rays.Count} rays differ");
        }

        [Test]
        public void AnyHitsMatchTheCpu() {
            TwoRooms();
            Box("Ball", new Vector3(2f, 0.5f, 0f), Vector3.one * 0.6f, shape: PrimitiveType.Sphere);
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 6f, 6f))).Data;
            TriangleBvh reference = Reference(data);
            List<Ray> rays = Rays(data, 1, 4000);
            using TracedGiRuntime runtime = Runtime(data);
            Vector4[] gpu = Trace(runtime, TraceShader(), "Any", rays);

            int differ = 0, blocked = 0;
            for (int r = 0; r < rays.Count; r++) {
                bool cpu = reference.Trace(rays[r].Origin, rays[r].Direction, 0f, rays[r].TMax, out _);
                blocked += cpu ? 1 : 0;
                differ += cpu != gpu[r].w > 0.5f ? 1 : 0;
            }
            Assert.That(blocked, Is.GreaterThan(0));
            Assert.That(blocked, Is.LessThan(rays.Count), "the short rays leave some unblocked");
            Assert.That(differ, Is.LessThan(rays.Count / 1000 + 2), $"{differ} of {rays.Count} rays differ");
        }

        // Rays per second for cosine-weighted rays from texels, nearest hit, 64 to a texel: two rooms, furniture, and
        // 200 balls of 760 triangles that only block. Explicit: run with --include-explicit true.
        [Test, Explicit]
        public void RaysPerSecond() {
            TwoRooms();
            Mesh ball = Track(Object.Instantiate(Resources.GetBuiltinResource<Mesh>("New-Sphere.fbx")));
            ball.uv2 = null; // no lightmap UVs: an occluder
            for (int i = 0; i < 200; i++) {
                GameObject go = Box($"Ball {i}", new Vector3(-3.5f + (i % 20) * 0.37f, 0.3f + (i / 20) * 0.2f, -1.5f + (i % 7) * 0.45f), Vector3.one * 0.15f);
                go.GetComponent<MeshFilter>().sharedMesh = ball;
            }
            TracedGiData data = TracedGiBuilder.Compute(Volume(new Vector3(10f, 6f, 6f))).Data;
            using TracedGiRuntime runtime = Runtime(data);
            ComputeShader compute = TraceShader();
            int kernel = compute.FindKernel("Bench");
            const int rays = 1 << 20;
            using var points = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.TexelCount, 16);
            using var normals = new GraphicsBuffer(GraphicsBuffer.Target.Structured, data.TexelCount, 16);
            using var output = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rays, 4);
            points.SetData(Enumerable.Range(0, data.TexelCount).Select(t => (Vector4)data.SamplePositions[t * 4]).ToArray());
            normals.SetData(Enumerable.Range(0, data.TexelCount).Select(t => (Vector4)data.SampleNormals[t * 4]).ToArray());

            double Run(int dispatches) {
                var commands = new CommandBuffer();
                runtime.BindTrace(commands, compute, kernel);
                commands.SetComputeBufferParam(compute, kernel, "_Points", points);
                commands.SetComputeBufferParam(compute, kernel, "_Normals", normals);
                commands.SetComputeBufferParam(compute, kernel, "_BenchOut", output);
                commands.SetComputeIntParam(compute, "_PointCount", data.TexelCount);
                for (int d = 0; d < dispatches; d++) {
                    commands.SetComputeIntParam(compute, "_Seed", d * 7919);
                    commands.DispatchCompute(compute, kernel, rays / GroupSize, 1, 1);
                }
                var watch = Stopwatch.StartNew();
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.Request(output, 4, 0).WaitForCompletion();
                commands.Release();
                return watch.Elapsed.TotalMilliseconds;
            }
            Run(2); // warm up
            // Interleaved, best of several: this laptop's GPU timings drift within a session.
            double one = double.MaxValue, nine = double.MaxValue;
            for (int i = 0; i < 6; i++) {
                one = System.Math.Min(one, Run(1));
                nine = System.Math.Min(nine, Run(9));
            }
            double perDispatch = (nine - one) / 8.0;
            double raysPerSecond = rays / (perDispatch / 1000.0);
            Debug.Log($"Traced GI rays: {data.BvhTriangles.Length / 3:N0} triangles, {data.BvhNodes.Length / 8:N0} nodes, " +
                $"{data.TexelCount:N0} texels; {rays:N0} rays in {perDispatch:F2} ms: {raysPerSecond / 1e6:F0} million rays per second " +
                $"({SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}).");
            Assert.That(raysPerSecond, Is.GreaterThan(0));
        }
    }
}
