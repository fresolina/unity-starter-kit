using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Acurati.TexelLinkedGi.Editor {
    [AutoStaticsCleanup]
    public static partial class TexelLinkedGiBaker {
        /// <summary>The most links a texel keeps, whatever the volume asks: what a Quest 3 gathers in its frame.</summary>
        public const int MaxLinks = 64;
        /// <summary>Bounces of the layers that load settled: more than the runtime works, for a bake costs nothing at runtime.</summary>
        public const int BakeBounces = 128;
        // Updates of the layers settled per step of the Editor: each a few gathers, so a step stays short.
        const int SettleUpdatesPerStep = 8;

        // The volume's emission groups, in order of their place in the hierarchy, each receiver given its group's place + 1.
        static TexelLinkedGiEmission[] EmissionGroups(TexelLinkedGiVolume volume, List<Receiver> receivers) {
            TexelLinkedGiEmission[] groups = UnityEngine.Object.FindObjectsByType<TexelLinkedGiEmission>(FindObjectsInactive.Exclude)
                .Where(g => g.isActiveAndEnabled && g.gameObject.scene == volume.gameObject.scene)
                .OrderBy(g => HierarchyPath(g.transform), Comparer<int[]>.Create(CompareHierarchy)).ToArray();
            foreach (Receiver receiver in receivers) {
                receiver.Group = 0;
                for (int g = 0; g < groups.Length; g++) {
                    if (Array.IndexOf(groups[g].Renderers, receiver.Renderer) >= 0) {
                        receiver.Group = g + 1;
                        break;
                    }
                }
            }
            return groups;
        }

        // The lights whose layers the bake settles: Mixed lights that can light the volume, in order of their place in the
        // hierarchy; and the constant lights (TexelLinkedGiLight), in their colours, for the constant layer.
        static Light[] BakedLights(TexelLinkedGiVolume volume, out TexelLinkedGiLights.Source[] constant) {
            Bounds bounds = volume.Bounds;
            var lights = UnityEngine.Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)
                .Where(l => l.isActiveAndEnabled && l.intensity > 0f && TexelLinkedGiLights.Bounces(l) && l.gameObject.scene == volume.gameObject.scene
                    && (l.type == LightType.Directional || bounds.SqrDistance(l.transform.position) <= l.range * l.range))
                .OrderBy(l => HierarchyPath(l.transform), Comparer<int[]>.Create(CompareHierarchy)).ToList();
            constant = lights.Where(l => l.TryGetComponent(out TexelLinkedGiLight settings) && settings.Constant).Select(TexelLinkedGiLights.Read).ToArray();
            return lights.Where(l => !(l.TryGetComponent(out TexelLinkedGiLight settings) && settings.Constant) && l.lightmapBakeType == LightmapBakeType.Mixed)
                .ToArray();
        }

        // A bake running in the Editor's updates, and the summary of the last one to end.
        sealed class Running {
            public Job Job;
            public TexelLinkedGiVolume Volume;
            public string ScenePath;
            public int ProgressId;
            public Stopwatch Watch;
        }

        // Kept on entering Play mode, which reloads no domain: the bake goes on, driven by the Editor's updates, to its end.
        [NoAutoStaticsCleanup] static Running s_running;
        static string s_lastBake;

        /// <summary>Whether a bake started with <see cref="StartBake"/> is running.</summary>
        public static bool IsBaking => s_running != null;

        /// <summary>The running bake's stage and progress, or how the last one ended.</summary>
        public static string BakeStatus => s_running != null
            ? string.Format(CultureInfo.InvariantCulture, "Baking {0}: {1}, {2:P0}", s_running.Volume != null ? s_running.Volume.name : "?",
                s_running.Job.Stage, s_running.Job.Fraction)
            : s_lastBake ?? "No bake has run.";

        /// <summary>
        /// Starts baking the volume and returns at once: the bake runs in the Editor's updates, a slice of rays at a time on
        /// the GPU and the rest on half the CPU's cores, so the Editor stays responsive. It shows in Unity's progress bar,
        /// where it can be cancelled, and when it ends writes its data next to the scene and loads it.
        /// </summary>
        public static void StartBake(TexelLinkedGiVolume volume) {
            if (s_running != null) {
                throw new InvalidOperationException("A bake is already running.");
            }
            string scenePath = ScenePathOf(volume);
            var job = new Job(volume);
            int id = Progress.Start("Texel Linked GI", $"Baking {volume.name}");
            Progress.RegisterCancelCallback(id, () => {
                job.Cancel();
                return true;
            });
            s_running = new Running { Job = job, Volume = volume, ScenePath = scenePath, ProgressId = id, Watch = Stopwatch.StartNew() };
            EditorApplication.update += UpdateBake;
        }

        /// <summary>Cancels the running bake, if any.</summary>
        public static void CancelBake() => s_running?.Job.Cancel();

        static void UpdateBake() {
            Running running = s_running;
            if (running == null) {
                EditorApplication.update -= UpdateBake;
                return;
            }
            bool ended = true;
            Progress.Status status = Progress.Status.Failed;
            try {
                // A few steps an update: each is a dispatch or a check on work under way, never a wait.
                for (int step = 0; step < 4; step++) {
                    if (!running.Job.Step(false)) {
                        break;
                    }
                }
                if (running.Job.Result == null) {
                    Progress.Report(running.ProgressId, running.Job.Fraction, running.Job.Stage);
                    ended = false;
                    return;
                }
                s_lastBake = Publish(running.Volume, running.ScenePath, running.Job.Result, running.Watch.Elapsed.TotalSeconds);
                Debug.Log(s_lastBake, running.Volume);
                status = Progress.Status.Succeeded;
            } catch (OperationCanceledException) {
                s_lastBake = "The bake was cancelled; the volume keeps its last bake.";
                status = Progress.Status.Canceled;
            } catch (Exception e) {
                s_lastBake = "The bake failed, and the volume keeps its last bake: " + e.Message;
                Debug.LogException(e);
            } finally {
                if (ended) {
                    EditorApplication.update -= UpdateBake;
                    Progress.Finish(running.ProgressId, status);
                    running.Job.Dispose();
                    s_running = null;
                }
            }
        }

        /// <summary>
        /// Runs a job in the Editor's updates, a few steps an update, and hands it to <paramref name="done"/> when it ends, or
        /// its exception to <paramref name="failed"/>; returns at once. For measuring tools: no update holds the Editor long,
        /// and the GPU's memory is released frame by frame.
        /// </summary>
        internal static void RunInUpdates(Job job, Action<Job> done, Action<Exception> failed) {
            EditorApplication.CallbackFunction update = null;
            update = () => {
                var held = Stopwatch.StartNew();
                try {
                    for (int step = 0; step < 4; step++) {
                        if (!job.Step(false)) {
                            break;
                        }
                    }
                    job.LongestUpdate = Math.Max(job.LongestUpdate, held.Elapsed.TotalSeconds);
                    if (job.Result == null) {
                        return;
                    }
                } catch (Exception e) {
                    EditorApplication.update -= update;
                    job.Dispose();
                    failed(e);
                    return;
                }
                EditorApplication.update -= update;
                job.Dispose();
                done(job);
            };
            EditorApplication.update += update;
        }

        /// <summary>
        /// Computes the volume's bake in the Editor's updates without writing it, and hands a summary to
        /// <paramref name="done"/>: its texels and rays, the GPU's time and the bake's in all. Returns at once. For measuring
        /// scripts (scripts/TexelLinkedGiBakeTime.cs, scripts/TexelLinkedGiBakeReference.cs); with a folder, the packed data and
        /// the summary are written there, outside the scene.
        /// </summary>
        public static void StartMeasuredBake(TexelLinkedGiVolume volume, int rays, Action<string> done, string folder = null) {
            var watch = Stopwatch.StartNew();
            RunInUpdates(new Job(volume, rays: rays), job => {
                Result result = job.Result;
                long rayCount = (long)result.Data.TexelCount * rays;
                string summary = string.Format(CultureInfo.InvariantCulture,
                    "{0:N0} triangles, {1:N0} texels at {2:N0} rays, {3:N0} rays; {4:N1} links a texel, {5} at most; {6:P1} of rays lost. " +
                    "The GPU's tracing and filtering, from dispatch to results read back, {7:N2} s, {10:N0} MB read back; the bake in all {8:N1} s: {9}. " +
                    "The longest Editor update it held, {11:N2} s; {12:N0} probe sites.",
                    result.Triangles, result.Data.TexelCount, rays, rayCount, result.LinksMean, result.LinksMost,
                    result.RayFates.Sum() > 0 ? (double)result.RayFates[(int)RayFate.Lost] / result.RayFates.Sum() : 0.0, result.TraceSeconds,
                    watch.Elapsed.TotalSeconds, result.Stages, result.BytesReadBack / (1024.0 * 1024.0), job.LongestUpdate, result.Data.ProbeCount);
                if (!string.IsNullOrEmpty(folder)) {
                    System.IO.Directory.CreateDirectory(folder);
                    byte[] packed = result.Data.Pack();
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, volume.name + ".texellinkedgi.bytes"), packed);
                    summary += string.Format(CultureInfo.InvariantCulture, " Packed, {0:N1} MB; written to {1}.", packed.Length / (1024.0 * 1024.0), folder);
                    System.IO.File.WriteAllText(System.IO.Path.Combine(folder, "summary.txt"), summary);
                }
                done(summary);
            }, e => done("The bake failed: " + e.Message));
        }

        static string ScenePathOf(TexelLinkedGiVolume volume) {
            string scenePath = volume.gameObject.scene.path;
            if (string.IsNullOrEmpty(scenePath)) {
                throw new InvalidOperationException("Save the scene before baking: the baked data is written next to it.");
            }
            return scenePath;
        }

        // Writes a finished bake next to the scene, loads it into the volume, and says what it was.
        static string Publish(TexelLinkedGiVolume volume, string scenePath, Result result, double seconds) {
            if (volume == null) {
                throw new InvalidOperationException("The volume was destroyed during the bake.");
            }
            CheckInputs(volume, result.Data);
            TextAsset asset = Write(volume, scenePath, result.Data);
            Undo.RecordObject(volume, "Bake Texel Linked GI");
            volume.SetBaked(asset, result.Receivers, result.Rects, result.BakedLights, result.EmissionGroups);
            EditorUtility.SetDirty(volume);
            EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            TexelLinkedGiData data = result.Data;
            if (result.SplitTexels != null && result.SplitTexels.Length > 0) {
                Debug.LogWarning(SplitWarning(volume, result.SplitTexels), volume);
            }
            int pages = TexelLinkedGiOcclusion.PageCount(data.AoPixels, data.AtlasWidth, data.AtlasHeight);
            return string.Format(CultureInfo.InvariantCulture,
                "Baked {0}: {1} receivers and {2} occluders, {3:N0} triangles; {4} rooms and {5} openings; {6:N0} texels and " +
                "{7:N0} nodes above them, a {8} x {9} light texture; {10:N0} rays, {11:P1} lost; {12:N1} links a texel, {13} at most; " +
                "contact occlusion on {16:N0} pixels in {17:N0} pages of {18:N0} KB; {14:N1} MB of data, in {15:N1} s.",
                volume.name, result.Receivers.Length, result.Occluders, result.Triangles, result.Layout.RoomCount,
                result.Layout.Openings.Length, data.TexelCount, data.NodeCount - data.TexelCount, data.AtlasWidth, data.AtlasHeight,
                result.RayFates.Sum(), result.RayFates.Sum() > 0 ? (double)result.RayFates[(int)RayFate.Lost] / result.RayFates.Sum() : 0.0,
                result.LinksMean, result.LinksMost, asset.dataSize / (1024f * 1024f), seconds, data.AoCount, pages,
                pages * TexelLinkedGiOcclusion.PageSide * TexelLinkedGiOcclusion.PageSide / 1024f);
        }

        /// <summary>
        /// The warning for texels that straddle something standing on their surface: each keeps one side, and the strip on
        /// the other shows, and from the lights receives, that side's light, up to a texel wide. A surface that ends where
        /// the wall stands, each room with its own floor, has none.
        /// </summary>
        internal static string SplitWarning(TexelLinkedGiVolume volume, Vector3[] splitTexels) {
            string places = string.Join("; ", splitTexels.Take(5).Select(p => string.Format(CultureInfo.InvariantCulture, "({0:F2}, {1:F2}, {2:F2})", p.x, p.y, p.z)));
            return string.Format(CultureInfo.InvariantCulture,
                "{0}: {1:N0} texels straddle a wall standing on their surface, or a doorway's plane, and keep one side; a strip up to a " +
                "texel wide beside them shows the other side's light. End each floor (or other surface) where the wall stands, " +
                "every room with its own: {2}{3}.",
                volume.name, splitTexels.Length, places, splitTexels.Length > 5 ? "; ..." : "");
        }

        // The CPU's share of a bake: half its cores, so that the Editor, and whatever else runs, stay responsive.
        static ParallelOptions Workers(CancellationToken cancel) =>
            new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2), CancellationToken = cancel };

        /// <summary>
        /// A bake in steps (<see cref="Step"/>), so that it never holds the Editor: the scene is read on the main thread, the
        /// texels laid out and the pyramid built on worker threads, then the rays traced and filtered on the GPU a slice at a
        /// time, each slice's results read back over the next frames and finished on worker threads while the GPU takes the
        /// next, and the data written out on a worker thread. Without compute shaders the CPU traces the slices instead.
        /// </summary>
        internal sealed class Job : IDisposable {
            /// <summary>The longest the job held one of the Editor's updates, in seconds, when run in them.</summary>
            public double LongestUpdate;
            enum Phase {
                Collect,
                Prepare,
                Trace,
                Occlusion,
                Finish,
                Settle,
                Done,
            }

            readonly TexelLinkedGiVolume _volume;
            readonly bool _gpu;
            readonly int _sliceRays;
            readonly bool _merge;
            readonly int _budget;
            readonly float _smoothing;
            readonly int _rays;
            readonly CancellationTokenSource _cancel = new CancellationTokenSource();
            readonly Stopwatch _traceWatch = new Stopwatch();
            readonly Stopwatch _clock = new Stopwatch();
            readonly List<(string stage, double seconds)> _stages = new List<(string, double)>();
            double _marked;
            readonly List<(Task task, uint[] words)> _inFlight = new List<(Task, uint[])>();
            readonly Stack<uint[]> _spare = new Stack<uint[]>();
            Phase _phase;
            Task _task;
            bool _useGpu;
            List<Receiver> _receivers;
            List<Vector3> _vertices;
            List<int> _indices;
            List<TriangleOwner> _owners;
            TexelLinkedGiLayout _layout;
            Vector3 _origin;
            TexelLinkedGiRays.Opening[] _openings;
            int _occluders;
            Vector2Int _atlas;
            Light[] _bakedLights;
            TexelLinkedGiEmission[] _groups;
            TexelLinkedGiLights.Source[] _constantLights;
            TexelLinkedGiRuntime _settle;
            TexelLinkedGiLayer[] _settleLights;
            CommandBuffer _settleCommands;
            LinkSettings _settings;
            List<Texel> _texels;
            TriangleBvh _bvh;
            TexelLinkedGiPyramid _pyramid;
            Tracing _tracing;
            TexelLinkedGiTracer.FilterScene _scene;
            TexelLinkedGiTracer _tracer;
            TexelLinkedGiTracer.Pending _pending;
            int _pendingFirst;
            int _pendingCount;
            double _dispatched;
            int _next;
            int _slice;
            int _maxSlice;
            float _linksMean;
            int _linksMost;
            uint[] _hashes;
            Vector4[] _aoPositions;
            Vector4[] _aoNormals;
            float[] _aoOpen;
            int _aoNext;

            /// <param name="gpu">Trace and filter the rays on the GPU where it can; else, or false, on the CPU.</param>
            /// <param name="sliceRays">About how many rays the GPU takes at once; 0 sizes each slice by the time the one before took.</param>
            /// <param name="merge">Merge links where that is exact (<see cref="TexelLinkedGiLinks.Finish"/>); off, for tests.</param>
            /// <param name="budget">The most links a texel keeps, at most <see cref="MaxLinks"/>; 0 for the volume's Link Budget.</param>
            /// <param name="smoothing">How widely a hit is spread; 0 for the volume's Smoothing.</param>
            /// <param name="rays">Rays per texel; 0 for the volume's Rays Per Texel.</param>
            public Job(TexelLinkedGiVolume volume, bool gpu = true, int sliceRays = 0, bool merge = true, int budget = 0, float smoothing = 0f,
                int rays = 0) {
                _volume = volume;
                _gpu = gpu;
                _sliceRays = sliceRays;
                _merge = merge;
                _budget = budget;
                _smoothing = smoothing;
                _rays = rays;
            }

            /// <summary>What the bake is doing, for its progress bar.</summary>
            public string Stage { get; private set; } = "Collecting static geometry";
            /// <summary>How far along it is, 0 to 1.</summary>
            public float Fraction { get; private set; }
            /// <summary>
            /// For TexelLinkedGiLinkError: instead of links, the light along each texel's rays, from the light each texel sends, per
            /// light (at most TexelLinkedGiTracer.ReferenceLights) per texel. Needs the GPU.
            /// </summary>
            public float[] ReferenceLight { get; set; }
            public int ReferenceLightCount { get; set; }
            /// <summary>With <see cref="ReferenceLight"/>: what each texel receives, per light per texel.</summary>
            public float[] ReferenceIncoming { get; private set; }
            /// <summary>The bake, once <see cref="Step"/> has returned false.</summary>
            public Result Result { get; private set; }

            public void Cancel() => _cancel.Cancel();

            /// <summary>Steps the bake to its end, waiting for the GPU and the CPU at each step: for tests and short bakes.</summary>
            public Result RunToEnd() {
                while (Step(true)) {
                }
                return Result;
            }

            /// <summary>
            /// One step on the main thread: reading the scene, a slice's dispatch, a check on work under way, or the result. Returns
            /// whether there is more to do. With <paramref name="wait"/> it waits for the GPU and the worker threads instead of
            /// returning early.
            /// </summary>
            public bool Step(bool wait) {
                _cancel.Token.ThrowIfCancellationRequested();
                switch (_phase) {
                    case Phase.Collect:
                        Collect();
                        return true;
                    case Phase.Prepare:
                        if (Ready(_task, wait)) {
                            StartTracing();
                        }
                        return true;
                    case Phase.Trace:
                        StepTrace(wait);
                        return true;
                    case Phase.Occlusion:
                        StepOcclusion();
                        return true;
                    case Phase.Finish:
                        if (!Ready(_task, wait)) {
                            return true;
                        }
                        if (CanSettle) {
                            StartSettle();
                            return true;
                        }
                        Build();
                        return false;
                    case Phase.Settle:
                        if (StepSettle()) {
                            return true;
                        }
                        Build();
                        return false;
                    default:
                        return false;
                }
            }

            // On the main thread: what Unity holds, the meshes, materials and renderers in the volume, and the rects.
            void Collect() {
                _layout = TexelLinkedGiLayout.Of(_volume);
                // The bake works relative to the volume's centre, and only what it writes is in the world: a ray leaves its
                // surface by a few units in the last place of its coordinates (TexelLinkedGiRays.Offset), which 5 km from the
                // world's origin would be 12 cm, more than a wall.
                _origin = _volume.transform.position;
                _openings = _layout.Openings.Select(o => new TexelLinkedGiRays.Opening(o, _origin)).ToArray();
                _receivers = new List<Receiver>();
                _vertices = new List<Vector3>();
                _indices = new List<int>();
                _owners = new List<TriangleOwner>();
                _clock.Start();
                var inputs = new List<(Bounds, ulong)>();
                _groups = EmissionGroups(_volume, _receivers);
                _bakedLights = BakedLights(_volume, out _constantLights);
                _occluders = TexelLinkedGiBaker.Collect(_volume, _origin, _receivers, _vertices, _indices, _owners, inputs);
                _atlas = Pack(_receivers, _volume, _layout);
                _settings = new LinkSettings {
                    Rays = _rays > 0 ? _rays : _volume.RaysPerTexel,
                    Budget = Mathf.Clamp(_budget > 0 ? _budget : _volume.LinkBudget, 1, MaxLinks),
                    Smoothing = _smoothing > 0f ? _smoothing : _volume.Smoothing,
                    Merge = _merge,
                };
                _useGpu = _gpu && TexelLinkedGiTracer.Supported;
                _hashes = RoomHashes(_layout, inputs, _openings, _settings, _volume.TexelSize, _volume.ExteriorTexelSize, _volume.OcclusionRadius);
                Mark("reading the scene");
                CancellationToken cancel = _cancel.Token;
                _task = Task.Run(() => Prepare(cancel), cancel);
                Stage = "Laying out texels";
                Fraction = 0.05f;
                _phase = Phase.Prepare;
            }

            // On a worker thread: the texels, the tree, the texels inside geometry, rooms, the pyramid, and what the GPU needs.
            void Prepare(CancellationToken cancel) {
                var texels = new List<Texel>();
                for (int r = 0; r < _receivers.Count; r++) {
                    Rasterise(_receivers[r], r, texels);
                }
                Mark("laying out texels");
                Stage = "Building the ray hierarchy";
                _bvh = new TriangleBvh(_vertices, _indices);
                Mark("building the tree");
                Stage = "Finding texels inside geometry";
                texels = DropBuried(texels, _bvh, _openings, Workers(cancel));
                Mark("finding buried sample points");
                FindNeighbours(texels, _bvh, _openings, Workers(cancel));
                Mark("finding neighbours");
                AssignRooms(texels, _layout, _origin);
                // In order of room, so that a layer keeps its light per room in one block (TexelLinkedGiData.RoomFirst).
                texels = texels.OrderBy(t => t.Room).ToList();
                Stage = "Building the pyramid";
                _pyramid = new TexelLinkedGiPyramid(texels.Select(t => new TexelLinkedGiPyramid.Texel {
                    Receiver = t.Receiver, X = t.X - Border, Y = t.Y - Border, Chart = t.Chart, Room = t.Room, Area = t.Area, Neighbours = t.Neighbours,
                }).ToList());
                if (_pyramid.NodeCount > 0xFFFFF) {
                    throw new InvalidOperationException($"{texels.Count:N0} texels and {_pyramid.NodeCount - texels.Count:N0} nodes above them; " +
                        "a volume holds at most 1,048,575 together. Make it smaller or its texels larger.");
                }
                MapPixels(_receivers, texels);
                if (_useGpu && ReferenceLight == null) {
                    OcclusionPoints(texels, _receivers, out _aoPositions, out _aoNormals);
                }
                foreach (Texel texel in texels) {
                    texel.Pattern = TexelLinkedGiRays.Pattern(texel.Position, texel.Normal);
                }
                _texels = texels;
                _tracing = new Tracing(texels, _receivers, _owners, _bvh, _origin, _pyramid, _settings, _layout, _openings);
                if (_useGpu) {
                    _scene = FilterSceneOf(texels, _receivers, _owners, _pyramid, _atlas);
                }
                Mark("building the pyramid");
            }

            // On the main thread: the GPU's tracer, with the scene uploaded once.
            void StartTracing() {
                if (ReferenceLight != null && !_useGpu) {
                    throw new InvalidOperationException("A reference of the light along the rays needs compute shaders.");
                }
                if (_useGpu) {
                    _tracer = new TexelLinkedGiTracer(_vertices, _indices, _layout.Openings, _origin);
                    _tracer.SetScene(_scene);
                    if (ReferenceLight != null) {
                        _tracer.SetReferenceLight(ReferenceLight, ReferenceLightCount, _texels.Count);
                        ReferenceIncoming = new float[ReferenceLightCount * _texels.Count];
                    }
                    _scene = null;
                }
                int rays = _settings.Rays;
                _maxSlice = Mathf.Max(1, MaxSliceRays / rays);
                _slice = Mathf.Clamp((_sliceRays > 0 ? _sliceRays : FirstSliceRays) / rays, 1, _maxSlice);
                Stage = string.Format(CultureInfo.InvariantCulture, "Tracing {0:N0} rays", (long)_texels.Count * rays);
                Fraction = 0.1f;
                Mark("uploading to the GPU");
                _phase = Phase.Trace;
            }

            void StepTrace(bool wait) {
                CancellationToken cancel = _cancel.Token;
                // A slice back from the GPU: finished on the worker threads while the GPU takes the next.
                if (_pending != null && (wait || _pending.Done)) {
                    if (ReferenceIncoming != null) {
                        float[] light = _tracer.CollectReference(_pending);
                        _traceWatch.Stop();
                        for (int t = 0; t < _pendingCount; t++) {
                            for (int l = 0; l < ReferenceLightCount; l++) {
                                ReferenceIncoming[l * _texels.Count + _pendingFirst + t] = light[t * TexelLinkedGiTracer.ReferenceLights + l];
                            }
                        }
                        _pending = null;
                    } else {
                        uint[] words = _spare.Count > 0 ? _spare.Pop() : null;
                        TexelLinkedGiTracer.FilterResults results = _tracer.CollectFilter(_pending, ref words);
                        _traceWatch.Stop();
                        double took = _traceWatch.Elapsed.TotalSeconds - _dispatched;
                        // Slices sized by their time, about SliceSeconds each, growing at most twice a step: no submission keeps
                        // the GPU long enough for Windows to reset it, as Baked GI's bake. The time includes waiting for frames.
                        if (_sliceRays <= 0 && _pendingCount == _slice) {
                            _slice = Mathf.Clamp((int)(_slice * Math.Min(2.0, SliceSeconds / Math.Max(took, 1e-3))), 1, _maxSlice);
                        }
                        int first = _pendingFirst;
                        _pending = null;
                        _inFlight.Add((Task.Run(() => _tracing.TakeFromGpu(first, results, Workers(cancel)), cancel), words));
                    }
                }
                for (int k = _inFlight.Count - 1; k >= 0; k--) {
                    if (_inFlight[k].task.IsCompleted) {
                        Ready(_inFlight[k].task, false);
                        if (_inFlight[k].words != null) {
                            _spare.Push(_inFlight[k].words);
                        }
                        _inFlight.RemoveAt(k);
                    }
                }
                // At most two slices on the worker threads and one on the GPU: memory stays bounded.
                if (_pending != null || _inFlight.Count >= 2) {
                    if (wait && _pending == null) {
                        Ready(_inFlight[0].task, true);
                    }
                    return;
                }
                int count = _texels.Count;
                if (_next < count) {
                    int sliceCount = Mathf.Min(_slice, count - _next);
                    if (_tracer != null) {
                        _pendingFirst = _next;
                        _pendingCount = sliceCount;
                        _dispatched = _traceWatch.Elapsed.TotalSeconds;
                        _traceWatch.Start();
                        _pending = ReferenceIncoming != null
                            ? _tracer.DispatchReference(_next, sliceCount, _settings.Rays, MaxRayDistance)
                            : _tracer.DispatchFilter(_next, sliceCount, _settings.Rays, _settings.Smoothing, MaxRayDistance);
                    } else {
                        int first = _next;
                        _inFlight.Add((Task.Run(() => _tracing.TraceOnCpu(first, sliceCount, Workers(cancel)), cancel), null));
                    }
                    _next += sliceCount;
                    Fraction = 0.1f + 0.85f * _next / count;
                    return;
                }
                if (_inFlight.Count > 0) {
                    if (wait) {
                        Ready(_inFlight[0].task, true);
                    }
                    return;
                }
                Mark("tracing, filtering and finishing links");
                if (_tracer != null && _aoPositions != null) {
                    _tracer.SetOcclusionPoints(_aoPositions, _aoNormals);
                    _aoOpen = new float[_aoPositions.Length];
                    Stage = string.Format(CultureInfo.InvariantCulture, "Tracing contact occlusion from {0:N0} points", _aoPositions.Length);
                    _phase = Phase.Occlusion;
                    return;
                }
                StartFinish();
            }

            // Contact occlusion on the GPU, a slice an update (Docs/texel-linked-realtime-gi/design.md, Ambient occlusion).
            void StepOcclusion() {
                int count = Mathf.Min(AoSlice, _aoPositions.Length - _aoNext);
                float[] open = _tracer.TraceOcclusion(_aoNext, count, _volume.OcclusionRadius);
                Array.Copy(open, 0, _aoOpen, _aoNext, count);
                _aoNext += count;
                Fraction = 0.95f + 0.01f * _aoNext / Mathf.Max(_aoPositions.Length, 1);
                if (_aoNext < _aoPositions.Length) {
                    return;
                }
                Mark("tracing contact occlusion");
                StartFinish();
            }

            // On a worker thread: the links written, the light texture's padding, contact occlusion's blocks and the probes.
            void StartFinish() {
                CancellationToken cancel = _cancel.Token;
                Stage = "Writing the links and baking the probes";
                Fraction = 0.96f;
                _task = Task.Run(() => {
                    if (ReferenceIncoming == null) {
                        _tracing.Finish(out _linksMean, out _linksMost);
                    }
                    _tracing.Data.AtlasWidth = _atlas.x;
                    _tracing.Data.AtlasHeight = _atlas.y;
                    _tracing.Data.Padding = Padding(_receivers, out _tracing.Data.PaddingCount);
                    _tracing.Data.RoomHashes = _hashes;
                    _tracing.Data.RoomReach = RoomReach(_tracing.Data);
                    GiMesh(_vertices, _indices, _owners, _receivers, _origin, _tracing.Data);
                    if (_aoOpen != null) {
                        OcclusionBlocks(_texels, _aoOpen, _tracing.Data);
                    }
                    if (ReferenceIncoming == null) {
                        ProbeSet probes = BakeProbes(_texels, _receivers, _owners, _bvh, _origin, _pyramid, _settings, _layout, _openings, Workers(cancel));
                        TexelLinkedGiData data = _tracing.Data;
                        data.ProbeCount = probes.Positions.Count;
                        data.ProbePositions = probes.Positions.ToArray();
                        data.ProbeSky = probes.Sky.ToArray();
                        data.ProbeLinkRanges = probes.Ranges.ToArray();
                        data.ProbeLinks = probes.Links.ToArray();
                        data.ProbeDistances = probes.Distances.ToArray();
                    }
                }, cancel);
                _phase = Phase.Finish;
            }

            // The layers that load settled (Docs/texel-linked-realtime-gi/design.md, Layers: ready at load) need the GPU; a
            // reference bake has no use for them.
            bool CanSettle => _useGpu && ReferenceIncoming == null && SystemInfo.supportsComputeShaders
                && Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath) != null;

            // On the main thread: the runtime on the bake's data, with the layers that load settled: the sky's four
            // patterns, the constant layer with its constant lights, each emission group, and each Mixed light, in white.
            void StartSettle() {
                Stage = "Settling the sky's, the glow's and the Mixed lights' light";
                Fraction = 0.98f;
                _settle = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), _tracing.Data, false) {
                    SettleBounces = BakeBounces,
                };
                if (_constantLights.Length > 0) {
                    _settle.SetLights(_settle.EmissionLayers[0], _constantLights);
                }
                _settleLights = new TexelLinkedGiLayer[_bakedLights.Length];
                for (int i = 0; i < _bakedLights.Length; i++) {
                    TexelLinkedGiLights.Source source = TexelLinkedGiLights.Read(_bakedLights[i]);
                    source.Colour = Color.white;
                    _settleLights[i] = _settle.AddLight(source);
                }
                _settleCommands = new CommandBuffer { name = "Texel Linked GI bake" };
                _phase = Phase.Settle;
            }

            // On the main thread: a few updates of the layers, and once all settled, their light written into the data.
            // Returns whether there is more to do.
            bool StepSettle() {
                for (int i = 0; i < SettleUpdatesPerStep; i++) {
                    if (AllSettled()) {
                        break;
                    }
                    _settleCommands.Clear();
                    _settle.Record(_settleCommands);
                    Graphics.ExecuteCommandBuffer(_settleCommands);
                }
                if (!AllSettled()) {
                    return true;
                }
                _settle.FinishPruning();
                TexelLinkedGiData data = _tracing.Data;
                data.BakedLightCount = _bakedLights.Length;
                for (int p = 0; p < _settle.SkyLayers.Length; p++) {
                    AddBaked(data, _settle.SkyLayers[p], TexelLinkedGiLayer.LayerKind.Sky, p);
                }
                for (int g = 0; g < _settle.EmissionLayers.Length; g++) {
                    AddBaked(data, _settle.EmissionLayers[g], TexelLinkedGiLayer.LayerKind.Emission, g);
                }
                for (int i = 0; i < _settleLights.Length; i++) {
                    AddBaked(data, _settleLights[i], TexelLinkedGiLayer.LayerKind.Light, i);
                }
                _settle.Dispose();
                _settle = null;
                _settleCommands.Release();
                _settleCommands = null;
                Mark("settling the layers that load ready");
                return false;
            }

            bool AllSettled() {
                foreach (TexelLinkedGiLayer layer in _settle.Layers) {
                    if (!layer.Settled) {
                        return false;
                    }
                }
                return true;
            }

            void AddBaked(TexelLinkedGiData data, TexelLinkedGiLayer layer, TexelLinkedGiLayer.LayerKind kind, int source) {
                if (layer == null) {
                    return;
                }
                uint[] light = _settle.ReadLayerWords(layer);
                TexelLinkedGiLights.Source pose = layer.Kind == TexelLinkedGiLayer.LayerKind.Light ? layer.Lights[0] : default;
                data.AddBaked(new TexelLinkedGiData.BakedLayer(kind, source, light.Length / 2, layer.Rooms, pose), light);
            }

            // On the main thread: the result, with the renderers that read it.
            void Build() {
                var rects = new Vector4[_receivers.Count];
                for (int r = 0; r < _receivers.Count; r++) {
                    Receiver receiver = _receivers[r];
                    rects[r] = new Vector4((float)receiver.Size / _atlas.x, (float)receiver.Size / _atlas.y,
                        (float)(receiver.AtlasX + Border) / _atlas.x, (float)(receiver.AtlasY + Border) / _atlas.y);
                }
                Vector3 origin = _origin;
                Result = new Result {
                    Data = _tracing.Data,
                    Receivers = _receivers.Select(r => r.Renderer).ToArray(),
                    Rects = rects,
                    Occluders = _occluders,
                    Triangles = _bvh.TriangleCount,
                    LinksMean = _linksMean,
                    LinksMost = _linksMost,
                    Pyramid = _pyramid,
                    AoPoints = _aoPositions,
                    AoOpen = _aoOpen,
                    Layout = _layout,
                    TraceSeconds = _traceWatch.Elapsed.TotalSeconds,
                    RayFates = _tracing.Fates,
                    Overflow = _tracing.Overflow / (double)TexelLinkedGiLinks.One,
                    GpuRaysTraced = _tracing.Traced,
                    BytesReadBack = _tracer?.BytesReadBack ?? 0,
                    BakedLights = _bakedLights ?? Array.Empty<Light>(),
                    EmissionGroups = _groups ?? Array.Empty<TexelLinkedGiEmission>(),
                    SplitTexels = _texels.Where(t => t.Split).Select(t => origin + t.Position).ToArray(),
                    SampleCentres = _texels.Select(t => origin + t.SamplePositions.Aggregate(Vector3.zero, (sum, p) => sum + p) / t.SamplePositions.Count)
                        .ToArray(),
                };
                Mark("writing the links and baking the probes");
                Result.Stages = string.Join(", ", _stages.Select(s => string.Format(CultureInfo.InvariantCulture, "{0} {1:N2} s", s.stage, s.seconds)))
                    + string.Format(CultureInfo.InvariantCulture, "; the links finished on worker threads in {0:N2} s of their time", _tracing.WorkerSeconds);
                Stage = "Done";
                Fraction = 1f;
                _phase = Phase.Done;
                _tracer?.Dispose();
                _tracer = null;
            }

            // Records how long the bake took since the last mark, as a stage.
            void Mark(string stage) {
                double now = _clock.Elapsed.TotalSeconds;
                lock (_stages) {
                    _stages.Add((stage, now - _marked));
                    _marked = now;
                }
            }

            // Whether a worker's task has ended, waiting for it if asked; its exception, if any, as the step's own.
            static bool Ready(Task task, bool wait) {
                if (wait) {
                    try {
                        task.Wait();
                    } catch (AggregateException) {
                        // Rethrown below as the task's own exception.
                    }
                }
                if (!task.IsCompleted) {
                    return false;
                }
                if (task.IsFaulted) {
                    Exception inner = task.Exception.InnerExceptions.Count == 1 ? task.Exception.InnerException : task.Exception;
                    ExceptionDispatchInfo.Capture(inner).Throw();
                }
                if (task.IsCanceled) {
                    throw new OperationCanceledException();
                }
                return true;
            }

            public void Dispose() {
                _settle?.Dispose();
                _settle = null;
                _settleCommands?.Release();
                _settleCommands = null;
                _cancel.Cancel();
                foreach ((Task task, _) in _inFlight) {
                    try {
                        task.Wait();
                    } catch (AggregateException) {
                        // Cancelled or failed: either way nothing waits for it.
                    }
                }
                try {
                    _task?.Wait();
                } catch (AggregateException) {
                    // As above.
                }
                _tracer?.Dispose();
                _tracer = null;
                _cancel.Dispose();
            }
        }

        // What the GPU's filter needs (TexelLinkedGiTracer.FilterScene): per texel its sample points and flags, per triangle
        // its atlas UVs, receiver and texels per metre, the atlas's pixel-to-texel map, and the pyramid's blocks.
        static TexelLinkedGiTracer.FilterScene FilterSceneOf(List<Texel> texels, List<Receiver> receivers, List<TriangleOwner> owners,
            TexelLinkedGiPyramid pyramid, Vector2Int atlas) {
            var scene = new TexelLinkedGiTracer.FilterScene { AtlasWidth = atlas.x };
            var info = new uint[texels.Count * 4];
            var positions = new List<Vector4>(texels.Count * MaxSamplePoints);
            var normals = new List<Vector4>(texels.Count * MaxSamplePoints);
            for (int t = 0; t < texels.Count; t++) {
                Texel texel = texels[t];
                info[t * 4] = (uint)positions.Count;
                info[t * 4 + 1] = (uint)texel.SamplePositions.Count;
                info[t * 4 + 2] = texel.Pattern;
                info[t * 4 + 3] = texel.Partial ? 1u : 0u;
                for (int s = 0; s < texel.SamplePositions.Count; s++) {
                    positions.Add(texel.SamplePositions[s]);
                    normals.Add(texel.SampleNormals[s]);
                }
            }
            scene.TexelInfo = info;
            scene.SamplePositions = positions.ToArray();
            scene.SampleNormals = normals.ToArray();
            scene.TexelNormals = texels.Select(t => (Vector4)t.Normal).ToArray();

            // A receiver's index as a float's value, -1 for an occluder: as bits, small indices would be denormals, which a GPU
            // may flush to zero.
            scene.TriangleInfo = new Vector4[owners.Count * 2];
            for (int t = 0; t < owners.Count; t++) {
                TriangleOwner owner = owners[t];
                if (owner.Receiver < 0) {
                    scene.TriangleInfo[t * 2 + 1] = new Vector4(0f, 0f, -1f, 0f);
                    continue;
                }
                Receiver receiver = receivers[owner.Receiver];
                Vector2 corner = new Vector2(receiver.AtlasX + Border, receiver.AtlasY + Border);
                Vector2 a = corner + receiver.Uv1[owner.A] * receiver.Size;
                Vector2 b = corner + receiver.Uv1[owner.B] * receiver.Size;
                Vector2 c = corner + receiver.Uv1[owner.C] * receiver.Size;
                scene.TriangleInfo[t * 2] = new Vector4(a.x, a.y, b.x, b.y);
                scene.TriangleInfo[t * 2 + 1] = new Vector4(c.x, c.y, owner.Receiver,
                    receiver.TexelsPerMetre[owner.Triangle]);
            }

            scene.Receivers = new uint[receivers.Count * 4];
            scene.PixelTexels = Enumerable.Repeat(TexelLinkedGiTracer.NoTriangle, atlas.x * atlas.y).ToArray();
            for (int r = 0; r < receivers.Count; r++) {
                Receiver receiver = receivers[r];
                scene.Receivers[r * 4] = (uint)receiver.AtlasX;
                scene.Receivers[r * 4 + 1] = (uint)receiver.AtlasY;
                scene.Receivers[r * 4 + 2] = (uint)receiver.Side;
                for (int y = 0; y < receiver.Side; y++) {
                    for (int x = 0; x < receiver.Side; x++) {
                        int texel = receiver.PixelTexel[y * receiver.Side + x];
                        if (texel >= 0) {
                            scene.PixelTexels[(receiver.AtlasY + y) * atlas.x + receiver.AtlasX + x] =
                                (uint)texel | (receiver.OwnTexel[y * receiver.Side + x] ? 0x80000000u : 0u);
                        }
                    }
                }
            }

            scene.TexelBlocks = pyramid.TexelBlock.Select(b => (uint)b).ToArray();
            scene.Blocks = new uint[pyramid.BlockCount * 4];
            for (int b = 0; b < pyramid.BlockCount; b++) {
                scene.Blocks[b * 4] = (uint)pyramid.BlockNode[b];
                scene.Blocks[b * 4 + 1] = pyramid.BlockValid[b] ? 1u : 0u;
                scene.Blocks[b * 4 + 2] = (uint)pyramid.BlockX[b];
                scene.Blocks[b * 4 + 3] = (uint)pyramid.BlockY[b];
            }
            scene.BlockNeighbours = pyramid.BlockNeighbours.Select(b => b == TexelLinkedGiPyramid.NoBlock ? TexelLinkedGiTracer.NoTriangle : (uint)b)
                .ToArray();
            return scene;
        }
    }
}
