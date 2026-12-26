using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// Bakes a <see cref="TexelLinkedGiVolume"/> (Docs/texel-linked-realtime-gi/design.md): the texels of every static
    /// receiver laid out with its lightmap UVs (UV1), their pyramid of senders (<see cref="TexelLinkedGiPyramid"/>), and
    /// rays from every texel against the static triangles, filtered into its links to the nodes it sees
    /// (<see cref="TexelLinkedGiLinks"/>), its sky visibility and its visibility map. Nothing about any light is baked.
    /// Writes the data next to the scene and hands it to the volume.
    /// </summary>
    public static partial class TexelLinkedGiBaker {
        /// <summary>Padding pixels around each receiver's rect in the light texture.</summary>
        const int Border = 2;
        const int MinRectSize = 4;
        const int MaxRectSize = 512;
        /// <summary>Subsamples per texel side when UV1 is rasterised.</summary>
        const int Supersampling = 4;
        const int MaxSamplePoints = 4;
        /// <summary>Rays per sample point that decide whether it lies inside geometry, and the share of back faces that says it does.</summary>
        const int ClassifyRays = 32;
        const float MaxBackFaceShare = 0.1f;
        /// <summary>A surface this near another, in metres, lies against it.</summary>
        const float Touching = 0.001f;
        /// <summary>
        /// How far above their surfaces two sample points are joined to see whether something stands between them (a
        /// wall on a floor that runs on under it), in metres.
        /// </summary>
        const float SideLift = 0.02f;
        /// <summary>
        /// A sample point is down a crack where fewer than this share as many of its rays get this far, in metres, as from the texel's most
        /// open point.
        /// </summary>
        const float CrackShare = 0.25f, CrackWidth = 0.05f;
        const uint CrackPattern = 0x5851F42Du;
        /// <summary>Neighbouring texels share links only with normals at most about 25 degrees apart.</summary>
        const float NeighbourNormalDot = 0.9f;
        const float MaxRayDistance = 10000f;
        const float MaxAlbedo = 0.95f;
        /// <summary>
        /// About how long the GPU traces at once: each slice of texels is sized by the time the one before took, so that no
        /// submission keeps the GPU long enough for Windows to reset it, as Baked GI's bake does. The first slice has
        /// <see cref="FirstSliceRays"/> rays, none more than <see cref="MaxSliceRays"/>.
        /// </summary>
        const double SliceSeconds = 0.1;
        const int FirstSliceRays = 1 << 20;
        const int MaxSliceRays = 1 << 22;
        /// <summary>
        /// Into how many parts a texel's candidates are split when they overflow its table on the GPU, and then into how many more. Of
        /// Playground's 20,914 texels 2,767 overflow, none of them in the first number of parts; what overflows in the last is the CPU's.
        /// </summary>
        const int FirstParts = 4, MaxParts = 16;

        sealed class Receiver {
            public MeshRenderer Renderer;
            /// <summary>Its emission group (TexelLinkedGiData.EmissionGroupCount): 0 for none, else its TexelLinkedGiEmission's place + 1.</summary>
            public int Group;
            public Vector3[] Positions;
            public Vector3[] Normals;
            /// <summary>The mesh's UV1 as read; once laid out (LayOutCharts), each vertex's place in the rect, from 0 to 1.</summary>
            public Vector2[] Uv1;
            /// <summary>Per vertex its UV chart, -1 for one that no triangle uses.</summary>
            public int[] VertexChart;
            public Chart[] Charts;
            /// <summary>How many metres a texel measures, unless its chart is narrower.</summary>
            public float TexelSize;
            public List<int> Triangles = new List<int>();
            public List<int> TriangleMaterial = new List<int>();
            public Color[] Albedo;
            public Color[] Emission;
            /// <summary>Per triangle, its UV chart.</summary>
            public int[] Chart;
            /// <summary>Per triangle: texels per metre on it, its UV's largest rate of change (TexelLinkedGiLinks.Hit.TexelsPerMetre).</summary>
            public float[] TexelsPerMetre;
            public float WorldArea;
            /// <summary>Whether nobody in a room can see it (TexelLinkedGiBaker.Outdoors); never where the scene states no rooms.</summary>
            public bool Outdoors;
            public float UvArea;
            /// <summary>Texels per side of the rect UV1 covers; the rect has <see cref="Border"/> more pixels on each side.</summary>
            public int Size;
            public int AtlasX;
            public int AtlasY;
            /// <summary>Per pixel of the bordered rect: the valid texel it holds or copies, or -1.</summary>
            public int[] PixelTexel;
            /// <summary>Per pixel of the bordered rect: true where a valid texel sits, false where it is copied from one.</summary>
            public bool[] OwnTexel;
            /// <summary>Per pixel of the bordered rect: true where it is buried and the texel it copies does not see it.</summary>
            public bool[] Unseen;
            public int Side => Size + 2 * Border;
        }

        sealed class Texel {
            public int Receiver;
            public int X;
            public int Y;
            public Vector3 Position;
            public Vector3 Normal;
            public float Area;
            public List<Vector3> SamplePositions = new List<Vector3>(MaxSamplePoints);
            public List<Vector3> SampleNormals = new List<Vector3>(MaxSamplePoints);
            public int Chart;
            /// <summary>How far the surface moves from it to the next texel along x and along y.</summary>
            public Vector3 StepX;
            public Vector3 StepY;
            public Color Albedo;
            public Color Emission;
            /// <summary>The room it lies in (TexelLinkedGiLayout.RoomAt), the layout's Exterior when in none.</summary>
            public int Room;
            /// <summary>
            /// The neighbouring texels on its own side of anything standing on its surface: bit (dy + 1) * 3 + dx + 1
            /// for the texel at (X + dx, Y + dy) (<see cref="FindNeighbours"/>).
            /// </summary>
            public int Neighbours;
            /// <summary>Part of it lies under geometry or on a wall's other side: it gathers for the rest only, and a hit on it must see where.</summary>
            public bool Partial;
            /// <summary>
            /// It straddles something standing on its surface (a wall on a floor running on under it, a doorway's plane) and
            /// kept one side: the strip on the other side shows, and receives, this side's light.
            /// </summary>
            public bool Split;
            /// <summary>
            /// The parts of its pixel, Supersampling x Supersampling (x fastest), on the other side of something standing on its
            /// surface or under something: bit per part.
            /// </summary>
            public int Across;
            /// <summary>The parts of its pixel that show its surface: those its triangles cover, less <see cref="Across"/>.</summary>
            public int Shown;
            /// <summary>Its subsamples (part, position, normal), until DropBuried has found <see cref="Across"/>.</summary>
            public (int sub, Vector3 p, Vector3 n)[] Subsamples;
            /// <summary>Its rays' pattern (<see cref="TexelLinkedGiRays.Pattern"/>).</summary>
            public uint Pattern;

            public bool HasNeighbour(int dx, int dy) => (Neighbours & (1 << ((dy + 1) * 3 + dx + 1))) != 0;
        }

        /// <summary>
        /// The receiver a triangle belongs to (-1 for an occluder), its index among that receiver's triangles, and its
        /// vertices in that receiver's mesh.
        /// </summary>
        struct TriangleOwner {
            public int Receiver;
            public int Triangle;
            public int A;
            public int B;
            public int C;
        }

        /// <summary>How a texel's ray ended: in the sky, on a back face, on an occluder (no texels), on a receiver without a texel
        /// it reaches (lost), or as part of a link.</summary>
        internal enum RayFate {
            Sky,
            BackFace,
            Occluder,
            Lost,
            Linked,
        }

        const int RayFateCount = 5;

        /// <summary>How rays become links: the rays per texel, the most links a texel keeps, the smoothing, and whether to merge.</summary>
        struct LinkSettings {
            public int Rays;
            public int Budget;
            public float Smoothing;
            public bool Merge;
        }

        /// <summary>What a bake computes: the data, the renderers that read it and their rects in the light texture.</summary>
        internal sealed class Result {
            public TexelLinkedGiData Data;
            public MeshRenderer[] Receivers;
            public Vector4[] Rects;
            public int Occluders;
            public int Triangles;
            /// <summary>Links a texel keeps, on average and at most.</summary>
            public float LinksMean;
            public int LinksMost;
            /// <summary>The pyramid of senders the links point at. Not saved; for tests.</summary>
            public TexelLinkedGiPyramid Pyramid;
            /// <summary>
            /// Per texel, the middle of the sample points it kept: where it gathers its light from, which for a texel
            /// straddling the foot of a wall is not its centroid. Not saved; for tests.
            /// </summary>
            public Vector3[] SampleCentres;
            /// <summary>The rooms and openings the bake found.</summary>
            public TexelLinkedGiLayout Layout;
            /// <summary>The time spent tracing the texels' rays on the GPU, their records read back included; 0 on the CPU.</summary>
            public double TraceSeconds;
            /// <summary>How many of the texels' rays ended each way, by <see cref="RayFate"/>.</summary>
            public long[] RayFates;
            /// <summary>The texels with more candidate links, or sky through more openings, than the GPU has room for: traced again on the CPU.</summary>
            public int Retraced;
            /// <summary>The rays the GPU says it traced (0 on the CPU): to check its counts of how they ended.</summary>
            public long GpuRaysTraced;
            /// <summary>How long each stage of the bake took.</summary>
            public string Stages;
            /// <summary>Contact occlusion's points relative to the volume's centre (w 0: none) and how open each is, for tests; null without the GPU.</summary>
            public Vector4[] AoPoints;
            public float[] AoOpen;
            /// <summary>Where texels straddle something standing on their surface and keep one side (Texel.Split), in the world.</summary>
            public Vector3[] SplitTexels;
            /// <summary>What is wrong with the geometry, for the light and the number of texels.</summary>
            public TexelLinkedGiGeometryReport Geometry;
            /// <summary>The bytes read back from the GPU.</summary>
            public long BytesReadBack;
            /// <summary>The emission groups, in the order of the data's.</summary>
            public TexelLinkedGiEmission[] EmissionGroups;
        }

        /// <summary>
        /// Bakes the volume and waits for it: writes its data next to the scene and loads it. Returns a summary. It holds the
        /// Editor until it ends; <see cref="StartBake"/> does not.
        /// </summary>
        public static string Bake(TexelLinkedGiVolume volume) {
            string scenePath = ScenePathOf(volume);
            var watch = Stopwatch.StartNew();
            using var job = new Job(volume);
            Result result = job.RunToEnd();
            return Publish(volume, scenePath, result, watch.Elapsed.TotalSeconds);
        }

        /// <summary>
        /// Computes the volume's baked data without writing or loading it, and waits for it: for tests and short bakes. A
        /// long run of these in one call holds the Editor, and on the GPU the memory of every slice read back, until it ends.
        /// </summary>
        /// <param name="gpu">Trace and filter the rays on the GPU where it can; else, or false, on the CPU.</param>
        /// <param name="sliceRays">About how many rays the GPU takes at once; 0 sizes each slice by the time the one before took.</param>
        /// <param name="merge">Merge links where that is exact (<see cref="TexelLinkedGiLinks.Finish"/>); off, for tests.</param>
        /// <param name="budget">The most links a texel keeps, at most <see cref="MaxLinks"/>; 0 for the volume's Link Budget.</param>
        /// <param name="smoothing">How widely a hit is spread; 0 for the volume's Smoothing.</param>
        /// <param name="rays">Rays per texel; 0 for the volume's Rays Per Texel.</param>
        internal static Result Compute(TexelLinkedGiVolume volume, bool gpu = true, int sliceRays = 0, bool merge = true, int budget = 0,
            float smoothing = 0f, int rays = 0) {
            using var job = new Job(volume, gpu, sliceRays, merge, budget, smoothing, rays);
            return job.RunToEnd();
        }

        // Every static renderer in the volume: receivers (with lightmap UVs) get texels; the rest only block light.
        // Transparent submeshes (glass) neither block nor receive. Positions are relative to the origin. Returns the number
        // of occluders.
        static int Collect(TexelLinkedGiVolume volume, Vector3 origin, List<Receiver> receivers, List<Vector3> vertices, List<int> indices,
            List<TriangleOwner> owners, List<Input> inputs = null) {
            Bounds box = volume.Bounds;
            var means = new Dictionary<Texture, Color>();
            int occluders = 0;
            // In the hierarchy's order. FindObjectsByType follows instance IDs, which change when the scene is opened
            // again, and with the renderers' order would change the texels' order, their ray patterns and so the data:
            // a scene rebaked without a change would bake differently.
            List<(MeshRenderer renderer, int[] path)> ordered = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)
                .Where(r => r.gameObject.scene == volume.gameObject.scene)
                .Select(r => (r, HierarchyPath(r.transform)))
                .ToList();
            ordered.Sort((a, b) => CompareHierarchy(a.path, b.path));
            foreach ((MeshRenderer renderer, _) in ordered) {
                if (!renderer.enabled
                    || !GameObjectUtility.AnyStaticEditorFlagsSet(renderer.gameObject, StaticEditorFlags.ContributeGI)
                    || !renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null
                    || !renderer.bounds.Intersects(box)) {
                    continue;
                }
                Mesh mesh = filter.sharedMesh;
                using Mesh.MeshDataArray meshData = Mesh.AcquireReadOnlyMeshData(mesh);
                Mesh.MeshData md = meshData[0];
                var local = new NativeArray<Vector3>(md.vertexCount, Allocator.Temp);
                md.GetVertices(local);
                var localNormals = new NativeArray<Vector3>(md.vertexCount, Allocator.Temp);
                md.GetNormals(localNormals);
                bool hasUv1 = md.HasVertexAttribute(VertexAttribute.TexCoord1);
                var uv1 = new NativeArray<Vector2>(md.vertexCount, Allocator.Temp);
                if (hasUv1) {
                    md.GetUVs(1, uv1);
                }
                Matrix4x4 toVolume = Matrix4x4.Translate(-origin) * renderer.localToWorldMatrix;
                Matrix4x4 normalToVolume = toVolume.inverse.transpose;
                Material[] materials = renderer.sharedMaterials;

                // The opaque triangles, with their submesh.
                var triangles = new List<int>();
                var triangleSubmesh = new List<int>();
                for (int s = 0; s < md.subMeshCount; s++) {
                    if (IsTransparent(materials.Length == 0 ? null : materials[Mathf.Min(s, materials.Length - 1)])) {
                        continue;
                    }
                    var submesh = new NativeArray<int>(md.GetSubMesh(s).indexCount, Allocator.Temp);
                    md.GetIndices(submesh, s);
                    for (int i = 0; i + 2 < submesh.Length; i += 3) {
                        triangles.Add(submesh[i]);
                        triangles.Add(submesh[i + 1]);
                        triangles.Add(submesh[i + 2]);
                        triangleSubmesh.Add(s);
                    }
                    submesh.Dispose();
                }
                float uvArea = 0f;
                for (int t = 0; hasUv1 && t < triangles.Count; t += 3) {
                    Vector2 ua = uv1[triangles[t]], ub = uv1[triangles[t + 1]], uc = uv1[triangles[t + 2]];
                    uvArea += Mathf.Abs((ub.x - ua.x) * (uc.y - ua.y) - (uc.x - ua.x) * (ub.y - ua.y)) * 0.5f;
                }
                if (triangles.Count > 0) {
                    // Without lightmap UVs that cover some area, the renderer only blocks light, and so does one too small
                    // for MinRectSize x MinRectSize texels, unless it glows. Its few texels would be a speck that only some
                    // of a far texel's rays find: the candle's top, lit by its flame 6 cm above to a hundred times the
                    // room's light, made the four ceiling texels whose rays happened to hit it four times brighter than
                    // their neighbours. Such a renderer reads the probes.
                    bool receives = uvArea > 1e-8f
                        && (RectSize(renderer, triangles, local, toVolume, uvArea, volume.TexelSize) >= MinRectSize
                            || materials.Any(m => Emission(m).maxColorComponent > 0f));
                    Receiver receiver = receives ? new Receiver {
                        Renderer = renderer,
                        Positions = new Vector3[md.vertexCount],
                        Normals = new Vector3[md.vertexCount],
                        Uv1 = uv1.ToArray(),
                        Albedo = new Color[Mathf.Max(materials.Length, 1)],
                        Emission = new Color[Mathf.Max(materials.Length, 1)],
                        UvArea = uvArea,
                    } : null;
                    int firstIndex = indices.Count;
                    int baseVertex = vertices.Count;
                    for (int v = 0; v < md.vertexCount; v++) {
                        Vector3 point = toVolume.MultiplyPoint3x4(local[v]);
                        vertices.Add(point);
                        if (receiver != null) {
                            receiver.Positions[v] = point;
                            receiver.Normals[v] = normalToVolume.MultiplyVector(localNormals[v]).normalized;
                        }
                    }
                    for (int t = 0; t < triangles.Count; t += 3) {
                        indices.Add(baseVertex + triangles[t]);
                        indices.Add(baseVertex + triangles[t + 1]);
                        indices.Add(baseVertex + triangles[t + 2]);
                        owners.Add(receiver == null
                            ? new TriangleOwner { Receiver = -1 }
                            : new TriangleOwner { Receiver = receivers.Count, Triangle = t / 3, A = triangles[t], B = triangles[t + 1], C = triangles[t + 2] });
                    }
                    if (receiver != null) {
                        receiver.Triangles = triangles;
                        for (int m = 0; m < receiver.Albedo.Length; m++) {
                            Material material = m < materials.Length ? materials[m] : null;
                            receiver.Albedo[m] = Albedo(material, means);
                            receiver.Emission[m] = Emission(material);
                        }
                        foreach (int s in triangleSubmesh) {
                            receiver.TriangleMaterial.Add(Mathf.Min(s, receiver.Albedo.Length - 1));
                        }
                        receivers.Add(receiver);
                    } else {
                        occluders++;
                    }
                    if (inputs != null) {
                        // What the bake reads of it: its triangles where they stand and its lightmap UVs, exactly, and its materials' colours.
                        ulong hash = Fnv(14695981039346656037UL, receiver != null ? 1u : 0u);
                        for (int i = firstIndex; i < indices.Count; i++) {
                            Vector3 p = vertices[indices[i]];
                            hash = Fnv(Fnv(Fnv(hash, Bits(p.x)), Bits(p.y)), Bits(p.z));
                        }
                        var colours = new List<Vector4>();
                        if (receiver != null) {
                            foreach (Vector2 uv in receiver.Uv1) {
                                hash = Fnv(Fnv(hash, Bits(uv.x)), Bits(uv.y));
                            }
                            hash = Fnv(hash, (uint)receiver.Albedo.Length);
                            for (int m = 0; m < receiver.Albedo.Length; m++) {
                                colours.Add(receiver.Albedo[m]);
                                colours.Add(receiver.Emission[m]);
                            }
                        }
                        inputs.Add(new Input { Bounds = renderer.bounds, Hash = hash, Colours = colours });
                    }
                }
                local.Dispose();
                localNormals.Dispose();
                uv1.Dispose();
            }
            return occluders;
        }

        // A transform's sibling indices from its root down: unique to it within its scene, and the same every time the
        // scene is opened.
        static int[] HierarchyPath(Transform transform) {
            var path = new List<int>();
            for (Transform t = transform; t != null; t = t.parent) {
                path.Add(t.GetSiblingIndex());
            }
            path.Reverse();
            return path.ToArray();
        }

        static int CompareHierarchy(int[] a, int[] b) {
            for (int i = 0; i < a.Length && i < b.Length; i++) {
                if (a[i] != b[i]) {
                    return a[i].CompareTo(b[i]);
                }
            }
            return a.Length.CompareTo(b.Length);
        }

        // Texels per side of a renderer's rect, before clamping: a texel covers about the volume's texel size on its
        // surface, scaled by the renderer's Scale In Lightmap.
        static int Texels(Renderer renderer, float worldArea, float uvArea, float texelSize) =>
            Mathf.CeilToInt(Mathf.Sqrt(worldArea / Mathf.Max(uvArea, 1e-6f)) / (texelSize / ScaleInLightmap(renderer)));

        static float ScaleInLightmap(Renderer renderer) {
            SerializedProperty scale = new SerializedObject(renderer).FindProperty("m_ScaleInLightmap");
            return scale != null && scale.floatValue > 0f ? scale.floatValue : 1f;
        }

        static int RectSize(Renderer renderer, List<int> triangles, NativeArray<Vector3> local, Matrix4x4 toVolume, float uvArea, float texelSize) {
            float worldArea = 0f;
            for (int t = 0; t < triangles.Count; t += 3) {
                Vector3 a = toVolume.MultiplyPoint3x4(local[triangles[t]]);
                Vector3 b = toVolume.MultiplyPoint3x4(local[triangles[t + 1]]);
                Vector3 c = toVolume.MultiplyPoint3x4(local[triangles[t + 2]]);
                worldArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
            }
            return Texels(renderer, worldArea, uvArea, texelSize);
        }

        // Each receiver's rect: its charts laid out so that a texel covers about the volume's texel size (scaled by the renderer's Scale In
        // Lightmap) on its surface, and the rects packed in shelves, each with its border. Where the scene states rooms, a receiver none of whose
        // triangles faces into one is outdoors and takes the exterior's coarser texels: the outside of a house's walls, roof and
        // floor as a mesh of its own, though its bounds hold the rooms.
        // Whether nobody in a room can see any part of the receiver that lies in it. Any part: a floor that runs on under a whole house is two
        // triangles, whose middles may lie outside the rooms or under a wall. Ground under the rooms' own floors is outdoors, though
        // the rooms' boxes may reach down to it.
        static bool Outdoors(Receiver receiver, float texelSize, TexelLinkedGiLayout layout, Vector3 origin, TriangleBvh bvh) {
            // With a margin: a floor ends where its room's box begins, and rounding would decide whether they touch.
            Bounds bounds = receiver.Renderer.bounds;
            bounds.Expand(0.04f);
            if (!layout.Boxes.Any(b => b.Bounds.Intersects(bounds))) {
                return true;
            }
            for (int t = 0; t < receiver.Triangles.Count; t += 3) {
                Vector3 a = receiver.Positions[receiver.Triangles[t]];
                Vector3 b = receiver.Positions[receiver.Triangles[t + 1]];
                Vector3 c = receiver.Positions[receiver.Triangles[t + 2]];
                if (SeenInRoom(a, b, c, t, texelSize, layout, origin, bvh)) {
                    return false;
                }
            }
            return true;
        }

        static bool ReachesInto(Vector3 a, Vector3 b, Vector3 c, Bounds box) => PartIn(a, b, c, box).Count > 2;

        // The part of a triangle in a box, more than a millimetre inside, as a polygon: what is left of it when cut at planes that far inside
        // its six sides; fewer than three corners for none. A surface ending exactly at a room's walls would else count as in it, by what rounding leaves.
        static List<Vector3> PartIn(Vector3 a, Vector3 b, Vector3 c, Bounds box) {
            var left = new List<Vector3> { a, b, c };
            var cut = new List<Vector3>();
            for (int plane = 0; plane < 6 && left.Count > 0; plane++) {
                int axis = plane / 2;
                // How far inside the plane a point lies.
                float Inside(Vector3 p) => (plane % 2 == 0 ? p[axis] - box.min[axis] : box.max[axis] - p[axis]) - 0.001f;
                cut.Clear();
                for (int i = 0; i < left.Count; i++) {
                    Vector3 from = left[i], to = left[(i + 1) % left.Count];
                    float start = Inside(from), end = Inside(to);
                    if (start > 0f) {
                        cut.Add(from);
                    }
                    if (start > 0f != end > 0f) {
                        cut.Add(Vector3.Lerp(from, to, start / (start - end)));
                    }
                }
                (left, cut) = (cut, left);
            }
            return left;
        }

        /// <summary>
        /// The texel size of a receiver, in metres. Outdoors it is the exterior's; but a piece of a cut surface (Cut At Rooms) keeps
        /// the rooms', which it had before, unless large texels save enough: a wall's outside holds the sides of its windows and
        /// its own ends, narrower than a large texel, which would miss them and leave them black.
        /// </summary>
        internal static float TexelSizeOf(TexelLinkedGiVolume volume, bool outdoors, bool piece, float area) {
            bool small = area / (volume.TexelSize * volume.TexelSize) < TexelLinkedGiGeometryReport.WorthSaving;
            return outdoors && !(piece && small) ? volume.ExteriorTexelSize : volume.TexelSize;
        }

        static Vector2Int Pack(List<Receiver> receivers, TexelLinkedGiVolume volume, TexelLinkedGiLayout layout, TexelLinkedGiRays.Opening[] openings,
            TriangleBvh bvh, List<Vector3> vertices, List<int> indices) {
            long area = 0;
            foreach (Receiver receiver in receivers) {
                for (int t = 0; t < receiver.Triangles.Count; t += 3) {
                    Vector3 a = receiver.Positions[receiver.Triangles[t]];
                    Vector3 b = receiver.Positions[receiver.Triangles[t + 1]];
                    Vector3 c = receiver.Positions[receiver.Triangles[t + 2]];
                    receiver.WorldArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                }
                receiver.Outdoors = layout.RoomCount > 0 && Outdoors(receiver, volume.TexelSize, layout, volume.transform.position, bvh);
                float texelSize = TexelSizeOf(volume, receiver.Outdoors, TexelLinkedGiCutter.CutOf(receiver.Renderer) != null, receiver.WorldArea);
                texelSize /= ScaleInLightmap(receiver.Renderer);
                MakeCharts(receiver, texelSize, openings);
                MarkHidden(receiver, texelSize, bvh, vertices, indices, layout, volume.transform.position);
                LayOutCharts(receiver, texelSize);
                area += (long)receiver.Side * receiver.Side;
            }
            int widest = receivers.Count == 0 ? 1 : receivers.Max(r => r.Side);
            int width = Mathf.Max(widest, Mathf.NextPowerOfTwo(Mathf.CeilToInt(Mathf.Sqrt(area * 1.2f))));
            int x = 0, y = 0, shelf = 0;
            foreach (Receiver receiver in receivers.OrderByDescending(r => r.Side)) {
                if (x + receiver.Side > width) {
                    x = 0;
                    y += shelf;
                    shelf = 0;
                }
                receiver.AtlasX = x;
                receiver.AtlasY = y;
                x += receiver.Side;
                shelf = Mathf.Max(shelf, receiver.Side);
            }
            int height = Mathf.Max(1, y + shelf);
            return new Vector2Int(width, (height + 3) / 4 * 4);
        }

        // A receiver's texels: UV1 rasterised at Supersampling x Supersampling subsamples per pixel of its rect. A pixel
        // any triangle covers is a texel: its centroid and normal, its area in square metres, up to four sample points
        // spread over it, the chart it lies in, and its albedo and emission, all weighted by the area each covers.
        static void Rasterise(Receiver receiver, int receiverIndex, List<Texel> texels) {
            int side = receiver.Side;
            int triangles = receiver.Triangles.Count / 3;
            receiver.TexelsPerMetre = TexelsPerMetre(receiver, triangles);
            var subsamples = new Dictionary<int, List<(int sub, Vector3 p, Vector3 n, float w, int triangle)>>();
            float step = 1f / Supersampling;
            for (int t = 0; t < triangles; t++) {
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                Vector2 a = Border * Vector2.one + receiver.Uv1[ia] * receiver.Size;
                Vector2 b = Border * Vector2.one + receiver.Uv1[ib] * receiver.Size;
                Vector2 c = Border * Vector2.one + receiver.Uv1[ic] * receiver.Size;
                float pixelArea = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5f;
                if (pixelArea < 1e-9f) {
                    continue;
                }
                Vector3 pa = receiver.Positions[ia], pb = receiver.Positions[ib], pc = receiver.Positions[ic];
                float worldArea = Vector3.Cross(pb - pa, pc - pa).magnitude * 0.5f;
                float weight = worldArea / pixelArea * step * step;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
                int x1 = Mathf.Min(side - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
                int y1 = Mathf.Min(side - 1, Mathf.FloorToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                for (int py = y0; py <= y1; py++) {
                    for (int px = x0; px <= x1; px++) {
                        for (int s = 0; s < Supersampling * Supersampling; s++) {
                            var point = new Vector2(px + (s % Supersampling + 0.5f) * step, py + (s / Supersampling + 0.5f) * step);
                            if (!Barycentric(point, a, b, c, out float wa, out float wb, out float wc)) {
                                continue;
                            }
                            int pixel = py * side + px;
                            if (!subsamples.TryGetValue(pixel, out var list)) {
                                list = new List<(int, Vector3, Vector3, float, int)>();
                                subsamples.Add(pixel, list);
                            }
                            if (list.Exists(e => e.sub == s)) {
                                continue; // overlapping UVs: the first triangle keeps the subsample
                            }
                            Vector3 position = pa * wa + pb * wb + pc * wc;
                            Vector3 normal = (receiver.Normals[ia] * wa + receiver.Normals[ib] * wb + receiver.Normals[ic] * wc).normalized;
                            list.Add((s, position, normal, weight, t));
                        }
                    }
                }
            }

            // Quadrant centres in subsample units, for spreading the sample points over a texel.
            var quadrants = new[] { new Vector2(1f, 1f), new Vector2(3f, 1f), new Vector2(1f, 3f), new Vector2(3f, 3f) };
            foreach (KeyValuePair<int, List<(int sub, Vector3 p, Vector3 n, float w, int triangle)>> entry in subsamples.OrderBy(e => e.Key)) {
                List<(int sub, Vector3 p, Vector3 n, float w, int triangle)> list = entry.Value;
                var texel = new Texel { Receiver = receiverIndex, X = entry.Key % side, Y = entry.Key / side };
                var chartWeights = new Dictionary<int, float>();
                Vector3 normal = Vector3.zero;
                foreach (var s in list) {
                    texel.Position += s.p * s.w;
                    normal += s.n * s.w;
                    texel.Area += s.w;
                    int material = receiver.TriangleMaterial[s.triangle];
                    texel.Albedo += receiver.Albedo[material] * s.w;
                    texel.Emission += receiver.Emission[material] * s.w;
                    int chart = receiver.Chart[s.triangle];
                    chartWeights[chart] = (chartWeights.TryGetValue(chart, out float cw) ? cw : 0f) + s.w;
                }
                if (texel.Area <= 0f || normal.sqrMagnitude < 1e-12f) {
                    continue;
                }
                texel.Position /= texel.Area;
                texel.Albedo /= texel.Area;
                texel.Emission /= texel.Area;
                texel.Normal = normal.normalized;
                texel.Chart = chartWeights.OrderByDescending(c => c.Value).First().Key;
                int most = list.GroupBy(s => s.triangle).OrderByDescending(g => g.Count()).First().Key * 3;
                int ta = receiver.Triangles[most], tb = receiver.Triangles[most + 1], tc = receiver.Triangles[most + 2];
                Steps(receiver.Positions[ta], receiver.Positions[tb], receiver.Positions[tc], receiver.Uv1[ta] * receiver.Size,
                    receiver.Uv1[tb] * receiver.Size, receiver.Uv1[tc] * receiver.Size, out texel.StepX, out texel.StepY);
                texel.Subsamples = list.Select(s => (s.sub, s.p, s.n)).ToArray();
                var chosen = new HashSet<int>();
                foreach (Vector2 quadrant in quadrants) {
                    var nearest = list.OrderBy(s => (new Vector2(s.sub % Supersampling + 0.5f, s.sub / Supersampling + 0.5f) - quadrant).sqrMagnitude).First();
                    if (chosen.Add(nearest.sub)) {
                        texel.SamplePositions.Add(nearest.p);
                        texel.SampleNormals.Add(nearest.n);
                    }
                }
                texels.Add(texel);
            }
        }

        // Per triangle, texels per metre on it: the largest rate of change of its texel coordinates along its surface, the
        // larger singular value of the map from its plane to its rect. 0 for a triangle without area. Across a chart narrower than a
        // texel, which is stretched to fill one, the rate is higher, but has no finer texels to choose from: the receiver's holds there.
        static float[] TexelsPerMetre(Receiver receiver, int triangles) {
            var rates = new float[triangles];
            for (int t = 0; t < triangles; t++) {
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                Vector3 e1 = receiver.Positions[ib] - receiver.Positions[ia], e2 = receiver.Positions[ic] - receiver.Positions[ia];
                Vector2 f1 = (receiver.Uv1[ib] - receiver.Uv1[ia]) * receiver.Size, f2 = (receiver.Uv1[ic] - receiver.Uv1[ia]) * receiver.Size;
                float length = e1.magnitude;
                Vector3 x = e1 / Mathf.Max(length, 1e-12f);
                float e2x = Vector3.Dot(e2, x);
                float e2y = (e2 - x * e2x).magnitude;
                if (length < 1e-9f || e2y < 1e-9f) {
                    continue;
                }
                // J = F E^-1, with E = [[length, e2x], [0, e2y]] in the plane's own axes, F the edges in the rect.
                float a = f1.x / length, c = f1.y / length;
                float b = (f2.x - a * e2x) / e2y, d = (f2.y - c * e2x) / e2y;
                float squares = a * a + b * b + c * c + d * d, determinant = a * d - b * c;
                float root = Mathf.Sqrt(Mathf.Max(squares * squares - 4f * determinant * determinant, 0f));
                rates[t] = Mathf.Min(Mathf.Sqrt((squares + root) * 0.5f), 1f / receiver.TexelSize);
            }
            return rates;
        }

        // Drops the sample points whose rays mostly hit back faces, which lie inside or under geometry, keeps one side of
        // a texel straddling a wall (KeepOneSide), and drops the texels left without any.
        // Whether a point on a surface lies inside or under geometry: too many of the rays from it hit back faces, or a front that touches it. Two
        // surfaces pressed together are each before or behind the other by the last digit of their coordinates.
        static bool Buried(Vector3 position, Vector3 normal, uint pattern, TriangleBvh bvh) {
            int back = 0;
            Vector3 origin = TexelLinkedGiRays.Offset(position, normal);
            for (int r = 0; r < ClassifyRays; r++) {
                Vector3 direction = TexelLinkedGiRays.CosineDirection(r, ClassifyRays, pattern, normal);
                if (bvh.Trace(origin, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit) && (hit.BackFace || hit.T < Touching)) {
                    back++;
                }
            }
            return back > ClassifyRays * MaxBackFaceShare;
        }

        static List<Texel> DropBuried(List<Texel> texels, TriangleBvh bvh, List<Vector3> vertices, List<int> indices, TexelLinkedGiRays.Opening[] openings,
            ParallelOptions workers) {
            var keep = new bool[texels.Count];
            Parallel.For(0, texels.Count, workers, i => {
                Texel texel = texels[i];
                int sampled = texel.SamplePositions.Count;
                for (int s = texel.SamplePositions.Count - 1; s >= 0; s--) {
                    uint pattern = TexelLinkedGiRays.Hash((uint)(i * MaxSamplePoints + s) ^ 0x9E3779B9u);
                    if (Buried(texel.SamplePositions[s], texel.SampleNormals[s], pattern, bvh)) {
                        texel.SamplePositions.RemoveAt(s);
                        texel.SampleNormals.RemoveAt(s);
                    }
                }
                if (texel.SamplePositions.Count > 0) {
                    KeepWhatIsSeen(texel, (uint)i, bvh, vertices, indices);
                }
                if (texel.SamplePositions.Count > 1) {
                    KeepOneSide(texel, bvh, openings);
                }
                // A thin wall can stand between the sample points, and a strip beyond it then counts as this side's: so every part is asked.
                texel.Partial = texel.SamplePositions.Count < sampled || texel.SamplePositions.Count > 0
                    && texel.Subsamples.Any(s => Buried(s.p, s.n, TexelLinkedGiRays.Hash((uint)(i * 16 + s.sub) ^ 0x7F4A7C15u), bvh));
                if (texel.Partial && texel.SamplePositions.Count > 0) {
                    FindAcross(texel, bvh, openings);
                }
                foreach ((int sub, _, _) in texel.Subsamples) {
                    texel.Shown |= 1 << sub;
                }
                texel.Shown &= ~texel.Across;
                texel.Subsamples = null;
                keep[i] = texel.SamplePositions.Count > 0;
            });
            var kept = new List<Texel>(texels.Count);
            for (int i = 0; i < texels.Count; i++) {
                if (keep[i]) {
                    kept.Add(texels[i]);
                }
            }
            return kept;
        }

        // The parts of a texel that lost sample points (Texel.Across): each subsample that does not see the nearest of the
        // sample points it kept, just above the surface, lies across a wall standing on it or under something. Direct light
        // landing there belongs to the texels across, not to this one, or a floor running under a wall would light the
        // texels at the wall's foot with the other side's light.
        static void FindAcross(Texel texel, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            int across = 0;
            foreach ((int sub, Vector3 p, Vector3 n) in texel.Subsamples) {
                int nearest = 0;
                for (int i = 1; i < texel.SamplePositions.Count; i++) {
                    if ((texel.SamplePositions[i] - p).sqrMagnitude < (texel.SamplePositions[nearest] - p).sqrMagnitude) {
                        nearest = i;
                    }
                }
                if ((texel.SamplePositions[nearest] - p).sqrMagnitude > 1e-10f
                    && !SeeEachOther(p, n, texel.SamplePositions[nearest], texel.SampleNormals[nearest], bvh, openings)) {
                    across |= 1 << sub;
                }
            }
            texel.Across = across;
        }

        // A texel whose sample points cannot see each other just above its surface straddles something standing on it,
        // a wall thinner than a texel. It keeps the side holding more of its sample points, so more of its area (on a
        // tie, the side of its first point), or it would gather the light of both sides. Points down a crack do not count, as nobody looks in
        // there: half of a blanket's edge was behind the part that hangs over the bed, and the edge showed the darkness between them.
        static void KeepOneSide(Texel texel, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            int count = texel.SamplePositions.Count;
            var side = new int[count];
            for (int i = 0; i < count; i++) {
                side[i] = i;
            }
            for (int i = 0; i < count; i++) {
                for (int j = i + 1; j < count; j++) {
                    if (side[i] == side[j]
                        || !SeeEachOther(texel.SamplePositions[i], texel.SampleNormals[i], texel.SamplePositions[j], texel.SampleNormals[j], bvh, openings)) {
                        continue;
                    }
                    int joined = side[j];
                    for (int k = 0; k < count; k++) {
                        if (side[k] == joined) {
                            side[k] = side[i];
                        }
                    }
                }
            }
            if (side.All(s => s == side[0])) {
                return;
            }
            int[] open = Enumerable.Range(0, count).Select(i => OpenRays(texel.SamplePositions[i], texel.SampleNormals[i], bvh)).ToArray();
            float least = CrackShare * open.Max();
            int best = side[0], bestCount = 0;
            for (int i = 0; i < count; i++) {
                int members = Enumerable.Range(0, count).Count(k => side[k] == side[i] && open[k] >= least);
                if (members > bestCount) {
                    best = side[i];
                    bestCount = members;
                }
            }
            for (int i = count - 1; i >= 0; i--) {
                if (side[i] != best) {
                    texel.SamplePositions.RemoveAt(i);
                    texel.SampleNormals.RemoveAt(i);
                    texel.Split = true;
                }
            }
        }

        // How many of ClassifyRays rays from a point on a surface get farther than a crack is wide. The same rays from every point and in every bake,
        // or a texel elsewhere in the scene could tip which side a texel keeps.
        static int OpenRays(Vector3 position, Vector3 normal, TriangleBvh bvh) {
            Vector3 origin = TexelLinkedGiRays.Offset(position, normal);
            return Enumerable.Range(0, ClassifyRays).Count(r =>
                !bvh.Trace(origin, TexelLinkedGiRays.CosineDirection(r, ClassifyRays, CrackPattern, normal), 0f, CrackWidth, out _));
        }

        // Whether two points on surfaces see each other just above them: nothing stands between them, and no opening's
        // rectangle: a texel lying across a doorway's plane (its threshold, its lintel's underside) keeps one room's side, as
        // one lying across a wall's foot keeps one side of the wall, until the bake cuts triangles at openings' planes.
        static bool SeeEachOther(Vector3 a, Vector3 aNormal, Vector3 b, Vector3 bNormal, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            Vector3 from = a + aNormal * SideLift;
            Vector3 path = b + bNormal * SideLift - from;
            float length = path.magnitude;
            return length < 1e-6f || (!bvh.Trace(from, path / length, 0f, length, out _)
                && TexelLinkedGiRays.Path(from, path / length, length, openings) == TexelLinkedGiLinks.NoPath);
        }

        // Each texel's neighbours on its own side of anything standing on its surface (Texel.Neighbours): the same
        // chart, normals within about 25 degrees, and nothing between their nearest sample points. A wall standing on a
        // floor that runs on under it (a fireplace's jamb on its hearth) has texels of that floor beside it on both of its
        // sides, neighbours in the rect. They must not share links (Trace) or a cluster (Cluster), or the light of one
        // side shows on the other.
        static void FindNeighbours(List<Texel> texels, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings, ParallelOptions workers) {
            Dictionary<(int, int, int), Texel> byPixel = texels.ToDictionary(t => (t.Receiver, t.X, t.Y));
            Parallel.For(0, texels.Count, workers, i => {
                Texel texel = texels[i];
                int neighbours = 0;
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        if ((dx == 0 && dy == 0) || !byPixel.TryGetValue((texel.Receiver, texel.X + dx, texel.Y + dy), out Texel other)
                            || other.Chart != texel.Chart || Vector3.Dot(other.Normal, texel.Normal) < NeighbourNormalDot) {
                            continue;
                        }
                        // Both texels trace the same ray, from the one first in the rect, so they agree.
                        bool first = dy > 0 || (dy == 0 && dx > 0);
                        if (first ? NearestSeeEachOther(texel, other, bvh, openings) : NearestSeeEachOther(other, texel, bvh, openings)) {
                            neighbours |= 1 << ((dy + 1) * 3 + dx + 1);
                        }
                    }
                }
                texel.Neighbours = neighbours;
            });
        }

        // Whether the nearest sample points of two texels see each other just above their surface.
        static bool NearestSeeEachOther(Texel a, Texel b, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            int nearestA = 0, nearestB = 0;
            float best = float.MaxValue;
            for (int i = 0; i < a.SamplePositions.Count; i++) {
                for (int j = 0; j < b.SamplePositions.Count; j++) {
                    float distance = (a.SamplePositions[i] - b.SamplePositions[j]).sqrMagnitude;
                    if (distance < best) {
                        best = distance;
                        nearestA = i;
                        nearestB = j;
                    }
                }
            }
            return SeeEachOther(a.SamplePositions[nearestA], a.SampleNormals[nearestA], b.SamplePositions[nearestB], b.SampleNormals[nearestB], bvh, openings);
        }

        // The rays and their links, a slice of texels at a time (TexelLinkedGiBaker.Job): set up once, then each slice
        // either traced and filtered on the CPU (TraceOnCpu) or filtered on the GPU and finished here (TakeFromGpu), then
        // written out (Finish). A ray that escapes adds to the sky visibility, listed by the openings it crossed; one that hits
        // the front of a receiver is filtered into the texel's candidate links (TexelLinkedGiLinks.Filter), which are merged
        // and held to the budget (TexelLinkedGiLinks.Finish). Every ray's direction and distance fill the visibility map, and
        // a cell no ray landed in gets one through its centre. Slices write only their own texels' entries, so slices may run
        // side by side.
        sealed class Tracing {
            public readonly TexelLinkedGiData Data;
            public readonly long[] Fates = new long[RayFateCount];
            /// <summary>The texels that overflowed the GPU's tables, which were traced again.</summary>
            public int Retraced;
            /// <summary>The texels to trace again in parts, or in more.</summary>
            public readonly ConcurrentQueue<uint> Overflowed = new ConcurrentQueue<uint>();
            /// <summary>The rays the GPU says it traced, to check its counts of how they ended.</summary>
            public long Traced;
            long _workerTicks;
            /// <summary>The time slices took on the worker threads, from start to end, added up.</summary>
            public double WorkerSeconds => _workerTicks / (double)Stopwatch.Frequency;
            readonly List<Texel> _texels;
            readonly List<Receiver> _receivers;
            readonly List<TriangleOwner> _owners;
            readonly TriangleBvh _bvh;
            readonly TexelLinkedGiPyramid _pyramid;
            readonly LinkSettings _settings;
            readonly TexelLinkedGiRays.Opening[] _openings;
            readonly List<TexelLinkedGiLinks.Link>[] _links;
            readonly Dictionary<int, Vector4>[] _sky;

            public Tracing(List<Texel> texels, List<Receiver> receivers, List<TriangleOwner> owners, TriangleBvh bvh, Vector3 origin,
                TexelLinkedGiPyramid pyramid, LinkSettings settings, TexelLinkedGiLayout layout, TexelLinkedGiRays.Opening[] openings) {
                _texels = texels;
                _receivers = receivers;
                _owners = owners;
                _bvh = bvh;
                _pyramid = pyramid;
                _settings = settings;
                _openings = openings;
                int count = texels.Count;
                _links = new List<TexelLinkedGiLinks.Link>[count];
                _sky = new Dictionary<int, Vector4>[count];
                Data = new TexelLinkedGiData {
                    TexelCount = count,
                    NodeCount = pyramid.NodeCount,
                    LevelFirst = pyramid.LevelFirst.Select(first => (uint)first).ToArray(),
                    TexelPositions = new Vector4[count],
                    TexelNormals = new Vector4[count],
                    TexelAlbedo = new uint[count * 2],
                    TexelEmission = new uint[count * 2],
                    TexelSky = new uint[count * 2],
                    TexelPixels = new uint[count],
                    TexelRooms = new uint[count],
                    TexelSides = new uint[count],
                    RoomCount = layout.RoomCount,
                    Visibility = new uint[count * TexelLinkedGiData.VisibilityWordsPerTexel],
                    NodeChildren = new uint[(pyramid.NodeCount - count) * TexelLinkedGiData.ChildSlots * 2],
                };
                for (int node = count; node < pyramid.NodeCount; node++) {
                    for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                        int child = pyramid.NodeChildren[(node - count) * 4 + slot];
                        int at = ((node - count) * TexelLinkedGiData.ChildSlots + slot) * 2;
                        Data.NodeChildren[at] = child == TexelLinkedGiPyramid.NoNode ? TexelLinkedGiData.NoNode : (uint)child;
                        Data.NodeChildren[at + 1] = child == TexelLinkedGiPyramid.NoNode
                            ? 0u
                            : (uint)BitConverter.SingleToInt32Bits(pyramid.NodeArea[child] / pyramid.NodeArea[node]);
                    }
                }
                for (int i = 0; i < count; i++) {
                    Texel texel = texels[i];
                    Receiver receiver = receivers[texel.Receiver];
                    Vector3 position = origin + texel.Position;
                    Data.TexelPositions[i] = new Vector4(position.x, position.y, position.z, texel.Area);
                    Data.TexelNormals[i] = texel.Normal;
                    PackHalf3(Data.TexelAlbedo, i, texel.Albedo);
                    PackHalf3(Data.TexelEmission, i, texel.Emission);
                    Data.TexelPixels[i] = (uint)(receiver.AtlasX + texel.X) | ((uint)(receiver.AtlasY + texel.Y) << 16);
                    Data.TexelRooms[i] = (uint)texel.Room;
                    Data.TexelSides[i] = (uint)texel.Neighbours | ((uint)texel.Across << 16);
                    Data.TexelEmission[i * 2 + 1] |= (uint)receiver.Group << 16;
                }
                // Texels lie in order of room (Prepare sorts them): each room's first texel, and the count at the end.
                Data.RoomFirst = new uint[layout.RoomCount + 2];
                for (int r = 0, t = 0; r <= layout.RoomCount + 1; r++) {
                    while (t < count && texels[t].Room < r) {
                        t++;
                    }
                    Data.RoomFirst[r] = (uint)t;
                }
                Data.EmissionGroupCount = receivers.Count == 0 ? 1 : receivers.Max(x => x.Group) + 1;
            }

            public int Count => _texels.Count;

            /// <summary>Traces and filters a slice's rays on the CPU's tree.</summary>
            public void TraceOnCpu(int first, int count, ParallelOptions workers) {
                long start = Stopwatch.GetTimestamp();
                Parallel.For(first, first + count, workers, TraceTexelOnCpu);
                Interlocked.Add(ref _workerTicks, Stopwatch.GetTimestamp() - start);
            }

            /// <summary>
            /// Finishes a slice the GPU traced and filtered: its candidates merged and held to the budget, its sky, its map. The slice's
            /// texels are those from <paramref name="first"/> on, or with <paramref name="texels"/> from there on in that list, each in
            /// <paramref name="parts"/> parts.
            /// </summary>
            public void TakeFromGpu(int first, TexelLinkedGiTracer.FilterResults results, ParallelOptions workers, uint[] texels = null, int parts = 1) {
                long start = Stopwatch.GetTimestamp();
                Parallel.For(0, results.Count / parts, workers, at => {
                    int i = texels != null ? (int)texels[first + at] : first + at, t = at * parts;
                    if (parts == 1) {
                        Interlocked.Add(ref Traced, results.Traced(t));
                    }
                    bool overflowed = false;
                    int candidates = 0;
                    for (int p = 0; p < parts; p++) {
                        overflowed |= results.Overflowed(t + p);
                        candidates += results.CandidateCount(t + p);
                    }
                    if (overflowed || results.SkyOverflowed(t)) {
                        // Which candidates found no place follows the order the GPU's threads ran in, so that two bakes of one scene
                        // differed, and their light was lost.
                        if (parts == 1) {
                            Interlocked.Increment(ref Retraced);
                        }
                        if (parts < MaxParts && !results.SkyOverflowed(t)) {
                            Overflowed.Enqueue((uint)i);
                        } else {
                            TraceTexelOnCpu(i);
                        }
                        return;
                    }
                    long[] keys = ArrayPool<long>.Shared.Rent(candidates), weights = ArrayPool<long>.Shared.Rent(candidates);
                    for (int p = 0, k = 0; p < parts; p++) {
                        for (int c = 0; c < results.CandidateCount(t + p); c++, k++) {
                            (uint key, uint weight) = results.Candidate(t + p, c);
                            keys[k] = TexelLinkedGiLinks.Key((int)(key & 0xFFFFFu), GpuPath(key >> 20));
                            weights[k] = weight;
                        }
                    }
                    int rays = _settings.Rays;
                    var sky = new Dictionary<int, Vector4>();
                    for (int s = 0; s < TexelLinkedGiTracer.SkyPaths; s++) {
                        (uint path, uint skyRays, int x, int y, int z) = results.Sky(t, s);
                        if (path == TexelLinkedGiTracer.NoTriangle || skyRays == 0u) {
                            continue;
                        }
                        const float unit = 1f / 65536f;
                        sky[(int)path] = new Vector4(skyRays, x * unit, y * unit, z * unit) / rays;
                    }
                    int firstWord = i * TexelLinkedGiData.VisibilityWordsPerTexel;
                    for (int w = 0; w < TexelLinkedGiData.VisibilityWordsPerTexel; w++) {
                        Data.Visibility[firstWord + w] = results.Visibility(t, w);
                    }
                    for (int fate = 0; fate < RayFateCount; fate++) {
                        Interlocked.Add(ref Fates[fate], results.Fate(t, fate));
                    }
                    _links[i] = TexelLinkedGiLinks.Finish(_pyramid, keys, weights, candidates, _settings.Budget, _settings.Merge);
                    ArrayPool<long>.Shared.Return(keys);
                    ArrayPool<long>.Shared.Return(weights);
                    _sky[i] = sky;
                });
                Interlocked.Add(ref _workerTicks, Stopwatch.GetTimestamp() - start);
            }

            // A path from the GPU's candidate key, two openings in six bits each (63 none), as a link's path: eight bits each.
            static int GpuPath(uint packed) {
                uint first = packed & 63u, second = (packed >> 6) & 63u;
                return (int)((first == 63u ? 0xFFu : first) | ((second == 63u ? 0xFFu : second) << 8));
            }

            void TraceTexelOnCpu(int i) {
                const int cells = TexelLinkedGiData.CellsPerTexel;
                Texel texel = _texels[i];
                int rays = _settings.Rays;
                var candidates = new Dictionary<long, long>();
                var sky = new Dictionary<int, Vector4>();
                var cellRays = new int[cells];
                var cellSky = new int[cells];
                var cellNearest = Enumerable.Repeat(float.PositiveInfinity, cells).ToArray();
                long share = TexelLinkedGiLinks.One / rays;
                var fate = new int[RayFateCount];
                float skyShare = 1f / rays;
                for (int r = 0; r < rays; r++) {
                    int s = r % texel.SamplePositions.Count;
                    Vector3 normal = texel.SampleNormals[s];
                    Vector3 direction = TexelLinkedGiRays.CosineDirection(r, rays, texel.Pattern, normal);
                    Vector3 rayOrigin = TexelLinkedGiRays.Offset(texel.SamplePositions[s], normal);
                    int cell = HemiOct.Cell(direction, texel.Normal, TexelLinkedGiData.VisibilityCells);
                    cellRays[cell]++;
                    bool found = _bvh.Trace(rayOrigin, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit);
                    int path = TexelLinkedGiRays.Path(rayOrigin, direction, found ? hit.T : MaxRayDistance, _openings);
                    if (!found) {
                        sky[path] = (sky.TryGetValue(path, out Vector4 seen) ? seen : Vector4.zero)
                            + new Vector4(skyShare, direction.x * skyShare, direction.y * skyShare, direction.z * skyShare);
                        cellSky[cell]++;
                        fate[(int)RayFate.Sky]++;
                        continue;
                    }
                    cellNearest[cell] = Mathf.Min(cellNearest[cell], hit.T);
                    if (hit.BackFace) {
                        fate[(int)RayFate.BackFace]++;
                        continue;
                    }
                    TriangleOwner owner = _owners[hit.Triangle];
                    Vector3 hitNormal = owner.Receiver < 0 ? Vector3.zero : Vector3.Cross(
                        _receivers[owner.Receiver].Positions[owner.B] - _receivers[owner.Receiver].Positions[owner.A],
                        _receivers[owner.Receiver].Positions[owner.C] - _receivers[owner.Receiver].Positions[owner.A]).normalized;
                    int target = HitTexel(owner, hit, rayOrigin + direction * hit.T, hitNormal, _receivers, _texels, _bvh, _openings, out Vector2 place);
                    if (target < 0) {
                        fate[owner.Receiver < 0 ? (int)RayFate.Occluder : (int)RayFate.Lost]++;
                        continue;
                    }
                    fate[(int)RayFate.Linked]++;
                    var filtered = new TexelLinkedGiLinks.Hit {
                        Texel = target,
                        Place = place,
                        Distance = hit.T,
                        Cos = Vector3.Dot(direction, normal),
                        HitCos = Mathf.Abs(Vector3.Dot(direction, hitNormal)),
                        Sin = Vector3.Cross(hitNormal, texel.Normal).magnitude,
                        TexelsPerMetre = _receivers[owner.Receiver].TexelsPerMetre[owner.Triangle],
                        Path = path,
                    };
                    TexelLinkedGiLinks.Filter(_pyramid, rays, _settings.Smoothing, filtered, share, candidates);
                }
                Vector3 firstOrigin = TexelLinkedGiRays.Offset(texel.SamplePositions[0], texel.SampleNormals[0]);
                for (int cell = 0; cell < cells; cell++) {
                    if (cellRays[cell] > 0) {
                        continue;
                    }
                    Vector3 direction = HemiOct.CellCentre(cell, texel.Normal, TexelLinkedGiData.VisibilityCells);
                    cellRays[cell] = 1;
                    if (_bvh.Trace(firstOrigin, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit)) {
                        cellNearest[cell] = hit.T;
                    } else {
                        cellSky[cell] = 1;
                    }
                }
                for (int k = 0; k < RayFateCount; k++) {
                    Interlocked.Add(ref Fates[k], fate[k]);
                }
                _links[i] = TexelLinkedGiLinks.Finish(_pyramid, candidates, _settings.Budget, _settings.Merge);
                _sky[i] = sky;
                int firstWord = i * TexelLinkedGiData.VisibilityWordsPerTexel;
                for (int cell = 0; cell < cells; cell++) {
                    uint value = TexelLinkedGiData.EncodeDistance(cellNearest[cell])
                        | ((uint)Mathf.RoundToInt(255f * cellSky[cell] / cellRays[cell]) << 8);
                    Data.Visibility[firstWord + cell / 2] |= value << (16 * (cell % 2));
                }
            }

            /// <summary>
            /// The links, slot by slot, as many slots as the texel with the most has; and the sky, all of it as if every door
            /// were open, and what came through openings listed by texel and path.
            /// </summary>
            public void Finish(out float linksMean, out int linksMost) {
                int count = _texels.Count;
                // Links in blocks of LinkBlock texels, slot by slot, each block as many slots as its texel with the most.
                int blocks = (count + TexelLinkedGiData.LinkBlock - 1) / TexelLinkedGiData.LinkBlock;
                Data.LinkBlocks = new uint[blocks * 2];
                int slots = 0, most = 0;
                for (int b = 0; b < blocks; b++) {
                    int fullest = 0;
                    for (int i = b * TexelLinkedGiData.LinkBlock; i < Math.Min(count, (b + 1) * TexelLinkedGiData.LinkBlock); i++) {
                        fullest = Math.Max(fullest, _links[i].Count);
                    }
                    Data.LinkBlocks[b * 2] = (uint)slots;
                    Data.LinkBlocks[b * 2 + 1] = (uint)fullest;
                    slots += fullest * TexelLinkedGiData.LinkBlock;
                    most = Math.Max(most, fullest);
                }
                Data.Links = new uint[slots * 2];
                var openingSky = new List<uint>();
                long linkSum = 0;
                for (int i = 0; i < count; i++) {
                    List<TexelLinkedGiLinks.Link> links = _links[i];
                    linkSum += links.Count;
                    for (int k = 0; k < links.Count; k++) {
                        uint weight = (uint)Math.Min(65535L, (long)Math.Round(links[k].Weight * 65535.0 / TexelLinkedGiLinks.One));
                        int at = ((int)Data.LinkBlocks[(i / TexelLinkedGiData.LinkBlock) * 2] + k * TexelLinkedGiData.LinkBlock
                            + i % TexelLinkedGiData.LinkBlock) * 2;
                        Data.Links[at] = (uint)links[k].Node;
                        Data.Links[at + 1] = Math.Max(weight, 1u) | ((uint)links[k].Path << 16);
                    }
                    Vector4 all = Vector4.zero;
                    foreach (KeyValuePair<int, Vector4> seen in _sky[i].OrderBy(entry => entry.Key)) {
                        all += seen.Value;
                        if (seen.Key != TexelLinkedGiLinks.NoPath) {
                            var words = new uint[2];
                            PackHalf4(words, 0, seen.Value);
                            openingSky.Add((uint)i);
                            openingSky.Add((uint)seen.Key);
                            openingSky.Add(words[0]);
                            openingSky.Add(words[1]);
                        }
                    }
                    PackHalf4(Data.TexelSky, i, all);
                }
                Data.OpeningSky = openingSky.ToArray();
                Data.OpeningSkyCount = openingSky.Count / 4;
                linksMean = count > 0 ? (float)linkSum / count : 0f;
                linksMost = count == 0 ? 0 : most;
            }
        }

        // The texel at a hit on a receiver's triangle: UV1 there, in the receiver's rect, and the texel that pixel holds
        // or copies. A pixel without a texel of its own copies the nearest one of its chart, and a texel that lost sample
        // points under something gathers on one side of it only; either can lie across a wall from the hit. The mantel's
        // 5 cm overhang past a fireplace jamb has no texel of its own (its sample points lie on the jamb's top), and the
        // nearest one is over the fire: the wall beside the jamb, which sees the overhang, glowed with the fire's light.
        // So such a texel is taken only if the hit sees its sample points, else the nearest one in reach that it sees,
        // else none (the ray's share is lost, a sliver's worth). Also gives where the hit is in the rect, in texels from its
        // corner without the border. The hit's normal is its triangle's, as the GPU's filter has it.
        static int HitTexel(TriangleOwner owner, TriangleBvh.Hit hit, Vector3 point, Vector3 normal, List<Receiver> receivers, List<Texel> texels,
            TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings, out Vector2 place) {
            place = Vector2.zero;
            if (owner.Receiver < 0) {
                return -1;
            }
            Receiver receiver = receivers[owner.Receiver];
            float wa = 1f - hit.U - hit.V;
            Vector2 uv = receiver.Uv1[owner.A] * wa + receiver.Uv1[owner.B] * hit.U + receiver.Uv1[owner.C] * hit.V;
            place = uv * receiver.Size;
            Vector2 pixel = Border * Vector2.one + place;
            int side = receiver.Side;
            int x = Mathf.Clamp(Mathf.FloorToInt(pixel.x), 0, side - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(pixel.y), 0, side - 1);
            int texel = receiver.PixelTexel[y * side + x];
            if (texel < 0 || (receiver.OwnTexel[y * side + x] && !texels[texel].Partial)) {
                return texel;
            }
            if (Reaches(point, normal, texels[texel], bvh, openings)) {
                return texel;
            }
            const int reach = 2;
            for (int distance = 1; distance <= reach * reach * 2; distance++) {
                for (int dy = -reach; dy <= reach; dy++) {
                    for (int dx = -reach; dx <= reach; dx++) {
                        int nx = x + dx, ny = y + dy;
                        if (dx * dx + dy * dy != distance || nx < 0 || ny < 0 || nx >= side || ny >= side || !receiver.OwnTexel[ny * side + nx]) {
                            continue;
                        }
                        int candidate = receiver.PixelTexel[ny * side + nx];
                        if (candidate != texel && Reaches(point, normal, texels[candidate], bvh, openings)) {
                            return candidate;
                        }
                    }
                }
            }
            return -1;
        }

        // Each texel's room: where its kept sample points are, just above its surface. A texel on a floor running under
        // the wall between two rooms has kept one side's points (KeepOneSide), so it takes that side's room; one in a
        // doorway takes the side of the opening's plane it faces. Ground hidden under a room's floor is outdoors, whatever the room's box
        // holds: dark there, it would dim the room's mean light.
        static void AssignRooms(List<Texel> texels, List<Receiver> receivers, TexelLinkedGiLayout layout, Vector3 origin) {
            foreach (Texel texel in texels) {
                Vector3 position = Vector3.zero, normal = Vector3.zero;
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    position += texel.SamplePositions[s];
                    normal += texel.SampleNormals[s];
                }
                position /= texel.SamplePositions.Count;
                Vector3 at = origin + position + normal.normalized * SideLift;
                texel.Room = receivers[texel.Receiver].Outdoors && !layout.InOpening(at) ? layout.Exterior : layout.RoomAt(at);
            }
        }

        // Per room, then the exterior, a bit per room its texels link to (TexelLinkedGiData.RoomReach): where a light lighting
        // the room bounces to. A node lies in one room, its texels'.
        internal static uint[] RoomReach(TexelLinkedGiData data) {
            int rooms = data.RoomCount + 1, words = TexelLinkedGiData.ReachWords(data.RoomCount);
            var nodeRoom = new int[data.NodeCount];
            for (int t = 0; t < data.TexelCount; t++) {
                nodeRoom[t] = (int)data.TexelRooms[t];
            }
            for (int node = data.TexelCount; node < data.NodeCount; node++) {
                nodeRoom[node] = data.RoomCount;
                for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                    if (data.Child(node, slot, out int child, out _)) {
                        nodeRoom[node] = nodeRoom[child];
                        break;
                    }
                }
            }
            var reach = new uint[rooms * words];
            for (int r = 0; r < rooms; r++) {
                reach[r * words + r / 32] |= 1u << (r % 32);
            }
            for (int t = 0; t < data.TexelCount; t++) {
                int room = (int)data.TexelRooms[t];
                foreach ((int node, float _, int _) in data.LinksOf(t)) {
                    int other = nodeRoom[node];
                    reach[room * words + other / 32] |= 1u << (other % 32);
                }
            }
            return reach;
        }

        // Whether a point on a surface sees the nearest of a texel's sample points just above their surfaces.
        static bool Reaches(Vector3 point, Vector3 normal, Texel texel, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            int nearest = 0;
            float best = float.MaxValue;
            for (int i = 0; i < texel.SamplePositions.Count; i++) {
                float distance = (texel.SamplePositions[i] - point).sqrMagnitude;
                if (distance < best) {
                    best = distance;
                    nearest = i;
                }
            }
            return SeeEachOther(point, normal, texel.SamplePositions[nearest], texel.SampleNormals[nearest], bvh, openings);
        }

        static bool Barycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out float wa, out float wb, out float wc) {
            float area = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
            wb = ((p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y)) / area;
            wc = ((b.x - a.x) * (p.y - a.y) - (p.x - a.x) * (b.y - a.y)) / area;
            wa = 1f - wb - wc;
            return wa >= 0f && wb >= 0f && wc >= 0f;
        }

        static bool IsTransparent(Material material) =>
            material != null && (material.renderQueue >= (int)RenderQueue.Transparent - 500
                || (material.HasProperty("_Surface") && material.GetFloat("_Surface") > 0.5f));

        // A material's albedo: its base colour times its base map's mean colour (as Baked GI's), linear, clamped below 1 so
        // light bouncing back and forth fades out. Procedural Materials' surfaces show their type's mean colour in their
        // base map until their textures are ready, so their bounce is about right from the start.
        internal static Color Albedo(Material material, Dictionary<Texture, Color> means) {
            Color colour = material == null ? Color.gray
                : material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor")
                : material.HasProperty("_Color") ? material.GetColor("_Color")
                : Color.gray;
            if (QualitySettings.activeColorSpace == ColorSpace.Linear) {
                colour = colour.linear;
            }
            Texture map = material == null ? null
                : material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap")
                : material.HasProperty("_MainTex") ? material.GetTexture("_MainTex")
                : null;
            if (map != null) {
                if (!means.TryGetValue(map, out Color mean)) {
                    mean = TextureMean(map);
                    means.Add(map, mean);
                }
                colour *= mean;
            }
            return new Color(Mathf.Min(colour.r, MaxAlbedo), Mathf.Min(colour.g, MaxAlbedo), Mathf.Min(colour.b, MaxAlbedo), 1f);
        }

        // A 2D texture's mean colour, as the shader samples it (linear in a linear project): drawn into 16 x 16 pixels, the
        // GPU picking the mip that fits, then averaged. Textures are usually compressed and not readable on the CPU, so
        // the GPU reads them. Other shapes count as white. From Baked GI's builder.
        static Color TextureMean(Texture texture) {
            if (texture.dimension != TextureDimension.Tex2D) {
                return Color.white;
            }
            const int Size = 16;
            RenderTexture target = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            Color mean = Color.white;
            try {
                Graphics.Blit(texture, target);
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(target, 0, TextureFormat.RGBAFloat);
                request.WaitForCompletion();
                if (!request.hasError) {
                    var sum = Vector3.zero;
                    foreach (Color c in request.GetData<Color>()) {
                        sum += new Vector3(c.r, c.g, c.b);
                    }
                    sum /= Size * Size;
                    mean = new Color(sum.x, sum.y, sum.z, 1f);
                }
            } finally {
                RenderTexture.ReleaseTemporary(target);
            }
            return mean;
        }

        static Color Emission(Material material) {
            if (material == null || !material.IsKeywordEnabled("_EMISSION") || !material.HasProperty("_EmissionColor")) {
                return Color.black;
            }
            Color colour = material.GetColor("_EmissionColor");
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? colour.linear : colour;
        }

        /// <summary>What the bake reads of a renderer, to tell later whether it has changed.</summary>
        sealed class Input {
            public Bounds Bounds;
            public ulong Hash;
            /// <summary>Per material its albedo and its emission; none for a blocker.</summary>
            public List<Vector4> Colours;
        }

        /// <summary>What each room's part of a bake depends on, as <see cref="TexelLinkedGiData"/> keeps it.</summary>
        struct RoomInputs {
            public uint[] Hashes;
            public uint[] ColourFirst;
            public Vector4[] Colours;
        }

        // Per room and then the exterior, a hash of what its part of the bake depends on, two words each: its boxes (the exterior's, every room's), the renderers
        // touching them (the exterior's, those touching none) in hierarchy order, every opening, and the bake's settings; and the
        // colours of those renderers' materials, which are compared and not hashed (SameRoom).
        static RoomInputs InputsByRoom(TexelLinkedGiLayout layout, List<Input> inputs, TexelLinkedGiRays.Opening[] openings, Vector3 origin,
            LinkSettings settings, float texelSize, float exteriorTexelSize, float occlusionRadius) {
            ulong common = Fnv(Fnv(Fnv(Fnv(Fnv(14695981039346656037UL, (uint)settings.Rays), (uint)settings.Budget), Bits(settings.Smoothing)),
                Bits(texelSize)), Bits(exteriorTexelSize));
            common = Fnv(Fnv(common, settings.Merge ? 1u : 0u), Bits(occlusionRadius));
            for (int o = 0; o < openings.Length; o++) {
                TexelLinkedGiRays.Opening opening = openings[o];
                common = Fnv(Fnv(Fnv(common, opening.Centre), Bits(opening.HalfWidth)), Bits(opening.HalfHeight));
                // Its depth places the probes before it.
                common = Fnv(Fnv(Fnv(common, opening.Outward), opening.Up), Bits(layout.Openings[o].Depth));
            }
            var hashes = new uint[(layout.RoomCount + 1) * 2];
            var first = new uint[layout.RoomCount + 2];
            var colours = new List<Vector4>();
            for (int room = 0; room <= layout.RoomCount; room++) {
                ulong hash = Fnv(common, (uint)room);
                foreach (TexelLinkedGiLayout.Box box in layout.Boxes) {
                    if (box.Room == room || room == layout.RoomCount) {
                        hash = Fnv(Fnv(hash, box.Bounds.min - origin), box.Bounds.max - origin);
                    }
                }
                foreach (Input input in inputs) {
                    bool touches = layout.Boxes.Any(b => b.Bounds.Intersects(input.Bounds) && b.Room == room);
                    bool outdoors = !layout.Boxes.Any(b => b.Bounds.Intersects(input.Bounds));
                    if (room < layout.RoomCount ? touches : outdoors) {
                        hash = Fnv(Fnv(hash, (uint)input.Hash), (uint)(input.Hash >> 32));
                        colours.AddRange(input.Colours);
                    }
                }
                first[room + 1] = (uint)colours.Count;
                hashes[room * 2] = (uint)hash;
                hashes[room * 2 + 1] = (uint)(hash >> 32);
            }
            return new RoomInputs { Hashes = hashes, ColourFirst = first, Colours = colours.ToArray() };
        }

        // Whether a room's part of a bake still matches: the same geometry, openings and settings, and colours that differ by less than shows.
        // A texture's mean colour depends on the build target, whose textures are compressed differently and whose shaders, which draw Procedural
        // Materials', are compiled differently: compared exactly, every room had changed after a switch from Windows to Android.
        static bool SameRoom(TexelLinkedGiData data, RoomInputs now, int room, bool colours = true) {
            const float least = 0.002f, share = 0.02f;
            if (data.RoomHashes[room * 2] != now.Hashes[room * 2] || data.RoomHashes[room * 2 + 1] != now.Hashes[room * 2 + 1]) {
                return false;
            }
            uint first = data.RoomColourFirst[room], count = data.RoomColourFirst[room + 1] - first;
            if (now.ColourFirst[room + 1] - now.ColourFirst[room] != count) {
                return false;
            }
            for (uint c = 0; colours && c < count; c++) {
                Vector4 a = data.RoomColours[first + c], b = now.Colours[now.ColourFirst[room] + c];
                for (int k = 0; k < 3; k++) {
                    if (Mathf.Abs(a[k] - b[k]) > least + share * Mathf.Max(a[k], b[k])) {
                        return false;
                    }
                }
            }
            return true;
        }

        /// <summary>
        /// The rooms whose part of the volume's bake no longer matches the scene, by name: what <see cref="InputsByRoom"/> gives
        /// now against what the bake stored. Empty when the bake is current; null when there is no bake to compare. Materials' colours are
        /// compared only while the volume is active: while it is off, another lighting solution may have its own materials on the renderers,
        /// with the same surfaces' colours a little different.
        /// </summary>
        /// <param name="refused">Why the volume's bake cannot be read, as one of an older version of the package; null when it can, or when there is none.</param>
        public static List<string> ChangedRooms(TexelLinkedGiVolume volume, out string refused) {
            refused = null;
            if (volume.BakedData == null) {
                return null;
            }
            TexelLinkedGiData data;
            try {
                data = TexelLinkedGiData.FromBytes(volume.BakedData.bytes);
            } catch (InvalidDataException e) {
                refused = e.Message;
                return null;
            }
            RoomInputs now = CurrentInputs(volume, new LinkSettings {
                Rays = volume.RaysPerTexel, Budget = Mathf.Clamp(volume.LinkBudget, 1, MaxLinks), Smoothing = volume.Smoothing, Merge = true,
            }, out TexelLinkedGiLayout layout);
            var changed = new List<string>();
            for (int room = 0; room <= layout.RoomCount; room++) {
                if (layout.RoomCount != data.RoomCount || !SameRoom(data, now, room, volume.gameObject.activeInHierarchy)) {
                    changed.Add(room < layout.RoomCount ? layout.RoomNames[room] : "the exterior");
                }
            }
            return changed;
        }

        // The rooms' inputs of the scene as it stands, on the main thread: the bake's collecting without its texels.
        static RoomInputs CurrentInputs(TexelLinkedGiVolume volume, LinkSettings settings, out TexelLinkedGiLayout layout) {
            layout = TexelLinkedGiLayout.Of(volume);
            Vector3 origin = volume.transform.position;
            TexelLinkedGiRays.Opening[] openings = layout.Openings.Select(o => new TexelLinkedGiRays.Opening(o, origin)).ToArray();
            var inputs = new List<Input>();
            Collect(volume, origin, new List<Receiver>(), new List<Vector3>(), new List<int>(), new List<TriangleOwner>(), inputs);
            return InputsByRoom(layout, inputs, openings, origin, settings, volume.TexelSize, volume.ExteriorTexelSize, volume.OcclusionRadius);
        }

        static ulong Fnv(ulong hash, uint value) {
            for (int b = 0; b < 4; b++) {
                hash ^= (value >> (8 * b)) & 0xFFu;
                hash *= 1099511628211UL;
            }
            return hash;
        }

        static ulong Fnv(ulong hash, Vector3 value) => Fnv(Fnv(Fnv(hash, Bits(value.x)), Bits(value.y)), Bits(value.z));

        static uint Bits(float value) => (uint)BitConverter.SingleToInt32Bits(value);

        static void PackHalf3(uint[] words, int index, Color colour) {
            words[index * 2] = Mathf.FloatToHalf(colour.r) | ((uint)Mathf.FloatToHalf(colour.g) << 16);
            words[index * 2 + 1] = Mathf.FloatToHalf(colour.b);
        }

        static void PackHalf4(uint[] words, int index, Vector4 value) {
            words[index * 2] = Mathf.FloatToHalf(value.x) | ((uint)Mathf.FloatToHalf(value.y) << 16);
            words[index * 2 + 1] = Mathf.FloatToHalf(value.z) | ((uint)Mathf.FloatToHalf(value.w) << 16);
        }

        // Next to the scene, in a folder named after it, as Unity keeps its own lighting data; packed (TexelLinkedGiData.Pack).
        static TextAsset Write(TexelLinkedGiVolume volume, string scenePath, TexelLinkedGiData data) {
            string folder = Path.Combine(Path.GetDirectoryName(scenePath), Path.GetFileNameWithoutExtension(scenePath)).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder)) {
                AssetDatabase.CreateFolder(Path.GetDirectoryName(folder).Replace('\\', '/'), Path.GetFileName(folder));
            }
            string path = $"{folder}/{volume.name}.texellinkedgi.bytes";
            WriteChecked(Path.GetFullPath(path), data.Pack());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        }

        /// <summary>
        /// Writes a bake's file aside, reads it back and checks it, and only then puts it in place: a bake that fails, or a
        /// file that does not read back, keeps the last bake.
        /// </summary>
        internal static void WriteChecked(string path, byte[] bytes) {
            string aside = path + ".new";
            File.WriteAllBytes(aside, bytes);
            try {
                byte[] written = File.ReadAllBytes(aside);
                if (written.Length != bytes.Length) {
                    throw new IOException($"{aside} was written short.");
                }
                TexelLinkedGiData.FromBytes(written);
            } catch {
                File.Delete(aside);
                throw;
            }
            if (File.Exists(path)) {
                File.Replace(aside, path, null);
            } else {
                File.Move(aside, path);
            }
        }

        // Refuses a bake whose inputs changed while it ran: the scene's rooms now against what it took at its start.
        internal static void CheckInputs(TexelLinkedGiVolume volume, TexelLinkedGiData data) {
            RoomInputs now = CurrentInputs(volume, new LinkSettings {
                Rays = volume.RaysPerTexel, Budget = Mathf.Clamp(volume.LinkBudget, 1, MaxLinks), Smoothing = volume.Smoothing, Merge = true,
            }, out TexelLinkedGiLayout layout);
            bool shown = volume.gameObject.activeInHierarchy;
            if (layout.RoomCount != data.RoomCount || Enumerable.Range(0, layout.RoomCount + 1).Any(room => !SameRoom(data, now, room, shown))) {
                throw new InvalidOperationException("The scene changed during the bake, so the bake was not written: bake again.");
            }
        }
    }
}
