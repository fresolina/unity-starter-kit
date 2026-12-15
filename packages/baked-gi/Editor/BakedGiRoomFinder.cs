using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Unity.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// Finds the rooms in a volume's static geometry, and the openings between them and to the outside (Docs/baked-gi/design.md,
    /// Rooms): an analysis, which changes nothing the light uses. The empty space is voxelised, each empty voxel gets its
    /// distance to the nearest solid one, and a watershed grows a region from each room's middle (a local maximum of the
    /// distance) down towards the walls. Where two regions meet through a passage much narrower than the smaller of them
    /// (a doorway, a window) they stay apart and the passage is an opening; where they meet nearly as wide as they are (an
    /// open-plan room, the space either side of a table) they merge. Space connected to the volume's boundary is the
    /// exterior. Runs on a worker thread after reading the meshes on the main thread.
    /// </summary>
    // Editor-only: a room search runs from EditorApplication.update and its results are kept for the inspector, not play state.
    [NoAutoStaticsCleanup]
    public static class BakedGiRoomFinder {
        /// <summary>The finest voxel, in metres; coarser when the volume would need more than <see cref="MaxVoxels"/>.</summary>
        public const float FinestVoxel = 0.1f;
        public const int MaxVoxels = 8 * 1024 * 1024;
        /// <summary>A region whose middle is nearer than this to geometry is no room: the inside of a hollow wall, a nook.</summary>
        public const float MinRoomRadius = 0.5f;
        /// <summary>Two regions meeting through a passage at least this share of the smaller one's radius wide are one room.</summary>
        public const float MergeRatio = 0.6f;
        /// <summary>Space nearer than this to geometry (in metres, at least 1.5 voxels) is a passage: assigned to rooms, never joining them.</summary>
        public const float MinPassage = 0.15f;
        /// <summary>
        /// A room needs this share of the surface around it facing into it, else it is a cavity: rooms measured 92 % to 100 %
        /// (Rooms, the cabin, Sponza's gallery) and Synty Western's interiors 72 % to 87 %; Sponza's hollow shell 55 %, the
        /// space under its floor 18 %, and the space under Synty's terrain 21 % to 52 %.
        /// </summary>
        public const float MinFacing = 0.65f;
        /// <summary>A room smaller than a closet, in cubic metres, joins the region it shares the most faces with.</summary>
        public const float MinRoomVolume = 4f;

        /// <summary>A room or the exterior: its voxels' bounds, volume and the radius of its widest point.</summary>
        public sealed class Room {
            public string Name;
            public bool Exterior;
            public Bounds Box;
            public float Volume;
            public float Radius;
            /// <summary>Its voxels' share of its box: 1 for a box-shaped room, less for an L-shaped one.</summary>
            public float Fill;
            /// <summary>
            /// A cavity: enclosed, but most of the surface around it faces away from it (the inside of a hollow wall, the
            /// space under a floor), so nothing visible looks into it. No cell is needed for it.
            /// </summary>
            public bool Hidden;
            /// <summary>The share of the surface around it that faces into it.</summary>
            public float Facing;
            /// <summary>Stated by the scene (<see cref="BakedGiRoom"/>) rather than found.</summary>
            public bool Stated;
        }

        /// <summary>Where two rooms, or a room and the exterior, meet through empty space: the faces between their voxels.</summary>
        public sealed class Opening {
            public int A;
            public int B;
            public Bounds Box;
            public Vector3 Centre;
            public float Area;
        }

        public sealed class Result {
            public float VoxelSize;
            public Vector3Int Dims;
            public int Triangles;
            public double Seconds;
            public readonly List<Room> Rooms = new List<Room>();
            public readonly List<Opening> Openings = new List<Opening>();
            /// <summary>Per voxel (x fastest), its room's index in <see cref="Rooms"/>, -1 for solid and -2 for a void.</summary>
            public int[] Labels;
            public Vector3 Origin;
            public string Error;
        }

        sealed class Job {
            public BakedGiVolume Volume;
            public Task<Result> Task;
            public Stopwatch Clock;
            public Action<Result> Done;
        }

        static Job s_job;
        static readonly Dictionary<BakedGiVolume, Result> s_results = new Dictionary<BakedGiVolume, Result>();

        public static bool Running => s_job != null;
        public static BakedGiVolume RunningVolume => s_job?.Volume;

        /// <summary>A volume's last result, or null.</summary>
        public static Result ResultOf(BakedGiVolume volume) => volume != null && s_results.TryGetValue(volume, out Result r) ? r : null;

        /// <summary>Every volume with a result, for the Scene view.</summary>
        internal static IEnumerable<KeyValuePair<BakedGiVolume, Result>> Results => s_results;

        /// <summary>
        /// Starts finding a volume's rooms in the background. Reads the meshes first, on the main thread.
        /// <paramref name="done"/> is given the result on the main thread, unless the search failed.
        /// </summary>
        public static void Start(BakedGiVolume volume, Action<Result> done = null) {
            if (s_job != null) {
                throw new InvalidOperationException("Rooms are already being found.");
            }
            var clock = Stopwatch.StartNew();
            (Vector3[] vertices, int[] indices) = Triangles(volume);
            Bounds box = volume.Bounds;
            List<(Vector3, string)> names = Names(volume);
            BakedGiLayout layout = BakedGiAuthoring.Capture(volume);
            List<(Bounds, string)> stated = Stated(volume);
            s_job = new Job { Volume = volume, Clock = clock, Done = done, Task = Task.Run(() => {
                Result found = Find(box, vertices, indices, stated, layout);
                if (layout == null) Rename(found, names);
                return found;
            }) };
            EditorApplication.update += Tick;
        }

        /// <summary>Finds the rooms at once: for tests.</summary>
        public static Result FindNow(BakedGiVolume volume) {
            var clock = Stopwatch.StartNew();
            (Vector3[] vertices, int[] indices) = Triangles(volume);
            var layout = BakedGiAuthoring.Capture(volume);
            Result result = Find(volume.Bounds, vertices, indices, Stated(volume), layout);
            if (layout == null) Rename(result, Names(volume));
            result.Seconds = clock.Elapsed.TotalSeconds;
            s_results[volume] = result;
            return result;
        }

        static void Tick() {
            Job job = s_job;
            if (job == null || !job.Task.IsCompleted) {
                return;
            }
            EditorApplication.update -= Tick;
            s_job = null;
            Result result = job.Task.IsFaulted ? new Result { Error = job.Task.Exception?.GetBaseException().Message } : job.Task.Result;
            result.Seconds = job.Clock.Elapsed.TotalSeconds;
            if (job.Volume != null) {
                s_results[job.Volume] = result;
                if (result.Error != null) {
                    Debug.LogError($"Finding the rooms of {job.Volume.name} failed: {result.Error}", job.Volume);
                } else {
                    Debug.Log(Summary(job.Volume, result), job.Volume);
                    job.Done?.Invoke(result);
                }
            }
            SceneView.RepaintAll();
        }

        public static string Summary(BakedGiVolume volume, Result r) {
            int rooms = r.Rooms.Count(x => !x.Exterior && !x.Hidden), cavities = r.Rooms.Count(x => x.Hidden), outside = r.Rooms.Count(x => x.Exterior);
            return $"Rooms of {(volume != null ? volume.name : "the volume")}: {rooms} room{(rooms == 1 ? "" : "s")}, {outside} exterior, {cavities} hidden {(cavities == 1 ? "cavity" : "cavities")}, " +
                $"{r.Openings.Count} opening{(r.Openings.Count == 1 ? "" : "s")}; {r.Triangles:N0} triangles in {r.Dims.x} x {r.Dims.y} x {r.Dims.z} " +
                $"voxels of {r.VoxelSize * 100f:F0} cm, in {r.Seconds:F1} s.";
        }

        // The volume's static triangles in world space, as the build takes them (transparent submeshes left out).
        static (Vector3[] vertices, int[] indices) Triangles(BakedGiVolume volume) {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            foreach (MeshRenderer renderer in BakedGiBuilder.StaticRenderers(volume)) {
                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                Material[] materials = renderer.sharedMaterials;
                using Mesh.MeshDataArray meshData = Mesh.AcquireReadOnlyMeshData(mesh);
                Mesh.MeshData md = meshData[0];
                var local = new NativeArray<Vector3>(md.vertexCount, Allocator.Temp);
                md.GetVertices(local);
                Matrix4x4 toWorld = renderer.localToWorldMatrix;
                int baseVertex = vertices.Count;
                for (int v = 0; v < local.Length; v++) {
                    vertices.Add(toWorld.MultiplyPoint3x4(local[v]));
                }
                local.Dispose();
                for (int s = 0; s < md.subMeshCount; s++) {
                    if (BakedGiBuilder.IsTransparent(materials.Length == 0 ? null : materials[Mathf.Min(s, materials.Length - 1)])) {
                        continue;
                    }
                    var submesh = new NativeArray<int>(md.GetSubMesh(s).indexCount, Allocator.Temp);
                    md.GetIndices(submesh, s);
                    for (int i = 0; i < submesh.Length / 3 * 3; i++) {
                        indices.Add(baseVertex + submesh[i]);
                    }
                    submesh.Dispose();
                }
            }
            return (vertices.ToArray(), indices.ToArray());
        }

        /// <summary>The voxel size a box gets: <see cref="FinestVoxel"/>, or coarser to stay within <see cref="MaxVoxels"/>.</summary>
        public static float VoxelSize(Vector3 size) {
            double volume = Math.Max(1e-6, (double)size.x * size.y * size.z);
            float voxel = Mathf.Max(FinestVoxel, (float)Math.Pow(volume / MaxVoxels, 1.0 / 3.0));
            // Rounded up to the centimetre, so the size reads plainly.
            return Mathf.Ceil(voxel * 100f) / 100f;
        }

        /// <summary>The air voxelised around a volume's box: a quarter of its largest side, from 2 to 10 m.</summary>
        public static float Margin(Vector3 size) => Mathf.Clamp(0.25f * Mathf.Max(size.x, Mathf.Max(size.y, size.z)), 2f, 10f);

        // The box boundary is no outside: a box that hugs a building would make its rooms exterior where they meet it under
        // the roof (the cabin), and a courtyard open to the sky would end in a thin layer under the box's top (Sponza). So
        // the grid takes a margin of air around the box, with whatever geometry lies there, and the exterior is the space
        // that reaches the grid's boundary.
        internal static Result Find(Bounds volumeBox, Vector3[] vertices, int[] indices,
            List<(Bounds box, string name)> stated = null, BakedGiLayout layout = null) {
            Bounds box = volumeBox;
            box.Expand(2f * Margin(volumeBox.size));
            float voxel = VoxelSize(box.size);
            var dims = new Vector3Int(Mathf.Max(1, Mathf.CeilToInt(box.size.x / voxel)), Mathf.Max(1, Mathf.CeilToInt(box.size.y / voxel)),
                Mathf.Max(1, Mathf.CeilToInt(box.size.z / voxel)));
            Vector3 origin = box.min;
            int nx = dims.x, ny = dims.y, nz = dims.z;
            int count = nx * ny * nz;
            var result = new Result { VoxelSize = voxel, Dims = dims, Triangles = indices.Length / 3 };

            byte[] solid = Voxelise(origin, voxel, dims, vertices, indices, out sbyte[] facing);
            if (layout != null) {
                // Only free space for probe placement and the tracing hierarchy needs voxelisation.
                // The authored slots already define the partition, including the exterior.
                result.Origin = origin;
                result.Labels = new int[count];
                for (int i = 0; i < layout.Exterior; i++) {
                    Bounds bounds = stated[i].box;
                    foreach (var piece in layout.Boxes) if (piece.Room == i) bounds.Encapsulate(piece.Bounds);
                    result.Rooms.Add(new Room { Stated = true, Name = stated[i].name, Box = bounds });
                }
                result.Rooms.Add(new Room { Exterior = true, Name = "Exterior", Box = box });
                var totals = new int[result.Rooms.Count];
                for (int i = 0; i < count; i++) {
                    if (solid[i] != 0) {
                        result.Labels[i] = -1;
                        continue;
                    }
                    var centre = new Vector3(i % nx + 0.5f, i / nx % ny + 0.5f, i / (nx * ny) + 0.5f);
                    int slot = layout.RoomAt(origin + centre * voxel);
                    result.Labels[i] = slot;
                    totals[slot]++;
                }
                for (int i = 0; i < totals.Length; i++) {
                    Room r = result.Rooms[i];
                    if (totals[i] == 0) throw new InvalidOperationException($"Room {r.Name} [{i}] has no free space for a probe.");
                    r.Volume = totals[i] * voxel * voxel * voxel;
                    Vector3 size = r.Box.size;
                    r.Fill = r.Volume / (size.x * size.y * size.z);
                }
                foreach (var p in layout.Portals) {
                    Vector3 size = p.Bounds.size;
                    result.Openings.Add(new Opening { A = p.From, B = p.To, Box = p.Bounds, Centre = p.Bounds.center,
                        Area = size.y * (Mathf.Abs(p.Outward.x) > 0.5f ? size.z : size.x) });
                }
                return result;
            }
            float[] sq = DistanceField(solid, dims);

            // The watershed, voxel by voxel from the widest space down to the walls: a union-find of regions, each root
            // holding its peak (the widest point, in voxels) and whether it reaches the volume's boundary (the exterior).
            int[] order = OrderByDistance(solid, sq, out int empties);
            var parent = new int[count];
            for (int i = 0; i < count; i++) {
                parent[i] = -1;
            }
            var peak = new float[count];
            var exterior = new bool[count];
            float minRoom = MinRoomRadius / voxel;
            int Root(int i) {
                int r = i;
                while (parent[r] != r) {
                    r = parent[r];
                }
                while (parent[i] != r) {
                    int next = parent[i];
                    parent[i] = r;
                    i = next;
                }
                return r;
            }
            float Effective(int r) => exterior[r] ? float.PositiveInfinity : peak[r];
            var roots = new List<int>(6);
            // Only space wider than a passage decides the rooms: thinner space, the shell along walls and any slot, is
            // assigned after, to whichever room reaches it first, so a region cannot creep along a wall through a slot.
            float minPassage = Mathf.Max(1.5f, MinPassage / voxel);
            // A voxel next to space already placed joins it, or starts a region when there is none.
            void Place(int v) {
                float d = Mathf.Sqrt(sq[v]);
                int x = v % nx, y = v / nx % ny, z = v / (nx * ny);
                bool onBoundary = x == 0 || y == 0 || z == 0 || x == nx - 1 || y == ny - 1 || z == nz - 1;
                roots.Clear();
                // The processed neighbour farthest from geometry, nearest its room's middle: the voxel joins its region.
                // Joining the widest region instead let a region creep along the surface where two rooms meet, every
                // voxel there touching both and the same one winning each tie.
                int steepest = -1;
                void Look(int n) {
                    if (parent[n] >= 0) {
                        if (steepest < 0 || sq[n] > sq[steepest]) {
                            steepest = n;
                        }
                        int r = Root(n);
                        if (!roots.Contains(r)) {
                            roots.Add(r);
                        }
                    }
                }
                if (x > 0) Look(v - 1);
                if (x < nx - 1) Look(v + 1);
                if (y > 0) Look(v - nx);
                if (y < ny - 1) Look(v + nx);
                if (z > 0) Look(v - nx * ny);
                if (z < nz - 1) Look(v + nx * ny);
                if (roots.Count == 0) {
                    parent[v] = v;
                    peak[v] = d;
                    exterior[v] = onBoundary;
                    return;
                }
                // The widest region first; each other one merges into it when the passage here is wide for the
                // narrower of the two, or the narrower is too small to be a room.
                roots.Sort((a, b) => Effective(b).CompareTo(Effective(a)));
                int into = roots[0];
                for (int k = 1; k < roots.Count; k++) {
                    int r = roots[k];
                    float narrower = Mathf.Min(Effective(into), Effective(r));
                    if (float.IsPositiveInfinity(narrower) || narrower < minRoom || d >= MergeRatio * narrower) {
                        parent[r] = into;
                        peak[into] = Mathf.Max(peak[into], peak[r]);
                        exterior[into] |= exterior[r];
                    }
                }
                int joined = Root(steepest);
                parent[v] = joined;
                exterior[joined] |= onBoundary;
            }

            // Level by level of distance. A level's voxels are placed from the farther ones outwards, not in grid order,
            // which let a region creep the length of a flat level: along a wall's foot, through doorways, into other rooms.
            var queued = new bool[count];
            var level = new Queue<int>();
            var around = new int[6];
            int Neighbours(int v) {
                int x = v % nx, y = v / nx % ny, z = v / (nx * ny), found = 0;
                if (x > 0) around[found++] = v - 1;
                if (x < nx - 1) around[found++] = v + 1;
                if (y > 0) around[found++] = v - nx;
                if (y < ny - 1) around[found++] = v + nx;
                if (z > 0) around[found++] = v - nx * ny;
                if (z < nz - 1) around[found++] = v + nx * ny;
                return found;
            }
            void Enqueue(int v) {
                queued[v] = true;
                level.Enqueue(v);
            }
            int watershed = 0;
            while (watershed < empties && Mathf.Sqrt(sq[order[watershed]]) >= minPassage) {
                int distance = Bucket(sq[order[watershed]]), end = watershed;
                while (end < empties && Bucket(sq[order[end]]) == distance) {
                    end++;
                }
                for (int o = watershed; o < end; o++) {
                    for (int k = Neighbours(order[o]) - 1; k >= 0; k--) {
                        if (parent[around[k]] >= 0) {
                            Enqueue(order[o]);
                            break;
                        }
                    }
                }
                int seed = watershed;
                while (true) {
                    while (level.Count > 0) {
                        int v = level.Dequeue();
                        Place(v);
                        for (int k = 0, found = Neighbours(v); k < found; k++) {
                            int n = around[k];
                            if (solid[n] == 0 && !queued[n] && Bucket(sq[n]) == distance) {
                                Enqueue(n);
                            }
                        }
                    }
                    // What is left of the level touches nothing placed: a region of its own starts there.
                    while (seed < end && queued[order[seed]]) {
                        seed++;
                    }
                    if (seed == end) {
                        break;
                    }
                    Enqueue(order[seed]);
                }
                watershed = end;
            }

            // The thin space, breadth first from every region at once: each voxel to the region that reaches it first.
            var queue = new Queue<int>(watershed);
            for (int o = 0; o < watershed; o++) {
                queue.Enqueue(order[o]);
            }
            while (queue.Count > 0) {
                int u = queue.Dequeue();
                int ru = Root(u);
                int ux = u % nx, uy = u / nx % ny, uz = u / (nx * ny);
                // A room reaching the boundary through thin space (a crack in an outer wall) stays a room.
                void Reach(int n) {
                    if (solid[n] == 0 && parent[n] < 0) {
                        parent[n] = ru;
                        queue.Enqueue(n);
                    }
                }
                if (ux > 0) Reach(u - 1);
                if (ux < nx - 1) Reach(u + 1);
                if (uy > 0) Reach(u - nx);
                if (uy < ny - 1) Reach(u + nx);
                if (uz > 0) Reach(u - nx * ny);
                if (uz < nz - 1) Reach(u + nx * ny);
            }

            // Exterior regions that touch are one exterior: the outside around a building, met only through thin space.
            for (int v = 0; v < count; v++) {
                if (parent[v] < 0) {
                    continue;
                }
                int vx = v % nx, vy = v / nx % ny;
                foreach (int n in new[] { vx < nx - 1 ? v + 1 : -1, vy < ny - 1 ? v + nx : -1, v + nx * ny < count ? v + nx * ny : -1 }) {
                    if (n < 0 || parent[n] < 0) {
                        continue;
                    }
                    int a = Root(v), b = Root(n);
                    if (a != b && exterior[a] && exterior[b]) {
                        parent[b] = a;
                        peak[a] = Mathf.Max(peak[a], peak[b]);
                    }
                }
            }

            // Specks: a room smaller than a closet (MinRoomVolume), a few voxels isolated in a nook, joins the region it
            // shares the most faces with; one that touches none stays, and is then a cavity or a tiny room.
            var regionSize = new Dictionary<int, int>();
            for (int v = 0; v < count; v++) {
                if (parent[v] >= 0) {
                    int r = Root(v);
                    regionSize[r] = regionSize.TryGetValue(r, out int s) ? s + 1 : 1;
                }
            }
            int minVoxels = Mathf.CeilToInt(MinRoomVolume / (voxel * voxel * voxel));
            var specks = new HashSet<int>(regionSize.Where(kv => !exterior[kv.Key] && peak[kv.Key] >= minRoom && kv.Value < minVoxels).Select(kv => kv.Key));
            if (specks.Count > 0) {
                var touching = new Dictionary<int, Dictionary<int, int>>();
                for (int v = 0; v < count; v++) {
                    if (parent[v] < 0) {
                        continue;
                    }
                    int vx = v % nx, vy = v / nx % ny;
                    foreach (int n in new[] { vx < nx - 1 ? v + 1 : -1, vy < ny - 1 ? v + nx : -1, v + nx * ny < count ? v + nx * ny : -1 }) {
                        if (n < 0 || parent[n] < 0) {
                            continue;
                        }
                        int a = Root(v), b = Root(n);
                        if (a == b) {
                            continue;
                        }
                        foreach ((int speck, int other) in new[] { (a, b), (b, a) }) {
                            if (!specks.Contains(speck) || (!exterior[other] && peak[other] < minRoom)) {
                                continue;
                            }
                            if (!touching.TryGetValue(speck, out Dictionary<int, int> counts)) {
                                touching[speck] = counts = new Dictionary<int, int>();
                            }
                            counts[other] = counts.TryGetValue(other, out int c) ? c + 1 : 1;
                        }
                    }
                }
                foreach (int speck in specks.OrderBy(s => regionSize[s])) {
                    if (!touching.TryGetValue(speck, out Dictionary<int, int> counts)) {
                        continue;
                    }
                    int best = counts.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key).Select(kv => Root(kv.Key)).FirstOrDefault(r => r != Root(speck));
                    if (counts.Count > 0 && best != Root(speck)) {
                        parent[Root(speck)] = best;
                    }
                }
            }

            // The regions: rooms (wide enough), the exterior, and voids (the inside of a hollow wall), left out.
            var regionOf = new Dictionary<int, int>();
            var lo = new List<Vector3Int>();
            var hi = new List<Vector3Int>();
            var voxels = new List<int>();
            var rootOf = new int[count];
            for (int v = 0; v < count; v++) {
                rootOf[v] = -1;
                if (parent[v] >= 0) {
                    int r = Root(v);
                    rootOf[v] = exterior[r] || peak[r] >= minRoom ? r : -1;
                }
            }
            // The stated rooms take their boxes' space as regions of their own, numbered after the voxels.
            var statedNames = new List<string>();
            if (stated != null && stated.Count > 0) {
                statedNames = stated.Select(s => s.name).Distinct().ToList();
                Array.Resize(ref exterior, count + statedNames.Count);
                Array.Resize(ref peak, count + statedNames.Count);
                Claim(stated, statedNames, origin, voxel, dims, solid, rootOf, exterior, peak);
            }
            for (int v = 0; v < count; v++) {
                int r = rootOf[v];
                if (r < 0) {
                    continue;
                }
                var p = new Vector3Int(v % nx, v / nx % ny, v / (nx * ny));
                if (!regionOf.TryGetValue(r, out int index)) {
                    index = lo.Count;
                    regionOf[r] = index;
                    lo.Add(p);
                    hi.Add(p);
                    voxels.Add(0);
                }
                lo[index] = Vector3Int.Min(lo[index], p);
                hi[index] = Vector3Int.Max(hi[index], p);
                voxels[index]++;
            }
            // Which way the surface around each region faces: for each empty voxel beside a solid one, whether the surface
            // there faces towards it (its triangle's normal against the step from the empty voxel to the solid one).
            var front = new long[lo.Count];
            var back = new long[lo.Count];
            for (int v = 0; v < count; v++) {
                if (rootOf[v] < 0) {
                    continue;
                }
                int index = regionOf[rootOf[v]];
                int x = v % nx, y = v / nx % ny, z = v / (nx * ny);
                void Side(int n, int axis, int step) {
                    if (solid[n] == 0) {
                        return;
                    }
                    int along = facing[n * 3 + axis] * step;
                    if (along < 0) {
                        front[index]++;
                    } else if (along > 0) {
                        back[index]++;
                    }
                }
                if (x > 0) Side(v - 1, 0, -1);
                if (x < nx - 1) Side(v + 1, 0, 1);
                if (y > 0) Side(v - nx, 1, -1);
                if (y < ny - 1) Side(v + nx, 1, 1);
                if (z > 0) Side(v - nx * ny, 2, -1);
                if (z < nz - 1) Side(v + nx * ny, 2, 1);
            }
            // The largest exterior is the outside; smaller ones reach the grid's edge from under single-sided ground, which they
            // see from below, and are cavities when they fail the same test as rooms.
            int outside = regionOf.Where(kv => exterior[kv.Key]).OrderByDescending(kv => voxels[kv.Value]).Select(kv => kv.Key).DefaultIfEmpty(-1).First();
            bool Hidden(KeyValuePair<int, int> kv) => kv.Key < count && kv.Key != outside && front[kv.Value] < MinFacing * (front[kv.Value] + back[kv.Value]);

            // Named in a stable order: the exterior first, then rooms by size, then cavities.
            var regions = regionOf.OrderByDescending(kv => exterior[kv.Key] && !Hidden(kv)).ThenBy(Hidden).ThenByDescending(kv => voxels[kv.Value])
                .ThenBy(kv => lo[kv.Value].x).ThenBy(kv => lo[kv.Value].z).ToList();
            var finalIndex = new Dictionary<int, int>();
            int roomNumber = 0, exteriorNumber = 0, cavityNumber = 0;
            foreach (KeyValuePair<int, int> kv in regions) {
                int i = kv.Value;
                Vector3 min = origin + (Vector3)lo[i] * voxel, max = origin + (Vector3)(hi[i] + Vector3Int.one) * voxel;
                var b = new Bounds();
                b.SetMinMax(min, max);
                Vector3Int size = hi[i] - lo[i] + Vector3Int.one;
                bool hidden = Hidden(kv), ext = exterior[kv.Key] && !hidden;
                long faces = front[i] + back[i];
                finalIndex[kv.Key] = result.Rooms.Count;
                result.Rooms.Add(new Room {
                    Name = kv.Key >= count ? statedNames[kv.Key - count]
                        : ext ? (exteriorNumber++ == 0 ? "Exterior" : $"Exterior {exteriorNumber}") : hidden ? $"Cavity {++cavityNumber}" : $"Room {++roomNumber}",
                    Stated = kv.Key >= count,
                    Exterior = ext,
                    Hidden = hidden,
                    Facing = faces > 0 ? front[i] / (float)faces : 1f,
                    Box = b,
                    Volume = voxels[i] * voxel * voxel * voxel,
                    Radius = peak[kv.Key] * voxel,
                    Fill = voxels[i] / (float)((long)size.x * size.y * size.z),
                });
            }

            result.Origin = origin;
            result.Labels = new int[count];
            for (int v = 0; v < count; v++) {
                result.Labels[v] = rootOf[v] >= 0 ? finalIndex[rootOf[v]] : solid[v] != 0 ? -1 : -2;
            }

            // Openings: the faces between empty voxels of different regions, gathered per pair of regions.
            var openings = new Dictionary<(int, int), (int faces, Vector3 sum, Vector3 min, Vector3 max)>();
            for (int v = 0; v < count; v++) {
                if (rootOf[v] < 0) {
                    continue;
                }
                int x = v % nx, y = v / nx % ny, z = v / (nx * ny);
                void Face(int n, Vector3 offset) {
                    if (rootOf[n] < 0 || rootOf[n] == rootOf[v]) {
                        return;
                    }
                    int a = finalIndex[rootOf[v]], b = finalIndex[rootOf[n]];
                    var key = (Math.Min(a, b), Math.Max(a, b));
                    Vector3 centre = origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * voxel + offset * (voxel * 0.5f);
                    openings[key] = openings.TryGetValue(key, out var o)
                        ? (o.faces + 1, o.sum + centre, Vector3.Min(o.min, centre), Vector3.Max(o.max, centre))
                        : (1, centre, centre, centre);
                }
                if (x < nx - 1) Face(v + 1, Vector3.right);
                if (y < ny - 1) Face(v + nx, Vector3.up);
                if (z < nz - 1) Face(v + nx * ny, Vector3.forward);
            }
            foreach (KeyValuePair<(int, int), (int faces, Vector3 sum, Vector3 min, Vector3 max)> kv in openings.OrderBy(k => k.Key)) {
                var b = new Bounds();
                b.SetMinMax(kv.Value.min, kv.Value.max);
                b.Expand(voxel);
                result.Openings.Add(new Opening {
                    A = kv.Key.Item1, B = kv.Key.Item2, Box = b, Centre = kv.Value.sum / kv.Value.faces,
                    Area = kv.Value.faces * voxel * voxel,
                });
            }
            return result;
        }

        // Gives every empty voxel in a stated box to that room. What is left of a found room that lost voxels (a doorway's
        // space, a nook outside the box) goes to the stated room that reaches it first; the exterior stays as it was.
        static void Claim(List<(Bounds box, string name)> stated, List<string> names, Vector3 origin, float voxel, Vector3Int dims,
            byte[] solid, int[] rootOf, bool[] exterior, float[] peak) {
            int nx = dims.x, ny = dims.y, nz = dims.z, count = solid.Length;
            var taken = new HashSet<int>();
            var queue = new Queue<int>();
            foreach ((Bounds box, string name) in stated) {
                int region = count + names.IndexOf(name);
                peak[region] = Mathf.Max(peak[region], 0.5f * Mathf.Min(box.size.x, box.size.z) / voxel);
                Vector3 lo = (box.min - origin) / voxel, hi = (box.max - origin) / voxel;
                // The voxels whose centres lie in the box.
                for (int z = Mathf.Max(0, Mathf.CeilToInt(lo.z - 0.5f)); z <= Mathf.Min(nz - 1, Mathf.FloorToInt(hi.z - 0.5f)); z++) {
                    for (int y = Mathf.Max(0, Mathf.CeilToInt(lo.y - 0.5f)); y <= Mathf.Min(ny - 1, Mathf.FloorToInt(hi.y - 0.5f)); y++) {
                        for (int x = Mathf.Max(0, Mathf.CeilToInt(lo.x - 0.5f)); x <= Mathf.Min(nx - 1, Mathf.FloorToInt(hi.x - 0.5f)); x++) {
                            int v = x + nx * (y + ny * z);
                            if (solid[v] != 0 || rootOf[v] >= count) {
                                continue;
                            }
                            if (rootOf[v] >= 0 && !exterior[rootOf[v]]) {
                                taken.Add(rootOf[v]);
                            }
                            rootOf[v] = region;
                            queue.Enqueue(v);
                        }
                    }
                }
            }
            var left = new Dictionary<int, int>();
            for (int v = 0; v < count; v++) {
                if (taken.Contains(rootOf[v])) {
                    left[v] = rootOf[v];
                }
            }
            while (queue.Count > 0) {
                int u = queue.Dequeue();
                int x = u % nx, y = u / nx % ny, z = u / (nx * ny);
                void Reach(int n) {
                    if (left.Remove(n)) {
                        rootOf[n] = rootOf[u];
                        queue.Enqueue(n);
                    }
                }
                if (x > 0) Reach(u - 1);
                if (x < nx - 1) Reach(u + 1);
                if (y > 0) Reach(u - nx);
                if (y < ny - 1) Reach(u + nx);
                if (z > 0) Reach(u - nx * ny);
                if (z < nz - 1) Reach(u + nx * ny);
            }
        }

        /// <summary>The boxes the volume's scene states as rooms (<see cref="BakedGiRoom"/>), in a stable order. Main thread.</summary>
        internal static List<(Bounds box, string name)> Stated(BakedGiVolume volume) =>
            volume.ExplicitRooms.Length > 0 ? volume.ExplicitRooms.Select(r => (r.Box, r.RoomName)).ToList() :
            BakedGiRoom.Named(UnityEngine.Object.FindObjectsByType<BakedGiRoom>()
                .Where(r => r.gameObject.scene == volume.gameObject.scene))
                .Select(r => (box: r.room.Box, r.name))
                .OrderBy(r => r.name, StringComparer.Ordinal).ThenBy(r => r.box.center.x).ThenBy(r => r.box.center.z).ToList();

        /// <summary>Where the volume's scene names rooms (<see cref="IBakedGiRoomName"/>), and what. Main thread.</summary>
        internal static List<(Vector3 position, string name)> Names(BakedGiVolume volume) {
            var names = new List<(Vector3, string)>();
            foreach (MonoBehaviour behaviour in UnityEngine.Object.FindObjectsByType<MonoBehaviour>()) {
                if (behaviour is IBakedGiRoomName named && behaviour.gameObject.scene == volume.gameObject.scene
                    && !string.IsNullOrEmpty(named.RoomName)) {
                    names.Add((behaviour.transform.position, named.RoomName));
                }
            }
            return names;
        }

        /// <summary>
        /// Gives each room the name at a position in it. A room without one whose number a name has taken gets the first
        /// free number instead.
        /// </summary>
        internal static void Rename(Result result, List<(Vector3 position, string name)> names) {
            var named = new HashSet<Room>(result.Rooms.Where(r => r.Stated));
            var taken = new HashSet<string>(named.Select(r => r.Name));
            foreach ((Vector3 position, string name) in names) {
                int i = RoomAt(result, position);
                if (i >= 0 && !result.Rooms[i].Exterior && !result.Rooms[i].Hidden && named.Add(result.Rooms[i])) {
                    result.Rooms[i].Name = name;
                    taken.Add(name);
                }
            }
            int number = 0;
            foreach (Room room in result.Rooms) {
                if (!named.Contains(room) && taken.Contains(room.Name)) {
                    string free;
                    do {
                        free = $"Room {++number}";
                    } while (taken.Contains(free) || result.Rooms.Any(r => r.Name == free));
                    room.Name = free;
                }
            }
        }

        /// <summary>The room (an index into <see cref="Result.Rooms"/>) whose voxel holds a point, or -1 (solid, a void, outside the grid).</summary>
        internal static int RoomAt(Result result, Vector3 point) {
            Vector3 g = (point - result.Origin) / result.VoxelSize;
            int x = Mathf.FloorToInt(g.x), y = Mathf.FloorToInt(g.y), z = Mathf.FloorToInt(g.z);
            Vector3Int d = result.Dims;
            if (x < 0 || y < 0 || z < 0 || x >= d.x || y >= d.y || z >= d.z) {
                return -1;
            }
            return Math.Max(-1, result.Labels[x + d.x * (y + d.y * z)]);
        }

        /// <summary>
        /// Per room, the triangles that border its space, in order: those with an empty voxel of the room beside a voxel
        /// they cross. A thin wall borders the rooms on both its sides.
        /// </summary>
        internal static List<int>[] TriangleRooms(Result result, Vector3[] vertices, int[] indices) {
            Vector3Int dims = result.Dims;
            int nx = dims.x, ny = dims.y, nz = dims.z;
            float voxel = result.VoxelSize, half = voxel * 0.5f;
            Vector3 origin = result.Origin;
            int[] labels = result.Labels;
            var rooms = new int[indices.Length / 3][];
            Parallel.For(0, rooms.Length, t => {
                Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
                Vector3 min = Vector3.Min(a, Vector3.Min(b, c)) - origin, max = Vector3.Max(a, Vector3.Max(b, c)) - origin;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(min.x / voxel)), x1 = Mathf.Min(nx - 1, Mathf.FloorToInt(max.x / voxel));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(min.y / voxel)), y1 = Mathf.Min(ny - 1, Mathf.FloorToInt(max.y / voxel));
                int z0 = Mathf.Max(0, Mathf.FloorToInt(min.z / voxel)), z1 = Mathf.Min(nz - 1, Mathf.FloorToInt(max.z / voxel));
                var found = new List<int>();
                for (int z = z0; z <= z1; z++) {
                    for (int y = y0; y <= y1; y++) {
                        for (int x = x0; x <= x1; x++) {
                            if (!TriangleTouchesBox(origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * voxel, half, a, b, c)) {
                                continue;
                            }
                            int i = x + nx * (y + ny * z);
                            void Beside(int n) {
                                int room = labels[n];
                                if (room >= 0 && !found.Contains(room)) {
                                    found.Add(room);
                                }
                            }
                            if (x > 0) Beside(i - 1);
                            if (x < nx - 1) Beside(i + 1);
                            if (y > 0) Beside(i - nx);
                            if (y < ny - 1) Beside(i + nx);
                            if (z > 0) Beside(i - nx * ny);
                            if (z < nz - 1) Beside(i + nx * ny);
                        }
                    }
                }
                rooms[t] = found.ToArray();
            });
            var triangles = new List<int>[result.Rooms.Count];
            for (int r = 0; r < triangles.Length; r++) {
                triangles[r] = new List<int>();
            }
            for (int t = 0; t < rooms.Length; t++) {
                foreach (int room in rooms[t]) {
                    triangles[room].Add(t);
                }
            }
            return triangles;
        }
        // Marks every voxel a triangle passes through (the exact triangle-box test), so a wall of any thickness, a
        // single-sided one included, closes the voxels it crosses; and which way the first triangle to mark it faces,
        // three signed bytes per voxel (an approximation where triangles of opposite facing share a voxel).
        static byte[] Voxelise(Vector3 origin, float voxel, Vector3Int dims, Vector3[] vertices, int[] indices, out sbyte[] facing) {
            int nx = dims.x, ny = dims.y, nz = dims.z;
            var solid = new byte[nx * ny * nz];
            // Per voxel the lowest-numbered triangle touching it, kept with an atomic minimum, so the facing is the same on
            // every run (the first triangle to arrive, in parallel, gave a different answer each time).
            var owner = new int[solid.Length];
            for (int i = 0; i < owner.Length; i++) {
                owner[i] = int.MaxValue;
            }
            float half = voxel * 0.5f;
            Parallel.For(0, indices.Length / 3, t => {
                Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
                Vector3 min = Vector3.Min(a, Vector3.Min(b, c)) - origin, max = Vector3.Max(a, Vector3.Max(b, c)) - origin;
                int x0 = Mathf.Max(0, Mathf.FloorToInt(min.x / voxel)), x1 = Mathf.Min(nx - 1, Mathf.FloorToInt(max.x / voxel));
                int y0 = Mathf.Max(0, Mathf.FloorToInt(min.y / voxel)), y1 = Mathf.Min(ny - 1, Mathf.FloorToInt(max.y / voxel));
                int z0 = Mathf.Max(0, Mathf.FloorToInt(min.z / voxel)), z1 = Mathf.Min(nz - 1, Mathf.FloorToInt(max.z / voxel));
                for (int z = z0; z <= z1; z++) {
                    for (int y = y0; y <= y1; y++) {
                        for (int x = x0; x <= x1; x++) {
                            int i = x + nx * (y + ny * z);
                            if (owner[i] <= t) {
                                continue;
                            }
                            Vector3 centre = origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * voxel;
                            if (TriangleTouchesBox(centre, half, a, b, c)) {
                                solid[i] = 1;
                                int seen = owner[i];
                                while (t < seen) {
                                    int was = System.Threading.Interlocked.CompareExchange(ref owner[i], t, seen);
                                    if (was == seen) {
                                        break;
                                    }
                                    seen = was;
                                }
                            }
                        }
                    }
                }
            });
            var faces = new sbyte[solid.Length * 3];
            Parallel.For(0, solid.Length, i => {
                int t = owner[i];
                if (t == int.MaxValue) {
                    return;
                }
                Vector3 a = vertices[indices[t * 3]];
                Vector3 n = Vector3.Cross(vertices[indices[t * 3 + 1]] - a, vertices[indices[t * 3 + 2]] - a).normalized;
                faces[i * 3] = (sbyte)Mathf.RoundToInt(n.x * 127f);
                faces[i * 3 + 1] = (sbyte)Mathf.RoundToInt(n.y * 127f);
                faces[i * 3 + 2] = (sbyte)Mathf.RoundToInt(n.z * 127f);
            });
            facing = faces;
            return solid;
        }

        // Akenine-Möller's separating-axis test of a triangle against an axis-aligned cube, the cube a thousandth larger:
        // a face lying exactly on a voxel's side touches it. Without the margin, rounding decided: a 10 cm slab aligned
        // with a 10 cm grid crossed none of the voxels it filled, and a plane on a grid line dropped out of both voxels
        // beside it, leaving a room open to whatever lay behind it.
        static bool TriangleTouchesBox(Vector3 centre, float half, Vector3 a, Vector3 b, Vector3 c) {
            half *= 1.001f;
            Vector3 v0 = a - centre, v1 = b - centre, v2 = c - centre;
            if (Mathf.Min(v0.x, Mathf.Min(v1.x, v2.x)) > half || Mathf.Max(v0.x, Mathf.Max(v1.x, v2.x)) < -half
                || Mathf.Min(v0.y, Mathf.Min(v1.y, v2.y)) > half || Mathf.Max(v0.y, Mathf.Max(v1.y, v2.y)) < -half
                || Mathf.Min(v0.z, Mathf.Min(v1.z, v2.z)) > half || Mathf.Max(v0.z, Mathf.Max(v1.z, v2.z)) < -half) {
                return false;
            }
            Vector3 e0 = v1 - v0, e1 = v2 - v1, e2 = v0 - v2;
            Vector3 normal = Vector3.Cross(e0, e1);
            float r = half * (Mathf.Abs(normal.x) + Mathf.Abs(normal.y) + Mathf.Abs(normal.z));
            if (Mathf.Abs(Vector3.Dot(normal, v0)) > r) {
                return false;
            }
            foreach (Vector3 e in new[] { e0, e1, e2 }) {
                foreach (Vector3 axis in new[] { Vector3.Cross(e, Vector3.right), Vector3.Cross(e, Vector3.up), Vector3.Cross(e, Vector3.forward) }) {
                    float p0 = Vector3.Dot(v0, axis), p1 = Vector3.Dot(v1, axis), p2 = Vector3.Dot(v2, axis);
                    float radius = half * (Mathf.Abs(axis.x) + Mathf.Abs(axis.y) + Mathf.Abs(axis.z));
                    if (Mathf.Min(p0, Mathf.Min(p1, p2)) > radius || Mathf.Max(p0, Mathf.Max(p1, p2)) < -radius) {
                        return false;
                    }
                }
            }
            return true;
        }

        // Per voxel, its squared distance to the nearest solid voxel in its own horizontal layer, in voxels (exact,
        // Felzenszwalb and Huttenlocher's separable transform, along x and then z). Horizontal only: walls and doorways are
        // what separate rooms, and a room's width is what a doorway is narrow against. In 3D a 2.5 m ceiling capped a room's
        // widest point at 1.25 m, and furniture filling its lower half brought it under 0.8 m, which a 1 m doorway passed
        // for wide: a house of twelve furnished rooms came out as one. But capped at twice the vertical distance to the
        // nearest solid voxel above or below, so that a low slot (between a wall's top and the ceiling) stays thin, as a
        // layer with no wall in it would otherwise make it wide. Space beyond the grid counts as empty, not a wall.
        static float[] DistanceField(byte[] solid, Vector3Int dims) {
            const double far = 1e12;
            int nx = dims.x, ny = dims.y, nz = dims.z;
            var sq = new float[solid.Length];
            var field = new double[solid.Length];
            for (int i = 0; i < solid.Length; i++) {
                field[i] = solid[i] != 0 ? 0.0 : far;
            }
            var vertical = (double[])field.Clone();
            void Pass(int lines, int length, Func<int, int, int> at) => PassOver(field, lines, length, at);
            void PassOver(double[] values, int lines, int length, Func<int, int, int> at) {
                Parallel.For(0, lines, () => (new double[length], new double[length], new int[length], new double[length + 1]),
                    (line, _, buffers) => {
                        (double[] f, double[] d, int[] v, double[] z) = buffers;
                        for (int q = 0; q < length; q++) {
                            f[q] = values[at(line, q)];
                        }
                        Transform(f, d, v, z, length);
                        for (int q = 0; q < length; q++) {
                            values[at(line, q)] = d[q];
                        }
                        return buffers;
                    }, _ => { });
            }
            Pass(ny * nz, nx, (line, q) => q + nx * line);
            Pass(nx * ny, nz, (line, q) => line + nx * ny * q);
            PassOver(vertical, nx * nz, ny, (line, q) => line % nx + nx * (q + ny * (line / nx)));
            for (int i = 0; i < solid.Length; i++) {
                sq[i] = (float)Math.Min(Math.Min(field[i], 4.0 * vertical[i]), 1e9);
            }
            return sq;
        }

        static void Transform(double[] f, double[] d, int[] v, double[] z, int n) {
            int k = 0;
            v[0] = 0;
            z[0] = double.NegativeInfinity;
            z[1] = double.PositiveInfinity;
            for (int q = 1; q < n; q++) {
                double s = (f[q] + (double)q * q - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                while (s <= z[k]) {
                    k--;
                    s = (f[q] + (double)q * q - (f[v[k]] + (double)v[k] * v[k])) / (2.0 * q - 2.0 * v[k]);
                }
                k++;
                v[k] = q;
                z[k] = s;
                z[k + 1] = double.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < n; q++) {
                while (z[k + 1] < q) {
                    k++;
                }
                d[q] = (double)(q - v[k]) * (q - v[k]) + f[v[k]];
            }
        }

        // The empty voxels, farthest from geometry first: a counting sort on the squared distance, whole voxels squared.
        static int[] OrderByDistance(byte[] solid, float[] sq, out int empties) {
            int top = 0;
            empties = 0;
            for (int i = 0; i < solid.Length; i++) {
                if (solid[i] == 0) {
                    empties++;
                    top = Math.Max(top, Bucket(sq[i]));
                }
            }
            var starts = new int[top + 2];
            for (int i = 0; i < solid.Length; i++) {
                if (solid[i] == 0) {
                    starts[top - Bucket(sq[i]) + 1]++;
                }
            }
            for (int b = 1; b < starts.Length; b++) {
                starts[b] += starts[b - 1];
            }
            var order = new int[empties];
            for (int i = 0; i < solid.Length; i++) {
                if (solid[i] == 0) {
                    order[starts[top - Bucket(sq[i])]++] = i;
                }
            }
            return order;
        }

        // Squared distances are whole numbers of voxels squared; far beyond any room they are capped.
        static int Bucket(float sq) => (int)Math.Min(sq, 4_000_000f);
    }
}
