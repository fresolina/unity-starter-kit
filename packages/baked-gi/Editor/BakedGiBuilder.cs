using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// Builds a <see cref="BakedGiVolume"/> (Docs/baked-gi/design.md, Load and Atlas): everything the static geometry alone
    /// decides. Each receiver's UV1 charts get a texel grid at 25 cm and the levels above it, laid out in tiles of 8 x 8
    /// texels, small charts sharing tiles; each 25 cm texel gets up to four sample points, minus those buried in
    /// geometry; the coarse texels are split into islands where something stands on their surface; and every chart gets
    /// a place of its own in the light texture's atlas, with a gutter, and each receiver its UV1 remapped into it. No
    /// light. Writes the data next to the scene and hands it to the volume.
    /// </summary>
    // Editor-only: the build's parallelism options, scale constants and data and texture caches, none of them play state.
    [NoAutoStaticsCleanup]
    public static class BakedGiBuilder {
        /// <summary>Pixels around each chart's grid in the light texture, copies of its own edge texels.</summary>
        public const int Gutter = BakedGiData.Gutter;
        /// <summary>A chart at most this many 25 cm texels on each side shares a tile with others.</summary>
        const int SmallChart = 4;
        /// <summary>The most 25 cm texels along a chart's side: a chart wider than this is stretched.</summary>
        const int MaxChartTexels = 1024;
        const int MaxAtlasSize = 8192;
        /// <summary>Subsamples per texel side when a chart is rasterised.</summary>
        const int Supersampling = 8;
        // How long one slice of the contact occlusion's rays may keep the GPU, in milliseconds.
        const double SliceTargetMs = 100.0;
        /// <summary>Rays per sample point that decide whether it lies inside geometry, and the share of back faces that says it does.</summary>
        const int ClassifyRays = 32;
        const float MaxBackFaceShare = 0.1f;
        /// <summary>A partial texel keeps no side open to the sky (escaping more than this share of its rays) smaller than this share of a texel (KeepLargestSide).</summary>
        const float MaxSliverEscape = 0.25f;
        const float MaxSliverShare = 0.25f;
        /// <summary>
        /// How far above their surfaces two sample points are joined to see whether something stands between them (a
        /// wall on a floor that runs on under it), in metres.
        /// </summary>
        const float SideLift = 0.02f;
        const float MaxRayDistance = 10000f;
        const float MaxAlbedo = 0.95f;
        /// <summary>Metres between probes.</summary>
        // The sample points of each room's probe.
        const int RoomSitesPerRoom = 8;
        const string ContactOcclusionShader = "Packages/com.acurati.baked-gi/Editor/BakedGiContactOcclusion.compute";

        internal sealed class Receiver {
            public MeshRenderer Renderer;
            public Mesh Source;
            public Vector3[] Positions;
            public Vector3[] Normals;
            public Vector2[] Uv1;
            public List<int> Triangles;
            public List<int> TriangleMaterial = new List<int>();
            public List<int> TriangleSubmesh;
            public BakedGiChartSplitter.Cut Cut;
            public Color[] Albedo;
            public Color[] Emission;
            public float Scale = 1f;
            /// <summary>Per vertex, its chart (an index into the build's charts), or -1 for a vertex no triangle uses.</summary>
            public int[] VertexChart;
        }

        internal sealed class Chart {
            public int Room = -1;
            public int Receiver;
            public List<int> Triangles = new List<int>();
            public Vector2 UvMin;
            public Vector2 UvMax;
            public Vector2 Density;
            public int Width;
            public int Height;
            public int TopLevel;
            /// <summary>Its blocks of 8 x 8 texels, BlocksX to a row, from FirstBlock on in the build's block list.</summary>
            public int FirstBlock;
            public int BlocksX;
            public int AtlasX;
            public int AtlasY;
            /// <summary>Pixels per texel along x and y in the light texture (ScaleCharts).</summary>
            public int ScaleX = 1;
            public int ScaleY = 1;
            /// <summary>Per grid cell, row by row: its texel, or null where no triangle covers it.</summary>
            public Texel[] Grid;

            public bool Refined => ScaleX > 1 || ScaleY > 1;
            public int PixelWidth => Width * ScaleX;
            public int PixelHeight => Height * ScaleY;

            public bool IsSmall => Width <= SmallChart && Height <= SmallChart;
            /// <summary>Neither small nor thin: both sides more than SmallChart texels; its blocks get tiles of their own.</summary>
            public bool IsBig => Width > SmallChart && Height > SmallChart;
        }

        internal sealed class Texel {
            public int Chart;
            public int I;
            public int J;
            public Vector3 Normal;
            public float Area;
            public Color Albedo;
            public Color Emission;
            public List<Vector3> SamplePositions = new List<Vector3>(BakedGiData.MaxSamplePoints);
            public List<Vector3> SampleNormals = new List<Vector3>(BakedGiData.MaxSamplePoints);
            /// <summary>Its subsamples while the build decides its sample points: index in the texel, position, normal, area.</summary>
            public List<(int sub, Vector3 p, Vector3 n, float w, int triangle)> Subsamples;
            /// <summary>
            /// Its contact occlusion points: its subsamples, Supersampling x Supersampling, row by row (position, and normal
            /// with 1 in w), or zero where no triangle covers one.
            /// </summary>
            public Vector4[] AoPositions;
            public Vector4[] AoNormals;
            /// <summary>It kept at least one sample point.</summary>
            public bool Valid;
            /// <summary>It lost sample points under geometry or to a wall's other side.</summary>
            public bool Partial;
            /// <summary>
            /// Its neighbours in the grid on its own side of anything standing on its surface: bit (dy + 1) * 3 + dx + 1
            /// for the texel at (I + dx, J + dy) (<see cref="FindNeighbours"/>).
            /// </summary>
            public int Neighbours;
            /// <summary>Per level, the record holding it: the texel's own at 0, its island's above, -1 above its chart's top.</summary>
            public int[] Records = { -1, -1, -1, -1 };
            /// <summary>Its contact occlusion, AoSide x AoSide bytes, 255 open (AddContactOcclusion); null until then.</summary>
            public byte[] AoBlock;

            public bool HasNeighbour(int dx, int dy) => (Neighbours & (1 << ((dy + 1) * 3 + dx + 1))) != 0;
        }

        /// <summary>A record before the records are sorted: a texel, or an island of a coarse texel.</summary>
        internal sealed class Record {
            public int Chart;
            public int Tile;
            public int X;
            public int Y;
            public int Level;
            public int Island;
            public uint Flags;
            public float Area;
            public Color Albedo;
            public Color Emission;
            public Texel Texel;
            public List<Texel> Members;
            public int Index;
        }

        /// <summary>What a build computes: the data and the renderers that read it.</summary>
        internal sealed class Result {
            public BakedGiData Data;
            public MeshRenderer[] Receivers;
            /// <summary>The renderers that only block light, with no texels of their own.</summary>
            public MeshRenderer[] OccluderRenderers;
            public int Occluders;
            public int Triangles;
            public int Charts;
            public int SmallCharts;
            public int ThinCharts;
        }

        /// <summary>
        /// A build under way, stage by stage (<see cref="Gather"/>, <see cref="Prepare"/>, the contact occlusion's slices,
        /// <see cref="Finish"/>): what was read from the scene and what each stage made. <see cref="BakedGiBuildJob"/> runs
        /// it in the background; <see cref="Build"/> and <see cref="Compute"/> run it at once.
        /// </summary>
        internal sealed class Work {
            public float TexelSize;
            public int Levels;
            public Bounds Box;
            public float OcclusionRadius;
            public bool SplitIntoRooms;
            public bool BuildRoomShading;
            public BakedGiLayout Layout;
            public (Plane plane, Vector3 inside)[] RoomDoorways;
            public (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] RoomOpenings;
            /// <summary>The rooms the cells were made from, when the volume is split into rooms.</summary>
            public BakedGiRoomFinder.Result Rooms;
            public List<(Vector3, string)> RoomNames;
            public List<(Bounds box, string name)> StatedRooms;
            /// <summary>Texels dropped for facing only cavities (<see cref="DropHidden"/>).</summary>
            public int HiddenTexels;
            public readonly List<Receiver> Receivers = new List<Receiver>();
            public readonly List<MeshRenderer> OccluderRenderers = new List<MeshRenderer>();
            public readonly List<Vector3> Vertices = new List<Vector3>();
            public readonly List<int> Indices = new List<int>();
            public readonly List<(int receiver, int a, int b, int c)> Owners = new List<(int, int, int, int)>();
            public int Occluders;
            public List<(string name, ulong hash)> Inputs;
            public List<Chart> Charts;
            public List<int> Blocks;
            public int TileCount;
            public List<Texel> Texels;
            public TriangleBvh Bvh;
            public BakedGiData Data;
            public List<RefinedPixel> Refined;
            /// <summary>The stage running, and the seconds each finished stage took, in order. Written by the stage's thread.</summary>
            public volatile string Stage = "";
            public volatile int StagesDone;
            public readonly List<(string stage, double seconds)> Times = new List<(string, double)>();
            readonly Stopwatch _stageClock = new Stopwatch();

            /// <summary>Starts a stage, ending the one before it.</summary>
            public void Begin(string stage) {
                End();
                Stage = stage;
                _stageClock.Restart();
            }

            /// <summary>Ends the stage running, recording its time.</summary>
            public void End() {
                if (_stageClock.IsRunning) {
                    _stageClock.Stop();
                    lock (Times) {
                        Times.Add((Stage, _stageClock.Elapsed.TotalSeconds));
                    }
                    StagesDone++;
                }
            }
        }

        /// <summary>The stages <see cref="Prepare"/> runs, for progress: their count.</summary>
        internal const int PrepareStages = 14;

        // The options every Parallel.For of a build runs with: a background build's cancellation. Per thread, since the loops
        // are started from the thread running the build's stages, and a cancelled build may still be finishing a stage when
        // the next one starts.
        [ThreadStatic] static ParallelOptions s_parallel;
        static readonly ParallelOptions s_noCancel = new ParallelOptions();
        static ParallelOptions Parallelism => s_parallel ?? s_noCancel;

        /// <summary>Builds the volume at once, writes its data next to the scene and loads it. Returns a summary.</summary>
        public static string Build(BakedGiVolume volume) {
            RequireBuildable(volume);
            var watch = Stopwatch.StartNew();
            Result result = Compute(volume, out Work work);
            return Apply(volume, result, work, watch.Elapsed.TotalSeconds);
        }

        // In play mode static batching has swapped the renderers' meshes for combined ones, and the build would be undone
        // on leaving it.
        internal static void RequireBuildable(BakedGiVolume volume) {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                throw new InvalidOperationException("Leave play mode before building.");
            }
            if (string.IsNullOrEmpty(volume.gameObject.scene.path)) {
                throw new InvalidOperationException("Save the scene before building: the built data is written next to it.");
            }
            // The renderers may have the materials of whatever lighting is on instead (StaleReasons).
            if (!volume.gameObject.activeInHierarchy) {
                throw new InvalidOperationException($"{volume.name} is off. Make it the scene's lighting first, with the materials that read it: the build takes their colours.");
            }
        }

        /// <summary>
        /// The renderers a build takes that are marked Batching Static. Static batching draws them as one combined mesh,
        /// which drops each receiver's UV1 stream into the light texture, and swaps their meshes and placements for the
        /// combined mesh's, so the build would look out of date in play mode (Docs/baked-gi/design.md, Atlas).
        /// </summary>
        internal static List<MeshRenderer> StaticallyBatched(BakedGiVolume volume) =>
            StaticRenderers(volume).Where(r => GameObjectUtility.AnyStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.BatchingStatic)).ToList();

        /// <summary>Turns Batching Static off on the renderers a build takes (<see cref="StaticallyBatched"/>), with undo. Returns how many had it.</summary>
        internal static int StopStaticBatching(BakedGiVolume volume) {
            List<MeshRenderer> batched = StaticallyBatched(volume);
            if (batched.Count == 0) {
                return 0;
            }
            GameObject[] objects = batched.Select(r => r.gameObject).Distinct().ToArray();
            Undo.RecordObjects(objects, "Turn Off Batching Static");
            foreach (GameObject go in objects) {
                GameObjectUtility.SetStaticEditorFlags(go, GameObjectUtility.GetStaticEditorFlags(go) & ~StaticEditorFlags.BatchingStatic);
                EditorUtility.SetDirty(go);
            }
            EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            return objects.Length;
        }

        internal static string CutWarning(BakedGiData data) {
            var cuts = data.RenderMeshes;
            if (cuts.Length == 0) return null;
            long before = cuts.Sum(c => (long)c.SourceCount);
            long after = cuts.Sum(c => (long)data.ReceiverUv[c.Receiver].Length);
            return $"Room boundaries required mesh cuts on {cuts.Length:N0} of {data.ReceiverUv.Length:N0} receivers. " +
                $"The affected meshes have {before:N0} source vertices and {after:N0} generated vertices. " +
                "The player build stores the generated meshes in its scene copy. Source assets are unchanged.";
        }

        /// <summary>Writes a build's data next to the scene and hands it to the volume. Returns a summary.</summary>
        internal static string Apply(BakedGiVolume volume, Result result, Work work, double seconds) {
            work.Begin("Writing");
            TextAsset asset = Write(volume, volume.gameObject.scene.path, result.Data);
            Undo.RecordObject(volume, "Build Baked GI");
            volume.SetBuilt(asset, result.Receivers, result.OccluderRenderers);
            EditorUtility.SetDirty(volume);
            EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            int unbatched = StopStaticBatching(volume);
            work.End();

            BakedGiData data = result.Data;
            string warning = CutWarning(data);
            if (warning != null)
                Debug.LogWarning($"{volume.name}: {warning} See Built geometry > Cut meshes on the volume.", volume);
            int[] perLevel = RecordsPerLevel(data);
            string times;
            lock (work.Times) {
                times = string.Join(", ", work.Times.Select(t => string.Format(CultureInfo.InvariantCulture, "{0} {1:N1}", t.stage.ToLowerInvariant(), t.seconds)));
            }
            return string.Format(CultureInfo.InvariantCulture,
                "Built {0}: {1} receivers and {2} occluders, {3:N0} triangles; {4:N0} charts ({5:N0} small and {15:N0} thin, sharing tiles) " +
                "in {6:N0} tiles; records per level {7:N0} / {8:N0} / {9:N0} / {10:N0}; a {11} x {12} light texture; " +
                "{13:N1} KB of data, in {14:N1} s ({16} s).",
                volume.name, result.Receivers.Length, result.Occluders, result.Triangles, result.Charts, result.SmallCharts,
                data.TileCount, perLevel[0], perLevel[1], perLevel[2], perLevel[3], data.AtlasWidth, data.AtlasHeight,
                asset.dataSize / 1024f, seconds, result.ThinCharts, times) + (work.Rooms == null ? "" : string.Format(CultureInfo.InvariantCulture,
                " Split into rooms: {0} cell{1} ({2}); {3:N0} texels facing only cavities dropped.", data.CellNames.Length,
                data.CellNames.Length == 1 ? "" : "s", data.CellNames.Length > 0 ? string.Join(", ", data.CellNames) : "no rooms", work.HiddenTexels))
                + (unbatched == 0 ? "" : $" Turned off Batching Static on {unbatched} object{(unbatched == 1 ? "" : "s")}: static batching would drop their light.");
        }

        internal static int[] RecordsPerLevel(BakedGiData data) {
            var counts = new int[BakedGiData.Levels];
            for (int r = 0; r < data.RecordCount; r++) {
                counts[BakedGiData.PlaceLevel(data.RecordPlace[r])]++;
            }
            return counts;
        }

        /// <summary>Computes the volume's data at once, without writing or loading it: for <see cref="Build"/>, and for tests.</summary>
        internal static Result Compute(BakedGiVolume volume) => Compute(volume, out _);

        static Result Compute(BakedGiVolume volume, out Work work) {
            work = Gather(volume);
            Prepare(work, CancellationToken.None);
            using (Occlusion occlusion = BeginOcclusion(work)) {
                work.Begin("Contact occlusion");
                while (!occlusion.Done) {
                    StepOcclusion(occlusion);
                }
                EndOcclusion(work, occlusion);
            }
            return Finish(work);
        }

        /// <summary>
        /// The build's first stage, on the main thread: reads the static renderers' meshes and materials, the volume's
        /// settings and the inputs the data will record (<see cref="Inputs"/>). The stages after it touch no Unity object.
        /// </summary>
        internal static Work Gather(BakedGiVolume volume) {
            BakedGiLayout layout = BakedGiAuthoring.Capture(volume);
            BakedGiSwitch[] switches = BakedGiBaker.SwitchesOf(volume);
            var work = new Work {
                TexelSize = volume.TexelSize, Levels = volume.LevelCount, Box = volume.Bounds, OcclusionRadius = volume.OcclusionRadius, SplitIntoRooms = volume.SplitIntoRooms,
                BuildRoomShading = volume.BuildRoomShading,
                Layout = layout,
                RoomDoorways = layout == null ? Doorways(volume) : Array.Empty<(Plane, Vector3)>(),
                RoomOpenings = switches.Select(s => s.Opening()).ToArray(),
            };
            work.Begin("Reading the scene");
            work.Occluders = Collect(volume, work.Receivers, work.OccluderRenderers, work.Vertices, work.Indices, work.Owners);
            work.Inputs = Inputs(volume);
            work.RoomNames = BakedGiRoomFinder.Names(volume);
            work.StatedRooms = BakedGiRoomFinder.Stated(volume);
            work.End();
            return work;
        }

        /// <summary>
        /// The build's stages on the CPU, from the charts to the probes: safe to run on a worker thread, cancelled between
        /// stages and inside their parallel loops.
        /// </summary>
        internal static void Prepare(Work work, CancellationToken token) {
            s_parallel = new ParallelOptions { CancellationToken = token };
            try {
                List<Receiver> receivers = work.Receivers;
                work.Begin("Charts");
                var charts = new List<Chart>();
                for (int r = 0; r < receivers.Count; r++) {
                    FindCharts(receivers[r], r, charts);
                }
                if (work.Layout != null) BakedGiChartSplitter.Split(work, charts, token);
                foreach (Chart chart in charts) {
                    SizeChart(receivers[chart.Receiver], chart, work.TexelSize, work.Levels, work.RoomOpenings);
                }
                var blocks = new List<int>();
                int tileCount = PlaceInTiles(charts, blocks);
                token.ThrowIfCancellationRequested();
                work.Begin("Rasterising");
                var texels = new List<Texel>();
                for (int c = 0; c < charts.Count; c++) {
                    Rasterise(receivers[charts[c].Receiver], charts[c], c, texels);
                    if ((c & 63) == 0) {
                        token.ThrowIfCancellationRequested();
                    }
                }
                work.Begin("Hierarchy for the build's rays");
                var bvh = new TriangleBvh(work.Vertices, work.Indices);
                TriangleBvh shut = work.RoomOpenings.Length > 0 ? WithShutDoors(work.Vertices, work.Indices, work.RoomOpenings) : bvh;
                token.ThrowIfCancellationRequested();
                if (work.SplitIntoRooms) {
                    // The rooms, before the records: texels facing only cavities are dropped, and cells are made of them.
                    work.Begin("Rooms");
                    work.Rooms = BakedGiRoomFinder.Find(work.Box, work.Vertices.ToArray(), work.Indices.ToArray(), work.StatedRooms, work.Layout);
                    if (work.Layout == null) BakedGiRoomFinder.Rename(work.Rooms, work.RoomNames);
                    token.ThrowIfCancellationRequested();
                }
                work.Begin("Buried sample points");
                DropBuried(texels, bvh, shut);
                if (work.Rooms != null) {
                    work.Begin("Hidden surfaces");
                    work.HiddenTexels = DropHidden(texels, work.Rooms);
                }
                work.Begin("Neighbours");
                FindNeighbours(texels, charts, shut);
                work.Begin("Records");
                List<Record> records = MakeRecords(texels, charts, blocks);
                token.ThrowIfCancellationRequested();
                work.Begin("Charts under walls");
                bool padRoomSeams = work.BuildRoomShading && work.Rooms != null;
                ScaleCharts(charts, bvh, padRoomSeams, work.Rooms);
                work.Begin("Atlas");
                Vector2Int atlas = PackAtlas(charts);
                BakedGiData data = Fill(work.TexelSize, charts, blocks, receivers, records, tileCount, atlas, bvh, work.RoomOpenings);
                token.ThrowIfCancellationRequested();
                work.Begin("Refined pixels");
                List<RefinedPixel> refined = RefinePixels(charts, bvh, shut);
                AddHitTexels(data, refined, charts);
                data.PaddedRoomSeams = padRoomSeams;
                work.Begin("Hierarchy for the GPU");
                AddHierarchy(data, work.Vertices, work.Indices, work.Owners, receivers, charts);
                token.ThrowIfCancellationRequested();
                if (work.SplitIntoRooms) {
                    token.ThrowIfCancellationRequested();
                    work.Begin("Room sites");
                    AddRoomSites(data, work.Rooms);
                    work.Begin("Cells");
                    AddCells(data, work, receivers, charts, bvh);
                }
                data.Refined = PackRefined(refined, charts);
                work.End();
                work.Charts = charts;
                work.Blocks = blocks;
                work.TileCount = tileCount;
                work.Texels = texels;
                work.Bvh = bvh;
                work.Data = data;
                work.Refined = refined;
            } finally {
                s_parallel = null;
            }
        }

        /// <summary>The build's last stage: the data's inputs, and the summary's counts.</summary>
        internal static Result Finish(Work work) {
            BakedGiData data = work.Data;
            data.RenderMeshes = work.Receivers.Select((r, i) => (r, i)).Where(x => x.r.Cut != null)
                .Select(x => BakedGiChartSplitter.RenderMesh(x.r, x.i, data)).ToArray();
            data.InputNames = work.Inputs.Select(i => i.name).ToArray();
            data.InputHashes = work.Inputs.Select(i => i.hash).ToArray();
            return new Result {
                Data = data,
                Receivers = work.Receivers.Select(r => r.Renderer).ToArray(),
                OccluderRenderers = work.OccluderRenderers.ToArray(),
                Occluders = work.Occluders,
                Triangles = work.Bvh.TriangleCount,
                Charts = work.Charts.Count,
                SmallCharts = work.Charts.Count(c => c.IsSmall),
                ThinCharts = work.Charts.Count(c => !c.IsSmall && !c.IsBig),
            };
        }

        // Every static renderer in the volume: receivers (with lightmap UVs) get texels; the rest only block light.
        // Transparent submeshes (glass) neither block nor receive. Returns the number of occluders.
        static int Collect(BakedGiVolume volume, List<Receiver> receivers, List<MeshRenderer> occluderRenderers,
            List<Vector3> vertices, List<int> indices, List<(int receiver, int a, int b, int c)> owners) {
            int occluders = 0;
            foreach (MeshRenderer renderer in StaticRenderers(volume)) {
                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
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
                Matrix4x4 toWorld = renderer.localToWorldMatrix;
                Matrix4x4 normalToWorld = toWorld.inverse.transpose;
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
                    // A receiver too small for a texel per face is for probes (step 6 of the plan); until then it gets
                    // texels like any other, at least one per chart.
                    Receiver receiver = uvArea > 1e-8f ? new Receiver {
                        Renderer = renderer,
                        Source = mesh,
                        Positions = new Vector3[md.vertexCount],
                        Normals = new Vector3[md.vertexCount],
                        Uv1 = uv1.ToArray(),
                        Triangles = triangles,
                        TriangleSubmesh = triangleSubmesh,
                        Albedo = new Color[Mathf.Max(materials.Length, 1)],
                        Emission = new Color[Mathf.Max(materials.Length, 1)],
                        Scale = ScaleInLightmap(renderer),
                    } : null;
                    int baseVertex = vertices.Count;
                    for (int v = 0; v < md.vertexCount; v++) {
                        Vector3 world = toWorld.MultiplyPoint3x4(local[v]);
                        vertices.Add(world);
                        if (receiver != null) {
                            receiver.Positions[v] = world;
                            receiver.Normals[v] = normalToWorld.MultiplyVector(localNormals[v]).normalized;
                        }
                    }
                    for (int t = 0; t < triangles.Count; t += 3) {
                        indices.Add(baseVertex + triangles[t]);
                        indices.Add(baseVertex + triangles[t + 1]);
                        indices.Add(baseVertex + triangles[t + 2]);
                        owners.Add((receiver != null ? receivers.Count : -1, triangles[t], triangles[t + 1], triangles[t + 2]));
                    }
                    if (receiver != null) {
                        for (int m = 0; m < receiver.Albedo.Length; m++) {
                            Material material = m < materials.Length ? materials[m] : null;
                            receiver.Albedo[m] = Albedo(material);
                            receiver.Emission[m] = Emission(material);
                        }
                        foreach (int s in triangleSubmesh) {
                            receiver.TriangleMaterial.Add(Mathf.Min(s, receiver.Albedo.Length - 1));
                        }
                        receivers.Add(receiver);
                    } else {
                        occluders++;
                        occluderRenderers.Add(renderer);
                    }
                }
                local.Dispose();
                localNormals.Dispose();
                uv1.Dispose();
            }
            return occluders;
        }

        // The renderers a build takes: enabled, Contribute Global Illumination, a mesh, in the box, in the volume's scene.
        // In the hierarchy's order: FindObjectsByType follows instance IDs, which change when the scene is opened again,
        // and with the renderers' order would change the data, so a scene built again without a change would build
        // differently.
        internal static List<MeshRenderer> StaticRenderers(BakedGiVolume volume) {
            Bounds box = volume.Bounds;
            List<(MeshRenderer renderer, int[] path)> ordered = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)
                .Where(r => r.gameObject.scene == volume.gameObject.scene && r.enabled
                    && GameObjectUtility.AnyStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI)
                    && r.TryGetComponent(out MeshFilter filter) && filter.sharedMesh != null
                    && r.bounds.Intersects(box))
                .Select(r => (r, HierarchyPath(r.transform)))
                .ToList();
            ordered.Sort((a, b) => CompareHierarchy(a.path, b.path));
            return ordered.Select(o => o.renderer).ToList();
        }

        /// <summary>The input that holds the volume's own settings, in <see cref="Inputs"/>.</summary>
        internal const string SettingsInput = "the volume's box, texel size, occlusion radius or Split Into Rooms";
        internal const string PlacementAspect = "placement";
        internal const string MeshAspect = "mesh";
        internal const string ScaleAspect = "Scale In Lightmap or a transparent material";
        internal const string ColourAspect = "colour of material ", GlowAspect = "glow of material ";

        /// <summary>
        /// What a build of the volume is made from, each with a hash: the volume's settings, and per renderer it takes
        /// (named by its path in the hierarchy) its placement, its mesh, its Scale In Lightmap and its materials. A
        /// mesh is hashed by its asset's import (its vertices only when it is no asset), so the check stays cheap enough
        /// for the inspector. The materials' colours are not hashed but packed, as they are compared with a tolerance.
        /// Stored in the built data, and compared with the scene by <see cref="StaleReasons"/>.
        /// </summary>
        internal static List<(string name, ulong hash)> Inputs(BakedGiVolume volume) {
            var inputs = new List<(string, ulong)>();
            Bounds box = volume.Bounds;
            var settings = new Hasher().Add(box.center).Add(box.size).Add(volume.TexelSize).Add(volume.OcclusionRadius)
                .Add(volume.SplitIntoRooms ? 1 : 0);
            // Added only when not the default, so data built before the setting stays current.
            if (volume.LevelCount != BakedGiData.Levels) {
                settings = settings.Add(volume.LevelCount);
            }
            BakedGiLayout layout = BakedGiAuthoring.Capture(volume);
            if (layout != null) {
                settings.Add("Room charts 1").Add(layout.Exterior).Add(BakedGiBaker.SwitchesOf(volume).Length);
                foreach (var piece in layout.Boxes) settings.Add(piece.Room).Add(piece.Bounds.center).Add(piece.Bounds.size);
                foreach (var portal in layout.Portals) {
                    settings.Add(portal.From).Add(portal.To).Add(portal.Bounds.center).Add(portal.Bounds.size).Add(portal.Outward);
                }
            } else if (volume.BuildRoomShading) {
                settings = settings.Add(1);
                for (int i = 0; i < volume.RoomDoorwayCount; i++) {
                    if (volume.TryGetRoomDoorway(i, out Plane doorway, out Vector3 inside)) {
                        settings = settings.Add(doorway.normal).Add(doorway.distance).Add(inside);
                    }
                }
            }
            inputs.Add((SettingsInput, settings.Value));
            // Explicit boxes are hashed above by slot. Renaming a label cannot change ownership.
            if (layout == null) {
                List<(Bounds box, string name)> stated = BakedGiRoomFinder.Stated(volume);
                for (int i = 0; i < stated.Count; i++) {
                    var room = new Hasher().Add(stated[i].box.center).Add(stated[i].box.size);
                    inputs.Add(($"Room box {i + 1} ({stated[i].name}): {PlacementAspect}", room.Value));
                }
            }
            var names = new HashSet<string>();
            foreach (MeshRenderer renderer in StaticRenderers(volume)) {
                // Objects of one name are numbered, past the numbers that others have in their names: after two called Box, one may be called Box (2).
                string full = NamePath(renderer.transform), name = full;
                for (int number = 2; !names.Add(name); number++) {
                    name = $"{full} ({number})";
                }
                Matrix4x4 m = renderer.localToWorldMatrix;
                var placement = new Hasher();
                for (int i = 0; i < 16; i++) {
                    placement.Add(m[i]);
                }
                inputs.Add(($"{name}: {PlacementAspect}", placement.Value));

                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                var meshHash = new Hasher().Add(mesh.name).Add(mesh.vertexCount).Add(mesh.subMeshCount).Add(mesh.bounds.center).Add(mesh.bounds.size);
                string path = AssetDatabase.GetAssetPath(mesh);
                if (!string.IsNullOrEmpty(path)) {
                    meshHash.Add(path).Add(AssetDatabase.GetAssetDependencyHash(path).ToString());
                } else {
                    foreach (Vector3 v in mesh.vertices) {
                        meshHash.Add(v);
                    }
                    foreach (int i in mesh.triangles) {
                        meshHash.Add(i);
                    }
                }
                inputs.Add(($"{name}: {MeshAspect}", meshHash.Value));

                var scale = new Hasher().Add(ScaleInLightmap(renderer));
                Material[] materials = renderer.sharedMaterials;
                for (int slot = 0; slot < materials.Length; slot++) {
                    scale.Add(IsTransparent(materials[slot]) ? 1 : 0);
                    inputs.Add(($"{name}: {ColourAspect}{slot + 1}", PackColour(Albedo(materials[slot]))));
                    inputs.Add(($"{name}: {GlowAspect}{slot + 1}", PackColour(Emission(materials[slot]))));
                }
                inputs.Add(($"{name}: {ScaleAspect}", scale.Value));
            }
            return inputs;
        }

        static bool IsColour(string input) => input.Contains(": " + ColourAspect) || input.Contains(": " + GlowAspect);

        static ulong PackColour(Color colour) {
            // The largest half: beyond it lies infinity, which any tolerance would take for the same as everything.
            ulong Half(float value) => Mathf.FloatToHalf(Mathf.Min(value, 65504f));
            return Half(colour.r) | Half(colour.g) << 16 | Half(colour.b) << 32;
        }

        /// <summary>Whether a volume's inputs are still what they were when a bake began, as <see cref="StaleReasons(BakedGiVolume, BakedGiData)"/> judges it.</summary>
        internal static bool SameInputs(BakedGiVolume volume, List<(string name, ulong hash)> before) => Differences(before, InputsShown(volume)).Count == 0;

        // The inputs without the colours of a volume that is off: another lighting solution may be on instead, with its own materials on the
        // renderers. They have the same surfaces' colours a little differently, and every one would count as changed.
        static List<(string name, ulong hash)> InputsShown(BakedGiVolume volume) {
            List<(string name, ulong hash)> inputs = Inputs(volume);
            if (!volume.gameObject.activeInHierarchy) {
                inputs.RemoveAll(input => IsColour(input.name));
            }
            return inputs;
        }

        // Whether two packed colours differ by less than shows. A texture's mean colour differs a little between build targets, whose
        // textures are compressed differently and whose shaders are compiled differently (Texel Linked GI's SameRoom is the same).
        static bool SameColour(ulong a, ulong b) {
            const float least = 0.002f, share = 0.02f;
            for (int k = 0; k < 48; k += 16) {
                float x = Mathf.HalfToFloat((ushort)(a >> k)), y = Mathf.HalfToFloat((ushort)(b >> k));
                if (Mathf.Abs(x - y) > least + share * Mathf.Max(x, y)) {
                    return false;
                }
            }
            return true;
        }

        /// <summary>
        /// Why a volume's built data no longer matches its scene, one reason each, or none: the volume's settings changed,
        /// a renderer moved or its mesh or materials changed, one added or taken out (Docs/baked-gi/design.md, Load).
        /// </summary>
        internal static List<string> StaleReasons(BakedGiData data, List<(string name, ulong hash)> now) =>
            Differences(data.InputNames.Zip(data.InputHashes, (name, hash) => (name, hash)), now);

        // What differs between two lists of inputs. A renderer's name only says which it probably is: one that does not match its namesake is
        // looked for by what it is, as renaming it, giving it another parent or ordering it among its namesakes changes no light.
        static List<string> Differences(IEnumerable<(string name, ulong hash)> before, List<(string name, ulong hash)> now) {
            Dictionary<string, Dictionary<string, ulong>> built = ByObject(before), current = ByObject(now);
            var left = new List<string>();
            foreach (string name in current.Keys) {
                if (built.TryGetValue(name, out var was) && !Changed(was, current[name]).Any()) {
                    built.Remove(name);
                } else {
                    left.Add(name);
                }
            }
            // The built ones without an equal namesake. Each stands for one renderer: a copy in the same place is one more.
            var places = built.Where(b => Place(b.Value) != null).ToLookup(b => Place(b.Value), b => b.Key);
            left.RemoveAll(name => {
                string same = places[Place(current[name])].FirstOrDefault(b => built.ContainsKey(b) && !Changed(built[b], current[name]).Any());
                return same != null && built.Remove(same);
            });

            var reasons = new List<string>();
            foreach (string name in left) {
                if (built.Remove(name, out var was)) {
                    reasons.AddRange(Changed(was, current[name]).Select(aspect => aspect == "" ? $"{name} changed" : $"{name}: {aspect} changed"));
                } else if (current[name].ContainsKey(PlacementAspect)) {
                    reasons.Add($"{name} is new to the build");
                }
            }
            reasons.AddRange(built.Where(b => b.Value.ContainsKey(PlacementAspect)).Select(b => $"{b.Key} is no longer in the build " +
                "(removed, disabled, not Contribute Global Illumination, or out of the box)"));
            return reasons;
        }

        // Inputs by what they are of, then by aspect. The volume's settings have none.
        static Dictionary<string, Dictionary<string, ulong>> ByObject(IEnumerable<(string name, ulong hash)> inputs) {
            var objects = new Dictionary<string, Dictionary<string, ulong>>();
            foreach ((string input, ulong hash) in inputs) {
                int end = input.LastIndexOf(": ", StringComparison.Ordinal);
                string name = end < 0 ? input : input.Substring(0, end);
                if (!objects.TryGetValue(name, out var aspects)) {
                    objects.Add(name, aspects = new Dictionary<string, ulong>());
                }
                aspects[end < 0 ? "" : input.Substring(end + 2)] = hash;
            }
            return objects;
        }

        // Where a renderer is and with which mesh; null for the settings and the rooms' boxes, whose names count.
        static (ulong placement, ulong mesh)? Place(Dictionary<string, ulong> aspects) =>
            aspects.TryGetValue(PlacementAspect, out ulong placement) && aspects.TryGetValue(MeshAspect, out ulong mesh) ? (placement, mesh) : null;

        // The aspects that differ, of those both have: an older build lacks some, and a volume that is off its colours.
        static IEnumerable<string> Changed(Dictionary<string, ulong> was, Dictionary<string, ulong> now) => now
            .Where(n => was.TryGetValue(n.Key, out ulong before) && before != n.Value
                && !((n.Key.StartsWith(ColourAspect) || n.Key.StartsWith(GlowAspect)) && SameColour(before, n.Value)))
            .Select(n => n.Key);

        /// <summary>
        /// Why a volume's built data no longer matches its scene (<see cref="StaleReasons(BakedGiData, List{ValueTuple{string, ulong}})"/>);
        /// the data read again only when its file changed. A volume not built, or built by an older version, has none.
        /// Materials' colours are compared only while the volume is active.
        /// </summary>
        internal static List<string> StaleReasons(BakedGiVolume volume) {
            if (volume.BuiltData == null) {
                return new List<string>();
            }
            BakedGiData data;
            try {
                data = BuiltData(volume);
            } catch (InvalidDataException e) {
                return new List<string> { e.Message };
            }
            return StaleReasons(volume, data);
        }

        internal static List<string> StaleReasons(BakedGiVolume volume, BakedGiData data) {
            List<(string name, ulong hash)> now = InputsShown(volume);
            List<string> reasons = StaleReasons(data, now);
            // The volume lights the very renderers it was built with.
            if (reasons.Count == 0 && volume.Receivers.Count > 0) {
                var here = new HashSet<MeshRenderer>(StaticRenderers(volume));
                int replaced = volume.Receivers.Concat(volume.Occluders).Count(r => r == null || !here.Contains(r));
                if (replaced > 0) {
                    reasons.Add($"{replaced} of the build's objects replaced by others just like them, which it does not light");
                }
            }
            if (now.Any(input => IsColour(input.name)) && !data.InputNames.Any(IsColour)) {
                reasons.Add("built by an older version of the package, whose materials cannot be compared");
            }
            return reasons;
        }

        /// <summary>
        /// A volume's built data, read again only when its file changed; null when it is not built. Throws
        /// <see cref="InvalidDataException"/> for data of another version.
        /// </summary>
        internal static BakedGiData BuiltData(BakedGiVolume volume) {
            if (volume.BuiltData == null) {
                return null;
            }
            return BakedGiPreviewCache.Geometry(volume.BuiltData);
        }

        // A transform's path of names from its root down.
        static string NamePath(Transform transform) {
            var names = new List<string>();
            for (Transform t = transform; t != null; t = t.parent) {
                names.Add(t.name);
            }
            names.Reverse();
            return string.Join("/", names);
        }

        /// <summary>FNV-1a over values' bits: the same values give the same hash in every session.</summary>
        sealed class Hasher {
            public ulong Value { get; private set; } = 14695981039346656037ul;

            Hasher Bytes(ulong bits, int count) {
                for (int i = 0; i < count; i++) {
                    Value = (Value ^ ((bits >> (8 * i)) & 0xFFul)) * 1099511628211ul;
                }
                return this;
            }

            public Hasher Add(float value) => Bytes((uint)BitConverter.SingleToInt32Bits(value), 4);
            public Hasher Add(int value) => Bytes((uint)value, 4);
            public Hasher Add(Vector3 value) => Add(value.x).Add(value.y).Add(value.z);

            public Hasher Add(string value) {
                foreach (char c in value) {
                    Bytes(c, 2);
                }
                return Bytes(0, 2);
            }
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

        static float ScaleInLightmap(Renderer renderer) {
            var serialized = new SerializedObject(renderer);
            SerializedProperty scale = serialized.FindProperty("m_ScaleInLightmap");
            return scale != null && scale.floatValue > 0f ? scale.floatValue : 1f;
        }

        // A receiver's UV charts: its triangles joined by the vertices they share. A UV seam splits vertices, so does a
        // hard edge, and so each vertex lies in one chart, which its remapped UV1 needs (PackAtlas).
        static void FindCharts(Receiver receiver, int receiverIndex, List<Chart> charts) {
            int vertexCount = receiver.Positions.Length;
            var parent = new int[vertexCount];
            for (int v = 0; v < vertexCount; v++) {
                parent[v] = v;
            }
            int Find(int v) {
                while (parent[v] != v) {
                    parent[v] = parent[parent[v]];
                    v = parent[v];
                }
                return v;
            }
            List<int> triangles = receiver.Triangles;
            for (int t = 0; t < triangles.Count; t += 3) {
                int a = Find(triangles[t]);
                parent[Find(triangles[t + 1])] = a;
                parent[Find(triangles[t + 2])] = a;
            }
            var chartOfRoot = new Dictionary<int, int>();
            receiver.VertexChart = Enumerable.Repeat(-1, vertexCount).ToArray();
            for (int t = 0; t < triangles.Count; t += 3) {
                int root = Find(triangles[t]);
                if (!chartOfRoot.TryGetValue(root, out int chart)) {
                    chart = charts.Count;
                    chartOfRoot.Add(root, chart);
                    charts.Add(new Chart { Receiver = receiverIndex });
                }
                charts[chart].Triangles.Add(t / 3);
                for (int k = 0; k < 3; k++) {
                    receiver.VertexChart[triangles[t + k]] = chart;
                }
            }
        }

        // A chart's grid: its UV bounds, and how many 25 cm texels a unit of UV spans along u and along v, from how far
        // the surface moves per unit of UV, averaged over its triangles by area. Along each axis separately, so a chart
        // whose UVs are stretched (a box scaled unevenly, keeping the unit cube's charts) still gets square texels on
        // its surface.
        static void SizeChart(Receiver receiver, Chart chart, float texelSize, int levels,
                (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] openings) {
            chart.UvMin = Vector2.positiveInfinity;
            chart.UvMax = Vector2.negativeInfinity;
            float alongU = 0f, alongV = 0f, weight = 0f;
            foreach (int t in chart.Triangles) {
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                Vector2 a = receiver.Uv1[ia], b = receiver.Uv1[ib], c = receiver.Uv1[ic];
                chart.UvMin = Vector2.Min(chart.UvMin, Vector2.Min(a, Vector2.Min(b, c)));
                chart.UvMax = Vector2.Max(chart.UvMax, Vector2.Max(a, Vector2.Max(b, c)));
                Vector2 d1 = b - a, d2 = c - a;
                float det = d1.x * d2.y - d2.x * d1.y;
                Vector3 e1 = receiver.Positions[ib] - receiver.Positions[ia];
                Vector3 e2 = receiver.Positions[ic] - receiver.Positions[ia];
                float area = Vector3.Cross(e1, e2).magnitude * 0.5f;
                if (Mathf.Abs(det) < 1e-12f || area <= 0f) {
                    continue;
                }
                Vector3 dPdu = (e1 * d2.y - e2 * d1.y) / det;
                Vector3 dPdv = (e2 * d1.x - e1 * d2.x) / det;
                alongU += dPdu.magnitude * area;
                alongV += dPdv.magnitude * area;
                weight += area;
            }
            float texel = texelSize / receiver.Scale;
            chart.Density = weight > 0f ? new Vector2(alongU / weight, alongV / weight) / texel : Vector2.zero;
            Vector2 extent = chart.UvMax - chart.UvMin;
            // A whisker of float error must not add a column: a 2 m wall is 8 texels, not 9.
            int wanted = Mathf.CeilToInt(extent.x * chart.Density.x - 1e-3f), tall = Mathf.CeilToInt(extent.y * chart.Density.y - 1e-3f);
            chart.Width = Mathf.Clamp(wanted, 1, MaxChartTexels);
            chart.Height = Mathf.Clamp(tall, 1, MaxChartTexels);
            // The grid fills the chart exactly: its texels are a little under 25 cm where the piece is not a whole number of them
            // across (a 1.1 m wall: 5 texels of 22 cm, not 4.4 of 25 cm in a grid of 5). Otherwise the last texel is covered in part,
            // the chart's edge lies inside it, and a fetch at the seam with the next chart reads that texel alone, never the pixel
            // beyond it that holds the neighbour's light: the step at the seam that the padding across it was to remove.
            if (extent.x > 1e-6f && wanted <= MaxChartTexels) {
                chart.Density.x = chart.Width / extent.x;
            }
            if (extent.y > 1e-6f && tall <= MaxChartTexels) {
                chart.Density.y = chart.Height / extent.y;
            }
            // A surface running through a doorway less than two texels deep (the underside of a lintel, the side of a jamb) gets
            // two across: one record would hold the light of both sides of the closed door.
            foreach ((Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) in openings) {
                if (chart.Width == 1 && RunsThrough(receiver, chart, bottom, up, right, size, 2f * texelSize, true)) {
                    chart.Width = 2;
                    chart.Density.x *= 2f;
                }
                if (chart.Height == 1 && RunsThrough(receiver, chart, bottom, up, right, size, 2f * texelSize, false)) {
                    chart.Height = 2;
                    chart.Density.y *= 2f;
                }
            }
            // The coarsest level: a small chart's is where it is one texel; a thin one's, where its narrow side is, so its
            // coarse texels stay within its width and it can share tiles; a big one's is the volume's coarsest.
            int narrow = chart.IsSmall ? Mathf.Max(chart.Width, chart.Height) : Mathf.Min(chart.Width, chart.Height);
            chart.TopLevel = Mathf.Min(levels - 1, Mathf.CeilToInt(Mathf.Log(narrow, 2f) - 1e-4f));
        }

        // Whether a chart crosses a doorway's plane within its opening, no deeper than maxDepth across it, with its U (or V)
        // axis the one that runs across.
        static bool RunsThrough(Receiver receiver, Chart chart, Vector3 bottom, Vector3 up, Vector3 right, Vector2 size, float maxDepth, bool alongU) {
            const float margin = 0.05f, past = 0.02f;
            Vector3 normal = Vector3.Cross(right, up);
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            float acrossU = 0f, acrossV = 0f;
            foreach (int t in chart.Triangles) {
                for (int k = 0; k < 3; k++) {
                    Vector3 offset = receiver.Positions[receiver.Triangles[t * 3 + k]] - bottom;
                    var p = new Vector3(Vector3.Dot(offset, right), Vector3.Dot(offset, up), Vector3.Dot(offset, normal));
                    min = Vector3.Min(min, p);
                    max = Vector3.Max(max, p);
                }
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                Vector2 d1 = receiver.Uv1[ib] - receiver.Uv1[ia], d2 = receiver.Uv1[ic] - receiver.Uv1[ia];
                float det = d1.x * d2.y - d2.x * d1.y;
                if (Mathf.Abs(det) < 1e-12f) {
                    continue;
                }
                Vector3 e1 = receiver.Positions[ib] - receiver.Positions[ia], e2 = receiver.Positions[ic] - receiver.Positions[ia];
                acrossU += Mathf.Abs(Vector3.Dot((e1 * d2.y - e2 * d1.y) / det, normal));
                acrossV += Mathf.Abs(Vector3.Dot((e2 * d1.x - e1 * d2.x) / det, normal));
            }
            return min.z < -past && max.z > past && max.z - min.z <= maxDepth
                && max.x >= -0.5f * size.x - margin && min.x <= 0.5f * size.x + margin
                && max.y >= -margin && min.y <= size.y + margin
                && (alongU ? acrossU > acrossV : acrossV > acrossU);
        }

        // The hierarchy that decides which texels of a surface belong together: the scene, and a sheet across each doorway,
        // as if its door were shut. A floor running on under a door then keeps its two sides apart, as under a wall.
        static TriangleBvh WithShutDoors(List<Vector3> sceneVertices, List<int> sceneIndices,
                (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] openings) {
            const float margin = 0.05f;
            var vertices = new List<Vector3>(sceneVertices);
            var indices = new List<int>(sceneIndices);
            foreach ((Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) in openings) {
                int first = vertices.Count;
                Vector3 side = right * (0.5f * size.x + margin), low = bottom - up * margin, high = bottom + up * (size.y + margin);
                vertices.AddRange(new[] { low - side, low + side, high + side, high - side });
                indices.AddRange(new[] { first, first + 1, first + 2, first, first + 2, first + 3 });
            }
            return new TriangleBvh(vertices, indices);
        }

        // Tiles of 8 x 8 texels at 25 cm, one 2 m texel and its levels each. A chart's grid is cut into blocks of 8 x 8
        // texels, each placed in a tile. A big chart's blocks get tiles of their own. A small or thin chart's blocks share
        // tiles with others, each at a position aligned to its chart's coarsest texel (2^top texels), in a rect it alone
        // occupies: its texels at every level up to its top then stay within it, and halving and doubling find its
        // parents and children. A thin chart (the edge of a wall or a board, a texel or two across and metres long) would
        // otherwise take a tile per 2 m of its length for a column of texels. Returns the number of tiles.
        static int PlaceInTiles(List<Chart> charts, List<int> blocks) {
            int tiles = 0;
            var pending = new List<(Chart chart, int block, int w, int h)>();
            foreach (Chart chart in charts) {
                chart.FirstBlock = blocks.Count;
                chart.BlocksX = (chart.Width + BakedGiData.TileSide - 1) / BakedGiData.TileSide;
                int blocksY = (chart.Height + BakedGiData.TileSide - 1) / BakedGiData.TileSide;
                int align = 1 << chart.TopLevel;
                for (int by = 0; by < blocksY; by++) {
                    for (int bx = 0; bx < chart.BlocksX; bx++) {
                        if (chart.IsBig) {
                            blocks.Add(BakedGiData.Block(tiles++, 0, 0));
                            continue;
                        }
                        int w = Mathf.Min(BakedGiData.TileSide, chart.Width - bx * BakedGiData.TileSide);
                        int h = Mathf.Min(BakedGiData.TileSide, chart.Height - by * BakedGiData.TileSide);
                        pending.Add((chart, blocks.Count, (w + align - 1) / align * align, (h + align - 1) / align * align));
                        blocks.Add(0);
                    }
                }
            }
            // Biggest rects first, so smaller ones fill the gaps they leave.
            var shared = new List<(int tile, bool[] used)>();
            foreach ((Chart chart, int block, int w, int h) in pending.OrderByDescending(p => p.w * p.h).ThenByDescending(p => 1 << p.chart.TopLevel)) {
                int align = 1 << chart.TopLevel;
                bool placed = false;
                foreach ((int tile, bool[] used) in shared) {
                    for (int y = 0; y + h <= BakedGiData.TileSide && !placed; y += align) {
                        for (int x = 0; x + w <= BakedGiData.TileSide && !placed; x += align) {
                            if (IsFree(used, x, y, w, h)) {
                                Take(used, x, y, w, h);
                                blocks[block] = BakedGiData.Block(tile, x, y);
                                placed = true;
                            }
                        }
                    }
                    if (placed) {
                        break;
                    }
                }
                if (!placed) {
                    var used = new bool[BakedGiData.TexelsPerTile];
                    Take(used, 0, 0, w, h);
                    shared.Add((tiles, used));
                    blocks[block] = BakedGiData.Block(tiles++, 0, 0);
                }
            }
            return tiles;
        }

        static bool IsFree(bool[] used, int x, int y, int w, int h) {
            for (int j = y; j < y + h; j++) {
                for (int i = x; i < x + w; i++) {
                    if (used[j * BakedGiData.TileSide + i]) {
                        return false;
                    }
                }
            }
            return true;
        }

        static void Take(bool[] used, int x, int y, int w, int h) {
            for (int j = y; j < y + h; j++) {
                for (int i = x; i < x + w; i++) {
                    used[j * BakedGiData.TileSide + i] = true;
                }
            }
        }

        // A texel's tile, and its place in that tile at 25 cm: its block's place, plus its place in the block.
        static (int tile, int x, int y) TilePlace(Chart chart, List<int> blocks, int i, int j) {
            int block = blocks[chart.FirstBlock + (j / BakedGiData.TileSide) * chart.BlocksX + i / BakedGiData.TileSide];
            return (BakedGiData.BlockTile(block), BakedGiData.BlockX(block) + i % BakedGiData.TileSide,
                BakedGiData.BlockY(block) + j % BakedGiData.TileSide);
        }

        // A chart's texels: its triangles rasterised in its grid at Supersampling x Supersampling subsamples per texel.
        // A cell any triangle covers is a texel: its normal, its area in square metres, up to four sample points spread
        // over it, and its albedo and emission, all weighted by the area each subsample covers.
        static void Rasterise(Receiver receiver, Chart chart, int chartIndex, List<Texel> texels) {
            chart.Grid = new Texel[chart.Width * chart.Height];
            var subsamples = new Dictionary<int, List<(int sub, Vector3 p, Vector3 n, float w, int triangle)>>();
            float step = 1f / Supersampling;
            foreach (int t in chart.Triangles) {
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                Vector2 a = Vector2.Scale(receiver.Uv1[ia] - chart.UvMin, chart.Density);
                Vector2 b = Vector2.Scale(receiver.Uv1[ib] - chart.UvMin, chart.Density);
                Vector2 c = Vector2.Scale(receiver.Uv1[ic] - chart.UvMin, chart.Density);
                float cellArea = Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) * 0.5f;
                if (cellArea < 1e-9f) {
                    continue;
                }
                Vector3 pa = receiver.Positions[ia], pb = receiver.Positions[ib], pc = receiver.Positions[ic];
                float weight = Vector3.Cross(pb - pa, pc - pa).magnitude * 0.5f / cellArea * step * step;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
                int x1 = Mathf.Min(chart.Width - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
                int y1 = Mathf.Min(chart.Height - 1, Mathf.FloorToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                for (int py = y0; py <= y1; py++) {
                    for (int px = x0; px <= x1; px++) {
                        for (int s = 0; s < Supersampling * Supersampling; s++) {
                            var point = new Vector2(px + (s % Supersampling + 0.5f) * step, py + (s / Supersampling + 0.5f) * step);
                            if (!Barycentric(point, a, b, c, out float wa, out float wb, out float wc)) {
                                continue;
                            }
                            int cell = py * chart.Width + px;
                            if (!subsamples.TryGetValue(cell, out var list)) {
                                list = new List<(int, Vector3, Vector3, float, int)>();
                                subsamples.Add(cell, list);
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
            var quadrants = Quadrants();
            foreach (KeyValuePair<int, List<(int sub, Vector3 p, Vector3 n, float w, int triangle)>> entry in subsamples.OrderBy(e => e.Key)) {
                var list = entry.Value;
                var texel = new Texel { Chart = chartIndex, I = entry.Key % chart.Width, J = entry.Key / chart.Width };
                Vector3 normal = Vector3.zero;
                foreach (var s in list) {
                    normal += s.n * s.w;
                    texel.Area += s.w;
                    int material = receiver.TriangleMaterial[s.triangle];
                    texel.Albedo += receiver.Albedo[material] * s.w;
                    texel.Emission += receiver.Emission[material] * s.w;
                }
                if (texel.Area <= 0f || normal.sqrMagnitude < 1e-12f) {
                    continue;
                }
                texel.Albedo /= texel.Area;
                texel.Emission /= texel.Area;
                texel.Normal = normal.normalized;
                var chosen = new HashSet<int>();
                foreach (Vector2 quadrant in quadrants) {
                    var nearest = list.OrderBy(s => (Subsample(s.sub) - quadrant).sqrMagnitude).First();
                    if (chosen.Add(nearest.sub)) {
                        texel.SamplePositions.Add(nearest.p);
                        texel.SampleNormals.Add(nearest.n);
                    }
                }
                texel.Subsamples = list;
                AoPoints(texel, list);
                chart.Grid[entry.Key] = texel;
                texels.Add(texel);
            }
        }

        // A texel's contact occlusion points: its rasterised subsamples, Supersampling x Supersampling, each traced on its
        // own; zero where no triangle covers one.
        static void AoPoints(Texel texel, List<(int sub, Vector3 p, Vector3 n, float w, int triangle)> subsamples) {
            texel.AoPositions = new Vector4[Supersampling * Supersampling];
            texel.AoNormals = new Vector4[Supersampling * Supersampling];
            foreach (var s in subsamples) {
                texel.AoPositions[s.sub] = s.p;
                texel.AoNormals[s.sub] = new Vector4(s.n.x, s.n.y, s.n.z, 1f);
            }
        }

        /// <summary>
        /// Contact occlusion being traced (Docs/baked-gi/design.md, Contact occlusion): on the GPU against the built hierarchy, rays
        /// as long as a texel, from each valid texel's subsamples, in slices (<see cref="StepOcclusion"/>) on the main thread.
        /// </summary>
        internal sealed class Occlusion : IDisposable {
            public List<Texel> Valid;
            public Vector4[] Normals;
            public float[] Open;
            public int Offset;
            public int Total;
            // In slices, each waited for, so that no submission keeps the GPU long enough for the driver to reset it (about
            // 2 s on Windows). A ray costs far more among Sponza's 265,000 triangles than among Rooms' few hundred, so a
            // fixed slice is either slow on small scenes or a reset on large ones: the slice is sized by its time, doubled
            // while it takes under SliceTargetMs and halved when over twice that.
            public int Slice = 4096;
            public float Radius;
            public int NodeCount;
            public ComputeShader Compute;
            public int Kernel;
            public GraphicsBuffer Nodes, Triangles, Points, PointNormals, Result;

            public bool Done => Offset >= Total;
            public float Progress => Total == 0 ? 1f : (float)Offset / Total;

            public void Dispose() {
                Nodes?.Dispose();
                Triangles?.Dispose();
                Points?.Dispose();
                PointNormals?.Dispose();
                Result?.Dispose();
                Nodes = Triangles = Points = PointNormals = Result = null;
            }
        }

        /// <summary>Sets contact occlusion's rays up on the GPU: its points, and the hierarchy they are traced against.</summary>
        internal static Occlusion BeginOcclusion(Work work) {
            const int subs = Supersampling * Supersampling;
            BakedGiData data = work.Data;
            var compute = AssetDatabase.LoadAssetAtPath<ComputeShader>(ContactOcclusionShader);
            if (compute == null) {
                throw new InvalidOperationException($"Baked GI could not load {ContactOcclusionShader}.");
            }
            List<Texel> valid = work.Texels.Where(t => t.Valid && t.Records[0] >= 0).ToList();
            var occlusion = new Occlusion {
                Valid = valid, Total = valid.Count * subs, Compute = compute, Radius = work.OcclusionRadius, NodeCount = data.SceneNodes,
            };
            occlusion.Normals = new Vector4[occlusion.Total];
            occlusion.Open = new float[occlusion.Total];
            if (valid.Count == 0) {
                return occlusion;
            }
            var positions = new Vector4[occlusion.Total];
            for (int t = 0; t < valid.Count; t++) {
                Array.Copy(valid[t].AoPositions, 0, positions, t * subs, subs);
                Array.Copy(valid[t].AoNormals, 0, occlusion.Normals, t * subs, subs);
            }
            occlusion.Nodes = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, data.BvhNodes.Length / 4), 16);
            occlusion.Triangles = new GraphicsBuffer(GraphicsBuffer.Target.Structured, Mathf.Max(1, data.BvhTriangles.Length), 16);
            occlusion.Points = new GraphicsBuffer(GraphicsBuffer.Target.Structured, positions.Length, 16);
            occlusion.PointNormals = new GraphicsBuffer(GraphicsBuffer.Target.Structured, positions.Length, 16);
            occlusion.Result = new GraphicsBuffer(GraphicsBuffer.Target.Structured, positions.Length, 4);
            occlusion.Nodes.SetData(data.BvhNodes);
            occlusion.Triangles.SetData(data.BvhTriangles);
            occlusion.Points.SetData(positions);
            occlusion.PointNormals.SetData(occlusion.Normals);
            occlusion.Kernel = compute.FindKernel("Occlusion");
            return occlusion;
        }

        /// <summary>Traces one slice of contact occlusion's points and waits for it, sizing the next slice by its time.</summary>
        internal static void StepOcclusion(Occlusion occlusion) {
            if (occlusion.Done) {
                return;
            }
            ComputeShader compute = occlusion.Compute;
            int kernel = occlusion.Kernel;
            // Bound again each slice: another build or test may have used the shader in between.
            compute.SetBuffer(kernel, "_BakedGiBvhNodes", occlusion.Nodes);
            compute.SetBuffer(kernel, "_BakedGiBvhTriangles", occlusion.Triangles);
            compute.SetInt("_BakedGiBvhNodeCount", occlusion.NodeCount);
            compute.SetBuffer(kernel, "_Points", occlusion.Points);
            compute.SetBuffer(kernel, "_Normals", occlusion.PointNormals);
            compute.SetBuffer(kernel, "_Open", occlusion.Result);
            compute.SetInt("_PointCount", occlusion.Total);
            compute.SetFloat("_Radius", occlusion.Radius);
            int count = Mathf.Min(occlusion.Slice, occlusion.Total - occlusion.Offset);
            var clock = Stopwatch.StartNew();
            compute.SetInt("_PointOffset", occlusion.Offset);
            compute.Dispatch(kernel, (count + 63) / 64, 1, 1);
            occlusion.Result.GetData(occlusion.Open, occlusion.Offset, occlusion.Offset, count);
            double ms = clock.Elapsed.TotalMilliseconds;
            occlusion.Offset += count;
            if (ms < SliceTargetMs) {
                occlusion.Slice = Mathf.Min(occlusion.Slice * 2, 1 << 20);
            } else if (ms > 2.0 * SliceTargetMs) {
                occlusion.Slice = Mathf.Max(occlusion.Slice / 2, 64);
            }
        }

        /// <summary>
        /// Turns the traced points into the data's blocks: each of a texel's AoSide x AoSide parts the mean of its subsamples
        /// that a triangle covers and that are not buried under geometry. Keeps the blocks of the texels where something is
        /// near enough to matter; a part with no such subsample takes its nearest seen neighbour's value.
        /// </summary>
        internal static void EndOcclusion(Work work, Occlusion occlusion) {
            const int side = BakedGiData.AoSide, parts = side * side, subs = Supersampling * Supersampling;
            const int per = Supersampling / side;
            work.Begin("Contact occlusion blocks");
            BakedGiData data = work.Data;
            List<RefinedPixel> refined = work.Refined;
            List<Chart> charts = work.Charts;
            List<Texel> valid = occlusion.Valid;
            Vector4[] normals = occlusion.Normals;
            float[] open = occlusion.Open;
            var kept = new List<int>();
            var blocks = new List<byte>();
            var block = new byte[parts];
            var value = new float[parts];
            var seen = new bool[parts];
            for (int t = 0; t < valid.Count; t++) {
                // A subsample is seen when a triangle covers it and it is not buried. A part is the mean of its seen
                // subsamples; a part with none takes the mean of its nearest seen parts, so the strip of a surface beside
                // a seam keeps the darkness of its own subsamples nearest the corner rather than going black or open.
                bool any = false;
                for (int part = 0; part < parts; part++) {
                    float sum = 0f;
                    int count = 0;
                    for (int s = 0; s < per * per; s++) {
                        int sub = ((part / side) * per + s / per) * Supersampling + (part % side) * per + s % per;
                        int point = t * subs + sub;
                        if (normals[point].w != 0f && open[point] >= 0f) {
                            sum += open[point];
                            count++;
                        }
                    }
                    seen[part] = count > 0;
                    value[part] = count > 0 ? sum / count : 0f;
                    any |= seen[part];
                }
                if (!any) {
                    continue;
                }
                byte least = 255;
                for (int part = 0; part < parts; part++) {
                    float v = value[part];
                    if (!seen[part]) {
                        int nearest = int.MaxValue;
                        float sum = 0f;
                        int count = 0;
                        for (int other = 0; other < parts; other++) {
                            if (!seen[other]) {
                                continue;
                            }
                            int dx = other % side - part % side, dy = other / side - part / side, d = dx * dx + dy * dy;
                            if (d < nearest) {
                                nearest = d;
                                sum = 0f;
                                count = 0;
                            }
                            if (d == nearest) {
                                sum += value[other];
                                count++;
                            }
                        }
                        v = sum / count;
                    }
                    block[part] = (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);
                    least = Math.Min(least, block[part]);
                }
                valid[t].AoBlock = (byte[])block.Clone();
                if (least < BakedGiData.AoOpen) {
                    kept.Add(valid[t].Records[0]);
                    blocks.AddRange(block);
                }
            }
            data.AoTexels = kept.ToArray();
            data.AoBlocks = blocks.ToArray();

            // A refined chart's pixels each get a block of their own: its values interpolated bilinearly between the
            // texels' values around them, as the shader's filter does at a pixel per texel, among the values of the
            // owner texel and its neighbours on its side (FindNeighbours) only, so nothing comes from across the wall; a
            // value with none of those around it (past the owner's edge on a texel's other side, or in the gutter) takes
            // the owner's nearest.
            var pixels = new List<uint>();
            var pixelBlocks = new List<byte>();
            var pixelBlock = new byte[parts];
            foreach (RefinedPixel pixel in refined) {
                Texel owner = pixel.Owner;
                Chart chart = charts[pixel.Chart];
                byte least = 255;
                for (int part = 0; part < parts; part++) {
                    // The place in the chart's grid of values, AoSide to a texel, centres at half-integers.
                    float vx = (pixel.X + (part % side + 0.5f) / side) / chart.ScaleX * side - 0.5f;
                    float vy = (pixel.Y + (part / side + 0.5f) / side) / chart.ScaleY * side - 0.5f;
                    int x0 = Mathf.FloorToInt(vx), y0 = Mathf.FloorToInt(vy);
                    float fx = vx - x0, fy = vy - y0, sum = 0f, total = 0f;
                    for (int k = 0; k < 4; k++) {
                        int x = x0 + (k & 1), y = y0 + (k >> 1);
                        float weight = ((k & 1) != 0 ? fx : 1f - fx) * ((k >> 1) != 0 ? fy : 1f - fy);
                        if (weight <= 0f || x < 0 || y < 0 || x >= chart.Width * side || y >= chart.Height * side) {
                            continue;
                        }
                        Texel texel = chart.Grid[(y / side) * chart.Width + x / side];
                        int dx = x / side - owner.I, dy = y / side - owner.J;
                        if (texel == null || !texel.Valid
                            || (texel != owner && (Mathf.Abs(dx) > 1 || Mathf.Abs(dy) > 1 || !owner.HasNeighbour(dx, dy)))) {
                            continue;
                        }
                        sum += weight * (texel.AoBlock != null ? texel.AoBlock[(y % side) * side + x % side] : 255f);
                        total += weight;
                    }
                    if (total > 0f) {
                        pixelBlock[part] = (byte)Mathf.RoundToInt(sum / total);
                    } else {
                        float gx = (vx + 0.5f) / side - owner.I, gy = (vy + 0.5f) / side - owner.J;
                        int px = Mathf.Clamp(Mathf.FloorToInt(gx * side), 0, side - 1);
                        int py = Mathf.Clamp(Mathf.FloorToInt(gy * side), 0, side - 1);
                        pixelBlock[part] = owner.AoBlock != null ? owner.AoBlock[py * side + px] : (byte)255;
                    }
                    least = Math.Min(least, pixelBlock[part]);
                }
                if (least < BakedGiData.AoOpen) {
                    pixels.Add((uint)(chart.AtlasX + pixel.X) | ((uint)(chart.AtlasY + pixel.Y) << 16));
                    pixelBlocks.AddRange(pixelBlock);
                }
            }
            data.AoPixels = pixels.ToArray();
            data.AoPixelBlocks = pixelBlocks.ToArray();
            work.End();
        }

        // Drops the sample points whose rays mostly hit back faces, which lie inside or under geometry, and keeps one
        // side of a texel straddling a wall (KeepOneSide). A texel left without any is not valid: no record, no light of
        // its own; its pixels copy a neighbour's (Padding).
        static void DropBuried(List<Texel> texels, TriangleBvh bvh, TriangleBvh shut) {
            Parallel.For(0, texels.Count, Parallelism, i => {
                Texel texel = texels[i];
                int sampled = texel.SamplePositions.Count;
                for (int s = texel.SamplePositions.Count - 1; s >= 0; s--) {
                    int back = 0;
                    var rotation = new Vector2(Hash01((uint)(i * 8 + s * 2)), Hash01((uint)(i * 8 + s * 2 + 1)));
                    Vector3 origin = OffsetRayOrigin(texel.SamplePositions[s], texel.SampleNormals[s]);
                    for (int r = 0; r < ClassifyRays; r++) {
                        Vector3 direction = CosineDirection(r, ClassifyRays, rotation, texel.SampleNormals[s]);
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
                    KeepOneSide(texel, shut);
                }
                texel.Partial = texel.SamplePositions.Count < sampled;
                if (texel.Partial) {
                    // It lost a point under geometry or to a wall's other side: four points are too few to say which side
                    // holds more of it. Its subsamples decide (KeepLargestSide).
                    KeepLargestSide(texel, bvh, shut, i);
                }
                texel.Valid = texel.SamplePositions.Count > 0;
                texel.Subsamples = null;
            });
        }

        // A subsample's centre in subsample units, and the four quadrant centres sample points are spread to.
        static Vector2 Subsample(int sub) => new Vector2(sub % Supersampling + 0.5f, sub / Supersampling + 0.5f);

        static Vector2[] Quadrants() {
            float a = Supersampling * 0.25f, b = Supersampling * 0.75f;
            return new[] { new Vector2(a, a), new Vector2(b, a), new Vector2(a, b), new Vector2(b, b) };
        }

        // A texel that lost sample points: its subsamples are sorted into sides, without the buried ones, neighbours on the
        // subsample grid joined when they see each other just above the surface; it keeps the side holding most of its
        // area, weighed by how enclosed it is, and up to four sample points from that side. Four points are too few to
        // say: where a wall runs on past the corner of another (a room's south wall reaching 5 cm past its east wall), the
        // texel at its end held 8.6 cm inside the room, 10 cm inside the east wall and 5 cm outside, one point inside and
        // one outside, and kept the outside's sky light, which its pixels in the room's corner then showed. By area alone
        // the bottom one of those texels still went outside (5 x 25 cm open down to the ground there, 8.6 x 15 cm in the
        // room above the floor): sky light leaking into a room shows far more than a room's light on a hidden stub outside,
        // so a side whose rays escape to the sky counts for less. Two sides indoors, or two outdoors, still go by area.
        static void KeepLargestSide(Texel texel, TriangleBvh bvh, TriangleBvh shut, int seed) {
            var subs = texel.Subsamples;
            if (subs == null || subs.Count == 0) {
                return;
            }
            var bySub = new Dictionary<int, int>();
            var open = new bool[subs.Count];
            var escaped = new int[subs.Count];
            for (int k = 0; k < subs.Count; k++) {
                bySub[subs[k].sub] = k;
                int back = 0, misses = 0;
                var rotation = new Vector2(Hash01((uint)(seed * 131 + k * 2)), Hash01((uint)(seed * 131 + k * 2 + 1)));
                Vector3 origin = OffsetRayOrigin(subs[k].p, subs[k].n);
                for (int r = 0; r < ClassifyRays / 2; r++) {
                    if (!bvh.Trace(origin, CosineDirection(r, ClassifyRays / 2, rotation, subs[k].n), 0f, MaxRayDistance, out TriangleBvh.Hit hit)) {
                        misses++;
                    } else if (hit.BackFace) {
                        back++;
                    }
                }
                open[k] = back <= ClassifyRays / 2 * MaxBackFaceShare;
                escaped[k] = misses;
            }
            var side = Enumerable.Range(0, subs.Count).ToArray();
            int Find(int k) {
                while (side[k] != k) {
                    side[k] = side[side[k]];
                    k = side[k];
                }
                return k;
            }
            for (int k = 0; k < subs.Count; k++) {
                if (!open[k]) {
                    continue;
                }
                int x = subs[k].sub % Supersampling, y = subs[k].sub / Supersampling;
                foreach ((int dx, int dy) in new[] { (1, 0), (0, 1), (1, 1), (-1, 1) }) {
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || nx >= Supersampling || ny >= Supersampling || !bySub.TryGetValue(ny * Supersampling + nx, out int other)
                        || !open[other] || Find(k) == Find(other)
                        || !SeeEachOther(subs[k].p, subs[k].n, subs[other].p, subs[other].n, shut)) {
                        continue;
                    }
                    side[Find(other)] = Find(k);
                }
            }
            // Each side's area, weighed by how enclosed it is: times the share of its rays that do not escape to the sky.
            var area = new Dictionary<int, float>();
            var escapes = new Dictionary<int, float>();
            var rays = new Dictionary<int, float>();
            for (int k = 0; k < subs.Count; k++) {
                if (open[k]) {
                    int s = Find(k);
                    area[s] = (area.TryGetValue(s, out float a) ? a : 0f) + subs[k].w;
                    escapes[s] = (escapes.TryGetValue(s, out float e) ? e : 0f) + escaped[k];
                    rays[s] = (rays.TryGetValue(s, out float r) ? r : 0f) + ClassifyRays / 2;
                }
            }
            texel.SamplePositions.Clear();
            texel.SampleNormals.Clear();
            if (area.Count == 0) {
                return;
            }
            int kept = area.OrderByDescending(e => e.Value * (1f - escapes[e.Key] / Mathf.Max(1f, rays[e.Key]))).First().Key;
            // A sliver open to the sky is not kept: the texel is dropped, and its pixels copy the nearest valid texel. Its
            // light would otherwise reach the texel beside it through filtering: the bottom row of a room's north wall,
            // running 5 cm past the east wall's outer face, lay wholly below the floor, and only its 5 x 9 cm stub
            // outside was visible; its sky light lit the room's corner above the floor, a texel away. Hidden stubs outside
            // show the room's light instead, the same trade as the weighing above.
            float cellArea = subs.Average(s => s.w) * Supersampling * Supersampling;
            if (escapes[kept] / Mathf.Max(1f, rays[kept]) > MaxSliverEscape && area[kept] < MaxSliverShare * cellArea) {
                return;
            }
            var members = Enumerable.Range(0, subs.Count).Where(k => open[k] && Find(k) == kept).ToList();
            var chosen = new HashSet<int>();
            foreach (Vector2 quadrant in Quadrants()) {
                int nearest = members.OrderBy(k => (Subsample(subs[k].sub) - quadrant).sqrMagnitude).First();
                if (chosen.Add(nearest)) {
                    texel.SamplePositions.Add(subs[nearest].p);
                    texel.SampleNormals.Add(subs[nearest].n);
                }
            }
        }

        // A texel whose sample points cannot see each other just above its surface straddles something standing on it,
        // a wall thinner than a texel. It keeps the side holding more of its sample points, so more of its area (on a
        // tie, the side of its first point), or it would hold the light of both sides.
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

        // Each valid texel's neighbours in its chart's grid on its own side of anything standing on its surface: their
        // nearest sample points see each other just above it. A wall standing on a floor that runs on under it has
        // texels of that floor beside it on both of its sides, neighbours in the grid; they must not join one island
        // (MakeRecords), or a coarse texel would hold the light of both sides.
        static void FindNeighbours(List<Texel> texels, List<Chart> charts, TriangleBvh bvh) {
            Parallel.For(0, texels.Count, Parallelism, i => {
                Texel texel = texels[i];
                if (!texel.Valid) {
                    return;
                }
                Chart chart = charts[texel.Chart];
                int neighbours = 0;
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        int x = texel.I + dx, y = texel.J + dy;
                        if ((dx == 0 && dy == 0) || x < 0 || y < 0 || x >= chart.Width || y >= chart.Height) {
                            continue;
                        }
                        Texel other = chart.Grid[y * chart.Width + x];
                        if (other == null || !other.Valid) {
                            continue;
                        }
                        // Both texels trace the same ray, from the one first in the grid, so they agree.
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

        // The records: a record per valid 25 cm texel, and per coarse texel one per island, the valid texels under it
        // joined by their neighbours (FindNeighbours) within it. Islands nest: texels joined under a 50 cm texel are
        // joined under its 1 m parent too. Each record's parent is the record of the level above holding its texels. The
        // 25 cm records come first, then the coarse ones, each sorted by tile, level, place and island.
        static List<Record> MakeRecords(List<Texel> texels, List<Chart> charts, List<int> blocks) {
            var records = new List<Record>();
            foreach (Texel texel in texels.Where(t => t.Valid)) {
                (int tile, int x, int y) = TilePlace(charts[texel.Chart], blocks, texel.I, texel.J);
                records.Add(new Record {
                    Chart = texel.Chart, Tile = tile, X = x, Y = y, Level = 0, Flags = texel.Partial ? BakedGiData.Partial : 0u,
                    Area = texel.Area, Albedo = texel.Albedo, Emission = texel.Emission, Texel = texel,
                    Members = new List<Texel> { texel },
                });
            }
            var queue = new Queue<Texel>();
            for (int c = 0; c < charts.Count; c++) {
                Chart chart = charts[c];
                List<Texel> valid = chart.Grid.Where(t => t != null && t.Valid).ToList();
                for (int level = 1; level <= chart.TopLevel; level++) {
                    foreach (IGrouping<(int, int), Texel> cell in valid.GroupBy(t => (t.I >> level, t.J >> level))) {
                        var members = new HashSet<Texel>(cell);
                        var assigned = new HashSet<Texel>();
                        int island = 0;
                        foreach (Texel start in cell.OrderBy(t => t.J).ThenBy(t => t.I)) {
                            if (!assigned.Add(start)) {
                                continue;
                            }
                            var record = new Record { Chart = c, Level = level, Island = island++, Members = new List<Texel>() };
                            queue.Enqueue(start);
                            while (queue.Count > 0) {
                                Texel texel = queue.Dequeue();
                                record.Members.Add(texel);
                                for (int dy = -1; dy <= 1; dy++) {
                                    for (int dx = -1; dx <= 1; dx++) {
                                        if ((dx == 0 && dy == 0) || !texel.HasNeighbour(dx, dy)) {
                                            continue;
                                        }
                                        Texel next = chart.Grid[(texel.J + dy) * chart.Width + texel.I + dx];
                                        if (members.Contains(next) && assigned.Add(next)) {
                                            queue.Enqueue(next);
                                        }
                                    }
                                }
                            }
                            Texel first = record.Members[0];
                            (int tile, int x, int y) = TilePlace(chart, blocks, first.I, first.J);
                            record.Tile = tile;
                            record.X = x >> level;
                            record.Y = y >> level;
                            foreach (Texel member in record.Members) {
                                record.Area += member.Area;
                                record.Albedo += member.Albedo * member.Area;
                                record.Emission += member.Emission * member.Area;
                            }
                            record.Albedo /= record.Area;
                            record.Emission /= record.Area;
                            records.Add(record);
                        }
                    }
                }
            }
            if (records.Any(r => r.Island > 0xFF)) {
                throw new InvalidOperationException("A coarse texel splits into more than 256 islands.");
            }
            records.Sort((a, b) => {
                int c = (a.Level == 0 ? 0 : 1).CompareTo(b.Level == 0 ? 0 : 1);
                if (c != 0) return c;
                c = a.Tile.CompareTo(b.Tile);
                if (c != 0) return c;
                c = a.Level.CompareTo(b.Level);
                if (c != 0) return c;
                c = a.Y.CompareTo(b.Y);
                if (c != 0) return c;
                c = a.X.CompareTo(b.X);
                return c != 0 ? c : a.Island.CompareTo(b.Island);
            });
            for (int r = 0; r < records.Count; r++) {
                records[r].Index = r;
                foreach (Texel member in records[r].Members) {
                    member.Records[records[r].Level] = r;
                }
            }
            return records;
        }

        // The atlas of the light texture: each chart's 25 cm grid in a rect of its own with a gutter of Gutter pixels,
        // packed in shelves, tallest first. Charts closer than a texel in a mesh's own UV1 (a wall's two faces) then
        // never share pixels, so bilinear filtering never blends their light (Docs/baked-gi/design.md, Atlas).
        static Vector2Int PackAtlas(List<Chart> charts) {
            long area = 0;
            int widest = 1;
            foreach (Chart chart in charts) {
                area += (long)(chart.PixelWidth + 2 * Gutter) * (chart.PixelHeight + 2 * Gutter);
                widest = Mathf.Max(widest, chart.PixelWidth + 2 * Gutter);
            }
            int width = Mathf.Max(Mathf.NextPowerOfTwo(widest), Mathf.NextPowerOfTwo(Mathf.CeilToInt(Mathf.Sqrt(area * 1.2f))));
            int x = 0, y = 0, shelf = 0;
            foreach (Chart chart in charts.OrderByDescending(c => c.PixelHeight).ThenByDescending(c => c.PixelWidth)) {
                int w = chart.PixelWidth + 2 * Gutter, h = chart.PixelHeight + 2 * Gutter;
                if (x + w > width) {
                    x = 0;
                    y += shelf;
                    shelf = 0;
                }
                chart.AtlasX = x + Gutter;
                chart.AtlasY = y + Gutter;
                x += w;
                shelf = Mathf.Max(shelf, h);
            }
            int height = (Mathf.Max(1, y + shelf) + 3) / 4 * 4;
            // MaxAtlasSize also leaves a texel's pixel x a bit for RefinedTexel (BakedGiData.TexelPixels).
            if (width > MaxAtlasSize || height > MaxAtlasSize) {
                throw new InvalidOperationException($"The light texture would be {width} x {height}, more than {MaxAtlasSize}: " +
                    "make the volume smaller or its texels larger.");
            }
            return new Vector2Int(width, height);
        }

        /// <summary>The scales a refined chart's axis takes, finest last (Docs/baked-gi/design.md, Charts that run under a wall).</summary>
        static readonly int[] s_scales = { 2, 4, 8, 16, 32 };

        // The most pixels a refined chart may have along an axis, so a big chart's refinement cannot overrun the atlas.
        const int MaxChartPixels = MaxAtlasSize / 4;

        // Each chart's pixels per texel along x and y. A chart in which two valid texels side by side lie on different
        // sides of something standing on it (not neighbours, FindNeighbours) is refined along the axis they lie on, so the
        // shader's bilinear fetch, which blends a pixel's width either side of a boundary, blends across that thing only
        // over its hidden top: a pixel no wider than the hidden gap between the two sides (PairScale).
        // That is for walls between rooms, whose light differs. The scale is the whole chart's, so between texels that do not see two rooms
        // it is at most OneSpaceScale: the ground of Playground, 30 m across, was 1920 x 960 pixels for a shed's corner boards.
        static void ScaleCharts(List<Chart> charts, TriangleBvh bvh, bool padRoomSeams, BakedGiRoomFinder.Result rooms) {
            var tooThin = new System.Collections.Concurrent.ConcurrentBag<string>();
            Parallel.For(0, charts.Count, Parallelism, c => {
                Chart chart = charts[c];
                int scaleX = 1, scaleY = 1;
                int unresolved = 0;
                Vector3 where = Vector3.zero;
                foreach (Texel a in chart.Grid) {
                    if (a == null || !a.Valid) {
                        continue;
                    }
                    // Along x and y only: the fetch blends a pixel with those beside it along an axis, and a wall at an
                    // angle separates such pairs along both. Diagonal pairs across a wall along an axis would split the
                    // other axis for nothing.
                    foreach ((int dx, int dy) in new[] { (1, 0), (0, 1) }) {
                        int x = a.I + dx, y = a.J + dy;
                        if (x >= chart.Width || y >= chart.Height || a.HasNeighbour(dx, dy)) {
                            continue;
                        }
                        Texel b = chart.Grid[y * chart.Width + x];
                        if (b == null || !b.Valid) {
                            continue;
                        }
                        int scale = PairScale(chart, a, b, bvh, padRoomSeams, out bool enough);
                        if (scale > OneSpaceScale && InOneSpace(chart, a, b, bvh, rooms)) {
                            scale = OneSpaceScale;
                            enough = true;
                        }
                        if (!enough) {
                            unresolved++;
                            GridPoint(chart, new Vector2((a.I + b.I) * 0.5f + 0.5f, (a.J + b.J) * 0.5f + 0.5f), out where, out _, out _);
                        }
                        if (dx != 0) {
                            scaleX = Mathf.Max(scaleX, scale);
                        }
                        if (dy != 0) {
                            scaleY = Mathf.Max(scaleY, scale);
                        }
                    }
                }
                while (scaleX > 1 && chart.Width * scaleX > MaxChartPixels) {
                    scaleX /= 2;
                    unresolved++;
                }
                while (scaleY > 1 && chart.Height * scaleY > MaxChartPixels) {
                    scaleY /= 2;
                    unresolved++;
                }
                chart.ScaleX = scaleX;
                chart.ScaleY = scaleY;
                if (unresolved > 0) {
                    tooThin.Add($"chart {c} near {where.ToString("F2")} ({unresolved})");
                }
            });
            if (!tooThin.IsEmpty) {
                // Not an error: the light may blend across the wall there, over a stretch up to a pixel wide.
                Debug.LogWarning($"Baked GI: {tooThin.Count} chart(s) have a wall or board thinner than the finest refinement allows "
                    + $"({s_scales[s_scales.Length - 1]}x pixels per texel), so light may leak across it. Use smaller texels (more Levels or a smaller "
                    + "Coarsest Texel Size) or a thicker wall: " + string.Join("; ", tooThin.OrderBy(t => t).Take(8)) + (tooThin.Count > 8 ? "; ..." : "."));
            }
        }

        const int OneSpaceScale = 4;

        // Whether what parts two texels stands within one room, or outdoors, and is no door. A chart split at the rooms of an explicit
        // layout lies in one. Else the two may not see two rooms between them, nor be parted by a shut door alone. One in a nook too narrow
        // for the room finder, behind a chimney or under a ramp, sees none, and nobody in a room sees what light it gets.
        static bool InOneSpace(Chart chart, Texel a, Texel b, TriangleBvh bvh, BakedGiRoomFinder.Result rooms) {
            if (chart.Room >= 0) {
                return true;
            }
            if (rooms == null || NearestSeeEachOther(a, b, bvh)) {
                return false;
            }
            int space = -1;
            foreach (Texel texel in new[] { a, b }) {
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    foreach (int seen in SpacesSeen(texel.SamplePositions[s], texel.SampleNormals[s], bvh, rooms)) {
                        if (space >= 0 && seen != space) {
                            return false;
                        }
                        space = seen;
                    }
                }
            }
            return true;
        }

        // The rooms a point on a surface looks into: the one straight out. Nothing straight out, as at the foot of a wall, whose grid
        // cells it cuts: those at a slant, eight ways, for a corner.
        static IEnumerable<int> SpacesSeen(Vector3 p, Vector3 n, TriangleBvh bvh, BakedGiRoomFinder.Result rooms) {
            int ahead = SpaceSeen(p, n, bvh, rooms);
            if (ahead >= 0) {
                yield return ahead;
                yield break;
            }
            Vector3 side = Vector3.Cross(n, Mathf.Abs(n.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            Vector3 other = Vector3.Cross(n, side);
            foreach (Vector3 slant in new[] { side, -side, other, -other, side + other, side - other, other - side, -side - other }) {
                int seen = SpaceSeen(p, (n + slant.normalized).normalized, bvh, rooms);
                if (seen >= 0) {
                    yield return seen;
                }
            }
        }

        // The first open space a point sees one way, a room or outdoors; -1 for none. Looking stops at the first surface: through a
        // wall, the first open space may be outdoors.
        static int SpaceSeen(Vector3 p, Vector3 direction, TriangleBvh bvh, BakedGiRoomFinder.Result rooms) {
            float step = rooms.VoxelSize * 0.5f;
            float clear = bvh.Trace(p + direction * 0.001f, direction, 0f, step * 4f, out TriangleBvh.Hit hit)
                ? hit.T : float.PositiveInfinity;
            for (int k = 1; k <= 4 && step * k < clear; k++) {
                int room = BakedGiRoomFinder.RoomAt(rooms, p + direction * (step * k));
                if (room >= 0 && (rooms.Rooms[room].Exterior || !rooms.Rooms[room].Hidden)) {
                    return room;
                }
            }
            return -1;
        }

        // The scale two texels on different sides need: the hidden gap between them is the share of the points on the
        // line between their centres, a subsample apart, that no triangle covers or that lie buried; the coarsest scale
        // whose pixel fits in it, the finest when there is none, with <c>enough</c> false when the gap is measured but narrower than the finest pixel.
        static int PairScale(Chart chart, Texel a, Texel b, TriangleBvh bvh, bool padRoomSeams, out bool enough) {
            enough = true;
            const int steps = Supersampling * 2;
            var from = new Vector2(a.I + 0.5f, a.J + 0.5f);
            var to = new Vector2(b.I + 0.5f, b.J + 0.5f);
            int hidden = 0, run = 0, longestRun = 0;
            for (int k = 0; k < steps; k++) {
                Vector2 g = Vector2.Lerp(from, to, (k + 0.5f) / steps);
                if (!GridPoint(chart, g, out Vector3 p, out Vector3 n, out _) || IsBuried(p, n, bvh, (uint)(k * 7919 + a.I * 31 + a.J))) {
                    hidden++;
                    longestRun = Mathf.Max(longestRun, ++run);
                } else {
                    run = 0;
                }
            }
            // Padding extends either side into the wall. Two pixel widths let the ownership
            // boundary land on the pixel grid with a full interpolation footprint under the wall.
            float gap = padRoomSeams ? longestRun / (2f * steps) : hidden / (float)steps;
            foreach (int scale in s_scales) {
                if (1f / scale <= gap) {
                    return scale;
                }
            }
            // None fits: the finest, and the caller reports the wall as thinner than a pixel. A gap of nothing (a wall thinner
            // than a subsample, which the line did not hit) is not reported: it was never measured.
            enough = gap <= 0f;
            return s_scales[s_scales.Length - 1];
        }

        // The surface point at a place in a chart's grid: the subsample of the texel there covering it. False where no
        // triangle covers it.
        static bool GridPoint(Chart chart, Vector2 g, out Vector3 p, out Vector3 n, out Texel texel) {
            p = n = Vector3.zero;
            texel = null;
            int i = Mathf.FloorToInt(g.x), j = Mathf.FloorToInt(g.y);
            if (i < 0 || j < 0 || i >= chart.Width || j >= chart.Height) {
                return false;
            }
            texel = chart.Grid[j * chart.Width + i];
            if (texel == null) {
                return false;
            }
            int sx = Mathf.Clamp(Mathf.FloorToInt((g.x - i) * Supersampling), 0, Supersampling - 1);
            int sy = Mathf.Clamp(Mathf.FloorToInt((g.y - j) * Supersampling), 0, Supersampling - 1);
            Vector4 normal = texel.AoNormals[sy * Supersampling + sx];
            if (normal.w == 0f) {
                return false;
            }
            p = texel.AoPositions[sy * Supersampling + sx];
            n = normal;
            return true;
        }

        // Whether a point lies inside or under geometry: most of its rays hit back faces (as DropBuried decides).
        static bool IsBuried(Vector3 p, Vector3 n, TriangleBvh bvh, uint seed) {
            var rotation = new Vector2(Hash01(seed * 2u), Hash01(seed * 2u + 1u));
            Vector3 origin = OffsetRayOrigin(p, n);
            int back = 0;
            for (int r = 0; r < ClassifyRays; r++) {
                if (bvh.Trace(origin, CosineDirection(r, ClassifyRays, rotation, n), 0f, MaxRayDistance, out TriangleBvh.Hit hit) && hit.BackFace) {
                    back++;
                }
            }
            return back > ClassifyRays * MaxBackFaceShare;
        }

        // Whether a point on a surface sees a texel just above it: its nearest sample point.
        static bool SeesTexel(Vector3 p, Vector3 n, Texel texel, TriangleBvh bvh) {
            int nearest = 0;
            float best = float.MaxValue;
            for (int s = 0; s < texel.SamplePositions.Count; s++) {
                float d = (texel.SamplePositions[s] - p).sqrMagnitude;
                if (d < best) {
                    best = d;
                    nearest = s;
                }
            }
            return SeeEachOther(p, n, texel.SamplePositions[nearest], texel.SampleNormals[nearest], bvh);
        }

        /// <summary>A pixel of a refined chart: where it is, the texel it belongs to, and the texels its light blends.</summary>
        internal sealed class RefinedPixel {
            public int Chart;
            /// <summary>Its place relative to its chart's first pixel past the gutter, so negative in the gutter.</summary>
            public int X;
            public int Y;
            public Texel Owner;
            public readonly Texel[] Taps = new Texel[4];
            public readonly float[] Weights = new float[4];
        }

        // The pixels of the refined charts, gutters included (Docs/baked-gi/design.md, Charts that run under a wall). A pixel whose
        // point is open belongs to the texel there if it sees that texel just above the surface, else to the nearest
        // neighbouring texel it sees: a texel straddling a wall keeps one side, and the pixels on its other side belong
        // to the texel beside them. Its light is the texels around its centre interpolated bilinearly, as the shader's
        // fetch would at a pixel per texel, among its own texel and that texel's neighbours (FindNeighbours) only. A
        // pixel that is buried, covered by nothing or in the gutter copies the nearest pixel that belongs to a texel, in
        // a straight line, as padding does.
        static List<RefinedPixel> RefinePixels(List<Chart> charts, TriangleBvh bvh, TriangleBvh shut) {
            var all = new List<RefinedPixel>();
            for (int c = 0; c < charts.Count; c++) {
                Chart chart = charts[c];
                if (!chart.Refined) {
                    continue;
                }
                int w = chart.PixelWidth + 2 * Gutter, h = chart.PixelHeight + 2 * Gutter;
                var pixels = new RefinedPixel[w * h];
                int chartIndex = c;
                Parallel.For(0, w * h, Parallelism, p => {
                    int x = p % w - Gutter, y = p / w - Gutter;
                    if (x < 0 || y < 0 || x >= chart.PixelWidth || y >= chart.PixelHeight) {
                        return;
                    }
                    var g = new Vector2((x + 0.5f) / chart.ScaleX, (y + 0.5f) / chart.ScaleY);
                    if (!GridPoint(chart, g, out Vector3 point, out Vector3 normal, out Texel cell)
                        || IsBuried(point, normal, bvh, unchecked((uint)p * 2654435761u + (uint)chartIndex))) {
                        return;
                    }
                    Texel owner = null;
                    if (cell.Valid && SeesTexel(point, normal, cell, shut)) {
                        owner = cell;
                    } else {
                        float best = float.MaxValue;
                        for (int dy = -1; dy <= 1; dy++) {
                            for (int dx = -1; dx <= 1; dx++) {
                                int i = cell.I + dx, j = cell.J + dy;
                                if ((dx == 0 && dy == 0) || i < 0 || j < 0 || i >= chart.Width || j >= chart.Height) {
                                    continue;
                                }
                                Texel other = chart.Grid[j * chart.Width + i];
                                if (other == null || !other.Valid) {
                                    continue;
                                }
                                float d = other.SamplePositions.Min(s => (s - point).sqrMagnitude);
                                if (d < best && SeesTexel(point, normal, other, shut)) {
                                    best = d;
                                    owner = other;
                                }
                            }
                        }
                    }
                    if (owner == null) {
                        return;
                    }
                    var pixel = new RefinedPixel { Chart = chartIndex, X = x, Y = y, Owner = owner };
                    Taps(chart, pixel, g);
                    pixels[p] = pixel;
                });

                // The rest copy the nearest pixel that belongs to a texel, in a straight line (as Padding).
                var nearest = new int[w * h];
                var distance = Enumerable.Repeat(int.MaxValue, w * h).ToArray();
                var queue = new Queue<int>();
                for (int p = 0; p < w * h; p++) {
                    if (pixels[p] != null) {
                        nearest[p] = p;
                        distance[p] = 0;
                        queue.Enqueue(p);
                    }
                }
                var source = new int[w * h];
                Array.Fill(source, -1);
                while (queue.Count > 0) {
                    int pixel = queue.Dequeue();
                    int x = pixel % w, y = pixel / w, from = nearest[pixel];
                    for (int dy = -1; dy <= 1; dy++) {
                        for (int dx = -1; dx <= 1; dx++) {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || pixels[ny * w + nx] != null) {
                                continue;
                            }
                            // In metres, not pixels: a refined chart splits its pixels more along one axis than the other (4 x 8), and
                            // counted in pixels the corner under two walls took the exterior pixel 3 pixels of 12 cm away over
                            // the interior one 5 of 6 cm away, which bilinear filtering showed as a bright speck in the room's corner.
                            int sx = nx - from % w, sy = ny - from / w, d = sx * sx * chart.ScaleY * chart.ScaleY + sy * sy * chart.ScaleX * chart.ScaleX;
                            if (d < distance[ny * w + nx]) {
                                distance[ny * w + nx] = d;
                                nearest[ny * w + nx] = from;
                                source[ny * w + nx] = from;
                                queue.Enqueue(ny * w + nx);
                            }
                        }
                    }
                }
                for (int p = 0; p < w * h; p++) {
                    RefinedPixel pixel = pixels[p];
                    if (pixel == null) {
                        if (source[p] >= 0) {
                            RefinedPixel from = pixels[source[p]];
                            pixel = new RefinedPixel { Chart = c, X = p % w - Gutter, Y = p / w - Gutter, Owner = from.Owner };
                            Array.Copy(from.Taps, pixel.Taps, 4);
                            Array.Copy(from.Weights, pixel.Weights, 4);
                        } else {
                            // No pixel of the chart belongs to a texel, so there is none to copy. Left out, the pixel is
                            // never written and shows black: in The Cabin's playground a log's underside, a strip 4.6 cm
                            // high in one row of 25 cm texels, whose sample points all lay on the strip below it in the
                            // seam between two logs, out of sight of every point on the strip itself. It takes the
                            // nearest valid texel of its chart instead.
                            Texel nearestTexel = NearestValidTexel(chart, new Vector2((p % w - Gutter + 0.5f) / chart.ScaleX, (p / w - Gutter + 0.5f) / chart.ScaleY));
                            if (nearestTexel == null) {
                                continue;
                            }
                            pixel = new RefinedPixel { Chart = c, X = p % w - Gutter, Y = p / w - Gutter, Owner = nearestTexel };
                            pixel.Taps[0] = nearestTexel;
                            pixel.Weights[0] = 1f;
                        }
                    }
                    all.Add(pixel);
                }
            }
            return all;
        }

        // The valid texel of a chart whose cell centre is nearest g (in its grid), or null when it has none.
        static Texel NearestValidTexel(Chart chart, Vector2 g) {
            Texel best = null;
            float bestDistance = float.MaxValue;
            foreach (Texel texel in chart.Grid) {
                if (texel == null || !texel.Valid) {
                    continue;
                }
                float d = (new Vector2(texel.I + 0.5f, texel.J + 0.5f) - g).sqrMagnitude;
                if (d < bestDistance) {
                    bestDistance = d;
                    best = texel;
                }
            }
            return best;
        }

        // A pixel's taps: the four texels around its centre g (in its chart's grid) with bilinear weights, keeping its
        // owner and the owner's neighbours (FindNeighbours) and weighing them up; its owner alone if none is left.
        static void Taps(Chart chart, RefinedPixel pixel, Vector2 g) {
            Vector2 b = g - new Vector2(0.5f, 0.5f);
            int i0 = Mathf.FloorToInt(b.x), j0 = Mathf.FloorToInt(b.y);
            float fx = b.x - i0, fy = b.y - j0, total = 0f;
            Texel owner = pixel.Owner;
            for (int k = 0; k < 4; k++) {
                int i = i0 + (k & 1), j = j0 + (k >> 1);
                float weight = ((k & 1) != 0 ? fx : 1f - fx) * ((k >> 1) != 0 ? fy : 1f - fy);
                if (i < 0 || j < 0 || i >= chart.Width || j >= chart.Height || weight <= 0f) {
                    continue;
                }
                Texel texel = chart.Grid[j * chart.Width + i];
                int dx = i - owner.I, dy = j - owner.J;
                bool same = texel == owner
                    || (texel != null && texel.Valid && Mathf.Abs(dx) <= 1 && Mathf.Abs(dy) <= 1 && owner.HasNeighbour(dx, dy));
                if (!same) {
                    continue;
                }
                pixel.Taps[k] = texel;
                pixel.Weights[k] = weight;
                total += weight;
            }
            if (total <= 0f) {
                Array.Clear(pixel.Taps, 0, 4);
                Array.Clear(pixel.Weights, 0, 4);
                pixel.Taps[0] = owner;
                pixel.Weights[0] = 1f;
                return;
            }
            for (int k = 0; k < 4; k++) {
                pixel.Weights[k] /= total;
            }
        }


        // The refined pixels as BakedGiData.Refined: the pixel, four texels (NoRecord for none) and their weights in bytes
        // summing to 255.
        static uint[] PackRefined(List<RefinedPixel> pixels, List<Chart> charts) {
            var packed = new uint[pixels.Count * BakedGiData.RefinedStride];
            for (int p = 0; p < pixels.Count; p++) {
                RefinedPixel pixel = pixels[p];
                Chart chart = charts[pixel.Chart];
                int at = p * BakedGiData.RefinedStride;
                packed[at] = (uint)(chart.AtlasX + pixel.X) | ((uint)(chart.AtlasY + pixel.Y) << 16);
                var bytes = new int[4];
                int sum = 0, largest = 0;
                for (int k = 0; k < 4; k++) {
                    packed[at + 1 + k] = pixel.Taps[k] != null ? (uint)pixel.Taps[k].Records[0] : unchecked((uint)BakedGiData.NoRecord);
                    bytes[k] = pixel.Taps[k] != null ? Mathf.RoundToInt(pixel.Weights[k] * 255f) : 0;
                    sum += bytes[k];
                    if (bytes[k] > bytes[largest]) {
                        largest = k;
                    }
                }
                bytes[largest] += 255 - sum;
                packed[at + 5] = (uint)bytes[0] | ((uint)bytes[1] << 8) | ((uint)bytes[2] << 16) | ((uint)bytes[3] << 24);
            }
            return packed;
        }

        // Per pixel of a refined chart's rect, the texel it belongs to, for the rays that hit there (BakedGiData.HitTexels).
        static void AddHitTexels(BakedGiData data, List<RefinedPixel> pixels, List<Chart> charts) {
            var starts = new int[charts.Count];
            int count = 0;
            for (int c = 0; c < charts.Count; c++) {
                starts[c] = charts[c].Refined ? count : BakedGiData.NoRecord;
                count += charts[c].Refined ? charts[c].PixelWidth * charts[c].PixelHeight : 0;
            }
            if (count == 0) {
                return;
            }
            var texels = new int[count];
            Array.Fill(texels, BakedGiData.NoRecord);
            foreach (RefinedPixel pixel in pixels) {
                Chart chart = charts[pixel.Chart];
                if (pixel.X >= 0 && pixel.Y >= 0 && pixel.X < chart.PixelWidth && pixel.Y < chart.PixelHeight) {
                    texels[starts[pixel.Chart] + pixel.Y * chart.PixelWidth + pixel.X] = pixel.Owner.Records[0];
                }
            }
            data.HitStarts = starts;
            data.HitTexels = texels;
        }

        // The room probes' sites (Docs/baked-gi/design.md, Rooms): a few points spread through each room's empty space, from
        // which the bake's rays read the room's light for the moving objects in it. There is no grid of probes: a room has
        // its sites, and the exterior (the last room) has its own.
        static void AddRoomSites(BakedGiData data, BakedGiRoomFinder.Result rooms) {
            Vector3Int dims = rooms.Dims;
            int roomCount = rooms.Rooms.Count;
            var counts = new int[roomCount];
            foreach (int label in rooms.Labels) {
                if (label >= 0) {
                    counts[label]++;
                }
            }
            // At most about 2,048 candidates a room: every few voxels of a large one.
            var strides = counts.Select(c => Mathf.Max(1, c / 2048)).ToArray();
            var seen = new int[roomCount];
            var candidates = new List<Vector3>[roomCount];
            for (int i = 0; i < roomCount; i++) {
                candidates[i] = new List<Vector3>();
            }
            for (int i = 0; i < rooms.Labels.Length; i++) {
                int label = rooms.Labels[i];
                if (label < 0 || seen[label]++ % strides[label] != 0) {
                    continue;
                }
                var voxel = new Vector3(i % dims.x, i / dims.x % dims.y, i / (dims.x * dims.y));
                candidates[label].Add(rooms.Origin + (voxel + new Vector3(0.5f, 0.5f, 0.5f)) * rooms.VoxelSize);
            }
            var positions = new List<Vector3>();
            for (int r = 0; r < roomCount; r++) {
                if (rooms.Rooms[r].Hidden || candidates[r].Count == 0) {
                    continue;
                }
                // Farthest point sampling from the candidate nearest the middle of the room's box.
                List<Vector3> pool = candidates[r];
                Vector3 centre = rooms.Rooms[r].Box.center;
                int first = 0;
                for (int i = 1; i < pool.Count; i++) {
                    if ((pool[i] - centre).sqrMagnitude < (pool[first] - centre).sqrMagnitude) {
                        first = i;
                    }
                }
                var chosen = new List<Vector3> { pool[first] };
                var nearest = pool.Select(p => (p - pool[first]).sqrMagnitude).ToArray();
                while (chosen.Count < RoomSitesPerRoom && chosen.Count < pool.Count) {
                    int best = 0;
                    for (int i = 1; i < pool.Count; i++) {
                        if (nearest[i] > nearest[best]) {
                            best = i;
                        }
                    }
                    chosen.Add(pool[best]);
                    for (int i = 0; i < pool.Count; i++) {
                        nearest[i] = Mathf.Min(nearest[i], (pool[i] - pool[best]).sqrMagnitude);
                    }
                }
                positions.AddRange(chosen);
            }
            data.ProbePositions = positions.ToArray();
        }

        // The hierarchy the GPU traces (GpuBvh), over every static triangle, and per triangle in its order the chart it
        // lies in and its vertices' places in that chart's grid, so a hit finds its texel.
        static void AddHierarchy(BakedGiData data, List<Vector3> vertices, List<int> indices, List<(int receiver, int a, int b, int c)> owners,
            List<Receiver> receivers, List<Chart> charts) {
            (uint[] nodes, Vector4[] triangles, int[] order) = GpuBvh.Build(vertices, indices);
            data.BvhNodes = nodes;
            data.BvhTriangles = triangles;
            data.TriangleChart = new int[order.Length];
            data.TriangleGrid = new Vector2[order.Length * 3];
            for (int i = 0; i < order.Length; i++) {
                (int receiver, int a, int b, int c) = owners[order[i]];
                int chart = receiver < 0 ? BakedGiData.NoRecord : receivers[receiver].VertexChart[a];
                data.TriangleChart[i] = chart;
                if (chart < 0) {
                    continue;
                }
                Chart owner = charts[chart];
                Vector2[] uv1 = receivers[receiver].Uv1;
                data.TriangleGrid[i * 3] = Vector2.Scale(uv1[a] - owner.UvMin, owner.Density);
                data.TriangleGrid[i * 3 + 1] = Vector2.Scale(uv1[b] - owner.UvMin, owner.Density);
                data.TriangleGrid[i * 3 + 2] = Vector2.Scale(uv1[c] - owner.UvMin, owner.Density);
            }
        }

        // The chart a triangle lies in (NoRecord for an occluder), and its vertices' places in that chart's 25 cm grid.
        static (int chart, Vector2 a, Vector2 b, Vector2 c) TriangleHit((int receiver, int a, int b, int c) owner, List<Receiver> receivers,
            List<Chart> charts) {
            int chart = owner.receiver < 0 ? BakedGiData.NoRecord : receivers[owner.receiver].VertexChart[owner.a];
            if (chart < 0) {
                return (chart, Vector2.zero, Vector2.zero, Vector2.zero);
            }
            Chart c = charts[chart];
            Vector2[] uv1 = receivers[owner.receiver].Uv1;
            return (chart, Vector2.Scale(uv1[owner.a] - c.UvMin, c.Density), Vector2.Scale(uv1[owner.b] - c.UvMin, c.Density),
                Vector2.Scale(uv1[owner.c] - c.UvMin, c.Density));
        }

        // Drops the texels that face only cavities (Docs/baked-gi/design.md, Cells): space nothing visible looks into, such as the
        // inside of a hollow shell or the underside of terrain. A texel's sample points look a little way along their
        // normals; one that sees a cavity and never a room or the exterior is dropped as a buried texel is: no record, no
        // rays, its pixels copying a neighbour's. One whose points see only solid keeps what it had. Returns the count.
        static int DropHidden(List<Texel> texels, BakedGiRoomFinder.Result rooms) {
            float step = rooms.VoxelSize * 0.5f;
            int dropped = 0;
            foreach (Texel texel in texels) {
                if (!texel.Valid) {
                    continue;
                }
                int hidden = 0, seen = 0;
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    for (int k = 1; k <= 4; k++) {
                        int room = BakedGiRoomFinder.RoomAt(rooms, texel.SamplePositions[s] + texel.SampleNormals[s] * (step * k));
                        if (room < 0) {
                            continue;
                        }
                        if (rooms.Rooms[room].Hidden) {
                            hidden++;
                        } else {
                            seen++;
                        }
                        break;
                    }
                }
                if (hidden > 0 && seen == 0) {
                    texel.SamplePositions.Clear();
                    texel.SampleNormals.Clear();
                    texel.Valid = false;
                    dropped++;
                }
            }
            return dropped;
        }

        static (Plane, Vector3)[] Doorways(BakedGiVolume volume) {
            var doorways = new (Plane, Vector3)[volume.RoomDoorwayCount];
            for (int i = 0; i < doorways.Length; i++) {
                if (!volume.TryGetRoomDoorway(i, out Plane plane, out Vector3 inside)) {
                    throw new InvalidOperationException($"Room doorway {i} has no Outward direction.");
                }
                doorways[i] = (plane, inside);
            }
            return doorways;
        }
        // The game's grid of rooms: the room finder's own labels over the volume's box, at its voxel size, doorways and all.
        // A solid voxel takes the nearest room, to half a metre, so each side of a wall between rooms belongs to the room it faces.
        static void BuildRoomGrid(BakedGiData data, BakedGiRoomFinder.Result rooms, int[] cellOfRoom, Bounds box) {
            float spacing = rooms.VoxelSize;
            var dims = new Vector3Int(Mathf.Max(1, Mathf.CeilToInt(box.size.x / spacing)),
                Mathf.Max(1, Mathf.CeilToInt(box.size.y / spacing)), Mathf.Max(1, Mathf.CeilToInt(box.size.z / spacing)));
            var grid = new byte[dims.x * dims.y * dims.z];
            for (int i = 0; i < grid.Length; i++) {
                var voxel = new Vector3Int(i % dims.x, i / dims.x % dims.y, i / (dims.x * dims.y));
                int room = BakedGiRoomFinder.RoomAt(rooms, box.min + (voxel + new Vector3(0.5f, 0.5f, 0.5f)) * spacing);
                grid[i] = room < 0 || rooms.Rooms[room].Hidden ? BakedGiData.RoomSolid
                    : rooms.Rooms[room].Exterior ? BakedGiData.RoomOutside
                    : cellOfRoom[room] < BakedGiData.RoomOutside ? (byte)cellOfRoom[room] : BakedGiData.RoomSolid;
            }
            var steps = new[] { -1, 1, -dims.x, dims.x, -dims.x * dims.y, dims.x * dims.y };
            // The rooms fill first and the outdoors what they do not reach: an object that dips into an outer wall stays in its room.
            foreach (bool outdoors in new[] { false, true }) {
                var front = new List<int>();
                for (int i = 0; i < grid.Length; i++) {
                    if (grid[i] != BakedGiData.RoomSolid && (grid[i] == BakedGiData.RoomOutside) == outdoors) front.Add(i);
                }
                for (int ring = Mathf.CeilToInt(0.5f / spacing); ring > 0 && front.Count > 0; ring--) {
                    var next = new List<int>();
                    foreach (int from in front) {
                        for (int s = 0; s < steps.Length; s++) {
                            int to = from + steps[s];
                            // Not across the grid's edge: a step along x stays in its row, along y in its slice.
                            if (to < 0 || to >= grid.Length || s < 2 && to / dims.x != from / dims.x
                                || s is 2 or 3 && to / (dims.x * dims.y) != from / (dims.x * dims.y)
                                || grid[to] != BakedGiData.RoomSolid) continue;
                            grid[to] = grid[from];
                            next.Add(to);
                        }
                    }
                    front = next;
                }
            }
            data.RoomGridOrigin = box.min;
            data.RoomGridDims = dims;
            data.RoomGridSpacing = spacing;
            data.RoomGrid = grid;
        }


        // A doorway plane splits the cells it joins: the cell that a point of this cell belongs to, by its side. -1 is
        // outside; a doorway that leads there takes nothing from it.
        static int DoorSide(BakedGiData data, int cell, Vector3 point) {
            if (cell < 0) return cell;
            foreach (BakedGiData.Doorway doorway in data.Doorways) {
                float side = Vector3.Dot(doorway.Plane, point) + doorway.Plane.w;
                if (cell == doorway.Cell && side > 0f) return doorway.OtherCell;
                if (cell == doorway.OtherCell && side < 0f) return doorway.Cell;
            }
            return cell;
        }


        // Cells (Docs/baked-gi/design.md, Cells): the rooms the room finder sees in the build's own triangles, each a cell with a
        // hierarchy of only the triangles bordering its space, appended after the whole scene's; and per texel, the cell
        // its sample points look into. A ray traces its texel's cell first and the whole scene when it misses there,
        // having left the room through an opening. Only rooms are cells (not the exterior, nor cavities).
        static void AddCells(BakedGiData data, Work work, List<Receiver> receivers, List<Chart> charts, TriangleBvh bvh) {
            Vector3[] vertices = work.Vertices.ToArray();
            int[] indices = work.Indices.ToArray();
            BakedGiRoomFinder.Result rooms = work.Rooms;
            var cellOfRoom = new int[rooms.Rooms.Count];
            var cells = new List<int>();
            for (int r = 0; r < rooms.Rooms.Count; r++) {
                // Rooms only: the exterior is no cell (its triangles are most of a town's, so its hierarchy would be the
                // scene's again for nothing; its texels trace the whole scene), nor is a cavity.
                cellOfRoom[r] = rooms.Rooms[r].Hidden || rooms.Rooms[r].Exterior ? -1 : cells.Count;
                if (cellOfRoom[r] >= 0) {
                    cells.Add(r);
                }
            }
            if (cells.Count == 0) {
                return;
            }

            data.Layout = work.Layout;
            data.Doorways = new BakedGiData.Doorway[work.RoomOpenings.Length];
            for (int i = 0; i < data.Doorways.Length; i++) {
                if (work.Layout != null) {
                    var link = work.Layout.Portals[i];
                    Vector3 direction = link.Outward;
                    data.Doorways[i] = new BakedGiData.Doorway {
                        Cell = link.From, OtherCell = link.To == work.Layout.Exterior ? -1 : link.To,
                        Plane = new Vector4(direction.x, direction.y, direction.z, -Vector3.Dot(direction, link.Bounds.center)),
                    };
                    continue;
                }
                (Plane plane, Vector3 inside) = work.RoomDoorways[i];
                int room = BakedGiRoomFinder.RoomAt(rooms, inside);
                int behind = room >= 0 ? cellOfRoom[room] : -1;
                if (behind < 0 || plane.GetDistanceToPoint(inside) >= 0f) {
                    throw new InvalidOperationException($"Room doorway {i}'s inside point must lie in an interior room behind its plane. " +
                        "Set its Point, Outward and Inside on the volume, or remove it if no door there changes the lighting at runtime.");
                }
                // The room beyond: the first free space out from the plane that is not the inside room. None, or the
                // exterior, leaves -1.
                int other = -1;
                Vector3 foot = plane.ClosestPointOnPlane(inside);
                for (int k = 1; k <= 8; k++) {
                    int beyond = BakedGiRoomFinder.RoomAt(rooms, foot + plane.normal * (0.25f * k));
                    if (beyond < 0 || cellOfRoom[beyond] == behind) continue;
                    other = cellOfRoom[beyond];
                    break;
                }
                Vector3 n = plane.normal;
                data.Doorways[i] = new BakedGiData.Doorway { Cell = behind, OtherCell = other, Plane = new Vector4(n.x, n.y, n.z, plane.distance) };
            }

            // A texel's cell: the room its sample points look into, a little way along their normals, by majority.
            data.TexelCell = new int[data.TexelCount];
            var votes = new int[cells.Count];
            var seesOutside = new bool[data.TexelCount];
            for (int texel = 0; texel < data.TexelCount; texel++) {
                Array.Clear(votes, 0, votes.Length);
                for (int s = 0; s < data.TexelSampleCount[texel]; s++) {
                    Vector3 p = data.SamplePositions[texel * BakedGiData.MaxSamplePoints + s];
                    Vector3 n = data.SampleNormals[texel * BakedGiData.MaxSamplePoints + s];
                    foreach (int room in SpacesSeen(p, n, bvh, rooms)) {
                        int cell = work.Layout == null ? DoorSide(data, cellOfRoom[room], p) : cellOfRoom[room];
                        if (cell >= 0) votes[cell]++;
                        else seesOutside[texel] = true;
                    }
                }
                int best = BakedGiData.NoRecord;
                for (int c = 0; c < cells.Count; c++) {
                    if (votes[c] > 0 && (best < 0 || votes[c] > votes[best])) {
                        best = c;
                    }
                }
                data.TexelCell[texel] = best;
            }

            // A probe's cell: the room it stands in.
            data.ProbeCell = new int[data.ProbePositions.Length];
            for (int p = 0; p < data.ProbePositions.Length; p++) {
                int room = BakedGiRoomFinder.RoomAt(rooms, data.ProbePositions[p]);
                data.ProbeCell[p] = room >= 0 ? cellOfRoom[room] : BakedGiData.NoRecord;
            }

            // The coarse grid of cells, for a light's cell at runtime: over the volume's box, at least 0.5 m apart, a
            // point gets a cell only when every empty voxel around it belongs to that cell's room. Beside a wall, in a
            // doorway or in no room it gets none, and a light there traces the whole scene: never a wrong cell.
            float spacing = Mathf.Max(0.5f, rooms.VoxelSize);
            Vector3 gridMin = work.Box.min;
            var gridDims = new Vector3Int(Mathf.Max(1, Mathf.CeilToInt(work.Box.size.x / spacing)),
                Mathf.Max(1, Mathf.CeilToInt(work.Box.size.y / spacing)), Mathf.Max(1, Mathf.CeilToInt(work.Box.size.z / spacing)));
            var grid = new ushort[gridDims.x * gridDims.y * gridDims.z];
            const ushort unseen = BakedGiData.RoomExterior;
            for (int i = 0; i < grid.Length; i++) {
                grid[i] = unseen;
            }
            Vector3Int fine = rooms.Dims;
            for (int z = 0; z < fine.z; z++) {
                for (int y = 0; y < fine.y; y++) {
                    for (int x = 0; x < fine.x; x++) {
                        int label = rooms.Labels[x + fine.x * (y + fine.y * z)];
                        if (label == -1) {
                            continue; // solid: geometry is in every cell around it
                        }
                        int cell = label >= 0 ? cellOfRoom[label] : -1;
                        // Every grid point within a fine voxel of this one: a light beside a wall sits in a voxel the wall
                        // makes solid, and the empty voxel next to it must still count for the grid point holding it.
                        Vector3 centre = rooms.Origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * rooms.VoxelSize;
                        Vector3 lo = (centre - Vector3.one * rooms.VoxelSize - gridMin) / spacing;
                        Vector3 hi = (centre + Vector3.one * rooms.VoxelSize - gridMin) / spacing;
                        for (int gz = Mathf.Max(0, Mathf.FloorToInt(lo.z)); gz <= Mathf.Min(gridDims.z - 1, Mathf.FloorToInt(hi.z)); gz++) {
                            for (int gy = Mathf.Max(0, Mathf.FloorToInt(lo.y)); gy <= Mathf.Min(gridDims.y - 1, Mathf.FloorToInt(hi.y)); gy++) {
                                for (int gx = Mathf.Max(0, Mathf.FloorToInt(lo.x)); gx <= Mathf.Min(gridDims.x - 1, Mathf.FloorToInt(hi.x)); gx++) {
                                    int at = gx + gridDims.x * (gy + gridDims.y * gz);
                                    ushort was = grid[at];
                                    grid[at] = cell < 0 ? BakedGiData.NoCell : was == unseen ? (ushort)cell : was == cell ? was : BakedGiData.NoCell;
                                }
                            }
                        }
                    }
                }
            }
            for (int i = 0; i < grid.Length; i++) {
                if (grid[i] == unseen) {
                    grid[i] = BakedGiData.NoCell;
                }
            }
            data.CellGridOrigin = gridMin;
            data.CellGridSpacing = spacing;
            data.CellGridDims = gridDims;
            data.CellGrid = grid;
            BuildRoomGrid(data, rooms, cellOfRoom, work.Box);

            // Which room's light each texel follows, the exterior's being the one no door dims (Docs/baked-gi/design.md, Rooms):
            // the stated room whose box it is in or on; else the room it sees; else outdoors if it sees that; else, seeing
            // neither, as under a rack, the found room whose box holds it.
            if (work.Layout != null) {
                data.ChartRooms = charts.Select(c => c.Room).ToArray();
                data.AssignChartRooms();
                for (int t = 0; t < data.TexelCount; t++)
                    if (data.TexelCell[t] != data.ChartRooms[data.RecordChart[t]]) data.TexelCell[t] = BakedGiData.NoRecord;
            } else if (work.BuildRoomShading) {
                var stated = new List<(Bounds box, int cell)>();
                foreach ((Bounds box, string name) in work.StatedRooms) {
                    int room = rooms.Rooms.FindIndex(r => r.Stated && r.Name == name);
                    Bounds spared = box;
                    spared.Expand(0.02f);
                    if (room >= 0 && cellOfRoom[room] >= 0) stated.Add((spared, cellOfRoom[room]));
                }
                // For the rooms not stated, whose own boxes are their shape. The finder's end at whole voxels, short of the
                // surfaces by one at most. The smallest first.
                var found = new List<(Bounds box, int cell)>();
                foreach (int room in Enumerable.Range(0, rooms.Rooms.Count).Where(r => cellOfRoom[r] >= 0 && !rooms.Rooms[r].Stated)
                             .OrderBy(r => rooms.Rooms[r].Volume)) {
                    Bounds spared = rooms.Rooms[room].Box;
                    spared.Expand(rooms.VoxelSize * 2.02f);
                    found.Add((spared, cellOfRoom[room]));
                }

                int Holding(List<(Bounds box, int cell)> boxes, int texel) {
                    for (int s = 0; s < data.TexelSampleCount[texel]; s++) {
                        Vector3 p = data.SamplePositions[texel * BakedGiData.MaxSamplePoints + s];
                        foreach ((Bounds box, int cell) in boxes) {
                            if (box.Contains(p) && DoorSide(data, cell, p) == cell) return cell;
                        }
                    }
                    return -1;
                }

                data.RoomSurfaceIds = new ushort[data.TexelCount];
                for (int texel = 0; texel < data.TexelCount; texel++) {
                    int cell = Holding(stated, texel);
                    if (cell >= 0 && cell != data.TexelCell[texel]) {
                        // Another room's cell is wrong, and in none its rays trace the whole scene.
                        data.TexelCell[texel] = BakedGiData.NoRecord;
                    }
                    if (cell < 0) cell = data.TexelCell[texel];
                    if (cell < 0 && !seesOutside[texel]) cell = Holding(found, texel);
                    data.RoomSurfaceIds[texel] = cell >= 0 ? (ushort)(cell + 1) : BakedGiData.RoomExterior;
                }
            }

            // Each cell's hierarchy, over the triangles bordering its room, appended: its skip links and leaves' first
            // triangles moved past what is already there, its triangles copied with their charts and grid places.
            List<int>[] roomTriangles = BakedGiRoomFinder.TriangleRooms(rooms, vertices, indices);
            data.SceneNodeCount = data.BvhNodes.Length / 8;
            data.SceneTriangleCount = data.BvhTriangles.Length / 3;
            var nodes = new List<uint>(data.BvhNodes);
            var triangles = new List<Vector4>(data.BvhTriangles);
            var triangleChart = new List<int>(data.TriangleChart);
            var triangleGrid = new List<Vector2>(data.TriangleGrid);
            data.CellNames = new string[cells.Count];
            data.CellBoxes = new Vector3[cells.Count * 2];
            data.CellNodes = new uint[cells.Count * 2];
            for (int c = 0; c < cells.Count; c++) {
                BakedGiRoomFinder.Room room = rooms.Rooms[cells[c]];
                data.CellNames[c] = room.Name;
                data.CellBoxes[c * 2] = room.Box.min;
                data.CellBoxes[c * 2 + 1] = room.Box.max;
                var subset = new List<int>();
                List<int> originals = roomTriangles[cells[c]];
                foreach (int t in originals) {
                    subset.Add(indices[t * 3]);
                    subset.Add(indices[t * 3 + 1]);
                    subset.Add(indices[t * 3 + 2]);
                }
                (uint[] cellNodes, Vector4[] cellTriangles, int[] order) = GpuBvh.Build(vertices, subset);
                uint nodeStart = (uint)(nodes.Count / 8), triangleStart = (uint)(triangles.Count / 3);
                for (int i = 0; i < cellNodes.Length; i += 8) {
                    cellNodes[i + 3] += nodeStart;
                    uint leaf = cellNodes[i + 7];
                    if (leaf != 0u) {
                        cellNodes[i + 7] = (((leaf >> 3) + triangleStart) << 3) | (leaf & 7u);
                    }
                }
                nodes.AddRange(cellNodes);
                triangles.AddRange(cellTriangles);
                foreach (int i in order) {
                    (int chart, Vector2 a, Vector2 b, Vector2 cc) = TriangleHit(work.Owners[originals[i]], receivers, charts);
                    triangleChart.Add(chart);
                    triangleGrid.Add(a);
                    triangleGrid.Add(b);
                    triangleGrid.Add(cc);
                }
                data.CellNodes[c * 2] = nodeStart;
                data.CellNodes[c * 2 + 1] = nodeStart + (uint)(cellNodes.Length / 8);
            }
            data.BvhNodes = nodes.ToArray();
            data.BvhTriangles = triangles.ToArray();
            data.TriangleChart = triangleChart.ToArray();
            data.TriangleGrid = triangleGrid.ToArray();
        }
        static BakedGiData Fill(float texelSize, List<Chart> charts, List<int> blocks, List<Receiver> receivers, List<Record> records, int tileCount, Vector2Int atlas, TriangleBvh bvh,
                (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] openings) {
            int texelCount = records.Count(r => r.Level == 0);
            var data = new BakedGiData {
                TexelSize = texelSize,
                AtlasWidth = atlas.x,
                AtlasHeight = atlas.y,
                TileCount = tileCount,
                TexelCount = texelCount,
                RecordCount = records.Count,
                RecordPlace = new uint[records.Count],
                RecordTile = new int[records.Count],
                RecordChart = new int[records.Count],
                RecordParent = new int[records.Count],
                RecordAlbedo = new uint[records.Count * 2],
                RecordEmission = new uint[records.Count * 2],
                RecordArea = new float[records.Count],
                TexelPixels = new uint[texelCount],
                TexelCells = new uint[texelCount],
                TexelSampleCount = new byte[texelCount],
                SamplePositions = new Vector3[texelCount * BakedGiData.MaxSamplePoints],
                SampleNormals = new Vector3[texelCount * BakedGiData.MaxSamplePoints],
                TileTexels = Enumerable.Repeat(BakedGiData.NoRecord, tileCount * BakedGiData.TexelsPerTile).ToArray(),
            };
            foreach (Record record in records) {
                int r = record.Index;
                data.RecordPlace[r] = BakedGiData.Place(record.X, record.Y, record.Level, record.Island, record.Flags);
                data.RecordTile[r] = record.Tile;
                data.RecordChart[r] = record.Chart;
                Texel any = record.Members[0];
                data.RecordParent[r] = record.Level + 1 < BakedGiData.Levels ? any.Records[record.Level + 1] : BakedGiData.NoRecord;
                BakedGiData.PackHalf3(data.RecordAlbedo, r, record.Albedo);
                BakedGiData.PackHalf3(data.RecordEmission, r, record.Emission);
                data.RecordArea[r] = record.Area;
                if (record.Level != 0) {
                    continue;
                }
                Texel texel = record.Texel;
                Chart chart = charts[texel.Chart];
                data.TexelPixels[r] = (uint)(chart.AtlasX + texel.I * chart.ScaleX) | ((uint)(chart.AtlasY + texel.J * chart.ScaleY) << 16)
                    | (chart.Refined ? BakedGiData.RefinedTexel : 0u);
                data.TexelCells[r] = (uint)texel.I | ((uint)texel.J << 16);
                data.TexelSampleCount[r] = (byte)texel.SamplePositions.Count;
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    data.SamplePositions[r * BakedGiData.MaxSamplePoints + s] = texel.SamplePositions[s];
                    data.SampleNormals[r * BakedGiData.MaxSamplePoints + s] = texel.SampleNormals[s];
                }
                data.TileTexels[record.Tile * BakedGiData.TexelsPerTile + record.Y * BakedGiData.TileSide + record.X] = r;
            }
            data.Charts = charts.Select(c => new BakedGiData.Chart {
                Receiver = c.Receiver, UvMin = c.UvMin, Density = c.Density, Width = c.Width, Height = c.Height, TopLevel = c.TopLevel,
                FirstBlock = c.FirstBlock, BlocksX = c.BlocksX, AtlasX = c.AtlasX, AtlasY = c.AtlasY, ScaleX = c.ScaleX, ScaleY = c.ScaleY,
            }).ToArray();
            data.ReceiverUv = receivers.Select(receiver => {
                var uvs = new Vector2[receiver.Uv1.Length];
                for (int v = 0; v < uvs.Length; v++) {
                    int c = receiver.VertexChart[v];
                    if (c < 0) {
                        continue;
                    }
                    Chart chart = charts[c];
                    Vector2 cell = Vector2.Scale(receiver.Uv1[v] - chart.UvMin, chart.Density);
                    uvs[v] = new Vector2((chart.AtlasX + cell.x * chart.ScaleX) / atlas.x, (chart.AtlasY + cell.y * chart.ScaleY) / atlas.y);
                }
                return uvs;
            }).ToArray();
            data.Blocks = blocks.ToArray();
            data.RecordNeighbours = CoarseNeighbours(charts, records, data.TexelCount);
            data.Padding = Padding(charts, receivers, texelSize, bvh, openings);
            return data;
        }

        // Per coarse record, the records of the eight cells around it at its level that lie on its own side of anything
        // standing on the surface: two records are neighbours when some texel of one and some texel of the other are
        // neighbours at 25 cm (FindNeighbours: their sample points see each other just above the surface). Compose
        // interpolates a coarse level between them, so the light comes in gradients rather than blocks, and never across
        // the foot of a wall.
        static int[] CoarseNeighbours(List<Chart> charts, List<Record> records, int texelCount) {
            int coarse = records.Count - texelCount;
            int[] neighbours = Enumerable.Repeat(BakedGiData.NoRecord, coarse * 9).ToArray();
            for (int r = texelCount; r < records.Count; r++) {
                neighbours[(r - texelCount) * 9 + 4] = r;
            }
            for (int t = 0; t < texelCount; t++) {
                Texel texel = records[t].Texel;
                Chart chart = charts[texel.Chart];
                for (int dy = -1; dy <= 1; dy++) {
                    for (int dx = -1; dx <= 1; dx++) {
                        if ((dx == 0 && dy == 0) || !texel.HasNeighbour(dx, dy)) {
                            continue;
                        }
                        Texel other = chart.Grid[(texel.J + dy) * chart.Width + texel.I + dx];
                        for (int level = 1; level <= chart.TopLevel; level++) {
                            int a = texel.Records[level], b = other.Records[level];
                            int cx = ((texel.I + dx) >> level) - (texel.I >> level), cy = ((texel.J + dy) >> level) - (texel.J >> level);
                            if (a < 0 || b < 0 || a == b || (cx == 0 && cy == 0)) {
                                continue;
                            }
                            neighbours[(a - texelCount) * 9 + (cy + 1) * 3 + cx + 1] = b;
                        }
                    }
                }
            }
            return neighbours;
        }

        static readonly (int dx, int dy)[] SeamDirections = { (-1, 0), (1, 0), (0, -1), (0, 1) };

        // Finds, for a texel at the edge of its chart's grid, the texel across the seam: one of another chart whose centre
        // lies where the next texel of the grid would. Either on the same plane, and seeing the edge texel just above the
        // surface (so not through a wall, and not past a corner: a perpendicular surface is not on the same plane); or of a
        // chart that the mesh runs on into smoothly (a sphere, a rounded edge), however the surface curves. Never through
        // one of the volume's doorways: its door is not in the build, and closed, a floor running on through the opening
        // would carry one room's light into the other.
        sealed class SeamFinder {
            readonly Dictionary<Vector3Int, List<Texel>> _cells = new Dictionary<Vector3Int, List<Texel>>();
            readonly float _texelSize;
            readonly TriangleBvh _bvh;
            readonly List<Chart> _charts;
            readonly List<Receiver> _receivers;
            // The pairs of charts that the mesh runs on between smoothly, each in both orders.
            readonly HashSet<(int, int)> _joined = new HashSet<(int, int)>();

            readonly (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] _openings;

            public SeamFinder(List<Chart> charts, List<Receiver> receivers, float texelSize, TriangleBvh bvh,
                    (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] openings) {
                _openings = openings;
                _charts = charts;
                _receivers = receivers;
                _texelSize = texelSize;
                _bvh = bvh;
                foreach (Receiver receiver in receivers) {
                    FindJoined(receiver);
                }
                foreach (Chart chart in charts) {
                    foreach (Texel texel in chart.Grid) {
                        if (texel != null && texel.Valid) {
                            Vector3Int key = Key(Centre(texel));
                            if (!_cells.TryGetValue(key, out List<Texel> list)) {
                                _cells[key] = list = new List<Texel>();
                            }
                            list.Add(texel);
                        }
                    }
                }
            }

            Vector3Int Key(Vector3 p) => new Vector3Int(Mathf.FloorToInt(p.x / _texelSize), Mathf.FloorToInt(p.y / _texelSize), Mathf.FloorToInt(p.z / _texelSize));

            // Whether the line between two texels passes through a doorway's opening, its frame and floor included, or comes
            // within a wall's thickness of it: the door stands somewhere in that depth, wherever the doorway's plane is marked,
            // and a threshold piece under it is lit by the room on one side of the door only.
            bool ThroughDoorway(Vector3 a, Vector3 b) {
                const float margin = 0.05f, depth = 0.15f;
                foreach ((Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) in _openings) {
                    Vector3 normal = Vector3.Cross(right, up);
                    float from = Vector3.Dot(a - bottom, normal), to = Vector3.Dot(b - bottom, normal);
                    if (Mathf.Min(from, to) > depth || Mathf.Max(from, to) < -depth) {
                        continue;
                    }
                    // The line's point nearest to the plane.
                    Vector3 nearest = (from > 0f) != (to > 0f) ? Vector3.Lerp(a, b, from / (from - to)) : Mathf.Abs(from) < Mathf.Abs(to) ? a : b;
                    Vector3 offset = nearest - bottom;
                    float height = Vector3.Dot(offset, up);
                    if (height >= -margin && height <= size.y + margin && Mathf.Abs(Vector3.Dot(offset, right)) <= 0.5f * size.x + margin) {
                        return true;
                    }
                }
                return false;
            }

            // Charts split along a smooth part of a mesh have a vertex each at the same place with the same normal; along
            // a hard edge the normals differ.
            void FindJoined(Receiver receiver) {
                var at = new Dictionary<(Vector3Int, Vector3Int), List<int>>();
                for (int v = 0; v < receiver.Positions.Length; v++) {
                    int chart = receiver.VertexChart[v];
                    if (chart < 0) {
                        continue;
                    }
                    var key = (Vector3Int.RoundToInt(receiver.Positions[v] * 10000f), Vector3Int.RoundToInt(receiver.Normals[v] * 100f));
                    if (!at.TryGetValue(key, out List<int> others)) {
                        at[key] = others = new List<int>();
                    }
                    foreach (int other in others) {
                        if (other != chart) {
                            _joined.Add((chart, other));
                            _joined.Add((other, chart));
                        }
                    }
                    others.Add(chart);
                }
            }

            static Vector3 Centre(Texel texel) {
                Vector3 sum = Vector3.zero;
                foreach (Vector3 p in texel.SamplePositions) {
                    sum += p;
                }
                return sum / Mathf.Max(1, texel.SamplePositions.Count);
            }

            static Vector3 NormalOf(Texel texel) {
                Vector3 sum = Vector3.zero;
                foreach (Vector3 n in texel.SampleNormals) {
                    sum += n;
                }
                return sum.normalized;
            }

            /// <summary>The texel across the seam from <paramref name="texel"/> in direction (dx, dy) of its chart's grid, or null.</summary>
            public Texel Across(Chart chart, Texel texel, int dx, int dy) => AcrossPlane(chart, texel, dx, dy) ?? AcrossCurve(chart, texel, dx, dy);

            /// <summary>
            /// The texel for the gutter pixel diagonally past the chart's corner texel, or null to keep the chart's own. Every
            /// chart meeting at the corner must read the same there: with one neighbour, its texel; where four texels meet, the
            /// diagonal one; where three charts meet (a corner of a sphere's), one of the three that all of them pick.
            /// </summary>
            public Texel Corner(Chart chart, Texel texel, int dx, int dy) {
                Texel x = Across(chart, texel, dx, 0), y = Across(chart, texel, 0, dy);
                if (x == null || y == null || x == y) {
                    return x ?? y;
                }
                Vector3 centre = Centre(texel);
                Vector3 expected = Centre(x) + Centre(y) - centre;
                Texel best = null;
                float bestDistance = 0.35f * (Centre(x) - centre).magnitude;
                Vector3Int at = Key(expected);
                for (int i = -1; i <= 1; i++) {
                    for (int j = -1; j <= 1; j++) {
                        for (int k = -1; k <= 1; k++) {
                            if (!_cells.TryGetValue(at + new Vector3Int(i, j, k), out List<Texel> list)) {
                                continue;
                            }
                            foreach (Texel other in list) {
                                float distance = (Centre(other) - expected).magnitude;
                                if (distance < bestDistance && other != x && other != y && other.Chart != texel.Chart
                                        && Vector3.Dot(NormalOf(other), NormalOf(x)) >= 0.5f && !ThroughDoorway(centre, Centre(other))
                                        && (_joined.Contains((x.Chart, other.Chart)) || NearestSeeEachOther(x, other, _bvh))) {
                                    best = other;
                                    bestDistance = distance;
                                }
                            }
                        }
                    }
                }
                if (best != null) {
                    return best;
                }
                Texel first = x.Records[0] < y.Records[0] ? x : y;
                return first.Records[0] < texel.Records[0] ? first : texel;
            }

            Texel AcrossPlane(Chart chart, Texel texel, int dx, int dy) {
                // The step of the grid in the world, from the texel opposite: the chart's own spacing there.
                int bx = texel.I - dx, by = texel.J - dy;
                if (bx < 0 || by < 0 || bx >= chart.Width || by >= chart.Height) {
                    return null;
                }
                Texel behind = chart.Grid[by * chart.Width + bx];
                if (behind == null || !behind.Valid) {
                    return null;
                }
                Vector3 centre = Centre(texel), normal = NormalOf(texel);
                Vector3 step = centre - Centre(behind);
                if (step.magnitude < 0.5f * _texelSize || step.magnitude > 1.5f * _texelSize) {
                    return null;
                }
                Vector3 expected = centre + step;
                Texel best = null;
                float bestDistance = 0.7f * _texelSize;
                Vector3Int at = Key(expected);
                for (int x = -1; x <= 1; x++) {
                    for (int y = -1; y <= 1; y++) {
                        for (int z = -1; z <= 1; z++) {
                            if (!_cells.TryGetValue(at + new Vector3Int(x, y, z), out List<Texel> list)) {
                                continue;
                            }
                            foreach (Texel other in list) {
                                if (other.Chart == texel.Chart) {
                                    continue;
                                }
                                Vector3 offset = Centre(other) - expected;
                                if (Vector3.Dot(NormalOf(other), normal) < 0.98f || Mathf.Abs(Vector3.Dot(offset, normal)) > 0.15f * _texelSize || offset.magnitude >= bestDistance) {
                                    continue;
                                }
                                if (!ThroughDoorway(centre, Centre(other)) && NearestSeeEachOther(texel, other, _bvh)) {
                                    best = other;
                                    bestDistance = offset.magnitude;
                                }
                            }
                        }
                    }
                }
                return best;
            }

            // The texel of a smoothly joined chart nearest to where the next one of this chart's grid would be. No line of
            // sight is asked for: on a convex surface the line between two texels runs inside it.
            Texel AcrossCurve(Chart chart, Texel texel, int dx, int dy) {
                Vector3 centre = Centre(texel), normal = NormalOf(texel);
                if (!TryGetGridStep(chart, centre, dx, dy, out Vector3 step)) {
                    return null;
                }
                Vector3 expected = centre + step;
                Texel best = null;
                float bestDistance = 0.75f * step.magnitude;
                Vector3Int at = Key(expected);
                for (int x = -1; x <= 1; x++) {
                    for (int y = -1; y <= 1; y++) {
                        for (int z = -1; z <= 1; z++) {
                            if (!_cells.TryGetValue(at + new Vector3Int(x, y, z), out List<Texel> list)) {
                                continue;
                            }
                            foreach (Texel other in list) {
                                float distance = (Centre(other) - expected).magnitude;
                                if (distance < bestDistance && _joined.Contains((texel.Chart, other.Chart)) && Vector3.Dot(NormalOf(other), normal) >= 0.5f
                                        && !ThroughDoorway(centre, Centre(other))) {
                                    best = other;
                                    bestDistance = distance;
                                }
                            }
                        }
                    }
                }
                return best;
            }

            // How far the surface moves from one texel of the grid to the next in direction (dx, dy), from the chart's
            // triangle nearest to the texel: a chart a single texel wide has no neighbour of its own to tell.
            bool TryGetGridStep(Chart chart, Vector3 centre, int dx, int dy, out Vector3 step) {
                Receiver receiver = _receivers[chart.Receiver];
                step = Vector3.zero;
                float nearest = float.MaxValue;
                foreach (int t in chart.Triangles) {
                    int a = receiver.Triangles[t * 3], b = receiver.Triangles[t * 3 + 1], c = receiver.Triangles[t * 3 + 2];
                    Vector3 pa = receiver.Positions[a], pb = receiver.Positions[b], pc = receiver.Positions[c];
                    float distance = ((pa + pb + pc) / 3f - centre).sqrMagnitude;
                    Vector2 ub = receiver.Uv1[b] - receiver.Uv1[a], uc = receiver.Uv1[c] - receiver.Uv1[a];
                    float determinant = ub.x * uc.y - uc.x * ub.y;
                    if (distance >= nearest || Mathf.Abs(determinant) < 1e-12f) {
                        continue;
                    }
                    nearest = distance;
                    Vector3 alongU = ((pb - pa) * uc.y - (pc - pa) * ub.y) / determinant;
                    Vector3 alongV = ((pc - pa) * ub.x - (pb - pa) * uc.x) / determinant;
                    step = alongU * (dx / chart.Density.x) + alongV * (dy / chart.Density.y);
                }
                return step.sqrMagnitude > 0f;
            }
        }

        // The padding: every pixel of a chart's rect, gutter included, that holds no valid texel copies the nearest one
        // of its own chart, the nearest in a straight line, so bilinear filtering at the chart's edges and over its
        // buried texels reads its own light. A chart without a valid texel stays black. A refined chart's pixels are all
        // RefinePixels'.
        static uint[] Padding(List<Chart> charts, List<Receiver> receivers, float texelSize, TriangleBvh bvh,
                (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size)[] openings) {
            var padding = new List<uint>();
            var seam = new SeamFinder(charts, receivers, texelSize, bvh, openings);
            foreach (Chart chart in charts) {
                if (chart.Refined) {
                    continue;
                }
                int w = chart.Width + 2 * Gutter, h = chart.Height + 2 * Gutter;
                var source = Enumerable.Repeat(-1, w * h).ToArray();
                var own = new bool[w * h];
                var queue = new Queue<int>();
                for (int j = 0; j < chart.Height; j++) {
                    for (int i = 0; i < chart.Width; i++) {
                        Texel texel = chart.Grid[j * chart.Width + i];
                        if (texel == null || !texel.Valid) {
                            continue;
                        }
                        int pixel = (j + Gutter) * w + i + Gutter;
                        source[pixel] = texel.Records[0];
                        own[pixel] = true;
                        queue.Enqueue(pixel);
                    }
                }
                // Each pixel takes the source nearest to it in a straight line, found by passing sources to neighbours while
                // they come nearer than what a pixel has: a pixel past the chart's edge takes the texel straight in from it,
                // not one diagonally beside it. By steps alone (whichever source reached it first), the gutter pixel at the
                // foot of a wall in a room's corner took the texel on the wall's other side, the bright room's, and bilinear
                // filtering showed it in the dark room's corner.
                var nearest = new int[w * h];
                var distance = Enumerable.Repeat(int.MaxValue, w * h).ToArray();
                foreach (int pixel in queue) {
                    nearest[pixel] = pixel;
                    distance[pixel] = 0;
                }
                while (queue.Count > 0) {
                    int pixel = queue.Dequeue();
                    int x = pixel % w, y = pixel / w, from = nearest[pixel];
                    for (int dy = -1; dy <= 1; dy++) {
                        for (int dx = -1; dx <= 1; dx++) {
                            int nx = x + dx, ny = y + dy;
                            if (nx < 0 || ny < 0 || nx >= w || ny >= h || own[ny * w + nx]) {
                                continue;
                            }
                            int sx = nx - from % w, sy = ny - from / w, d = sx * sx + sy * sy;
                            if (d < distance[ny * w + nx]) {
                                distance[ny * w + nx] = d;
                                nearest[ny * w + nx] = from;
                                source[ny * w + nx] = source[from];
                                queue.Enqueue(ny * w + nx);
                            }
                        }
                    }
                }
                // Where the chart ends against another chart's coplanar edge (a wall in several pieces, a sill beside the wall
                // above it), or where a smooth surface is split between charts (a sphere), the first gutter pixel copies the texel across the seam, not its own edge texel: bilinear
                // filtering then runs on from one chart into the next, as it does within a chart. Without it each chart's light
                // is held flat out to the seam, and a gradient shows as a step there.
                for (int j = 0; j < chart.Height; j++) {
                    for (int i = 0; i < chart.Width; i++) {
                        Texel texel = chart.Grid[j * chart.Width + i];
                        if (texel == null || !texel.Valid) {
                            continue;
                        }
                        foreach ((int dx, int dy) in SeamDirections) {
                            int gx = i + dx + Gutter, gy = j + dy + Gutter;
                            if (own[gy * w + gx] || (i + dx >= 0 && i + dx < chart.Width && j + dy >= 0 && j + dy < chart.Height)) {
                                continue;
                            }
                            Texel across = seam.Across(chart, texel, dx, dy);
                            if (across != null && charts[across.Chart].Room == chart.Room) {
                                source[gy * w + gx] = across.Records[0];
                            }
                        }
                        // The chart's own corners, diagonally past a corner texel.
                        for (int dy = -1; dy <= 1; dy += 2) {
                            for (int dx = -1; dx <= 1; dx += 2) {
                                if ((i + dx >= 0 && i + dx < chart.Width) || (j + dy >= 0 && j + dy < chart.Height)) {
                                    continue;
                                }
                                Texel across = seam.Corner(chart, texel, dx, dy);
                                if (across != null && charts[across.Chart].Room == chart.Room) {
                                    source[(j + dy + Gutter) * w + i + dx + Gutter] = across.Records[0];
                                }
                            }
                        }
                    }
                }
                for (int p = 0; p < w * h; p++) {
                    if (own[p] || source[p] < 0) {
                        continue;
                    }
                    int ax = chart.AtlasX - Gutter + p % w, ay = chart.AtlasY - Gutter + p / w;
                    padding.Add((uint)ax | ((uint)ay << 16));
                    padding.Add((uint)source[p]);
                }
            }
            return padding.ToArray();
        }

        /// <summary>
        /// A ray's origin moved off its surface along the normal by a few units in the last place of its coordinates,
        /// not by a fixed distance: a fixed one either hits its own surface or, large enough not to, starts beyond a
        /// 2 cm wall (Wächter and Binder, "A Fast and Robust Method for Avoiding Self-Intersection", Ray Tracing Gems,
        /// chapter 6).
        /// </summary>
        internal static Vector3 OffsetRayOrigin(Vector3 p, Vector3 n) {
            const float origin = 1f / 32f;
            const float floatScale = 1f / 65536f;
            const float intScale = 256f;
            return new Vector3(Offset(p.x, n.x), Offset(p.y, n.y), Offset(p.z, n.z));

            static float Offset(float p, float n) {
                int ofi = (int)(intScale * n);
                float pi = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(p) + (p < 0f ? -ofi : ofi));
                return Mathf.Abs(p) < origin ? p + floatScale * n : pi;
            }
        }

        static float Hash01(uint x) {
            x ^= x >> 16;
            x *= 0x7FEB352Du;
            x ^= x >> 15;
            x *= 0x846CA68Bu;
            x ^= x >> 16;
            return (x >> 8) * (1f / 16777216f);
        }

        static Vector3 CosineDirection(int r, int n, Vector2 rotation, Vector3 normal) {
            float u1 = Frac((r + 0.5f) / n + rotation.x);
            float u2 = Frac(RadicalInverse((uint)r) + rotation.y);
            float radius = Mathf.Sqrt(u1);
            float angle = 2f * Mathf.PI * u2;
            Vector3 tangent = Mathf.Abs(normal.y) < 0.99f
                ? Vector3.Normalize(Vector3.Cross(Vector3.up, normal))
                : Vector3.Normalize(new Vector3(1f, 0f, 0f) - normal * normal.x);
            Vector3 bitangent = Vector3.Cross(normal, tangent);
            return (tangent * (radius * Mathf.Cos(angle)) + bitangent * (radius * Mathf.Sin(angle)) + normal * Mathf.Sqrt(Mathf.Max(0f, 1f - u1))).normalized;
        }

        static float Frac(float value) => value - Mathf.Floor(value);

        static float RadicalInverse(uint bits) {
            bits = (bits << 16) | (bits >> 16);
            bits = ((bits & 0x55555555u) << 1) | ((bits & 0xAAAAAAAAu) >> 1);
            bits = ((bits & 0x33333333u) << 2) | ((bits & 0xCCCCCCCCu) >> 2);
            bits = ((bits & 0x0F0F0F0Fu) << 4) | ((bits & 0xF0F0F0F0u) >> 4);
            bits = ((bits & 0x00FF00FFu) << 8) | ((bits & 0xFF00FF00u) >> 8);
            return bits * 2.3283064365386963e-10f;
        }

        static bool Barycentric(Vector2 p, Vector2 a, Vector2 b, Vector2 c, out float wa, out float wb, out float wc) {
            float area = (b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y);
            wb = ((p.x - a.x) * (c.y - a.y) - (c.x - a.x) * (p.y - a.y)) / area;
            wc = ((b.x - a.x) * (p.y - a.y) - (p.x - a.x) * (b.y - a.y)) / area;
            wa = 1f - wb - wc;
            return wa >= 0f && wb >= 0f && wc >= 0f;
        }

        internal static bool IsTransparent(Material material) =>
            material != null && (material.renderQueue >= (int)RenderQueue.Transparent - 500
                || (material.HasProperty("_Surface") && material.GetFloat("_Surface") > 0.5f));

        // A material's albedo: its base colour times its base map's mean colour, linear, clamped below 1 so light bouncing
        // back and forth fades out. One colour per material: a texel takes the texture's mean, not the texels it covers,
        // which the Meta pass would give (Docs/baked-gi/design.md, Load). The base colour alone was not enough: The Cabin's
        // materials are white with dark textures (logs, floorboards, books), and bounced as near-white surfaces, at 0.95
        // a bounce instead of a fifth or less, which lit the room several times brighter than it renders.
        internal static Color Albedo(Material material) {
            Color colour = material == null ? Color.gray
                : material.HasProperty("_BaseColor") ? material.GetColor("_BaseColor")
                : material.HasProperty("_Color") ? material.GetColor("_Color")
                : Color.gray;
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            if (linear) {
                colour = colour.linear;
            }
            Texture map = material == null ? null
                : material.HasProperty("_BaseMap") ? material.GetTexture("_BaseMap")
                : material.HasProperty("_MainTex") ? material.GetTexture("_MainTex")
                : null;
            if (map != null) {
                colour *= TextureMean(map);
            }
            return new Color(Mathf.Min(colour.r, MaxAlbedo), Mathf.Min(colour.g, MaxAlbedo), Mathf.Min(colour.b, MaxAlbedo), 1f);
        }

        // Each texture's mean colour, kept while the texture is unchanged: the inspector hashes the materials on every
        // repaint to tell whether the build is out of date (Inputs).
        static readonly Dictionary<Texture, (uint updateCount, Color mean)> s_textureMeans = new Dictionary<Texture, (uint, Color)>();

        // A 2D texture's mean colour, as the shader samples it (linear in a linear project): drawn into 16 x 16 pixels, the
        // GPU picking the mip that fits, then averaged. Textures are usually compressed and not readable on the CPU, so
        // the GPU reads them. Other shapes count as white.
        static Color TextureMean(Texture texture) {
            if (texture.dimension != TextureDimension.Tex2D) {
                return Color.white;
            }
            if (s_textureMeans.TryGetValue(texture, out var cached) && cached.updateCount == texture.updateCount) {
                return cached.mean;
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
            s_textureMeans[texture] = (texture.updateCount, mean);
            return mean;
        }

        static Color Emission(Material material) {
            if (material == null || !material.IsKeywordEnabled("_EMISSION") || !material.HasProperty("_EmissionColor")) {
                return Color.black;
            }
            Color colour = material.GetColor("_EmissionColor");
            return QualitySettings.activeColorSpace == ColorSpace.Linear ? colour.linear : colour;
        }

        // Next to the scene, in a folder named after it, as Unity keeps its own lighting data.
        static TextAsset Write(BakedGiVolume volume, string scenePath, BakedGiData data) {
            string folder = Path.Combine(Path.GetDirectoryName(scenePath), Path.GetFileNameWithoutExtension(scenePath)).Replace('\\', '/');
            if (!AssetDatabase.IsValidFolder(folder)) {
                AssetDatabase.CreateFolder(Path.GetDirectoryName(folder).Replace('\\', '/'), Path.GetFileName(folder));
            }
            string path = $"{folder}/{volume.name}.bakedgi.bytes";
            File.WriteAllBytes(Path.GetFullPath(path), data.ToBytes());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            return AssetDatabase.LoadAssetAtPath<TextAsset>(path);
        }
    }
}
