using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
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
    /// Bakes a <see cref="TexelLinkedGiVolume"/> (Docs/texel-linked-realtime-gi/design.md, Bake): the texels of every static receiver laid out with its
    /// lightmap UVs (UV1), their clusters, and rays from every texel against the static triangles, which give its links
    /// to the clusters it sees, its sky visibility and its visibility map. Nothing about any light is baked. Writes the
    /// data next to the scene and hands it to the volume.
    /// </summary>
    public static class TexelLinkedGiBaker {
        /// <summary>Links kept per texel: the strongest, scaled up to the texel's whole view (<see cref="WriteLinks"/>).</summary>
        public const int LinksPerTexel = 64;
        // The slots a texel's strongest clusters get however many parents it must also reach: half of them.
        const int NearLinks = LinksPerTexel / 2;
        const int ClusterSide = 4;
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
        /// <summary>
        /// How far above their surfaces two sample points are joined to see whether something stands between them (a
        /// wall on a floor that runs on under it), in metres.
        /// </summary>
        const float SideLift = 0.02f;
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

        sealed class Receiver {
            public MeshRenderer Renderer;
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Vector2[] Uv1;
            public List<int> Triangles = new List<int>();
            public List<int> TriangleMaterial = new List<int>();
            public Color[] Albedo;
            public Color[] Emission;
            public int[] Chart;
            public float WorldArea;
            public float UvArea;
            /// <summary>Texels per side of the rect UV1 covers; the rect has <see cref="Border"/> more pixels on each side.</summary>
            public int Size;
            public int AtlasX;
            public int AtlasY;
            /// <summary>Per pixel of the bordered rect: the valid texel it holds or copies, or -1.</summary>
            public int[] PixelTexel;
            /// <summary>Per pixel of the bordered rect: true where a valid texel sits, false where it is copied from one.</summary>
            public bool[] OwnTexel;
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
            public Color Albedo;
            public Color Emission;
            public int Cluster;
            /// <summary>The room it lies in (TexelLinkedGiLayout.RoomAt), the layout's Exterior when in none.</summary>
            public int Room;
            /// <summary>
            /// The neighbouring texels on its own side of anything standing on its surface: bit (dy + 1) * 3 + dx + 1
            /// for the texel at (X + dx, Y + dy) (<see cref="FindNeighbours"/>).
            /// </summary>
            public int Neighbours;
            /// <summary>Which of its cluster tile's groups of neighbours it is in (<see cref="Cluster"/>).</summary>
            public int Group;
            /// <summary>It lost sample points under geometry or to a wall's other side: it gathers for part of its area only.</summary>
            public bool Partial;
            /// <summary>Its rays' pattern (<see cref="TexelLinkedGiRays.Pattern"/>).</summary>
            public uint Pattern;

            public bool HasNeighbour(int dx, int dy) => (Neighbours & (1 << ((dy + 1) * 3 + dx + 1))) != 0;
        }

        /// <summary>The receiver a triangle belongs to (-1 for an occluder) and its vertices in that receiver's mesh.</summary>
        struct TriangleOwner {
            public int Receiver;
            public int A;
            public int B;
            public int C;
        }

        /// <summary>What a bake computes: the data, the renderers that read it and their rects in the light texture.</summary>
        internal sealed class Result {
            public TexelLinkedGiData Data;
            public MeshRenderer[] Receivers;
            public Vector4[] Rects;
            public int Occluders;
            public int Triangles;
            /// <summary>The share of a texel's view reached through parents for want of link slots: on average, and at most.</summary>
            public float FoldedMean;
            public float FoldedMost;
            /// <summary>
            /// Per texel, the middle of the sample points it kept: where it gathers its light from, which for a texel
            /// straddling the foot of a wall is not its centroid. Not saved; for tests.
            /// </summary>
            public Vector3[] SampleCentres;
            /// <summary>The rooms and openings the bake found.</summary>
            public TexelLinkedGiLayout Layout;
            /// <summary>The time spent tracing the texels' rays on the GPU, their records read back included; 0 on the CPU.</summary>
            public double TraceSeconds;
        }

        /// <summary>Bakes the volume, writes its data next to the scene and loads it. Returns a summary.</summary>
        public static string Bake(TexelLinkedGiVolume volume) {
            string scenePath = volume.gameObject.scene.path;
            if (string.IsNullOrEmpty(scenePath)) {
                throw new InvalidOperationException("Save the scene before baking: the baked data is written next to it.");
            }
            var watch = Stopwatch.StartNew();
            try {
                Result result = Compute(volume, true);
                EditorUtility.DisplayProgressBar("Texel Linked GI", "Writing", 0.95f);
                TextAsset asset = Write(volume, scenePath, result.Data);
                Undo.RecordObject(volume, "Bake Texel Linked GI");
                volume.SetBaked(asset, result.Receivers, result.Rects);
                EditorUtility.SetDirty(volume);
                EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);

                TexelLinkedGiData data = result.Data;
                return string.Format(CultureInfo.InvariantCulture,
                    "Baked {0}: {1} receivers and {2} occluders, {3:N0} triangles; {15} rooms and {16} openings; {4:N0} texels in {5:N0} clusters, a {6} x {7} light texture; " +
                    "{8:N0} rays; {9:P0} of a texel's view reached through the {14:N0} parent clusters on average, {11:P0} at most, " +
                    "{10} links each; {12:N1} MB of data, in {13:N1} s.",
                    volume.name, result.Receivers.Length, result.Occluders, result.Triangles, data.TexelCount, data.ClusterCount,
                    data.AtlasWidth, data.AtlasHeight, (long)data.TexelCount * volume.RaysPerTexel, result.FoldedMean, LinksPerTexel,
                    result.FoldedMost, asset.dataSize / (1024f * 1024f), watch.Elapsed.TotalSeconds, data.ParentCount,
                    result.Layout.RoomCount, result.Layout.Openings.Length);
            } finally {
                EditorUtility.ClearProgressBar();
            }
        }

        /// <summary>Computes the volume's baked data without writing or loading it: for <see cref="Bake"/>, and for tests.</summary>
        /// <param name="gpu">Trace the rays on the GPU where it can; else, or false, on the CPU.</param>
        /// <param name="sliceRays">
        /// About how many rays the GPU traces at once; 0 sizes each slice by the time the one before took
        /// (<see cref="SliceSeconds"/>).
        /// </param>
        internal static Result Compute(TexelLinkedGiVolume volume, bool showProgress = false, bool gpu = true, int sliceRays = 0) {
            void Progress(string stage, float done) {
                if (showProgress) {
                    EditorUtility.DisplayProgressBar("Texel Linked GI", stage, done);
                }
            }
            Progress("Collecting static geometry", 0f);
            var receivers = new List<Receiver>();
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            var owners = new List<TriangleOwner>();
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(volume);
            // The bake works relative to the volume's centre, and only what it writes is in the world: a ray leaves its
            // surface by a few units in the last place of its coordinates (TexelLinkedGiRays.Offset), which 5 km from the
            // world's origin would be 12 cm, more than a wall.
            Vector3 origin = volume.transform.position;
            int occluders = Collect(volume, origin, receivers, vertices, indices, owners);

            Progress("Laying out texels", 0.1f);
            Vector2Int atlas = Pack(receivers, volume, layout);
            var texels = new List<Texel>();
            for (int r = 0; r < receivers.Count; r++) {
                Rasterise(receivers[r], r, texels);
            }

            Progress("Building the ray hierarchy", 0.2f);
            var bvh = new TriangleBvh(vertices, indices);

            Progress("Finding texels inside geometry", 0.25f);
            texels = DropBuried(texels, bvh);
            FindNeighbours(texels, bvh);
            AssignRooms(texels, layout, origin);

            List<int> clusterFirst = Cluster(texels);
            List<List<int>> parents = Parents(texels, clusterFirst.Count, out int[] clusterParent);
            if (clusterFirst.Count + parents.Count > 0xFFFF) {
                throw new InvalidOperationException($"{clusterFirst.Count} clusters and {parents.Count} parents; a volume holds at most " +
                    "65,535 together. Make it smaller or its texels larger.");
            }
            MapPixels(receivers, texels);
            foreach (Texel texel in texels) {
                texel.Pattern = TexelLinkedGiRays.Pattern(texel.Position, texel.Normal);
            }

            Progress($"Tracing {(long)texels.Count * volume.RaysPerTexel:N0} rays", 0.3f);
            var traceWatch = new Stopwatch();
            TexelLinkedGiData data = Trace(texels, receivers, owners, bvh, vertices, indices, origin, gpu, sliceRays, traceWatch, clusterFirst,
                parents, clusterParent, volume.RaysPerTexel, layout,
                out float foldedMean, out float foldedMost);
            data.AtlasWidth = atlas.x;
            data.AtlasHeight = atlas.y;
            data.Padding = Padding(receivers, out data.PaddingCount);

            var rects = new Vector4[receivers.Count];
            for (int r = 0; r < receivers.Count; r++) {
                Receiver receiver = receivers[r];
                rects[r] = new Vector4((float)receiver.Size / atlas.x, (float)receiver.Size / atlas.y,
                    (float)(receiver.AtlasX + Border) / atlas.x, (float)(receiver.AtlasY + Border) / atlas.y);
            }
            return new Result {
                Data = data,
                Receivers = receivers.Select(r => r.Renderer).ToArray(),
                Rects = rects,
                Occluders = occluders,
                Triangles = bvh.TriangleCount,
                FoldedMean = foldedMean,
                FoldedMost = foldedMost,
                Layout = layout,
                TraceSeconds = traceWatch.Elapsed.TotalSeconds,
                SampleCentres = texels.Select(t => origin + t.SamplePositions.Aggregate(Vector3.zero, (sum, p) => sum + p) / t.SamplePositions.Count).ToArray(),
            };
        }

        // Every static renderer in the volume: receivers (with lightmap UVs) get texels; the rest only block light.
        // Transparent submeshes (glass) neither block nor receive. Positions are relative to the origin. Returns the number
        // of occluders.
        static int Collect(TexelLinkedGiVolume volume, Vector3 origin, List<Receiver> receivers, List<Vector3> vertices, List<int> indices,
            List<TriangleOwner> owners) {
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
                    // their neighbours. Such a renderer is for probes (not built yet); until then it keeps URP's ambient.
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
                            : new TriangleOwner { Receiver = receivers.Count, A = triangles[t], B = triangles[t + 1], C = triangles[t + 2] });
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
        static int Texels(Renderer renderer, float worldArea, float uvArea, float texelSize) {
            var serialized = new SerializedObject(renderer);
            SerializedProperty scaleProperty = serialized.FindProperty("m_ScaleInLightmap");
            float scale = scaleProperty != null && scaleProperty.floatValue > 0f ? scaleProperty.floatValue : 1f;
            return Mathf.CeilToInt(Mathf.Sqrt(worldArea / Mathf.Max(uvArea, 1e-6f)) / (texelSize / scale));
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

        // Each receiver's rect: sized so a texel covers about the volume's texel size (scaled by the renderer's Scale In
        // Lightmap) on its surface, and packed in shelves with its border. Where the scene states rooms, a receiver that
        // reaches into none of them is outdoors and takes the exterior's coarser texels.
        static Vector2Int Pack(List<Receiver> receivers, TexelLinkedGiVolume volume, TexelLinkedGiLayout layout) {
            long area = 0;
            foreach (Receiver receiver in receivers) {
                for (int t = 0; t < receiver.Triangles.Count; t += 3) {
                    Vector3 a = receiver.Positions[receiver.Triangles[t]];
                    Vector3 b = receiver.Positions[receiver.Triangles[t + 1]];
                    Vector3 c = receiver.Positions[receiver.Triangles[t + 2]];
                    receiver.WorldArea += Vector3.Cross(b - a, c - a).magnitude * 0.5f;
                }
                Bounds bounds = receiver.Renderer.bounds;
                bool outdoors = layout.RoomCount > 0 && !layout.Boxes.Any(b => b.Bounds.Intersects(bounds));
                float texelSize = outdoors ? volume.ExteriorTexelSize : volume.TexelSize;
                receiver.Size = Mathf.Clamp(Texels(receiver.Renderer, receiver.WorldArea, receiver.UvArea, texelSize), MinRectSize, MaxRectSize);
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
            receiver.Chart = Charts(receiver.Triangles, triangles);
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

        // UV charts: triangles joined by an edge whose two vertices they share (a UV seam splits vertices).
        static int[] Charts(List<int> triangleIndices, int triangles) {
            var parent = new int[triangles];
            for (int t = 0; t < triangles; t++) {
                parent[t] = t;
            }
            int Find(int t) {
                while (parent[t] != t) {
                    parent[t] = parent[parent[t]];
                    t = parent[t];
                }
                return t;
            }
            var edges = new Dictionary<long, int>();
            for (int t = 0; t < triangles; t++) {
                for (int e = 0; e < 3; e++) {
                    int i = triangleIndices[t * 3 + e];
                    int j = triangleIndices[t * 3 + (e + 1) % 3];
                    long key = ((long)Mathf.Min(i, j) << 32) | (uint)Mathf.Max(i, j);
                    if (edges.TryGetValue(key, out int other)) {
                        parent[Find(t)] = Find(other);
                    } else {
                        edges.Add(key, t);
                    }
                }
            }
            var chart = new int[triangles];
            for (int t = 0; t < triangles; t++) {
                chart[t] = Find(t);
            }
            return chart;
        }

        // Drops the sample points whose rays mostly hit back faces, which lie inside or under geometry, keeps one side of
        // a texel straddling a wall (KeepOneSide), and drops the texels left without any.
        static List<Texel> DropBuried(List<Texel> texels, TriangleBvh bvh) {
            var keep = new bool[texels.Count];
            Parallel.For(0, texels.Count, i => {
                Texel texel = texels[i];
                int sampled = texel.SamplePositions.Count;
                for (int s = texel.SamplePositions.Count - 1; s >= 0; s--) {
                    int back = 0;
                    uint pattern = TexelLinkedGiRays.Hash((uint)(i * MaxSamplePoints + s) ^ 0x9E3779B9u);
                    Vector3 origin = TexelLinkedGiRays.Offset(texel.SamplePositions[s], texel.SampleNormals[s]);
                    for (int r = 0; r < ClassifyRays; r++) {
                        Vector3 direction = TexelLinkedGiRays.CosineDirection(r, ClassifyRays, pattern, texel.SampleNormals[s]);
                        if (bvh.Trace(origin, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit) && hit.BackFace) {
                            back++;
                        }
                    }
                    if (back > ClassifyRays * MaxBackFaceShare) {
                        texel.SamplePositions.RemoveAt(s);
                        texel.SampleNormals.RemoveAt(s);
                    }
                }
                if (texel.SamplePositions.Count > 1) {
                    KeepOneSide(texel, bvh);
                }
                texel.Partial = texel.SamplePositions.Count < sampled;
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

        // A texel whose sample points cannot see each other just above its surface straddles something standing on it,
        // a wall thinner than a texel. It keeps the side holding more of its sample points, so more of its area (on a
        // tie, the side of its first point), or it would gather the light of both sides.
        static void KeepOneSide(Texel texel, TriangleBvh bvh) {
            int count = texel.SamplePositions.Count;
            var side = new int[count];
            for (int i = 0; i < count; i++) {
                side[i] = i;
            }
            for (int i = 0; i < count; i++) {
                for (int j = i + 1; j < count; j++) {
                    if (side[i] == side[j]
                        || !SeeEachOther(texel.SamplePositions[i], texel.SampleNormals[i], texel.SamplePositions[j], texel.SampleNormals[j], bvh)) {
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
            int best = side[0], bestCount = 0;
            for (int i = 0; i < count; i++) {
                int members = side.Count(s => s == side[i]);
                if (members > bestCount) {
                    best = side[i];
                    bestCount = members;
                }
            }
            for (int i = count - 1; i >= 0; i--) {
                if (side[i] != best) {
                    texel.SamplePositions.RemoveAt(i);
                    texel.SampleNormals.RemoveAt(i);
                }
            }
        }

        // Whether two points on surfaces see each other just above them: nothing stands between them.
        static bool SeeEachOther(Vector3 a, Vector3 aNormal, Vector3 b, Vector3 bNormal, TriangleBvh bvh) {
            Vector3 from = a + aNormal * SideLift;
            Vector3 path = b + bNormal * SideLift - from;
            float length = path.magnitude;
            return length < 1e-6f || !bvh.Trace(from, path / length, 0f, length, out _);
        }

        // Each texel's neighbours on its own side of anything standing on its surface (Texel.Neighbours): the same
        // chart, normals within about 25 degrees, and nothing between their nearest sample points. A wall standing on a
        // floor that runs on under it (a fireplace's jamb on its hearth) has texels of that floor beside it on both of its
        // sides, neighbours in the rect. They must not share links (Trace) or a cluster (Cluster), or the light of one
        // side shows on the other.
        static void FindNeighbours(List<Texel> texels, TriangleBvh bvh) {
            Dictionary<(int, int, int), Texel> byPixel = texels.ToDictionary(t => (t.Receiver, t.X, t.Y));
            Parallel.For(0, texels.Count, i => {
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
                        if (first ? NearestSeeEachOther(texel, other, bvh) : NearestSeeEachOther(other, texel, bvh)) {
                            neighbours |= 1 << ((dy + 1) * 3 + dx + 1);
                        }
                    }
                }
                texel.Neighbours = neighbours;
            });
        }

        // Whether the nearest sample points of two texels see each other just above their surface.
        static bool NearestSeeEachOther(Texel a, Texel b, TriangleBvh bvh) {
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
            return SeeEachOther(a.SamplePositions[nearestA], a.SampleNormals[nearestA], b.SamplePositions[nearestB], b.SampleNormals[nearestB], bvh);
        }

        // Clusters: tiles of ClusterSide x ClusterSide texels of one chart of one receiver, each split into the groups its
        // texels' neighbours join (FindNeighbours), so a cluster never spans a wall standing on its surface and the light
        // leaving it is the average of one side's. Sorts the texels so each cluster's are consecutive, and returns each
        // cluster's first texel.
        static List<int> Cluster(List<Texel> texels) {
            Dictionary<(int, int, int), Texel> byPixel = texels.ToDictionary(t => (t.Receiver, t.X, t.Y));
            var queue = new Queue<Texel>();
            foreach (IGrouping<(int, int, int, int), Texel> tile in texels.GroupBy(TileKey)) {
                List<Texel> members = tile.OrderBy(t => t.Y).ThenBy(t => t.X).ToList();
                foreach (Texel texel in members) {
                    texel.Group = -1;
                }
                int groups = 0;
                foreach (Texel start in members) {
                    if (start.Group >= 0) {
                        continue;
                    }
                    start.Group = groups;
                    queue.Enqueue(start);
                    while (queue.Count > 0) {
                        Texel texel = queue.Dequeue();
                        for (int dy = -1; dy <= 1; dy++) {
                            for (int dx = -1; dx <= 1; dx++) {
                                if ((dx == 0 && dy == 0) || !texel.HasNeighbour(dx, dy)
                                    || !byPixel.TryGetValue((texel.Receiver, texel.X + dx, texel.Y + dy), out Texel next)
                                    || TileKey(next) != tile.Key || next.Group >= 0) {
                                    continue;
                                }
                                next.Group = groups;
                                queue.Enqueue(next);
                            }
                        }
                    }
                    groups++;
                }
            }
            texels.Sort((a, b) => {
                int c = TileKey(a).CompareTo(TileKey(b));
                if (c != 0) return c;
                c = a.Group.CompareTo(b.Group);
                if (c != 0) return c;
                c = a.Y.CompareTo(b.Y);
                return c != 0 ? c : a.X.CompareTo(b.X);
            });
            var clusterFirst = new List<int>();
            for (int i = 0; i < texels.Count; i++) {
                Texel texel = texels[i];
                if (i == 0 || TileKey(texel) != TileKey(texels[i - 1]) || texel.Group != texels[i - 1].Group) {
                    clusterFirst.Add(i);
                }
                texel.Cluster = clusterFirst.Count - 1;
            }
            return clusterFirst;
        }

        static (int, int, int, int) TileKey(Texel texel) =>
            (texel.Receiver, texel.Chart * 1024 + texel.Room, (texel.Y - Border) / ClusterSide, (texel.X - Border) / ClusterSide);

        // Every pixel of each receiver's bordered rect gets the valid texel it holds, or else the nearest one (by steps
        // through neighbouring pixels), so a ray hitting a gap between texels still finds a texel, and the padding knows
        // what to copy.
        static void MapPixels(List<Receiver> receivers, List<Texel> texels) {
            foreach (Receiver receiver in receivers) {
                receiver.PixelTexel = Enumerable.Repeat(-1, receiver.Side * receiver.Side).ToArray();
                receiver.OwnTexel = new bool[receiver.Side * receiver.Side];
            }
            var queues = new Dictionary<Receiver, Queue<int>>();
            for (int i = 0; i < texels.Count; i++) {
                Receiver receiver = receivers[texels[i].Receiver];
                int pixel = texels[i].Y * receiver.Side + texels[i].X;
                receiver.PixelTexel[pixel] = i;
                receiver.OwnTexel[pixel] = true;
                if (!queues.TryGetValue(receiver, out Queue<int> queue)) {
                    queues.Add(receiver, queue = new Queue<int>());
                }
                queue.Enqueue(pixel);
            }
            foreach (KeyValuePair<Receiver, Queue<int>> entry in queues) {
                Receiver receiver = entry.Key;
                Queue<int> queue = entry.Value;
                int side = receiver.Side;
                while (queue.Count > 0) {
                    int pixel = queue.Dequeue();
                    int x = pixel % side, y = pixel / side;
                    for (int dy = -1; dy <= 1; dy++) {
                        for (int dx = -1; dx <= 1; dx++) {
                            int nx = x + dx, ny = y + dy;
                            if ((dx == 0 && dy == 0) || nx < 0 || ny < 0 || nx >= side || ny >= side) {
                                continue;
                            }
                            int neighbour = ny * side + nx;
                            if (receiver.PixelTexel[neighbour] < 0) {
                                receiver.PixelTexel[neighbour] = receiver.PixelTexel[pixel];
                                queue.Enqueue(neighbour);
                            }
                        }
                    }
                }
            }
        }

        // The padding: every pixel of a bordered rect within two pixels of a valid texel, but not one itself, copies
        // the nearest one, so bilinear sampling at chart edges and over dropped texels reads its light.
        static uint[] Padding(List<Receiver> receivers, out int count) {
            var padding = new List<uint>();
            foreach (Receiver receiver in receivers) {
                int side = receiver.Side;
                for (int y = 0; y < side; y++) {
                    for (int x = 0; x < side; x++) {
                        int texel = receiver.PixelTexel[y * side + x];
                        if (texel < 0 || receiver.OwnTexel[y * side + x] || !WithinTwo(receiver, x, y)) {
                            continue;
                        }
                        padding.Add((uint)(receiver.AtlasX + x) | ((uint)(receiver.AtlasY + y) << 16));
                        padding.Add((uint)texel);
                    }
                }
            }
            count = padding.Count / 2;
            return padding.ToArray();
        }

        static bool WithinTwo(Receiver receiver, int x, int y) {
            for (int dy = -2; dy <= 2; dy++) {
                for (int dx = -2; dx <= 2; dx++) {
                    int nx = x + dx, ny = y + dy;
                    if (nx >= 0 && ny >= 0 && nx < receiver.Side && ny < receiver.Side && receiver.OwnTexel[ny * receiver.Side + nx]) {
                        return true;
                    }
                }
            }
            return false;
        }

        // The rays: from each texel's sample points, cosine-weighted over the hemisphere and stratified, against the
        // static triangles. A ray that escapes adds to the sky visibility; one that hits the front of a receiver adds its
        // share to the link to the hit texel's cluster. Every ray's direction and distance fill the visibility map, and
        // a cell no ray landed in gets one through its centre.
        static TexelLinkedGiData Trace(List<Texel> texels, List<Receiver> receivers, List<TriangleOwner> owners, TriangleBvh bvh,
            List<Vector3> vertices, List<int> indices, Vector3 origin, bool gpu, int sliceRays, Stopwatch traceWatch,
            List<int> clusterFirst, List<List<int>> parents, int[] clusterParent, int rays, TexelLinkedGiLayout layout, out float foldedMean,
            out float foldedMost) {
            int count = texels.Count;
            int clusters = clusterFirst.Count;
            var data = new TexelLinkedGiData {
                TexelCount = count,
                ClusterCount = clusters,
                ParentCount = parents.Count,
                ParentClusters = Enumerable.Repeat(TexelLinkedGiData.NoCluster, parents.Count * TexelLinkedGiData.ParentSlots).ToArray(),
                LinksPerTexel = LinksPerTexel,
                TexelPositions = new Vector4[count],
                TexelNormals = new Vector4[count],
                TexelAlbedo = new uint[count * 2],
                TexelEmission = new uint[count * 2],
                TexelSky = new uint[count * 2],
                TexelPixels = new uint[count],
                TexelRooms = new uint[count],
                RoomCount = layout.RoomCount,
                Visibility = new uint[count * TexelLinkedGiData.VisibilityWordsPerTexel],
                Links = new uint[count * LinksPerTexel],
                ClusterTexels = Enumerable.Repeat(TexelLinkedGiData.NoTexel, clusters * TexelLinkedGiData.ClusterSlots).ToArray(),
            };
            var clusterArea = new float[clusters];
            foreach (Texel texel in texels) {
                clusterArea[texel.Cluster] += texel.Area;
            }
            for (int p = 0; p < parents.Count; p++) {
                float parentArea = parents[p].Sum(c => clusterArea[c]);
                for (int s = 0; s < parents[p].Count; s++) {
                    int c = parents[p][s];
                    data.ParentClusters[p * TexelLinkedGiData.ParentSlots + s] =
                        (uint)c | ((uint)Mathf.FloatToHalf(clusterArea[c] / Mathf.Max(parentArea, 1e-12f)) << 16);
                }
            }
            for (int i = 0; i < count; i++) {
                Texel texel = texels[i];
                Receiver receiver = receivers[texel.Receiver];
                int slot = i - clusterFirst[texel.Cluster];
                data.ClusterTexels[texel.Cluster * TexelLinkedGiData.ClusterSlots + slot] = (uint)i;
                Vector3 position = origin + texel.Position;
                data.TexelPositions[i] = new Vector4(position.x, position.y, position.z, texel.Area / clusterArea[texel.Cluster]);
                data.TexelNormals[i] = texel.Normal;
                PackHalf3(data.TexelAlbedo, i, texel.Albedo);
                PackHalf3(data.TexelEmission, i, texel.Emission);
                data.TexelPixels[i] = (uint)(receiver.AtlasX + texel.X) | ((uint)(receiver.AtlasY + texel.Y) << 16);
                data.TexelRooms[i] = (uint)texel.Room;
            }

            const int cells = TexelLinkedGiData.CellsPerTexel;
            var texelWeights = new Dictionary<int, float>[count];
            var texelSky = new Vector4[count];
            // The rays on the GPU where it can, a slice of texels at a time, each ray a record the CPU reads below; else
            // traced here. A ray's record does not depend on the slice it was traced in, so neither does the bake.
            TexelLinkedGiTracer tracer = gpu && TexelLinkedGiTracer.Supported ? new TexelLinkedGiTracer(vertices, indices, layout.Openings, origin) : null;
            int maxSlice = Mathf.Max(1, MaxSliceRays / Mathf.Max(1, rays));
            int slice = Mathf.Clamp((sliceRays > 0 ? sliceRays : FirstSliceRays) / Mathf.Max(1, rays), 1, maxSlice);
            try {
                for (int sliceFirst = 0, sliceCount; sliceFirst < count; sliceFirst += sliceCount) {
                    sliceCount = Mathf.Min(slice, count - sliceFirst);
                    TexelLinkedGiTracer.Records records = default;
                    if (tracer != null) {
                        double before = traceWatch.Elapsed.TotalSeconds;
                        traceWatch.Start();
                        records = TraceSlice(tracer, texels, sliceFirst, sliceCount, rays);
                        traceWatch.Stop();
                        double took = traceWatch.Elapsed.TotalSeconds - before;
                        if (sliceRays <= 0 && sliceCount == slice) {
                            slice = Mathf.Clamp((int)(slice * SliceSeconds / Math.Max(took, 1e-3)), 1, maxSlice);
                        }
                    }
                    int start = sliceFirst;
                    Parallel.For(sliceFirst, sliceFirst + sliceCount, i => {
                        Texel texel = texels[i];
                        uint pattern = texel.Pattern;
                        var weights = new Dictionary<int, float>();
                        var cellRays = new int[cells];
                        var cellSky = new int[cells];
                        var cellNearest = Enumerable.Repeat(float.PositiveInfinity, cells).ToArray();
                        int skyRays = 0;
                        Vector3 skyDirections = Vector3.zero;
                        float share = 1f / rays;
                        for (int r = 0; r < rays; r++) {
                            int s = r % texel.SamplePositions.Count;
                            Vector3 direction = TexelLinkedGiRays.CosineDirection(r, rays, pattern, texel.SampleNormals[s]);
                            Vector3 origin = TexelLinkedGiRays.Offset(texel.SamplePositions[s], texel.SampleNormals[s]);
                            int cell = HemiOct.Cell(direction, texel.Normal, TexelLinkedGiData.VisibilityCells);
                            cellRays[cell]++;
                            bool found;
                            TriangleBvh.Hit hit;
                            if (tracer != null) {
                                TexelLinkedGiTracer.Ray record = records[(i - start) * rays + r];
                                found = record.Triangle != TexelLinkedGiTracer.NoTriangle;
                                hit = new TriangleBvh.Hit { Triangle = (int)record.Triangle, T = record.T, U = record.U, V = record.V, BackFace = record.BackFace };
                            } else {
                                found = bvh.Trace(origin, direction, 0f, MaxRayDistance, out hit);
                            }
                            if (!found) {
                                skyRays++;
                                skyDirections += direction;
                                cellSky[cell]++;
                                continue;
                            }
                            cellNearest[cell] = Mathf.Min(cellNearest[cell], hit.T);
                            if (hit.BackFace) {
                                continue;
                            }
                            int target = HitTexel(owners[hit.Triangle], hit, origin + direction * hit.T, receivers, texels, bvh);
                            if (target >= 0) {
                                int cluster = texels[target].Cluster;
                                weights[cluster] = (weights.TryGetValue(cluster, out float w) ? w : 0f) + share;
                            }
                        }
                        for (int cell = 0; cell < cells; cell++) {
                            if (cellRays[cell] > 0) {
                                continue;
                            }
                            Vector3 direction = HemiOct.CellCentre(cell, texel.Normal, TexelLinkedGiData.VisibilityCells);
                            Vector3 origin = TexelLinkedGiRays.Offset(texel.SamplePositions[0], texel.SampleNormals[0]);
                            cellRays[cell] = 1;
                            if (bvh.Trace(origin, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit)) {
                                cellNearest[cell] = hit.T;
                            } else {
                                cellSky[cell] = 1;
                            }
                        }
                        texelWeights[i] = weights;
                        texelSky[i] = new Vector4(skyRays * share, skyDirections.x * share, skyDirections.y * share, skyDirections.z * share);
                        int first = i * TexelLinkedGiData.VisibilityWordsPerTexel;
                        for (int cell = 0; cell < cells; cell++) {
                            uint value = TexelLinkedGiData.EncodeDistance(cellNearest[cell])
                                | ((uint)Mathf.RoundToInt(255f * cellSky[cell] / cellRays[cell]) << 8);
                            data.Visibility[first + cell / 2] |= value << (16 * (cell % 2));
                        }
                    });
                }
            } finally {
                tracer?.Dispose();
            }

            // Each texel's links and sky visibility, averaged with those of its neighbours on its own side of anything
            // standing on its surface (FindNeighbours): nine texels' rays for every texel, against a blur of 3 x 3 texels in
            // light that is smooth anyway. Averaged across a wall's foot, the texels beside a fireplace's jamb gathered
            // half the fire-lit inside of the fireplace.
            var dropped = new float[count];
            Parallel.For(0, count, i => {
                Texel texel = texels[i];
                Receiver receiver = receivers[texel.Receiver];
                var weights = new Dictionary<int, float>();
                Vector4 sky = Vector4.zero;
                int neighbours = 0;
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        int x = texel.X + dx, y = texel.Y + dy;
                        if (x < 0 || y < 0 || x >= receiver.Side || y >= receiver.Side || !receiver.OwnTexel[y * receiver.Side + x]) {
                            continue;
                        }
                        if ((dx != 0 || dy != 0) && !texel.HasNeighbour(dx, dy)) {
                            continue;
                        }
                        int n = receiver.PixelTexel[y * receiver.Side + x];
                        foreach (KeyValuePair<int, float> link in texelWeights[n]) {
                            weights[link.Key] = (weights.TryGetValue(link.Key, out float w) ? w : 0f) + link.Value;
                        }
                        sky += texelSky[n];
                        neighbours++;
                    }
                }
                float average = 1f / neighbours;
                foreach (int cluster in weights.Keys.ToArray()) {
                    weights[cluster] *= average;
                }
                dropped[i] = WriteLinks(data.Links, i, count, weights, clusterParent, clusters);
                PackHalf4(data.TexelSky, i, sky * average);
            });
            foldedMean = count > 0 ? dropped.Average() : 0f;
            foldedMost = count > 0 ? dropped.Max() : 0f;
            return data;
        }


        // The texel at a hit on a receiver's triangle: UV1 there, in the receiver's rect, and the texel that pixel holds
        // or copies. A pixel without a texel of its own copies the nearest one in the rect, and a texel that lost sample
        // points under something gathers on one side of it only; either can lie across a wall from the hit. The mantel's
        // 5 cm overhang past a fireplace jamb has no texel of its own (its sample points lie on the jamb's top), and the
        // nearest one is over the fire: the wall beside the jamb, which sees the overhang, glowed with the fire's light.
        // So such a texel is taken only if the hit sees its sample points, else the nearest one in reach that it sees,
        // else none (the ray's share is lost, a sliver's worth).
        static int HitTexel(TriangleOwner owner, TriangleBvh.Hit hit, Vector3 point, List<Receiver> receivers, List<Texel> texels, TriangleBvh bvh) {
            if (owner.Receiver < 0) {
                return -1;
            }
            Receiver receiver = receivers[owner.Receiver];
            float wa = 1f - hit.U - hit.V;
            Vector2 uv = receiver.Uv1[owner.A] * wa + receiver.Uv1[owner.B] * hit.U + receiver.Uv1[owner.C] * hit.V;
            Vector2 pixel = Border * Vector2.one + uv * receiver.Size;
            int side = receiver.Side;
            int x = Mathf.Clamp(Mathf.FloorToInt(pixel.x), 0, side - 1);
            int y = Mathf.Clamp(Mathf.FloorToInt(pixel.y), 0, side - 1);
            int texel = receiver.PixelTexel[y * side + x];
            if (texel < 0 || (receiver.OwnTexel[y * side + x] && !texels[texel].Partial)) {
                return texel;
            }
            Vector3 normal = (receiver.Normals[owner.A] * wa + receiver.Normals[owner.B] * hit.U + receiver.Normals[owner.C] * hit.V).normalized;
            if (Reaches(point, normal, texels[texel], bvh)) {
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
                        if (candidate != texel && Reaches(point, normal, texels[candidate], bvh)) {
                            return candidate;
                        }
                    }
                }
            }
            return -1;
        }

        // Each texel's room: where its kept sample points are, just above its surface. A texel on a floor running under
        // the wall between two rooms has kept one side's points (KeepOneSide), so it takes that side's room; one in a
        // doorway takes the side of the opening's plane it faces.
        static void AssignRooms(List<Texel> texels, TexelLinkedGiLayout layout, Vector3 origin) {
            foreach (Texel texel in texels) {
                Vector3 position = Vector3.zero, normal = Vector3.zero;
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    position += texel.SamplePositions[s];
                    normal += texel.SampleNormals[s];
                }
                position /= texel.SamplePositions.Count;
                texel.Room = layout.RoomAt(origin + position + normal.normalized * SideLift);
            }
        }

        // Whether a point on a surface sees the nearest of a texel's sample points just above their surfaces.
        static bool Reaches(Vector3 point, Vector3 normal, Texel texel, TriangleBvh bvh) {
            int nearest = 0;
            float best = float.MaxValue;
            for (int i = 0; i < texel.SamplePositions.Count; i++) {
                float distance = (texel.SamplePositions[i] - point).sqrMagnitude;
                if (distance < best) {
                    best = distance;
                    nearest = i;
                }
            }
            return SeeEachOther(point, normal, texel.SamplePositions[nearest], texel.SampleNormals[nearest], bvh);
        }

        // A texel's links, sorted by target, slot by slot. If it sees more clusters than it has slots, it keeps the
        // strongest one by one and reaches the rest through their parents (Parents): a parent's link weighs as much as
        // its clusters the texel did not keep, and brings their parent's averaged light. A small, bright cluster (the
        // fire-lit hearth seen from across the room) then still counts on every texel, whether its own link or its
        // parent's carries it. Dropping such links and scaling up the kept ones instead gave neighbouring texels either
        // all of its light or none: seams where two meshes meet and patches on the walls. Only if even the parents
        // outnumber the slots are the weakest dropped, and the kept scaled to the texel's whole view. Returns the share
        // of the view reached through parents or dropped.
        static float WriteLinks(uint[] links, int texel, int texelCount, Dictionary<int, float> weights, int[] clusterParent, int clusterCount) {
            List<KeyValuePair<int, float>> sorted = weights.OrderByDescending(w => w.Value).ThenBy(w => w.Key).ToList();
            float total = sorted.Sum(w => w.Value);
            var chosen = new List<KeyValuePair<int, float>>(LinksPerTexel);
            if (sorted.Count <= LinksPerTexel) {
                chosen.AddRange(sorted);
            } else {
                // Each parent's weight and number of clusters not yet kept one by one; a parent with any needs a slot.
                var parentWeight = new Dictionary<int, float>();
                var parentLeft = new Dictionary<int, int>();
                foreach (KeyValuePair<int, float> link in sorted) {
                    int parent = clusterParent[link.Key];
                    parentWeight[parent] = (parentWeight.TryGetValue(parent, out float w) ? w : 0f) + link.Value;
                    parentLeft[parent] = (parentLeft.TryGetValue(parent, out int n) ? n : 0) + 1;
                }
                int parentsNeeded = parentLeft.Count;
                var kept = new List<KeyValuePair<int, float>>();
                foreach (KeyValuePair<int, float> link in sorted) {
                    int parent = clusterParent[link.Key];
                    bool lastOfParent = parentLeft[parent] == 1;
                    // The strongest are kept whatever it costs the parents. Beyond them, keeping one takes a slot, and gives one
                    // back if it was its parent's last cluster left.
                    if (kept.Count >= NearLinks && kept.Count + 1 + parentsNeeded - (lastOfParent ? 1 : 0) > LinksPerTexel) {
                        continue;
                    }
                    kept.Add(link);
                    parentWeight[parent] -= link.Value;
                    parentLeft[parent]--;
                    if (lastOfParent) {
                        parentsNeeded--;
                    }
                }
                chosen.AddRange(kept);
                foreach (KeyValuePair<int, int> parent in parentLeft) {
                    if (parent.Value > 0) {
                        chosen.Add(new KeyValuePair<int, float>(clusterCount + parent.Key, Mathf.Max(parentWeight[parent.Key], 0f)));
                    }
                }
                if (chosen.Count > LinksPerTexel) {
                    int near = Mathf.Min(NearLinks, kept.Count);
                    chosen = chosen.Take(near).Concat(chosen.Skip(near).OrderByDescending(w => w.Value).ThenBy(w => w.Key)
                        .Take(LinksPerTexel - near)).ToList();
                }
            }
            float chosenSum = chosen.Sum(w => w.Value);
            float scale = chosenSum > 0f ? total / chosenSum : 0f;
            List<KeyValuePair<int, float>> byTarget = chosen.OrderBy(w => w.Key).ToList();
            float direct = 0f;
            for (int k = 0; k < LinksPerTexel; k++) {
                uint value = 0u;
                if (k < byTarget.Count) {
                    float weight = byTarget[k].Value * scale;
                    if (byTarget[k].Key < clusterCount) {
                        direct += weight;
                    }
                    value = (uint)byTarget[k].Key | ((uint)Mathf.Clamp(Mathf.RoundToInt(weight * 65535f), 0, 65535) << 16);
                }
                links[k * texelCount + texel] = value;
            }
            return total > 0f ? 1f - direct / total : 0f;
        }

        // Parents: the clusters of each 4 x 4 tile of clusters of one chart of one receiver (4 m at 25 cm texels), split
        // like the clusters into the groups that neighbouring texels join (FindNeighbours), so a parent never spans a
        // wall standing on its surface, and cut into runs of at most ParentSlots. Every cluster has one parent.
        static List<List<int>> Parents(List<Texel> texels, int clusterCount, out int[] clusterParent) {
            const int tile = ClusterSide * 4;
            (int, int, int, int) ParentKey(Texel t) => (t.Receiver, t.Chart * 1024 + t.Room, (t.Y - Border) / tile, (t.X - Border) / tile);
            Dictionary<(int, int, int), Texel> byPixel = texels.ToDictionary(t => (t.Receiver, t.X, t.Y));
            var root = Enumerable.Range(0, clusterCount).ToArray();
            int Find(int c) {
                while (root[c] != c) {
                    root[c] = root[root[c]];
                    c = root[c];
                }
                return c;
            }
            foreach (Texel texel in texels) {
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        if ((dx == 0 && dy == 0) || !texel.HasNeighbour(dx, dy)
                            || !byPixel.TryGetValue((texel.Receiver, texel.X + dx, texel.Y + dy), out Texel other)
                            || other.Cluster == texel.Cluster || ParentKey(other) != ParentKey(texel)) {
                            continue;
                        }
                        int a = Find(texel.Cluster), b = Find(other.Cluster);
                        if (a != b) {
                            root[Mathf.Max(a, b)] = Mathf.Min(a, b);
                        }
                    }
                }
            }
            var parents = new List<List<int>>();
            var open = new Dictionary<int, int>();
            clusterParent = new int[clusterCount];
            for (int c = 0; c < clusterCount; c++) {
                int group = Find(c);
                if (!open.TryGetValue(group, out int parent) || parents[parent].Count == TexelLinkedGiData.ParentSlots) {
                    parent = parents.Count;
                    parents.Add(new List<int>(TexelLinkedGiData.ParentSlots));
                    open[group] = parent;
                }
                parents[parent].Add(c);
                clusterParent[c] = parent;
            }
            return parents;
        }

        // The rays of a slice of texels on the GPU: their sample points and patterns, and back each ray's record.
        static TexelLinkedGiTracer.Records TraceSlice(TexelLinkedGiTracer tracer, List<Texel> texels, int first, int count, int rays) {
            var info = new (int first, int count, uint pattern)[count];
            var positions = new List<Vector4>(count * MaxSamplePoints);
            var normals = new List<Vector4>(count * MaxSamplePoints);
            for (int t = 0; t < count; t++) {
                Texel texel = texels[first + t];
                info[t] = (positions.Count, texel.SamplePositions.Count, texel.Pattern);
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    positions.Add(texel.SamplePositions[s]);
                    normals.Add(texel.SampleNormals[s]);
                }
            }
            return tracer.Trace(info, positions.ToArray(), normals.ToArray(), rays, MaxRayDistance);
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

        static void PackHalf3(uint[] words, int index, Color colour) {
            words[index * 2] = Mathf.FloatToHalf(colour.r) | ((uint)Mathf.FloatToHalf(colour.g) << 16);
            words[index * 2 + 1] = Mathf.FloatToHalf(colour.b);
        }

        static void PackHalf4(uint[] words, int index, Vector4 value) {
            words[index * 2] = Mathf.FloatToHalf(value.x) | ((uint)Mathf.FloatToHalf(value.y) << 16);
            words[index * 2 + 1] = Mathf.FloatToHalf(value.z) | ((uint)Mathf.FloatToHalf(value.w) << 16);
        }

        // Next to the scene, in a folder named after it, as Unity keeps its own lighting data.
        static TextAsset Write(TexelLinkedGiVolume volume, string scenePath, TexelLinkedGiData data) {
            string folder = Path.Combine(Path.GetDirectoryName(scenePath), Path.GetFileNameWithoutExtension(scenePath)).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder)) {
                AssetDatabase.CreateFolder(Path.GetDirectoryName(folder).Replace('\\', '/'), Path.GetFileName(folder));
            }
            string path = $"{folder}/{volume.name}.texellinkedgi.bytes";
            File.WriteAllBytes(Path.GetFullPath(path), data.ToBytes());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        }
    }
}
