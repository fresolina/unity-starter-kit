using System.Collections.Generic;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// The bake and the runtime on a closed room of six slabs, 2 m inside, far from anything else, whose answers can be
    /// worked out on paper: every inside texel sees only the room; a room glowing everywhere settles at its emission over
    /// one minus its albedo; and a light inside lights nothing outside.
    /// </summary>
    public class TexelLinkedGiTests {
        static readonly Vector3 s_centre = new Vector3(1000f, 1f, 0f);
        const float Albedo = 0.5f;
        const float Emission = 0.1f;

        readonly List<Object> _created = new List<Object>();
        TexelLinkedGiVolume _volume;

        [SetUp]
        public void SetUp() {
            _created.Clear();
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
        public void EveryTexelInsideAClosedRoomSeesOnlyTheRoom() {
            Room(Material(Albedo, 0f), false);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_volume).Data;

            int inside = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                Vector3 position = data.TexelPositions[p];
                Vector3 normal = data.TexelNormals[p];
                float sky = Mathf.HalfToFloat((ushort)(data.TexelSky[p * 2] & 0xFFFF));
                if (!IsInside(position, normal)) {
                    continue;
                }
                inside++;
                Assert.That(LinkSum(data, p) + sky, Is.EqualTo(1f).Within(0.02f), $"texel {p} at {position}");
                Assert.That(sky, Is.LessThan(0.005f), $"texel {p} at {position}");
            }
            Assert.That(inside, Is.GreaterThan(100), "the room's inside has texels");
        }

        [Test]
        public void TheTopOfTheRoomSeesOnlySky() {
            Room(Material(Albedo, 0f), false);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_volume).Data;

            int top = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                Vector3 position = data.TexelPositions[p];
                if (data.TexelNormals[p].y > 0.9f && position.y > s_centre.y + 1.09f) {
                    top++;
                    Assert.That(Mathf.HalfToFloat((ushort)(data.TexelSky[p * 2] & 0xFFFF)), Is.GreaterThan(0.98f), $"texel {p} at {position}");
                }
            }
            Assert.That(top, Is.GreaterThan(30));
        }

        [Test]
        public void AClosedRoomGlowingEverywhereSettlesAtItsEmissionOverOneMinusItsAlbedo() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            Room(Material(Albedo, Emission), false);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_volume).Data;

            // Every surface sends E + albedo * what it receives, and every inside texel receives what the room sends:
            // B = E + albedo * B, so B = E / (1 - albedo).
            Vector3[] incoming = Run(data, new Vector4[TexelLinkedGiLights.MaxLights * TexelLinkedGiLights.VectorsPerLight], 0, 60);
            float expected = Emission / (1f - Albedo);
            int inside = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                if (IsInside(data.TexelPositions[p], data.TexelNormals[p])) {
                    inside++;
                    Assert.That(incoming[p].x, Is.EqualTo(expected).Within(expected * 0.04f), $"texel {p} at {(Vector3)data.TexelPositions[p]}");
                }
            }
            Assert.That(inside, Is.GreaterThan(100));
        }

        [Test]
        public void AHallGlowingEverywhereSettlesAtItsEmissionOverOneMinusItsAlbedoThroughCoarseLinks() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            // A 6 m cube: each texel sees about 2,300 texels, far more than its links, so most of its view comes through
            // nodes high in the pyramid, and only if they average their texels right does the steady state hold.
            const float half = 3f;
            Material material = Material(Albedo, Emission);
            Slab(new Vector3(2f * half + 0.2f, 0.1f, 2f * half + 0.2f), new Vector3(0f, -half - 0.05f, 0f), material);
            Slab(new Vector3(2f * half + 0.2f, 0.1f, 2f * half + 0.2f), new Vector3(0f, half + 0.05f, 0f), material);
            Slab(new Vector3(0.1f, 2f * half, 2f * half), new Vector3(half + 0.05f, 0f, 0f), material);
            Slab(new Vector3(0.1f, 2f * half, 2f * half), new Vector3(-half - 0.05f, 0f, 0f), material);
            Slab(new Vector3(2f * half + 0.2f, 2f * half, 0.1f), new Vector3(0f, 0f, half + 0.05f), material);
            Slab(new Vector3(2f * half + 0.2f, 2f * half, 0.1f), new Vector3(0f, 0f, -half - 0.05f), material);
            Volume(new Vector3(8f, 8f, 8f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;
            Assert.That(CoarseShare(data, result.Pyramid, 2), Is.GreaterThan(0.3f), "a good part of the view comes through nodes of 1 m or more");

            float expected = Emission / (1f - Albedo);
            Vector3[] gpu = Run(data, new Vector4[TexelLinkedGiLights.MaxLights * TexelLinkedGiLights.VectorsPerLight], 0, 60);
            Vector3[] cpu = TexelLinkedGiCpuSolver.Run(data, null, 60);
            int inside = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                Vector3 local = result.SampleCentres[p] - s_centre;
                if (Mathf.Abs(local.x) < half && Mathf.Abs(local.y) < half + 0.01f && Mathf.Abs(local.z) < half
                    && Vector3.Dot(data.TexelNormals[p], -local) > 0f) {
                    inside++;
                    Assert.That(gpu[p].x, Is.EqualTo(expected).Within(expected * 0.04f), $"texel {p} at {result.SampleCentres[p]}, on the GPU");
                    Assert.That(cpu[p].x, Is.EqualTo(expected).Within(expected * 0.04f), $"texel {p} at {result.SampleCentres[p]}, on the CPU");
                }
            }
            Assert.That(inside, Is.GreaterThan(1000));
        }

        [Test]
        public void TheStrongestLinksSurviveTheBudget() {
            // A hundred small slabs, each with a surface of its own facing up, under a ceiling 1.4 m above them: a ceiling
            // texel sees a hundred charts, which merge into nothing larger, against a budget of 16 links. The slabs
            // nearest below it, which it sees best, must keep their own links, and its view stay whole.
            Material material = Material(Albedo, 0f);
            for (int x = 0; x < 10; x++) {
                for (int z = 0; z < 10; z++) {
                    Slab(new Vector3(0.3f, 0.1f, 0.3f), new Vector3((x - 4.5f) * 0.5f, 0f, (z - 4.5f) * 0.5f), material);
                }
            }
            Slab(new Vector3(5f, 0.1f, 5f), new Vector3(0f, 1.5f, 0f), material);
            Volume(new Vector3(8f, 4f, 8f));
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume, budget: 16);
            TexelLinkedGiData data = result.Data;

            int checkedTexels = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                Vector3 local = result.SampleCentres[p] - s_centre;
                if (data.TexelNormals[p].y > -0.9f || local.y < 1.4f || local.y > 1.46f || Mathf.Abs(local.x) > 2f || Mathf.Abs(local.z) > 2f) {
                    continue;
                }
                // The ceiling's underside, over the slabs: the slab straight below it.
                var below = new Vector3(Mathf.Round(local.x / 0.5f - 0.5f) * 0.5f + 0.25f, 0.05f, Mathf.Round(local.z / 0.5f - 0.5f) * 0.5f + 0.25f);
                if (Mathf.Abs(local.x - below.x) > 0.15f || Mathf.Abs(local.z - below.z) > 0.15f) {
                    continue;
                }
                checkedTexels++;
                bool[] holds = NodesHolding(data, t => {
                    Vector3 l = (Vector3)data.TexelPositions[t] - s_centre;
                    return data.TexelNormals[t].y > 0.9f && Mathf.Abs(l.x - below.x) < 0.16f && Mathf.Abs(l.z - below.z) < 0.16f && l.y < 0.1f;
                });
                bool linked = false;
                for (int k = 0; k < data.LinksPerTexel; k++) {
                    uint link = data.Links[k * data.TexelCount + p];
                    linked |= link >> 16 != 0u && holds[link & 0xFFFFu];
                }
                Assert.That(linked, Is.True, $"the ceiling texel at {local} keeps a link to the slab below it, at {below}");
                Assert.That(LinkSum(data, p) + Mathf.HalfToFloat((ushort)(data.TexelSky[p * 2] & 0xFFFF)), Is.EqualTo(1f).Within(0.02f),
                    $"texel at {local}: links {LinkSum(data, p)}, sky {Mathf.HalfToFloat((ushort)(data.TexelSky[p * 2] & 0xFFFF))}; rays by fate {string.Join(", ", result.RayFates)}");
            }
            Assert.That(checkedTexels, Is.GreaterThan(30));
            Assert.That(result.LinksMost, Is.LessThanOrEqualTo(16));
        }

        [Test]
        public void NoTexelOutsideAClosedRoomLinksToItsInside() {
            Room(Material(Albedo, 0f), true);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;

            bool[] inside = NodesHolding(data, t => FacesIn(data.TexelPositions[t], data.TexelNormals[t]));
            int outside = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                Vector3 position = data.TexelPositions[p];
                if (!IsOutside(position, data.TexelNormals[p])) {
                    continue;
                }
                outside++;
                for (int k = 0; k < data.LinksPerTexel; k++) {
                    uint link = data.Links[k * data.TexelCount + p];
                    Assert.That((link >> 16) == 0u || !inside[link & 0xFFFFu], Is.True,
                        $"texel {p} at {position} outside links to node {link & 0xFFFFu} inside");
                }
            }
            Assert.That(outside, Is.GreaterThan(1000));
        }

        [Test]
        public void ASliverOfRoofOverhangingTheWallsLinksNothingOutsideToTheInside() {
            Room(Material(Albedo, 0f), true, roofOverhang: true);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;

            bool[] inside = NodesHolding(data, t => FacesIn(result.SampleCentres[t], data.TexelNormals[t]));
            int outside = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                if (!IsOutside(result.SampleCentres[p], data.TexelNormals[p])) {
                    continue;
                }
                outside++;
                for (int k = 0; k < data.LinksPerTexel; k++) {
                    uint link = data.Links[k * data.TexelCount + p];
                    Assert.That((link >> 16) == 0u || !inside[link & 0xFFFFu], Is.True,
                        $"texel {p} outside, gathering at {result.SampleCentres[p]}, links to node {link & 0xFFFFu} inside");
                }
            }
            Assert.That(outside, Is.GreaterThan(1000));
        }

        [Test]
        public void AFloorRunningOutUnderAWallKeepsItsTwoSidesApart() {
            Room(Material(Albedo, 0f), false, floorRunsOut: true);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_volume);
            TexelLinkedGiData data = result.Data;
            TexelLinkedGiPyramid pyramid = result.Pyramid;

            // A texel is on the side its kept sample points are on: one straddling the wall's foot has its centroid
            // under the wall, but gathers its light, and is seen, beside it.
            bool Inside(int t) {
                Vector3 local = result.SampleCentres[t] - s_centre;
                return Mathf.Abs(local.x) < 1f && Mathf.Abs(local.y) < 1.01f && Mathf.Abs(local.z) < 1f
                    && Vector3.Dot(data.TexelNormals[t], -local) > 0f;
            }
            bool OnFloorOutside(int t) => data.TexelNormals[t].y > 0.9f && Mathf.Abs(result.SampleCentres[t].y - (s_centre.y - 1f)) < 0.01f
                && result.SampleCentres[t].x - s_centre.x > 1.1f;
            bool[] holdsInside = NodesHolding(data, Inside);
            bool[] holdsOutside = NodesHolding(data, OnFloorOutside);
            for (int node = 0; node < data.NodeCount; node++) {
                Assert.That(holdsInside[node] && holdsOutside[node] && pyramid.NodeValid[node], Is.False,
                    $"node {node} of level {pyramid.NodeLevel[node]}, a sender, holds texels of the floor on both sides of the wall");
            }
            int floorOutside = 0;
            for (int p = 0; p < data.TexelCount; p++) {
                if (!OnFloorOutside(p)) {
                    continue;
                }
                floorOutside++;
                for (int k = 0; k < data.LinksPerTexel; k++) {
                    uint link = data.Links[k * data.TexelCount + p];
                    Assert.That((link >> 16) == 0u || !holdsInside[link & 0xFFFFu], Is.True,
                        $"texel {p} of the floor outside, gathering at {result.SampleCentres[p]}, links to node {link & 0xFFFFu} inside");
                }
            }
            Assert.That(floorOutside, Is.GreaterThan(10), "the floor outside has texels");
        }

        [Test]
        public void ALightInsideAClosedRoomLeavesTheGroundOutsideDark() {
            if (!SystemInfo.supportsComputeShaders) {
                Assert.Ignore("This platform has no compute shaders.");
            }
            Room(Material(Albedo, 0f), true);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_volume).Data;
            var lights = new Vector4[TexelLinkedGiLights.MaxLights * TexelLinkedGiLights.VectorsPerLight];
            lights[0] = new Vector4(s_centre.x, s_centre.y, s_centre.z, 1f); // a point light in the middle of the room
            lights[1] = new Vector4(10f, 10f, 10f, 1f / (10f * 10f));

            Vector3[] incoming = Run(data, lights, 1, 30);

            int inside = 0, ground = 0;
            float insideSum = 0f, groundMost = 0f;
            Vector3 brightest = Vector3.zero;
            for (int p = 0; p < data.TexelCount; p++) {
                Vector3 position = data.TexelPositions[p];
                if (IsInside(position, data.TexelNormals[p])) {
                    inside++;
                    insideSum += incoming[p].x;
                    Assert.That(incoming[p].x, Is.GreaterThan(0.05f), $"inside texel {p} at {position} gets the light's bounce");
                } else if (position.y < s_centre.y - 1.5f) {
                    ground++;
                    if (incoming[p].x > groundMost) {
                        groundMost = incoming[p].x;
                        brightest = position;
                    }
                }
            }
            Assert.That(inside, Is.GreaterThan(100));
            Assert.That(ground, Is.GreaterThan(100));
            // No ray from outside reaches the inside (the test above), so only a trace gets out, as direct light: a texel's
            // visibility map is filtered over the four cells nearest the light's direction, and at the ground's far corners
            // one of them looks past the room at the horizon. That trace is about 1e-8 of the light inside, measured; allow
            // a millionth, twenty stops below it.
            Assert.That(groundMost, Is.LessThan(insideSum / inside * 1e-6f), $"the ground at {brightest} gets light through the room");
        }

        // A closed room 2 m inside, of slabs 0.1 m thick, in a volume of its own; with a ground slab below it if asked.
        // With floorRunsOut, the floor runs on for 1 m outside under the wall at +x, which stands on it, as a hearth runs
        // under a fireplace's jambs or one floor under a wall between two rooms.
        // With roofOverhang, the roof reaches 5 cm past the walls, as a mantel past a fireplace's jambs: a sliver under
        // it, outside, too narrow for a texel of its own.
        void Room(Material material, bool ground, bool floorRunsOut = false, bool roofOverhang = false) {
            Slab(new Vector3(floorRunsOut ? 3.2f : 2.2f, 0.1f, 2.2f), new Vector3(floorRunsOut ? 0.5f : 0f, -1.05f, 0f), material);
            float roof = roofOverhang ? 2.3f : 2.2f;
            Slab(new Vector3(roof, 0.1f, roof), new Vector3(0f, 1.05f, 0f), material);
            Slab(new Vector3(0.1f, 2f, 2f), new Vector3(1.05f, 0f, 0f), material);
            Slab(new Vector3(0.1f, 2f, 2f), new Vector3(-1.05f, 0f, 0f), material);
            Slab(new Vector3(2.2f, 2f, 0.1f), new Vector3(0f, 0f, 1.05f), material);
            Slab(new Vector3(2.2f, 2f, 0.1f), new Vector3(0f, 0f, -1.05f), material);
            if (ground) {
                Slab(new Vector3(8f, 0.1f, 8f), new Vector3(0f, -1.6f, 0f), material);
            }
            Volume(new Vector3(10f, 5f, 10f));
        }

        // A volume of the given size around the test's centre, at 25 cm texels and 512 rays.
        void Volume(Vector3 size) {
            var go = new GameObject("TexelLinkedGi Volume");
            _created.Add(go);
            go.transform.position = s_centre;
            _volume = go.AddComponent<TexelLinkedGiVolume>();
            var serialized = new SerializedObject(_volume);
            serialized.FindProperty("_size").vector3Value = size;
            serialized.FindProperty("_texelSize").floatValue = 0.25f;
            serialized.FindProperty("_raysPerTexel").intValue = 512;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        void Slab(Vector3 size, Vector3 offset, Material material) {
            var go = new GameObject("Slab");
            _created.Add(go);
            go.transform.position = s_centre + offset;
            Mesh mesh = BoxMesh(size);
            _created.Add(mesh);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = material;
            GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
        }

        // The built-in cube's faces scaled to the size, with lightmap UVs generated for it.
        static Mesh BoxMesh(Vector3 size) {
            Mesh cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
            Vector3[] vertices = cube.vertices;
            for (int i = 0; i < vertices.Length; i++) {
                vertices[i] = Vector3.Scale(vertices[i], size);
            }
            var mesh = new Mesh { vertices = vertices, normals = cube.normals, uv = cube.uv, triangles = cube.triangles };
            UnwrapParam.SetDefaults(out UnwrapParam settings);
            settings.packMargin = 0.1f;
            Unwrapping.GenerateSecondaryUVSet(mesh, settings);
            mesh.RecalculateBounds();
            return mesh;
        }

        Material Material(float albedo, float emission) {
            var material = new Material(Shader.Find("Texel Linked GI/Lit"));
            _created.Add(material);
            material.SetColor("_BaseColor", Stored(albedo));
            if (emission > 0f) {
                material.SetColor("_EmissionColor", Stored(emission));
                material.EnableKeyword("_EMISSION");
            }
            return material;
        }

        // The colour a material stores for a grey the shader (and so the bake) reads as the value: in a linear project
        // Unity converts material colours from gamma, in a gamma one it doesn't.
        static Color Stored(float value) {
            var colour = new Color(value, value, value);
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? colour.gamma : colour;
        }

        // A texel on the room's inside: within its 2 m cube, facing its middle.
        static bool IsInside(Vector3 position, Vector3 normal) {
            Vector3 local = position - s_centre;
            return Mathf.Abs(local.x) < 1.01f && Mathf.Abs(local.y) < 1.01f && Mathf.Abs(local.z) < 1.01f && Vector3.Dot(normal, -local) > 0f;
        }

        // A texel facing the room's middle from anywhere within its walls: those on the inside, and those in a corner whose
        // centroid lies a little into a wall.
        static bool FacesIn(Vector3 position, Vector3 normal) {
            Vector3 local = position - s_centre;
            return Mathf.Abs(local.x) < 1.09f && Mathf.Abs(local.y) < 1.09f && Mathf.Abs(local.z) < 1.09f && Vector3.Dot(normal, -local) > 0f;
        }

        // A texel outside the room: on the ground, or on the room's outer surface facing out.
        static bool IsOutside(Vector3 position, Vector3 normal) {
            Vector3 local = position - s_centre;
            float reach = Mathf.Max(Mathf.Abs(local.x), Mathf.Max(Mathf.Abs(local.y), Mathf.Abs(local.z)));
            return local.y < -1.5f || (reach > 1.095f && Vector3.Dot(normal, local) > 0f);
        }

        // Per node, whether any of its texels passes the test: nodes are numbered level by level, so a node's children come
        // before it.
        static bool[] NodesHolding(TexelLinkedGiData data, System.Func<int, bool> test) {
            var holds = new bool[data.NodeCount];
            for (int t = 0; t < data.TexelCount; t++) {
                holds[t] = test(t);
            }
            for (int node = data.TexelCount; node < data.NodeCount; node++) {
                for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                    uint entry = data.NodeChildren[(node - data.TexelCount) * TexelLinkedGiData.ChildSlots + slot];
                    holds[node] |= entry != TexelLinkedGiData.NoNode && holds[entry & 0xFFFFu];
                }
            }
            return holds;
        }

        // The share of all texels' link weight that goes to nodes of the level given or above.
        static float CoarseShare(TexelLinkedGiData data, TexelLinkedGiPyramid pyramid, int level) {
            double coarse = 0.0, all = 0.0;
            for (int i = 0; i < data.Links.Length; i++) {
                double weight = (data.Links[i] >> 16) / 65535.0;
                all += weight;
                if (pyramid.NodeLevel[data.Links[i] & 0xFFFFu] >= level) {
                    coarse += weight;
                }
            }
            return (float)(coarse / all);
        }

        static float LinkSum(TexelLinkedGiData data, int texel) {
            float sum = 0f;
            for (int k = 0; k < data.LinksPerTexel; k++) {
                sum += (data.Links[k * data.TexelCount + texel] >> 16) / 65535f;
            }
            return sum;
        }

        // Runs the given number of updates with no sky and returns every texel's incoming light.
        static Vector3[] Run(TexelLinkedGiData data, Vector4[] lights, int lightCount, int updates) {
            var compute = Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath);
            using var runtime = new TexelLinkedGiRuntime(compute, data);
            using var commands = new CommandBuffer();
            var sky = new SHCoefficients(new SphericalHarmonicsL2());
            for (int i = 0; i < updates; i++) {
                commands.Clear();
                runtime.Record(commands, lights, lightCount, sky);
                Graphics.ExecuteCommandBuffer(commands);
            }
            return runtime.ReadIncoming();
        }
    }
}
