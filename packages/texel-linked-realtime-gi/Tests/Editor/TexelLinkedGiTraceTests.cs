using System.Collections.Generic;
using System.Threading.Tasks;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// The bake's rays on the GPU: the GPU tracer finds the hits the CPU's tree finds and makes each texel's rays as the CPU
    /// does, records the openings a ray crosses, and a bake comes out as the same bytes twice and whatever its slices' size.
    /// </summary>
    public class TexelLinkedGiTraceTests {
        // The bake's scenes, far from the world's origin; the tracer's, relative to a volume's centre as the bake traces.
        static readonly Vector3 s_centre = new Vector3(2000f, 1f, -60f);
        static readonly Vector3 s_local = new Vector3(0.5f, 1f, -0.25f);

        readonly List<Object> _created = new List<Object>();
        TexelLinkedGiVolume _volume;

        [SetUp]
        public void SetUp() {
            if (!TexelLinkedGiTracer.Supported) {
                Assert.Ignore("This machine cannot run compute shaders.");
            }
        }

        [TearDown]
        public void TearDown() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
        }

        [Test]
        public void TheGpuTracerFindsTheCpuTreesHits() {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            Clutter(vertices, indices);
            var bvh = new TriangleBvh(vertices, indices);
            using var tracer = new TexelLinkedGiTracer(vertices, indices, new TexelLinkedGiOpening[0]);

            // A million rays from points on the triangles' fronts, cosine-weighted around their normals.
            const int count = 1 << 20;
            var origins = new Vector4[count];
            var directions = new Vector4[count];
            var random = new System.Random(7);
            int triangles = indices.Count / 3;
            for (int i = 0; i < count; i++) {
                int t = random.Next(triangles);
                Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
                float u = (float)random.NextDouble(), v = (float)random.NextDouble();
                if (u + v > 1f) {
                    u = 1f - u;
                    v = 1f - v;
                }
                Vector3 p = a + (b - a) * u + (c - a) * v;
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                Vector3 origin = TexelLinkedGiRays.Offset(p, n);
                origins[i] = new Vector4(origin.x, origin.y, origin.z, 1e4f);
                directions[i] = TexelLinkedGiRays.CosineDirection(i % 256, 256, (uint)(i / 256), n);
            }
            TexelLinkedGiTracer.Records gpu = tracer.TraceRays(origins, directions);
            var cpu = new TriangleBvh.Hit[count];
            var found = new bool[count];
            Parallel.For(0, count, i => found[i] = bvh.Trace(origins[i], directions[i], 0f, 1e4f, out cpu[i]));

            Assert.That(Compare(gpu, found, cpu, out string report), Is.LessThanOrEqualTo(count / 100000), report);
        }

        [Test]
        public void TheGpuMakesEachTexelsRaysAsTheCpuDoes() {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            Clutter(vertices, indices);
            var bvh = new TriangleBvh(vertices, indices);
            using var tracer = new TexelLinkedGiTracer(vertices, indices, new TexelLinkedGiOpening[0]);

            // 4,096 texels of 1 to 4 sample points on the floor and the walls, 256 rays each.
            const int texelCount = 4096, rays = 256;
            var random = new System.Random(11);
            var texels = new (int first, int count, uint pattern)[texelCount];
            var positions = new List<Vector4>();
            var normals = new List<Vector4>();
            Vector3[] faces = { Vector3.up, Vector3.right, Vector3.left, Vector3.forward, Vector3.back };
            for (int t = 0; t < texelCount; t++) {
                Vector3 n = faces[t % faces.Length];
                Vector3 onFace = s_local - n * 1.999f;
                int samples = 1 + random.Next(4);
                texels[t] = (positions.Count, samples, TexelLinkedGiRays.Hash((uint)t));
                for (int s = 0; s < samples; s++) {
                    Vector3 spread = Vector3.ProjectOnPlane(new Vector3((float)random.NextDouble() - 0.5f, (float)random.NextDouble() - 0.5f,
                        (float)random.NextDouble() - 0.5f) * 3f, n);
                    positions.Add(onFace + spread);
                    normals.Add(n);
                }
            }
            TexelLinkedGiTracer.Records gpu = tracer.Trace(texels, positions.ToArray(), normals.ToArray(), rays, 1e4f);
            var cpu = new TriangleBvh.Hit[texelCount * rays];
            var found = new bool[texelCount * rays];
            Parallel.For(0, texelCount, t => {
                for (int r = 0; r < rays; r++) {
                    int s = texels[t].first + r % texels[t].count;
                    Vector3 direction = TexelLinkedGiRays.CosineDirection(r, rays, texels[t].pattern, normals[s]);
                    Vector3 origin = TexelLinkedGiRays.Offset(positions[s], normals[s]);
                    found[t * rays + r] = bvh.Trace(origin, direction, 0f, 1e4f, out cpu[t * rays + r]);
                }
            });

            // The GPU's sines and cosines are not the CPU's to the last bit: a ray grazing an edge may land on its other side.
            Assert.That(Compare(gpu, found, cpu, out string report), Is.LessThanOrEqualTo(gpu.Count / 1000), report);
        }

        [Test]
        public void ARayThroughTwoOpeningsRecordsBoth() {
            // Two openings 1 m square across +x at x = 1 and x = 3, listed far one first, and a wall facing them at x = 5.
            TexelLinkedGiOpening far = Opening(s_local + new Vector3(3f, -0.5f, 0f));
            TexelLinkedGiOpening near = Opening(s_local + new Vector3(1f, -0.5f, 0f));
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            Quad(vertices, indices, s_local + new Vector3(5f, 0f, 0f), Vector3.left, 20f);
            using var tracer = new TexelLinkedGiTracer(vertices, indices, new[] { far, near });

            Vector4 Origin(Vector3 offset, float tMax) {
                Vector3 o = s_local + offset;
                return new Vector4(o.x, o.y, o.z, tMax);
            }
            TexelLinkedGiTracer.Records records = tracer.TraceRays(
                new[] {
                    Origin(Vector3.zero, 1e4f), Origin(new Vector3(0f, 2f, 0f), 1e4f), Origin(new Vector3(2f, 0f, 0f), 1e4f),
                    Origin(new Vector3(4f, 0f, 0f), 1e4f), Origin(Vector3.zero, 2f),
                },
                new Vector4[] { Vector3.right, Vector3.right, Vector3.right, Vector3.left, Vector3.right });
            const uint none = TexelLinkedGiTracer.NoOpening;

            Assert.That(records[0].Triangle, Is.Not.EqualTo(TexelLinkedGiTracer.NoTriangle), "through both, onto the wall");
            Assert.That(records[0].T, Is.EqualTo(5f).Within(1e-3f));
            Assert.That((records[0].FirstOpening, records[0].SecondOpening), Is.EqualTo((1u, 0u)), "the near opening first");
            Assert.That((records[1].FirstOpening, records[1].SecondOpening), Is.EqualTo((none, none)), "above both");
            Assert.That((records[2].FirstOpening, records[2].SecondOpening), Is.EqualTo((0u, none)), "past the near one already");
            Assert.That(records[3].Triangle, Is.EqualTo(TexelLinkedGiTracer.NoTriangle), "back the other way, into the sky");
            Assert.That((records[3].FirstOpening, records[3].SecondOpening), Is.EqualTo((0u, 1u)), "a ray escaping records its openings");
            Assert.That((records[4].FirstOpening, records[4].SecondOpening), Is.EqualTo((1u, none)), "a ray ending first crosses one");
        }

        [Test]
        public void ABakeIsTheSameTwice() {
            Scene();
            byte[] first = TexelLinkedGiBaker.Compute(_volume).Data.ToBytes();
            byte[] second = TexelLinkedGiBaker.Compute(_volume).Data.ToBytes();
            Assert.That(second, Is.EqualTo(first));
        }

        [Test]
        public void ABakeIsTheSameTwiceWhereTexelsSeeMoreThanTheirTableHolds() {
            // A hall so large that its texels each see thousands of others: their tables on the GPU overflow.
            using var scene = new TestScene();
            Material grey = scene.Material(0.5f);
            Vector3 centre = new Vector3(400f, 2f, 300f);
            scene.Slab(centre + new Vector3(0f, -1.55f, 0f), new Vector3(9.2f, 0.1f, 9.2f), grey);
            scene.Slab(centre + new Vector3(0f, 1.55f, 0f), new Vector3(9.2f, 0.1f, 9.2f), grey);
            foreach (float side in new[] { -4.55f, 4.55f }) {
                scene.Slab(centre + new Vector3(side, 0f, 0f), new Vector3(0.1f, 3f, 9.2f), grey);
                scene.Slab(centre + new Vector3(0f, 0f, side), new Vector3(9f, 3f, 0.1f), grey);
            }
            scene.Room("Hall", centre, new Vector3(9f, 3f, 9f));
            TexelLinkedGiVolume volume = scene.MakeVolume(centre, new Vector3(11f, 5f, 11f), rays: 2048);
            TexelLinkedGiBaker.Result first = TexelLinkedGiBaker.Compute(volume), second = TexelLinkedGiBaker.Compute(volume);
            Assert.That(first.Retraced, Is.GreaterThan(0), "texels whose table overflowed");
            Assert.That(second.Retraced, Is.EqualTo(first.Retraced), "the same texels overflow");
            Assert.That(System.Linq.Enumerable.SequenceEqual(second.Data.ToBytes(), first.Data.ToBytes()), "the same bytes");

            // Traced again in parts, each texel has all its candidates: the light through its links is what the CPU's give, which has no such table.
            // One half of the hall is lit.
            Vector3[] direct = System.Array.ConvertAll(first.Data.TexelPositions, p => p.x > centre.x ? Vector3.one : Vector3.zero);
            Vector3[] gpu = TexelLinkedGiCpuSolver.Run(first.Data, direct, 4);
            Vector3[] cpu = TexelLinkedGiCpuSolver.Run(TexelLinkedGiBaker.Compute(volume, gpu: false).Data, direct, 4);
            Assert.That(gpu.Length, Is.EqualTo(cpu.Length));
            float difference = 0f, sum = 0f;
            for (int i = 0; i < cpu.Length; i++) {
                difference += Mathf.Abs(gpu[i].x - cpu[i].x);
                sum += cpu[i].x;
            }
            Assert.That(sum, Is.GreaterThan(0f));
            Assert.That(difference / sum, Is.LessThan(0.01f), "the light differs from the CPU's by under 1 % on average");
        }

        [Test]
        public void TheSliceSizeDoesNotChangeTheBake() {
            Scene();
            // About 3,000 texels at 64 rays: slices of 2,048 texels, and of 256.
            byte[] whole = TexelLinkedGiBaker.Compute(_volume, sliceRays: 1 << 17).Data.ToBytes();
            byte[] eighths = TexelLinkedGiBaker.Compute(_volume, sliceRays: 1 << 14).Data.ToBytes();
            Assert.That(eighths, Is.EqualTo(whole));
        }

        // Counts the rays whose GPU record is not the CPU's hit: a hit against a miss, or distances more than 0.1 mm apart.
        // Another triangle at the same distance is the same hit (an edge two triangles share), and so is its side.
        static int Compare(TexelLinkedGiTracer.Records gpu, bool[] found, TriangleBvh.Hit[] cpu, out string report) {
            int hits = 0, missed = 0, extra = 0, farther = 0, side = 0;
            for (int i = 0; i < gpu.Count; i++) {
                bool gpuFound = gpu[i].Triangle != TexelLinkedGiTracer.NoTriangle;
                if (found[i] && !gpuFound) {
                    missed++;
                } else if (!found[i] && gpuFound) {
                    extra++;
                } else if (found[i]) {
                    hits++;
                    if (Mathf.Abs(gpu[i].T - cpu[i].T) > 1e-4f) {
                        farther++;
                    } else if (gpu[i].Triangle == cpu[i].Triangle && gpu[i].BackFace != cpu[i].BackFace) {
                        side++;
                    }
                }
            }
            report = $"{gpu.Count:N0} rays, {hits:N0} hits on both; {missed} hits the GPU missed, {extra} it found the CPU did not, " +
                $"{farther} at other distances, {side} on the other side";
            return missed + extra + farther + side;
        }

        // A closed room 4 m inside around the centre, facing in, with 60 boxes of 0.1 to 1 m standing and floating in it.
        static void Clutter(List<Vector3> vertices, List<int> indices) {
            Box(vertices, indices, s_local, new Vector3(4f, 4f, 4f), inward: true);
            var random = new System.Random(3);
            for (int b = 0; b < 60; b++) {
                var size = new Vector3(0.1f + 0.9f * (float)random.NextDouble(), 0.1f + 0.9f * (float)random.NextDouble(),
                    0.1f + 0.9f * (float)random.NextDouble());
                var place = new Vector3((float)random.NextDouble() * 3f - 1.5f, (float)random.NextDouble() * 3f - 1.5f,
                    (float)random.NextDouble() * 3f - 1.5f);
                Box(vertices, indices, s_local + place, size, inward: false);
            }
        }

        // A box's six faces, two triangles each, their fronts out of it or into it.
        static void Box(List<Vector3> vertices, List<int> indices, Vector3 centre, Vector3 size, bool inward) {
            Vector3[] axes = { Vector3.right, Vector3.up, Vector3.forward };
            for (int axis = 0; axis < 3; axis++) {
                for (int sign = -1; sign <= 1; sign += 2) {
                    Vector3 normal = axes[axis] * sign;
                    Vector3 u = axes[(axis + 1) % 3] * size[(axis + 1) % 3] * 0.5f;
                    Vector3 v = axes[(axis + 2) % 3] * size[(axis + 2) % 3] * 0.5f;
                    Vector3 middle = centre + normal * size[axis] * 0.5f;
                    Face(vertices, indices, middle - u - v, middle + u - v, middle + u + v, middle - u + v, inward ? -normal : normal);
                }
            }
        }

        // A square of a side facing a direction.
        static void Quad(List<Vector3> vertices, List<int> indices, Vector3 centre, Vector3 normal, float side) {
            HemiOct.Basis(normal, out Vector3 tangent, out Vector3 bitangent);
            Vector3 u = tangent * side * 0.5f, v = bitangent * side * 0.5f;
            Face(vertices, indices, centre - u - v, centre + u - v, centre + u + v, centre - u + v, normal);
        }

        // Two triangles over four corners in order round, wound so that their fronts face the normal: cross(b - a, c - a)
        // is a front's normal, as TriangleBvh reads it.
        static void Face(List<Vector3> vertices, List<int> indices, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 normal) {
            bool flip = Vector3.Dot(Vector3.Cross(b - a, c - a), normal) < 0f;
            int first = vertices.Count;
            vertices.Add(a);
            vertices.Add(b);
            vertices.Add(c);
            vertices.Add(d);
            indices.AddRange(flip ? new[] { first, first + 2, first + 1, first, first + 3, first + 2 }
                : new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
        }

        TexelLinkedGiOpening Opening(Vector3 bottom) {
            var go = new GameObject("Opening");
            _created.Add(go);
            go.transform.position = bottom;
            TexelLinkedGiOpening opening = go.AddComponent<TexelLinkedGiOpening>();
            opening.Set(Vector3.zero, Vector3.right, new Vector2(1f, 1f), 0.1f);
            return opening;
        }

        // A room 3 m inside of six slabs with a doorway, a block standing in it, a room beside it through the doorway,
        // and a volume of 25 cm texels at 64 rays.
        void Scene() {
            Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(6.3f, 0.1f, 3.2f));
            Slab(s_centre + new Vector3(0f, 3.05f, 0f), new Vector3(6.3f, 0.1f, 3.2f));
            Slab(s_centre + new Vector3(-3.1f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f));
            Slab(s_centre + new Vector3(3.1f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f));
            Slab(s_centre + new Vector3(0f, 1.5f, -1.55f), new Vector3(6.3f, 3f, 0.1f));
            Slab(s_centre + new Vector3(0f, 1.5f, 1.55f), new Vector3(6.3f, 3f, 0.1f));
            Slab(s_centre + new Vector3(0f, 1.5f, -0.95f), new Vector3(0.1f, 3f, 1.1f));
            Slab(s_centre + new Vector3(0f, 1.5f, 0.95f), new Vector3(0.1f, 3f, 1.1f));
            Slab(s_centre + new Vector3(0f, 2.5f, 0f), new Vector3(0.1f, 1f, 0.8f));
            Slab(s_centre + new Vector3(-1.5f, 0.4f, 0.3f), new Vector3(0.8f, 0.8f, 0.6f));
            Room("West", s_centre + new Vector3(-1.55f, 1.5f, 0f), new Vector3(3f, 3f, 3f));
            Room("East", s_centre + new Vector3(1.55f, 1.5f, 0f), new Vector3(3f, 3f, 3f));
            var go = new GameObject("Doorway");
            _created.Add(go);
            go.transform.position = s_centre;
            go.AddComponent<TexelLinkedGiOpening>().Set(Vector3.zero, Vector3.right, new Vector2(0.8f, 2f), 0.1f);

            var volume = new GameObject("Texel Linked GI Volume");
            _created.Add(volume);
            volume.transform.position = s_centre + new Vector3(0f, 1.5f, 0f);
            _volume = volume.AddComponent<TexelLinkedGiVolume>();
            var serialized = new SerializedObject(_volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(10f, 6f, 6f);
            serialized.FindProperty("_texelSize").floatValue = 0.25f;
            serialized.FindProperty("_raysPerTexel").intValue = 64;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        void Room(string name, Vector3 position, Vector3 size) {
            var go = new GameObject(name);
            _created.Add(go);
            go.transform.position = position;
            go.AddComponent<TexelLinkedGiRoom>().SetBox(Vector3.zero, size);
        }

        void Slab(Vector3 position, Vector3 size) {
            var go = new GameObject("Slab");
            _created.Add(go);
            go.transform.position = position;
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Vector3[] corners = cube.vertices;
            for (int i = 0; i < corners.Length; i++) {
                corners[i] = Vector3.Scale(corners[i], size);
            }
            var mesh = new Mesh { vertices = corners, normals = cube.normals, uv = cube.uv, triangles = cube.triangles };
            UnwrapParam.SetDefaults(out UnwrapParam settings);
            settings.packMargin = 0.1f;
            Unwrapping.GenerateSecondaryUVSet(mesh, settings);
            mesh.RecalculateBounds();
            _created.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var material = new Material(Shader.Find("Texel Linked GI/Lit"));
            _created.Add(material);
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
        }
    }
}
