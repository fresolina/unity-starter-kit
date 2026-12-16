using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// Bakes a volume's light (Docs/baked-gi/design.md, Bake): the emission, the sky's four patterns and every static light
    /// (Mode Mixed), each converged alone by the ray engine, in the background on Editor updates a slice of time each. The
    /// engine holds a few lights at once, so they are baked in groups, as many as the scene needs. What each source gives
    /// each room is kept apart, and baked again with doors shut only where they change it: first all doors open, then each
    /// door shut alone, which tells which doors a room's light follows, then the combinations of those. Written next to the
    /// built data as the only thing a player needs.
    /// </summary>
    // Editor-only bake state, not play state: a bake runs from EditorApplication.update and must not lose s_job under its Tick,
    // and the file caches stay valid across play mode.
    [NoAutoStaticsCleanup]
    public static class BakedGiBaker {
        // Time spent per Editor update, in milliseconds: frames are recorded and run until it is used up.
        const int SliceMilliseconds = 100;
        // Records traced per frame: the whole volume, below the 65,535 thread groups a dispatch may have. Which records a
        // frame traces decides what their rays read of the others, so the budget is the same in every bake and two bakes of
        // one scene come out alike. Only a frame that takes over SlowFrameMs halves it, so that the driver does not reset a
        // GPU that takes too long (about 2 s on Windows); such a bake is not repeatable. A frame here takes tens of ms.
        const int BakeBudget = 65535;
        const double SlowFrameMs = 500.0;
        // How long a step waits for work on another thread before it gives the Editor its turn.
        const int WaitMilliseconds = 10;
        // Updates composed before a pass's first light texture is read: the engine fades its records in over some, and
        // a level published late in the pass may still be fading. Every source after it is composed once.
        const int ComposeFrames = 24;
        // A switch changes what a source gives a room when the room's light differs between its two states by more than
        // this share of it, summed over its pixels: the rays of two bakes differ by noise below it.
        const float DependencyThreshold = 0.03f;
        // A source is stored for a room only where it gives it more than this share of the brightest light it gives
        // anywhere: below it, the light is too faint to see and would be stored for every room a doorway links.
        const float VisibleShare = 1f / 2000f;

        // The sources, in the order of the bake's layers: the emission, the sky's four patterns, then the baked lights.
        const int EmissionSource = 0;
        const int SkySource = 1;
        const int LightSource = SkySource + BakedGiLights.SkyLayers;

        // What a source gives a room in one state of the doors: the room's blocks' pixels, and its probe.
        sealed class RoomLight {
            public uint[] Pixels;
            public Vector4[] SH;
        }

        // A state of the doors: which are shut, and per source baked in it, its light per room.
        sealed class State {
            public int[] Closed = Array.Empty<int>();
            public readonly Dictionary<int, Dictionary<int, RoomLight>> Sources = new Dictionary<int, Dictionary<int, RoomLight>>();
        }

        // One run of the engine to convergence: a state, a group of lights, and the sources read from it.
        sealed class Pass {
            public State State;
            public Light[] Lights;
            public List<int> Sources;
        }

        // A room's blocks of the light texture, and per block which of its pixels are the room's.
        struct RoomBlocks {
            public int[] Blocks;
            public ulong[] Masks;
        }

        enum Stage { Open, OneShut, Combinations }

        sealed class Job {
            public BakedGiVolume Volume;
            public BakedGiData Data;
            public BakedGiSwitch[] Switches;
            public Light[] Baked;
            public BakedGiRuntime Runtime;
            public BakedGiLights Lights;
            public Stage Stage;
            public readonly Queue<Pass> Passes = new Queue<Pass>();
            public Pass Pass;
            public int Done, Planned;
            public readonly Dictionary<string, State> States = new Dictionary<string, State>();
            // Per source and room it is stored for, the switches that change it.
            public readonly Dictionary<(int source, int room), List<int>> Follows = new Dictionary<(int, int), List<int>>();
            public float[] Peaks;
            public int ProgressId;
            public int Frames;
            public float Progress;
            public Stopwatch Clock;
            public long RayCount;
            public byte[] Ao;
            public int[] RoomByCell;
            public RoomBlocks[] Rooms;
            public int[] PixelRooms;
            // The shadow masks, traced after the light.
            public BakedGiMaskBaker Masks;
            // What follows a settled pass, or the last mask: the CPU's part runs on other threads, so the Editor does not freeze.
            public IEnumerator<Task> Conclusion;
            public readonly BakedGiBakeTimes Times = new BakedGiBakeTimes();
        }

        static Job s_job;

        /// <summary>The timings of the bake running, or of the last one.</summary>
        internal static BakedGiBakeTimes LastTimes { get; private set; }

        /// <summary>Whether a bake is running; one at a time.</summary>
        public static bool Baking => s_job != null;

        /// <summary>The running bake's volume, and how far it has come, 0 to 1.</summary>
        public static BakedGiVolume Volume => s_job?.Volume;
        public static float Progress => s_job?.Progress ?? 0f;

        /// <summary>
        /// The lights a bake of this scene holds: lights in the GI whose Mode is Mixed, switched on or off. A light that is
        /// off, by its component or its GameObject, is baked where it stands, and its layer is composed with its multiplier
        /// when it comes on: a moon by day, or a lamp not yet lit.
        /// </summary>
        public static Light[] StaticLights() => Object.FindObjectsByType<Light>(FindObjectsInactive.Include)
            .Where(IsStatic)
            // Lamps of one name by where they stand: the search returns them in no set order, and theirs is the layers'.
            .OrderBy(l => l.name, StringComparer.Ordinal)
            .ThenBy(l => l.transform.position.x).ThenBy(l => l.transform.position.y).ThenBy(l => l.transform.position.z)
            .ToArray();

        static bool IsStatic(Light light) =>
            BakedGiPlacement.InGi(light) && light.lightmapBakeType == LightmapBakeType.Mixed;

        /// <summary>The switches a bake of this volume holds: its listed ones.</summary>
        public static BakedGiSwitch[] SwitchesOf(BakedGiVolume volume) => volume.ExplicitRooms.Length == 0
            ? volume.Switches.ToArray() : volume.Portals.Where(p => p.Door != null).Select(p => p.Door).ToArray();

        /// <summary>
        /// Why a volume's bake no longer holds what it would bake now, one reason each, or none: built again since, a
        /// baked light moved or no longer static, a static light not in it (Docs/baked-gi/design.md, Bake). A light's colour,
        /// intensity and Indirect Multiplier are not part of a bake, nor the sky: its layers hold for any sky.
        /// </summary>
        public static List<string> StaleReasons(BakedGiVolume volume) {
            var reasons = new List<string>();
            if (volume.Bake == null || volume.BuiltData == null) {
                return reasons;
            }
            BakedGiBake bake;
            try {
                bake = Read(volume.Bake);
            } catch (InvalidDataException e) {
                reasons.Add(e.Message);
                return reasons;
            }
            if (bake.BuildHash != DataHash(volume.BuiltData)) {
                reasons.Add("built again since the bake");
            }
            if (bake.SwitchNames.Length != SwitchesOf(volume).Length) {
                reasons.Add("the volume's switches changed");
            }
            if (bake.Layout != null && !volume.Switches.SequenceEqual(SwitchesOf(volume))) {
                reasons.Add("portal switch references changed");
            }
            var baked = new HashSet<Light>();
            foreach (BakedGiBake.Layer layer in bake.Layers) {
                if (layer.Source != BakedGiBake.Source.Light) {
                    continue; // emission and the sky's patterns hold for any sky
                }
                Light light = layer.Index >= 0 && layer.Index < volume.BakedLights.Count ? volume.BakedLights[layer.Index] : null;
                if (light == null) {
                    reasons.Add("a baked light has been deleted");
                    continue;
                }
                baked.Add(light);
                if (!IsStatic(light)) {
                    reasons.Add($"{light.name} is no longer a static light in the GI (Mode Mixed, Indirect Multiplier above 0)");
                } else if (BakedGiPlacement.Moved(layer.Placement, BakedGiPlacement.Of(light))) {
                    reasons.Add($"{light.name} has moved, or its range or spot angles changed");
                }
            }
            foreach (Light light in StaticLights()) {
                if (!baked.Contains(light)) {
                    reasons.Add($"{light.name} is a static light (Mode Mixed) not in the bake");
                }
            }
            return reasons;
        }

        internal static BakedGiBake Read(TextAsset asset) => BakedGiPreviewCache.Read(asset);

        internal static ulong DataHash(TextAsset asset) => BakedGiPreviewCache.DataHash(asset);

        /// <summary>Starts baking a volume in the background. Throws when it has no built data or a bake is running.</summary>
        public static void Start(BakedGiVolume volume) {
            if (s_job != null) {
                throw new InvalidOperationException("A baked GI bake is already running.");
            }
            if (BakedGiBuildJob.Building) {
                throw new InvalidOperationException("A baked GI build is running: wait for it or cancel it before baking.");
            }
            if (volume.BuiltData == null) {
                throw new InvalidOperationException($"{volume.name} is not built: build it before baking.");
            }
            Begin(volume, BakedGiData.FromBytes(volume.BuiltData.bytes));
            AssemblyReloadEvents.beforeAssemblyReload += Cancel;
            EditorApplication.update += Tick;
        }

        static Job Begin(BakedGiVolume volume, BakedGiData data) {
            if ((data.Layout != null || volume.ExplicitRooms.Length > 0) &&
                BakedGiBuilder.StaleReasons(data, BakedGiBuilder.Inputs(volume)).Count != 0) {
                throw new InvalidOperationException("The explicit layout or its geometry changed. Build Geometry before baking.");
            }
            var job = new Job {
                Volume = volume, Data = data, Baked = StaticLights(), Switches = SwitchesOf(volume), Clock = Stopwatch.StartNew(),
            };
            job.Peaks = new float[LightSource + job.Baked.Length];
            job.ProgressId = UnityEditor.Progress.Start($"Baking GI: {volume.name}",
                $"the sky, emission and {job.Baked.Length} static light{(job.Baked.Length == 1 ? "" : "s")}, {job.Switches.Length} door{(job.Switches.Length == 1 ? "" : "s")}");
            UnityEditor.Progress.RegisterCancelCallback(job.ProgressId, () => {
                Stop(UnityEditor.Progress.Status.Canceled);
                return true;
            });
            s_job = job;
            LastTimes = job.Times;
            try {
                using (job.Times.Measure("plan")) {
                    Plan(job, StateOf(job, Array.Empty<int>()), Enumerable.Range(0, LightSource + job.Baked.Length));
                }
                BeginPass(job);
            } catch (Exception) {
                Stop(UnityEditor.Progress.Status.Failed);
                throw;
            }
            return job;
        }

        /// <summary>Bakes built data at once, blocking, and writes nothing: for tests.</summary>
        internal static BakedGiBake BakeNow(BakedGiVolume volume, BakedGiData data, Action afterStep = null) {
            if (s_job != null) {
                throw new InvalidOperationException("A baked GI bake is already running.");
            }
            Job job = Begin(volume, data);
            try {
                while (!Step(job)) {
                    afterStep?.Invoke();
                    Await(job.Conclusion?.Current);
                }
                while (!job.Masks.Step()) {
                    afterStep?.Invoke();
                    Await(job.Masks.Working);
                }
                BakedGiBake bake = Header(job, 0ul);
                Fill(job, bake);
                return bake;
            } finally {
                Stop(UnityEditor.Progress.Status.Succeeded);
            }
        }

        // BakeNow blocks, so it waits for another thread's work in full: it then takes the same steps in every bake.
        static void Await(Task task) => ((IAsyncResult)task)?.AsyncWaitHandle.WaitOne();

        /// <summary>Stops the running bake, writing nothing.</summary>
        public static void Cancel() => Stop(UnityEditor.Progress.Status.Canceled);

        static State StateOf(Job job, int[] closed) {
            string key = string.Join(",", closed);
            if (!job.States.TryGetValue(key, out State state)) {
                job.States[key] = state = new State { Closed = closed };
            }
            return state;
        }

        // The passes that read these sources in a state: one per group of lights that holds one, the emission and the sky
        // with the first. A light's group is the same in every state, so that its rays are, and only the doors differ.
        static void Plan(Job job, State state, IEnumerable<int> sources) {
            var groups = new SortedDictionary<int, List<int>>();
            foreach (int source in sources) {
                int group = source < LightSource ? 0 : (source - LightSource) / BakedGiLights.MaxLights;
                if (!groups.TryGetValue(group, out List<int> list)) {
                    groups[group] = list = new List<int>();
                }
                list.Add(source);
            }
            foreach (KeyValuePair<int, List<int>> group in groups) {
                job.Passes.Enqueue(new Pass {
                    State = state, Sources = group.Value,
                    Lights = job.Baked.Skip(group.Key * BakedGiLights.MaxLights).Take(BakedGiLights.MaxLights).ToArray(),
                });
                job.Planned++;
            }
        }

        // A fresh engine for the pass: its lights, and its shut doors as slabs in the light's way.
        static void BeginPass(Job job) {
            job.Pass = job.Passes.Dequeue();
            job.Times.BeginPass(job.Pass.State.Closed, job.Pass.Sources);
            using var timing = job.Times.Measure("engine setup");
            job.Runtime?.Dispose();
            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            job.Runtime = new BakedGiRuntime(compute, job.Data, roomProbes: true) {
                RaysPerTexel = job.Volume.BakeRaysPerTexel, Budget = BakeBudget, ProbeBudget = int.MaxValue,
            };
            job.Runtime.SetSlabs(job.Pass.State.Closed.Where(s => job.Switches[s] != null)
                .Select(s => job.Switches[s].ClosedSlab()).ToArray());
            job.Lights = new BakedGiLights(new HashSet<Light>(job.Pass.Lights).Contains, includeInactive: true);
            job.Frames = 0;
        }

        static void Tick() {
            Job job = s_job;
            if (job.Volume == null) {
                Stop(UnityEditor.Progress.Status.Failed);
                return;
            }
            var slice = Stopwatch.StartNew();
            try {
                while (slice.ElapsedMilliseconds < SliceMilliseconds) {
                    if (job.Conclusion != null && job.Masks != null) {
                        // The masks are done: the bake is being put together.
                        if (Finished(job.Conclusion.Current) && !job.Conclusion.MoveNext()) {
                            Stop(UnityEditor.Progress.Status.Succeeded);
                            return;
                        }
                    } else if (job.Masks == null) {
                        Step(job);
                    } else if (job.Masks.Step()) {
                        job.Conclusion = Finish(job);
                    }
                }
            } catch (Exception e) {
                Debug.LogException(e, job.Volume);
                Stop(UnityEditor.Progress.Status.Failed);
                return;
            }
            if (job.Masks != null) {
                UnityEditor.Progress.Report(job.ProgressId, job.Progress, $"shadow masks {job.Masks.Progress:P0}, {job.Clock.Elapsed.TotalSeconds:F0} s");
                return;
            }
            // How far: the passes done of those planned, which the first two stages add to, and in this one the records still
            // listed for rays against them all, never going back.
            int listed = job.Runtime.LastListCounts.Sum();
            int layers = BitCount(job.Lights.Occupied);
            float done = 1f - Mathf.Clamp01(listed / (float)Mathf.Max(1, job.Runtime.RecordCount * layers));
            int expected = job.Stage == Stage.Open ? job.Planned * (1 + job.Switches.Length) : job.Planned;
            job.Progress = Mathf.Max(job.Progress, (job.Done + (job.Frames < 4 ? 0f : done)) / Mathf.Max(1, expected) * 0.99f);
            UnityEditor.Progress.Report(job.ProgressId, job.Progress,
                $"pass {job.Done + 1} of {job.Planned}{(job.Stage == Stage.Open && job.Switches.Length > 0 ? " and more for the doors" : "")}, " +
                $"{job.Clock.Elapsed.TotalSeconds:F0} s");
        }

        // One frame of the engine; true once the last pass is done.
        static bool Step(Job job) {
            if (job.Conclusion != null) {
                return Advance(job);
            }
            var frame = Stopwatch.StartNew();
            uint moved;
            bool changed;
            uint fresh;
            using (job.Times.Measure("trace submit")) {
                moved = job.Lights.Update(out changed, out fresh);
                var commands = new CommandBuffer { name = "Baked GI bake" };
                job.Runtime.Record(commands, BakedGiView.Off, 0, job.Lights.Occupied, moved, fresh, job.Lights.Data,
                    job.Lights.Multipliers, new SHCoefficients(RenderSettings.ambientProbe), changed);
                Graphics.ExecuteCommandBuffer(commands);
                commands.Release();
            }
            // The work lists' counts, which tell the runtime it has settled.
            using (job.Times.Measure("trace wait")) {
                AsyncGPUReadback.WaitAllRequests();
            }
            if (frame.Elapsed.TotalMilliseconds > SlowFrameMs) {
                job.Runtime.Budget = Mathf.Max(job.Runtime.Budget / 2, 64);
            }
            job.Frames++;
            if (job.Frames <= 1 || !job.Runtime.Settled) {
                return false;
            }
            job.Conclusion = Conclude(job);
            return Advance(job);
        }

        // Goes on with what follows a pass once its thread is done, waiting only a moment for it. True when the masks are next.
        static bool Advance(Job job) {
            if (!Finished(job.Conclusion.Current) || job.Conclusion.MoveNext()) {
                return false;
            }
            job.Conclusion = null;
            return job.Masks != null;
        }

        // Whether a thread's work is done, or there is none; waits a few milliseconds for it, and throws what it threw.
        internal static bool Finished(Task task) {
            if (task == null) {
                return true;
            }
            if (!((IAsyncResult)task).AsyncWaitHandle.WaitOne(WaitMilliseconds)) {
                return false;
            }
            task.GetAwaiter().GetResult();
            return true;
        }

        // Runs work on another thread and counts its time to a stage once it is done.
        static IEnumerable<Task> Aside(Job job, string stage, Action work) {
            double seconds = 0;
            yield return Task.Run(() => {
                var time = Stopwatch.StartNew();
                work();
                seconds = time.Elapsed.TotalSeconds;
            });
            job.Times.Add(stage, seconds);
        }

        static IEnumerator<Task> Conclude(Job job) {
            foreach (Task work in Harvest(job)) {
                yield return work;
            }
            job.Done++;
            // A stage done, the next is planned from what it found.
            job.Times.EndPasses();
            while (job.Passes.Count == 0 && job.Stage != Stage.Combinations) {
                Stage next = ++job.Stage;
                foreach (Task work in Aside(job, "plan", () => {
                    if (next == Stage.OneShut) {
                        PlanOneShut(job);
                    } else {
                        PlanCombinations(job);
                    }
                })) {
                    yield return work;
                }
            }
            if (job.Passes.Count == 0) {
                using (job.Times.Measure("mask plan")) {
                    job.Masks = new BakedGiMaskBaker(job.Data, job.Baked, job.Switches, job.Runtime, job.PixelRooms, job.Times);
                }
            } else {
                BeginPass(job);
            }
        }

        // Each door shut alone, for the sources that light a room beside it with the doors open: only their light passes it.
        static void PlanOneShut(Job job) {
            State open = job.States[""];
            for (int s = 0; s < job.Switches.Length; s++) {
                var beside = new List<int>();
                if (s < job.Data.Doorways.Length) {
                    BakedGiData.Doorway doorway = job.Data.Doorways[s];
                    beside.Add(Row(job, doorway.Cell));
                    beside.Add(Row(job, doorway.OtherCell));
                }
                List<int> sources = open.Sources.Where(source => beside.Count == 0 || beside.Any(source.Value.ContainsKey))
                    .Select(source => source.Key).OrderBy(source => source).ToList();
                Plan(job, StateOf(job, new[] { s }), sources);
            }
        }

        // A cell's room, the exterior's for none.
        static int Row(Job job, int cell) =>
            cell >= 0 && cell < job.RoomByCell.Length && job.RoomByCell[cell] >= 0 ? job.RoomByCell[cell] : job.Rooms.Length - 1;

        // Which switches each source's light in each room follows, and the states with several of them shut.
        static void PlanCombinations(Job job) {
            State open = job.States[""];
            var wanted = new Dictionary<State, SortedSet<int>>();
            // Comparing the light is the dear part: every source and room at once, each on its own.
            var shutStates = Enumerable.Range(0, job.Switches.Length).Select(s => StateOf(job, new[] { s })).ToArray();
            var pairs = open.Sources.SelectMany(source => source.Value.Select(room => (source: source.Key, room: room.Key, light: room.Value)))
                .ToArray();
            var followed = new List<int>[pairs.Length];
            Parallel.For(0, pairs.Length, p => {
                (int source, int room, RoomLight light) = pairs[p];
                var follows = followed[p] = new List<int>();
                for (int s = 0; s < shutStates.Length; s++) {
                    if (shutStates[s].Sources.TryGetValue(source, out Dictionary<int, RoomLight> shut)
                        && Differs(light.Pixels, shut[room].Pixels, light.SH, shut[room].SH)) {
                        follows.Add(s);
                    }
                }
            });
            for (int p = 0; p < pairs.Length; p++) {
                (int source, int room, RoomLight _) = pairs[p];
                List<int> follows = followed[p];
                job.Follows[(source, room)] = follows;
                for (int v = 0; v < 1 << follows.Count; v++) {
                    int[] closed = Closed(follows, v);
                    if (closed.Length < 2) {
                        continue;
                    }
                    State state = StateOf(job, closed);
                    if (!wanted.TryGetValue(state, out SortedSet<int> sources)) {
                        wanted[state] = sources = new SortedSet<int>();
                    }
                    sources.Add(source);
                }
            }
            foreach (KeyValuePair<State, SortedSet<int>> state in wanted) {
                Plan(job, state.Key, state.Value);
            }
        }

        // The switches shut in a variant of a part: bit k of the variant is the k-th switch it follows, 1 open.
        static int[] Closed(List<int> follows, int variant) => follows.Where((_, k) => (variant & (1 << k)) == 0).ToArray();

        /// <summary>
        /// Whether a door changes what a source gives a room: its light with the door open and shut differ, summed over the
        /// pixels, or in its probe, by more than <see cref="DependencyThreshold"/> of the light with it open.
        /// </summary>
        internal static bool Differs(uint[] open, uint[] shut, Vector4[] openProbe, Vector4[] shutProbe) {
            double difference = 0, total = 0;
            for (int i = 0; i < open.Length; i++) {
                Vector3 x = BakedGiPacking.Unpack(open[i]), y = BakedGiPacking.Unpack(shut[i]);
                difference += Mathf.Abs(x.x - y.x) + Mathf.Abs(x.y - y.y) + Mathf.Abs(x.z - y.z);
                total += x.x + x.y + x.z;
            }
            if (total > 0 && difference > DependencyThreshold * total) {
                return true;
            }
            double probeDifference = 0, probeTotal = 0;
            for (int i = 0; i < openProbe.Length; i++) {
                for (int k = 0; k < 4; k++) {
                    probeDifference += Mathf.Abs(openProbe[i][k] - shutProbe[i][k]);
                    probeTotal += Mathf.Abs(openProbe[i][k]);
                }
            }
            return probeTotal > 0 && probeDifference > DependencyThreshold * probeTotal;
        }

        // The converged engine's wanted sources, each composed alone at unit strength and split into the rooms.
        static IEnumerable<Task> Harvest(Job job) {
            BakedGiRuntime runtime = job.Runtime;
            BakedGiData data = job.Data;
            job.RayCount += runtime.RecordRays;
            using (job.Times.Measure("packing")) {
                if (job.Rooms == null) {
                    job.Ao = runtime.AoTexture != null ? ReadBytes(job, runtime.AoTexture) : Enumerable.Repeat((byte)255, data.AtlasWidth * data.AtlasHeight * BakedGiBake.AoSide * BakedGiBake.AoSide).ToArray();
                    job.RoomByCell = (int[])runtime.RoomByCell.Clone();
                    if (data.Layout != null && (runtime.RoomProbeCount != data.Layout.Exterior + 1 ||
                        job.RoomByCell.Where((row, slot) => row != slot).Any())) {
                        throw new InvalidOperationException("Explicit room slots and baked probe rows disagree.");
                    }
                    job.PixelRooms = runtime.PixelRooms();
                }
            }
            if (job.Rooms == null) {
                int rooms = runtime.RoomProbeCount;
                foreach (Task work in Aside(job, "packing", () => job.Rooms = BlocksOfRooms(job.PixelRooms, data.AtlasWidth, data.AtlasHeight, rooms))) {
                    yield return work;
                }
            }
            uint occupied = job.Lights.Occupied | BakedGiLights.SkyMask;
            int composes = ComposeFrames;
            foreach (int source in job.Pass.Sources) {
                int layer = source == EmissionSource ? 0 : source < LightSource ? BakedGiLights.SkyFirst + source - SkySource : -1;
                if (layer < 0) {
                    Light light = job.Baked[source - LightSource];
                    for (int l = 1; l < BakedGiLights.LightLayers; l++) {
                        if (job.Lights.LightOf(l) == light) {
                            layer = l;
                        }
                    }
                    if (layer < 0) {
                        throw new InvalidOperationException($"The bake lost {light.name}: was it changed while baking?");
                    }
                }
                var multipliers = new Vector4[BakedGiLights.Layers];
                multipliers[layer] = new Vector4(1f, 1f, 1f, 0f);
                runtime.ComposeMultipliers = multipliers;
                using (job.Times.Measure("compose")) for (int i = 0; i < composes; i++) {
                    var commands = new CommandBuffer { name = "Baked GI harvest" };
                    runtime.Record(commands, BakedGiView.Off, 0, occupied, 0u, 0u, job.Lights.Data, multipliers,
                        new SHCoefficients(RenderSettings.ambientProbe), true);
                    Graphics.ExecuteCommandBuffer(commands);
                    commands.Release();
                }
                uint[] image = ReadLight(runtime.LightTexture, job.Times);
                Vector4[] probes = ReadRooms(job, runtime.RoomLighting);
                foreach (Task work in Aside(job, "packing", () => Keep(job, source, image, probes))) {
                    yield return work;
                }
                composes = 1;
            }
            runtime.ComposeMultipliers = null;
        }

        static RoomBlocks[] BlocksOfRooms(int[] pixelRooms, int width, int height, int roomCount) {
            var blocks = new List<int>[roomCount];
            var masks = new List<ulong>[roomCount];
            for (int r = 0; r < roomCount; r++) {
                blocks[r] = new List<int>();
                masks[r] = new List<ulong>();
            }
            int side = BakedGiBake.BlockSide, wide = (width + side - 1) / side;
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    int room = pixelRooms[y * width + x];
                    int block = y / side * wide + x / side;
                    // Rows of blocks are filled together: the room's block is among its last few.
                    int at = blocks[room].LastIndexOf(block);
                    if (at < 0) {
                        at = blocks[room].Count;
                        blocks[room].Add(block);
                        masks[room].Add(0ul);
                    }
                    masks[room][at] |= 1ul << (y % side * side + x % side);
                }
            }
            return Enumerable.Range(0, roomCount).Select(r => new RoomBlocks { Blocks = blocks[r].ToArray(), Masks = masks[r].ToArray() }).ToArray();
        }

        // Splits a source's light in the pass's state into the rooms. With the doors open, the rooms it can be seen in are
        // found; the other states keep the same.
        static void Keep(Job job, int source, uint[] image, Vector4[] probes) {
            bool open = job.Pass.State.Closed.Length == 0;
            Dictionary<int, RoomLight> openRooms = null;
            if (open) {
                float peak = 0f;
                // On all cores, here and below: a bake keeps millions of pixels, and unpacks each to judge it. The largest
                // of them and each room's are the same in any order.
                object gate = new object();
                Parallel.ForEach(Partitioner.Create(0, image.Length), () => 0f, (range, _, most) => {
                    for (int i = range.Item1; i < range.Item2; i++) {
                        most = Mathf.Max(most, Brightest(image[i]));
                    }
                    return most;
                }, most => {
                    lock (gate) {
                        peak = Mathf.Max(peak, most);
                    }
                });
                job.Peaks[source] = peak;
            } else if (!job.States[""].Sources.TryGetValue(source, out openRooms)) {
                return;
            }
            float visible = job.Peaks[source] * VisibleShare;
            var kept = new Dictionary<int, RoomLight>();
            int width = job.Data.AtlasWidth, side = BakedGiBake.BlockSide;
            int wide = (width + side - 1) / side;
            var found = new RoomLight[job.Rooms.Length];
            Parallel.For(0, job.Rooms.Length, r => {
                if (!open && !openRooms.ContainsKey(r)) {
                    return;
                }
                RoomBlocks room = job.Rooms[r];
                var pixels = new uint[room.Blocks.Length * BakedGiBake.BlockPixels];
                float brightest = 0f;
                for (int b = 0; b < room.Blocks.Length; b++) {
                    int x0 = room.Blocks[b] % wide * side, y0 = room.Blocks[b] / wide * side;
                    for (int i = 0; i < BakedGiBake.BlockPixels; i++) {
                        if ((room.Masks[b] & (1ul << i)) == 0ul) {
                            continue;
                        }
                        uint word = image[(y0 + i / side) * width + x0 + i % side];
                        pixels[b * BakedGiBake.BlockPixels + i] = word;
                        brightest = Mathf.Max(brightest, Brightest(word));
                    }
                }
                var sh = new[] { probes[r * 3], probes[r * 3 + 1], probes[r * 3 + 2] };
                foreach (Vector4 value in sh) {
                    brightest = Mathf.Max(brightest, Mathf.Abs(value.w));
                }
                if (!open || brightest > visible) {
                    found[r] = new RoomLight { Pixels = pixels, SH = sh };
                }
            });
            for (int r = 0; r < found.Length; r++) {
                if (found[r] != null) {
                    kept[r] = found[r];
                }
            }
            job.Pass.State.Sources[source] = kept;
        }

        static float Brightest(uint word) {
            Vector3 value = BakedGiPacking.Unpack(word);
            return Mathf.Max(value.x, Mathf.Max(value.y, value.z));
        }

        // The light texture as R11G11B10 words, as the GPU stores them and the volume uploads them.
        internal static uint[] ReadLight(RenderTexture texture, BakedGiBakeTimes times) {
            // In the format's own words where the texture has them: a quarter of the bytes, and nothing to convert.
            bool packed = texture.graphicsFormat == GraphicsFormat.B10G11R11_UFloatPack32;
            AsyncGPUReadbackRequest request = packed ? AsyncGPUReadback.Request(texture, 0)
                : AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            using (times.Measure("readback wait")) {
                request.WaitForCompletion();
            }
            Check(request);
            times.ReadBytes += request.layerDataSize;
            if (packed) {
                return request.GetData<uint>().ToArray();
            }
            var floats = request.GetData<float>();
            var words = new uint[texture.width * texture.height];
            for (int i = 0; i < words.Length; i++) {
                words[i] = BakedGiPacking.Pack(new Vector3(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2]));
            }
            return words;
        }

        // The rooms' probes: a texture of three texels (the colours' SH) a row per room.
        static Vector4[] ReadRooms(Job job, RenderTexture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            using (job.Times.Measure("readback wait")) {
                request.WaitForCompletion();
            }
            Check(request);
            job.Times.ReadBytes += request.layerDataSize;
            var floats = request.GetData<float>();
            var sh = new Vector4[texture.width * texture.height];
            for (int i = 0; i < sh.Length; i++) {
                sh[i] = new Vector4(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2], floats[i * 4 + 3]);
            }
            return sh;
        }

        static byte[] ReadBytes(Job job, Texture2D texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0);
            using (job.Times.Measure("readback wait")) {
                request.WaitForCompletion();
            }
            Check(request);
            job.Times.ReadBytes += request.layerDataSize;
            return request.GetData<byte>().ToArray();
        }

        static void Check(AsyncGPUReadbackRequest request) {
            if (request.hasError) {
                throw new InvalidOperationException("Reading the baked light back from the GPU failed: the bake is stopped.");
            }
        }

        // Writes beside the file and then puts it in its place in one step, so that a write that fails or is cut short leaves
        // the old one. Unity ignores files named .tmp.
        internal static void Replace(string path, byte[] bytes) {
            string written = path + ".tmp";
            try {
                File.WriteAllBytes(written, bytes);
                if (File.Exists(path)) {
                    File.Replace(written, path, null);
                } else {
                    File.Move(written, path);
                }
            } finally {
                File.Delete(written);
            }
        }

        // The bake of what the passes found.
        // The bake's parts that are read from Unity's objects.
        static BakedGiBake Header(Job job, ulong buildHash) {
            using var assembling = job.Times.Measure("assemble");
            BakedGiData data = job.Data;
            var bake = new BakedGiBake {
                BuildHash = buildHash,
                Layout = data.Layout,
                Width = data.AtlasWidth, Height = data.AtlasHeight,
                ReceiverUv = (Vector2[][])data.ReceiverUv.Clone(),
                SwitchNames = job.Switches.Select(s => s != null ? s.name : "").ToArray(),
            };
            foreach (var cut in data.RenderMeshes) bake.ReceiverUv[cut.Receiver] = Array.Empty<Vector2>();

            var layers = new List<BakedGiBake.Layer> { new BakedGiBake.Layer { Source = BakedGiBake.Source.Emission } };
            for (int p = 0; p < BakedGiLights.SkyLayers; p++) {
                layers.Add(new BakedGiBake.Layer { Source = BakedGiBake.Source.Sky, Index = p });
            }
            for (int i = 0; i < job.Baked.Length; i++) {
                layers.Add(new BakedGiBake.Layer { Source = BakedGiBake.Source.Light, Index = i, Placement = BakedGiPlacement.Of(job.Baked[i]), Strength = BakedGiPlacement.Strength(job.Baked[i]) });
            }
            bake.Layers = layers.ToArray();

            return bake;
        }

        // The rest, from what the job holds: on another thread.
        static void Fill(Job job, BakedGiBake bake) {
            BakedGiData data = job.Data;
            SparseOcclusion(job.Ao, data.AtlasWidth, data.AtlasHeight, out bake.AoPixels, out bake.AoBlocks);
            Rooms(job, bake);
            Surfaces(job, bake);
            var parts = new List<BakedGiBake.Part>();
            foreach (KeyValuePair<(int source, int room), List<int>> entry in job.Follows.OrderBy(f => f.Key)) {
                (int source, int room) = entry.Key;
                List<int> follows = entry.Value;
                var part = new BakedGiBake.Part { Layer = source, Room = room, Switches = follows.ToArray() };
                var variants = new RoomLight[part.VariantCount];
                for (int v = 0; v < variants.Length; v++) {
                    variants[v] = job.States[string.Join(",", Closed(follows, v))].Sources[source][room];
                }
                // The blocks some variant lights: the others are black, as the texture is without them.
                var used = new List<int>();
                for (int b = 0; b < job.Rooms[room].Blocks.Length; b++) {
                    if (variants.Any(light => Lit(light.Pixels, b))) {
                        used.Add(b);
                    }
                }
                part.Blocks = used.Select(b => job.Rooms[room].Blocks[b]).ToArray();
                part.Pixels = variants.Select(light => {
                    var pixels = new uint[used.Count * BakedGiBake.BlockPixels];
                    for (int b = 0; b < used.Count; b++) {
                        Array.Copy(light.Pixels, used[b] * BakedGiBake.BlockPixels, pixels, b * BakedGiBake.BlockPixels, BakedGiBake.BlockPixels);
                    }
                    return pixels;
                }).ToArray();
                part.SH = variants.Select(light => light.SH).ToArray();
                parts.Add(part);
            }
            bake.Parts = parts.ToArray();
            job.Masks.Write(bake);
        }

        // Writes the bake next to the built data and hands it to the volume.
        static IEnumerator<Task> Finish(Job job) {
            BakedGiVolume volume = job.Volume;
            BakedGiBake bake;
            using (job.Times.Measure("assemble")) {
                bake = Header(job, BakedGiBake.Hash(volume.BuiltData.bytes));
            }
            byte[] bytes = null;
            foreach (Task work in Aside(job, "assemble", () => {
                Fill(job, bake);
                bytes = bake.ToBytes();
                BakedGiBake.FromBytes(bytes); // never put a bake that does not read in the place of one that does
            })) {
                yield return work;
            }

            string dataPath = AssetDatabase.GetAssetPath(volume.BuiltData);
            string path = $"{Path.GetDirectoryName(dataPath).Replace('\\', '/')}/{volume.name} Bake.bakedgi.bytes";
            using (job.Times.Measure("write")) {
                Replace(Path.GetFullPath(path), bytes);
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);

            Undo.RecordObject(volume, "Bake Baked GI");
            volume.SetSwitches(job.Switches);
            volume.SetBake(asset, job.Baked);
            EditorUtility.SetDirty(volume);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            long blocks = bake.Parts.Sum(p => (long)p.Blocks.Length * p.VariantCount);
            Debug.Log($"Baked {volume.name}: the sky, emission and {job.Baked.Length} static light{(job.Baked.Length == 1 ? "" : "s")} " +
                $"({string.Join(", ", job.Baked.Select(l => l.name))}), {job.Switches.Length} door{(job.Switches.Length == 1 ? "" : "s")}, " +
                $"{volume.BakeRaysPerTexel:N0} rays per texel, {job.Done} passes, {job.RayCount / 1e6:F0}M rays in {job.Clock.Elapsed.TotalSeconds:F1} s; " +
                $"{bake.RoomCount} rooms, {bake.Parts.Length} lit pairs of a source and a room in {blocks:N0} blocks of {bake.Width} x {bake.Height}, " +
                $"{new FileInfo(Path.GetFullPath(path)).Length / 1024:N0} KB. {Memory(bake, job.Baked)} {Masks(bake)}", volume);
            job.Times.Stop();
            BakedGiBakeCosts.Save(asset, job.Times, bake.Layers.Length);
            Debug.Log($"Bake times of {volume.name}, CPU seconds: {job.Times.Report()}", volume);
            if (job.Masks.CrowdedBlocks > 0) {
                Debug.LogError($"{volume.name}: more than {BakedGiBake.MaskChannels} lamps reach the same surface in {job.Masks.CrowdedBlocks} " +
                    "places (2 x 2 m squares at 25 cm texels). The dimmest of them are left dark there: shorten the lamps' ranges or move some.",
                    volume);
            }
        }

        // What the rooms' light takes, and which cost the most: a room's grows with the sources that reach it and with the
        // doors they follow, each doubling a part.
        static string Memory(BakedGiBake bake, Light[] baked) {
            if (bake.Parts.Length == 0) {
                return "";
            }
            const double blockKb = BakedGiBake.BlockPixels * 4 / 1024.0;
            var rooms = bake.Parts.GroupBy(p => p.Room)
                .Select(g => (room: g.Key, kb: g.Sum(p => p.Blocks.Length * p.VariantCount) * blockKb, sources: g.Count()))
                .OrderByDescending(r => r.kb).ToArray();
            string text = $"Light per room {rooms.Average(r => r.kb):N0} KB on average, most in {bake.RoomNames[rooms[0].room]}: " +
                $"{rooms[0].kb:N0} KB from {rooms[0].sources} sources.";
            BakedGiBake.Part most = bake.Parts.OrderByDescending(p => p.Switches.Length).First();
            if (most.Switches.Length > 0) {
                text += $" {bake.Parts.Count(p => p.Switches.Length > 0)} pairs follow doors, at most {most.Switches.Length} " +
                    $"({LayerName(bake.Layers[most.Layer], baked)} in {bake.RoomNames[most.Room]}, stored {most.VariantCount} times).";
            }
            return text;
        }

        static string Masks(BakedGiBake bake) {
            long tiles = bake.MaskBlocks.Sum(m => (long)m.Tiles.Length);
            long kb = tiles * BakedGiBake.MaskTileSide * BakedGiBake.MaskTileSide * BakedGiBake.MaskChannels / 1024;
            return $"Shadow masks of {bake.MaskLamps.Length} lamps: {bake.MaskBlocks.Length:N0} blocks, " +
                $"{bake.MaskBlocks.Count(m => m.Tiles.Length > 0):N0} with tiles, {tiles:N0} tiles stored, {kb:N0} KB.";
        }

        static bool Lit(uint[] pixels, int block) {
            for (int i = block * BakedGiBake.BlockPixels; i < (block + 1) * BakedGiBake.BlockPixels; i++) {
                if (pixels[i] != 0u) {
                    return true;
                }
            }
            return false;
        }

        static string LayerName(BakedGiBake.Layer layer, Light[] baked) => layer.Source switch {
            BakedGiBake.Source.Emission => "emission",
            BakedGiBake.Source.Sky => $"sky {layer.Index}",
            _ => baked[layer.Index].name,
        };

        // Contact occlusion as only its blocks that hold some: the light texture pixels whose 4 x 4 square is not all open.
        static void SparseOcclusion(byte[] dense, int width, int height, out uint[] pixels, out byte[] blocks) {
            int side = BakedGiBake.AoSide, stride = width * side;
            var list = new List<uint>();
            var bytes = new List<byte>();
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    bool any = false;
                    for (int j = 0; j < side && !any; j++) {
                        for (int i = 0; i < side; i++) {
                            if (dense[(y * side + j) * stride + x * side + i] < 255) {
                                any = true;
                                break;
                            }
                        }
                    }
                    if (!any) {
                        continue;
                    }
                    list.Add((uint)x | ((uint)y << 16));
                    for (int j = 0; j < side; j++) {
                        for (int i = 0; i < side; i++) {
                            bytes.Add(dense[(y * side + j) * stride + x * side + i]);
                        }
                    }
                }
            }
            pixels = list.ToArray();
            blocks = bytes.ToArray();
        }

        // The rooms the engine made probes for, named by their cells, the exterior last, and the grid that finds the room at a point.
        static void Rooms(Job job, BakedGiBake bake) {
            BakedGiData data = job.Data;
            int exterior = job.Rooms.Length - 1;
            var names = new string[job.Rooms.Length];
            for (int cell = 0; cell < job.RoomByCell.Length; cell++) {
                if (job.RoomByCell[cell] >= 0) {
                    names[job.RoomByCell[cell]] = cell < data.CellNames.Length ? data.CellNames[cell] : $"Room {cell + 1}";
                }
            }
            names[exterior] = "Exterior";
            bake.RoomNames = names;
            if (data.Layout != null) return; // Explicit bounds replace the voxel lookup in the player.
            ushort Room(int cell) => cell < job.RoomByCell.Length && job.RoomByCell[cell] >= 0
                ? (ushort)job.RoomByCell[cell] : BakedGiBake.NoRoom;
            // The room finder's fine grid, doorways and walls included; geometry built before it has the coarse one of cells.
            if (data.RoomGrid.Length != 0) {
                bake.RoomOrigin = data.RoomGridOrigin;
                bake.RoomDims = data.RoomGridDims;
                bake.RoomSpacing = data.RoomGridSpacing;
                bake.RoomVoxels = new ushort[data.RoomGrid.Length];
                for (int i = 0; i < bake.RoomVoxels.Length; i++) {
                    byte cell = data.RoomGrid[i];
                    bake.RoomVoxels[i] = cell == BakedGiData.RoomOutside ? (ushort)exterior
                        : cell == BakedGiData.RoomSolid ? BakedGiBake.NoRoom : Room(cell);
                }
                return;
            }
            bake.RoomOrigin = data.CellGridOrigin;
            bake.RoomDims = data.CellGridDims;
            bake.RoomSpacing = data.CellGridSpacing;
            bake.RoomVoxels = new ushort[data.CellGrid.Length];
            for (int i = 0; i < bake.RoomVoxels.Length; i++) {
                int cell = data.CellGrid[i];
                bake.RoomVoxels[i] = cell == BakedGiData.NoCell ? BakedGiBake.NoRoom : Room(cell);
            }
        }

        // What the bounce of a light that was not baked needs: each room's surface area and colour, and which room each pixel
        // of the light texture is in.
        static void Surfaces(Job job, BakedGiBake bake) {
            BakedGiData data = job.Data;
            int exterior = job.Rooms.Length - 1;
            bake.RoomArea = new float[job.Rooms.Length];
            bake.RoomAlbedo = new Vector3[job.Rooms.Length];
            for (int texel = 0; texel < data.TexelCount; texel++) {
                int room = data.SurfaceRoom(texel, job.RoomByCell, exterior);
                if (room == exterior) {
                    continue;
                }
                Color albedo = BakedGiData.UnpackHalf3(data.RecordAlbedo, texel);
                float area = data.RecordArea[texel];
                bake.RoomArea[room] += area;
                bake.RoomAlbedo[room] += new Vector3(albedo.r, albedo.g, albedo.b) * area;
            }
            for (int room = 0; room < bake.RoomArea.Length; room++) {
                bake.RoomAlbedo[room] /= Mathf.Max(bake.RoomArea[room], 1e-6f);
            }

            int side = BakedGiBake.BlockSide, width = data.AtlasWidth, height = data.AtlasHeight;
            bake.BlockRooms = new int[bake.BlocksWide * bake.BlocksHigh];
            var mixed = new List<ushort>();
            var block = new ushort[BakedGiBake.BlockPixels];
            for (int b = 0; b < bake.BlockRooms.Length; b++) {
                int x0 = b % bake.BlocksWide * side, y0 = b / bake.BlocksWide * side;
                bool one = true;
                for (int i = 0; i < block.Length; i++) {
                    int x = x0 + i % side, y = y0 + i / side;
                    block[i] = (ushort)(x < width && y < height ? job.PixelRooms[y * width + x] : exterior);
                    one &= block[i] == block[0];
                }
                if (one) {
                    bake.BlockRooms[b] = block[0];
                } else {
                    bake.BlockRooms[b] = -1 - mixed.Count / BakedGiBake.BlockPixels;
                    mixed.AddRange(block);
                }
            }
            bake.MixedRooms = mixed.ToArray();
        }

        static void Stop(UnityEditor.Progress.Status status) {
            Job job = s_job;
            if (job == null) {
                return;
            }
            s_job = null;
            AssemblyReloadEvents.beforeAssemblyReload -= Cancel;
            EditorApplication.update -= Tick;
            job.Masks?.Dispose();
            job.Runtime?.Dispose();
            if (UnityEditor.Progress.Exists(job.ProgressId)) {
                UnityEditor.Progress.Finish(job.ProgressId, status);
            }
        }

        static int BitCount(uint mask) {
            int count = 0;
            for (; mask != 0u; mask &= mask - 1u) {
                count++;
            }
            return count;
        }
    }
}
