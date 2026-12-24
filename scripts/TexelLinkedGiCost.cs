using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.TexelLinkedGi;
using Acurati.TexelLinkedGi.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

// What Texel Linked Realtime GI costs on this computer, printed as an entry for Docs/texel-linked-realtime-gi/performance.md.
// In the open Editor, from project-demo, with no unsaved scene changes; nothing is saved, and the Rooms sample is open after it:
//   unity command "script run" --file C:/path/to/scripts/TexelLinkedGiCost.cs --entry TexelLinkedGiCost.Prepare --args "[2]"
//   ... --entry TexelLinkedGiCost.Status          until it says the copies are baked; then the same with 4
//   ... --entry TexelLinkedGiCost.Run --args '[[1, 2, 4], 15, "", "what changed"]' --timeout 900
// Prepare bakes copies of the sample side by side, 20 m apart, into Logs/TexelLinkedGiCost; one copy needs none, as it is
// the sample's own bake. Run's arguments: the copies, the rounds, a compute shader to compare with, and the entry's title.
//
// To compare the kernels with another commit's, put that commit's TexelLinkedGiUpdate.compute in Assets under another name and
// give its asset path: every row of the update is then measured with both, one after the other, in the same rounds, through
// the current C#. Remove it afterwards. A change to the C# needs two runs, with a checkout between them (and that commit's baked files), and so do kernels from
// before 2026-12-25, whose readers want other buffers than the C# now sets: this script then runs with that commit's C# too, without the rows it has no code for.
//
// Another scene, with one bake or several taking turns in the same rounds, is measured by Bakes: how the update's cost follows what was baked.
// The scene's lights, doors and rooms are the same for each, so only the static geometry may differ between them:
//   ... --entry TexelLinkedGiCost.Bakes --args '[["", "Logs/TexelLinkedGiCost/uncut.bytes"], ["", ""], ["cut", "uncut"], 15, "title"]' --timeout 900
// The scene is Playground (s_playground below). Per column its bake, "" the scene's own or a file; its kernels, "" the package's or a compute shader in
// Assets, as for Run; and its name. The scene is open after the run, unsaved changes refused.
//
// The update: single dispatches take some microseconds, so each is recorded many times into one command buffer, which is
// timed from its submission until a read back has waited for the GPU; the median of the rounds, every other round in
// reverse order. A blit, which the package does not touch, is the reference row: its change over the session is the drift. A
// dispatch that does nothing is the floor, the time to submit one: a stage near it costs at most what its row says.
// Per pixel: 4 and 24 screen-filling layers drawn back to front, as scripts/TextureCost.cs does, the difference divided by
// 20. The CPU: the volume's methods in edit mode, each call by itself.
public static class TexelLinkedGiCost {
    const string ScenePath = "Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity";
    const string Folder = "Logs/TexelLinkedGiCost";
    const string StatusKey = "TexelLinkedGiCost.Status";

    // What a scene calls the things that change, and what is measured of them.
    sealed class Setup {
        public string Path, Door, Title;
        /// <summary>How open the scene holds the door that swings, and so where its leaf stands.</summary>
        public float DoorOpen;
        /// <summary>Only the lights that are on, or every one it has.</summary>
        public bool OnlyLit;
        /// <summary>Per light whose stages are measured: what to call it, the end of its path in the hierarchy, and its views.</summary>
        public (string name, string light, int views)[] Lights;
        public (string name, string[] lights)[] Flicker;
        public (string name, string light)[] Turn;
    }

    static readonly Setup s_rooms = new Setup {
        Path = ScenePath, Door = "Door Switch 6-7", DoorOpen = 1f, Title = "the Rooms sample",
        Lights = new[] { ("the flashlight, 1 view", "Flashlight", 1), ("a lamp, 6 views", "Lamp", 6), ("the sun, 1 view", "Sun", 1) },
        Flicker = new[] { ("a lamp flickers", new[] { "Lamp" }) },
        Turn = new[] { ("the flashlight turns", "Flashlight"), ("the sun turns", "Sun") },
    };

    static readonly Setup s_playground = new Setup {
        Path = "Assets/Playground/Playground.unity", Door = "Front Doorway, Door Half", DoorOpen = 0f, OnlyLit = true, Title = "Playground",
        Lights = new[] { ("a candle, 6 views", "House/Candle/Flame/Flicker Light", 6), ("the sun, 1 view", "Sun", 1) },
        Flicker = new[] {
            ("one candle flickers", new[] { "House/Candle/Flame/Flicker Light" }),
            ("both lit candles flicker", new[] { "House/Candle/Flame/Flicker Light", "Furniture/Candle/Flame/Flicker Light" }),
        },
        Turn = new[] { ("the sun turns", "Sun") },
    };

    static Setup s_setup = s_rooms;
    // The sky's light, read once for all that is compared: a dynamic sky goes on changing it by itself, also in edit mode.
    static SphericalHarmonicsL2 s_ambient;

    static string PathOf(Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;
    const float Spacing = 20f;
    // Objects without texels in each of the sample's rooms.
    const int ReadersARoom = 16;
    // How long a command buffer should keep the GPU: long against its submission, and short enough that Windows leaves it alone.
    const double BatchMs = 30.0;
    const int MaxRepeats = 600;
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    // In the Editor's session state: every script run compiles this file anew, with statics of its own.
    public static string Status() => SessionState.GetString(StatusKey, "Not run.");

    // ---- Copies of the sample ----

    public static string Prepare(int copies) {
        RefuseUnsaved();
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
        foreach (GameObject root in scene.GetRootGameObjects().Where(root => root != volume.gameObject && Baked(root)).ToList()) {
            for (int c = 1; c < copies; c++) {
                GameObject copy = Object.Instantiate(root, root.transform.position + Vector3.right * (Spacing * c), root.transform.rotation);
                copy.name = $"{root.name} ({c})";
            }
        }
        var serialized = new SerializedObject(volume);
        serialized.FindProperty("_size").vector3Value += Vector3.right * (Spacing * (copies - 1));
        serialized.ApplyModifiedPropertiesWithoutUndo();
        volume.transform.position += Vector3.right * (Spacing * (copies - 1) * 0.5f);
        string folder = Path.Combine(Folder, copies.ToString());

        List<string> lines = Openings(volume).ConvertAll(o =>
            $"{o.centre.x:R} {o.centre.y:R} {o.centre.z:R} {o.albedo.x:R} {o.albedo.y:R} {o.albedo.z:R} {o.rooms.x} {o.rooms.y}");
        SessionState.SetString(StatusKey, "baking");
        TexelLinkedGiBaker.StartMeasuredBake(volume, volume.RaysPerTexel, summary => {
            if (Directory.Exists(folder)) {
                File.WriteAllLines(Path.Combine(folder, "openings.txt"), lines);
            }
            SessionState.SetString(StatusKey, $"{copies} copies: {summary}");
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }, folder);
        return "started";
    }

    // The scene's openings in the bake's order, which its links name: where each is, its leaf's albedo and its two rooms. Not by
    // its transform: the sample's two doors share a place, and differ in their rectangles.
    // The doorway of a door, for the light on its leaf, or null: in code from before 2026-12-24 there is none.
    static List<(Vector3 centre, Vector3 albedo, Vector2Int rooms, string name, object doorway)> Openings(TexelLinkedGiVolume volume) {
        object layout = TypeOf("TexelLinkedGiLayout").GetMethods(Any)
            .First(m => m.Name == "Of" && m.GetParameters()[0].ParameterType == typeof(TexelLinkedGiVolume)).Invoke(null, new object[] { volume });
        var portals = (Array)Get(layout, "Portals");
        MethodInfo albedo = typeof(TexelLinkedGiBaker).GetMethod("LeafAlbedo", Any);
        // The volume's own while it runs: Activator leaves a struct with a constructor empty here.
        object doors = Get(volume, "_doors");
        var doorways = (Array)doors?.GetType().GetField("_doorways", Any)?.GetValue(doors);
        var own = (TexelLinkedGiOpening[])Get(volume, "_openings");
        return ((TexelLinkedGiOpening[])Get(layout, "Openings")).Select((opening, i) => {
            object portal = portals.GetValue(i);
            return ((Vector3)Get(portal, "Centre"), (Vector3)albedo.Invoke(null, new object[] { opening }),
                new Vector2Int((int)Get(portal, "Front"), (int)Get(portal, "Back")), opening.name,
                doorways != null && opening.IsDoor ? doorways.GetValue(Array.IndexOf(own, opening)) : null);
        }).ToList();
    }

    // A root the bake reads: one with static geometry that contributes to GI, a room or an opening.
    static bool Baked(GameObject root) =>
        root.GetComponentsInChildren<TexelLinkedGiRoom>(true).Length > 0
        || root.GetComponentsInChildren<TexelLinkedGiOpening>(true).Length > 0
        || root.GetComponentsInChildren<MeshRenderer>(true).Any(r => GameObjectUtility.AnyStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI));

    // ---- The entry ----

    public static string Run(int[] copies, int rounds, string beforePath, string title) {
        RefuseUnsaved();
        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int quality = QualitySettings.GetQualityLevel();
        int desktop = Array.IndexOf(QualitySettings.names, "Desktop");
        if (desktop >= 0) {
            QualitySettings.SetQualityLevel(desktop, true);
        }
        var report = new StringBuilder();
        try {
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
            s_ambient = RenderSettings.ambientProbe;
            Heading(report, title, rounds);
            ComputeShader now = Resources.Load<ComputeShader>("TexelLinkedGi/TexelLinkedGiUpdate");
            ComputeShader before = string.IsNullOrEmpty(beforePath) ? null : AssetDatabase.LoadAssetAtPath<ComputeShader>(beforePath);
            if (before == null && !string.IsNullOrEmpty(beforePath)) {
                throw new ArgumentException("There is no compute shader at " + beforePath);
            }
            foreach (int count in copies) {
                Update(count, rounds, now, before, report);
            }
            Pixels(rounds, report);
            Cpu(report);
        } finally {
            CultureInfo.CurrentCulture = culture;
            QualitySettings.SetQualityLevel(quality, true);
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }
        return report.ToString();
    }

    public static string Bakes(string[] bakes, string[] kernels, string[] names, int rounds, string title) {
        RefuseUnsaved();
        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        int quality = QualitySettings.GetQualityLevel(), desktop = Array.IndexOf(QualitySettings.names, "Desktop");
        if (desktop >= 0) {
            QualitySettings.SetQualityLevel(desktop, true);
        }
        var report = new StringBuilder();
        s_setup = s_playground;
        var rigs = new List<Rig>();
        try {
            EditorSceneManager.OpenScene(s_setup.Path, OpenSceneMode.Single);
            s_ambient = RenderSettings.ambientProbe;
            Heading(report, title, rounds);
            TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
            List<(Vector3 centre, Vector3 albedo, Vector2Int rooms, string name, object doorway)> openings = Openings(volume);
            int door = openings.FindIndex(o => o.name == s_setup.Door);
            report.AppendLine($"**The update in {s_setup.Title}:** every room gathers. Milliseconds a time, the median and the range.").AppendLine();
            for (int b = 0; b < bakes.Length; b++) {
                object data = TypeOf("TexelLinkedGiData").GetMethod("FromBytes", Any).Invoke(null,
                    new object[] { bakes[b] == "" ? volume.BakedData.bytes : File.ReadAllBytes(bakes[b]) });
                ComputeShader compute = kernels[b] == "" ? Resources.Load<ComputeShader>("TexelLinkedGi/TexelLinkedGiUpdate") : AssetDatabase.LoadAssetAtPath<ComputeShader>(kernels[b]);
                rigs.Add(new Rig(compute != null ? compute : throw new ArgumentException("There is no compute shader at " + kernels[b]), data, Leaves(openings), volume, 1, door));
                report.AppendLine($"- {names[b]}: {Size(rigs[b], data)}");
            }
            report.AppendLine();
            Measure(rigs, names, rounds, report);
            for (int b = 1; b < rigs.Count; b++) {
                if (bakes[b] == bakes[0]) {
                    report.AppendLine($"The readers' light, {names[b]} against {names[0]}: {ReadersDiffer(rigs[0], rigs[b])}");
                }
            }
        } finally {
            rigs.ForEach(r => r.Dispose());
            CultureInfo.CurrentCulture = culture;
            QualitySettings.SetQualityLevel(quality, true);
            EditorSceneManager.OpenScene(s_setup.Path, OpenSceneMode.Single);
            s_setup = s_rooms;
        }
        return report.ToString();
    }

    // The vectors a reader's light takes: three in code from before 2026-12-25.
    static int ReaderVectors() => (int)(TypeOf("TexelLinkedGiRuntime").GetField("ReaderVectors", Any)?.GetRawConstantValue() ?? 3);

    // The most any reader's light differs between two rigs of one bake, of the brightest of its own numbers.
    static string ReadersDiffer(Rig a, Rig b) {
        int vectors = ReaderVectors();
        Vector4[] Read(Rig rig) {
            // Bounced until nothing is left to change: where the update stops by itself, a dark room may still be far off in proportion.
            using var commands = new CommandBuffer();
            rig.Reset();
            for (int i = 0; i < 400; i++) {
                commands.Clear();
                rig.Work();
                rig.Record(commands);
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests();
            }
            var light = new Vector4[rig.Property<int>("ReaderCount") * vectors];
            rig.Property<GraphicsBuffer>("ReaderLight").GetData(light);
            return light;
        }
        Vector4[] x = Read(a), y = Read(b);
        float most = 0f;
        int worst = 0;
        for (int i = 0; i < x.Length; i++) {
            Vector4 off = x[i] - y[i];
            float scale = Mathf.Max(Mathf.Abs(x[i].x), Mathf.Abs(x[i].y), Mathf.Abs(x[i].z), Mathf.Abs(x[i].w), 1e-9f);
            float share = Mathf.Max(Mathf.Abs(off.x), Mathf.Abs(off.y), Mathf.Abs(off.z), Mathf.Abs(off.w)) / scale;
            if (share > most) {
                most = share;
                worst = i;
            }
        }
        // Past its first six a reader's vectors are no light.
        float brightest = x.Where((_, i) => i % vectors < 6).Max(v => v.w);
        return $"at most {most * 100f:G3} % off, {x.Length / vectors} readers, the brightest {brightest:G4}; the worst, reader {worst / vectors}, {x[worst].w:G4} and {y[worst].w:G4}.";
    }

    static void Heading(StringBuilder report, string title, int rounds) {
        var pipeline = (UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
        report.AppendLine($"## {DateTime.Now:yyyy-MM-dd HH:mm}: {title}").AppendLine();
        report.AppendLine($"{SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, {SystemInfo.processorType.Trim()}, "
            + $"{SystemInfo.operatingSystem}; Unity {Application.unityVersion}, in the Editor, \"{QualitySettings.names[QualitySettings.GetQualityLevel()]}\" "
            + $"quality, MSAA {pipeline.msaaSampleCount}; commit {Output("git", "rev-parse --short HEAD").Trim()}. `scripts/TexelLinkedGiCost.cs`, {rounds} rounds, "
            + "every other in reverse order.").AppendLine();
    }

    // ---- The update on the GPU ----

    // A runtime of its own, driven as the volume drives its own, with the sample's sun and flashlight, and its lamps and doors
    // once a copy.
    sealed class Rig : IDisposable {
        public readonly ComputeShader Compute;
        public readonly List<(object drawn, object source, string name)> Lights = new List<(object, object, string)>();
        readonly object _runtime;
        readonly List<(object blocker, Mesh mesh, Matrix4x4 matrix)> _leaves = new List<(object, Mesh, Matrix4x4)>();
        readonly Dictionary<string, MethodInfo> _methods = new Dictionary<string, MethodInfo>();
        readonly int _door;
        Vector3 _hinge;
        bool _changed;

        public Rig(ComputeShader compute, object data, Array leaves, TexelLinkedGiVolume volume, int copies, int door) {
            Compute = compute;
            _door = door;
            _runtime = Activator.CreateInstance(TypeOf("TexelLinkedGiRuntime"), Any, null, new[] { compute, data, leaves }, null);
            MethodInfo read = TypeOf("TexelLinkedGiLights").GetMethod("Read", Any);
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include).Where(l => !s_setup.OnlyLit || l.isActiveAndEnabled)
                .OrderBy(l => l.name, StringComparer.Ordinal).ThenBy(l => PathOf(l.transform), StringComparer.Ordinal)) {
                for (int c = 0; c < (light.type == LightType.Point ? copies : 1); c++) {
                    object source = read.Invoke(null, new object[] { light, light.GetComponent<TexelLinkedGiSteadyLight>() });
                    FieldInfo position = source.GetType().GetField("Position");
                    position.SetValue(source, (Vector3)position.GetValue(source) + Vector3.right * (Spacing * c));
                    Lights.Add((Call("AddLight", source), source, PathOf(light.transform)));
                }
            }
            foreach (TexelLinkedGiOpening opening in (TexelLinkedGiOpening[])Get(volume, "_openings")) {
                if (opening.name == s_setup.Door) {
                    _hinge = opening.Leaf[0].transform.parent.position;
                }
                foreach (Renderer renderer in opening.Leaf) {
                    Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                    for (int c = 0; c < copies; c++) {
                        Matrix4x4 matrix = Matrix4x4.Translate(Vector3.right * (Spacing * c)) * renderer.localToWorldMatrix;
                        object blocker = Call("AddBlocker", mesh, matrix);
                        if (c == 0 && opening.name == s_setup.Door) {
                            _leaves.Add((blocker, mesh, matrix));
                        }
                    }
                }
            }
            if (_door < 0 || _leaves.Count == 0) {
                throw new InvalidOperationException("The scene lacks " + s_setup.Door);
            }
            // The other doors as the scene holds them.
            List<(Vector3 centre, Vector3 albedo, Vector2Int rooms, string name, object doorway)> all = Openings(volume);
            if (copies == 1 && s_setup != s_rooms) {
                var order = (TexelLinkedGiOpening[])Get(volume, "_openings");
                for (int i = 0; i < all.Count; i++) {
                    Call("SetOpenness", i, order.First(o => o.name == all[i].name && (o.Centre - all[i].centre).sqrMagnitude < 1e-4f).Open);
                }
            }
            // Readers in every room of the first copy, a row along each room's middle, and one on either side of each opening.
            AddReaders(volume);
            _changed = true;
            Reset();
        }

        /// <summary>How many of the readers stand right beside an opening.</summary>
        public int BesideOpenings { get; private set; }

        void AddReaders(TexelLinkedGiVolume volume) {
            var at = new List<Vector3>();
            foreach (TexelLinkedGiOpening opening in (TexelLinkedGiOpening[])Get(volume, "_openings")) {
                Vector3 away = opening.Frame().outward * (opening.Depth * 0.5f + 0.1f);
                at.Add(opening.Centre - away);
                at.Add(opening.Centre + away);
            }
            BesideOpenings = at.Count;
            foreach (object box in (Array)Get(volume, "_roomBoxes")) {
                var bounds = (Bounds)Get(box, "Bounds");
                at.AddRange(Enumerable.Range(0, ReadersARoom).Select(i => bounds.min + Vector3.Scale(bounds.size, new Vector3((i + 0.5f) / ReadersARoom, 0.3f, 0.5f))));
            }
            object own = Get(volume, "_readers");
            Type type = own.GetType();
            MethodInfo set = type.GetMethod("SetPoints", Any);
            // The first copy's rooms have the numbers they have in the scene's own bake, but the exterior is behind all copies'.
            int outdoors = (int)Get(own, "_exterior"), exterior = Field<int>("_rooms") - 1;
            int Room(int room) => room == outdoors ? exterior : room;
            if (set != null) {
                object readers = Activator.CreateInstance(type, Any, null, new[] {
                    _runtime, Get(volume, "_roomBoxes"), Get(volume, "_openings"),
                    ((Vector2Int[])Get(volume, "_openingRooms")).Select(rooms => new Vector2Int(Room(rooms.x), Room(rooms.y))).ToArray(), exterior, volume.Bounds, Array.Empty<Renderer>(), 1u,
                }, null);
                set.Invoke(readers, new object[] { at, 0.3f });
                return;
            }
            // In code from before 2026-12-25, two vectors a reader, with the doors as the volume's own readers know them.
            type.GetMethod("Update", Any).Invoke(own, null);
            MethodInfo placeOf = type.GetMethod("PlaceOf", Any);
            Vector4[] places = at.SelectMany(point => {
                object place = placeOf.Invoke(own, new object[] { point });
                return new[] { new Vector4(point.x, point.y, point.z, 0.3f), new Vector4(Room((int)Get(place, "Room")), Room((int)Get(place, "Other")), (float)Get(place, "Share"), 0f) };
            }).ToArray();
            Call("SetReaders", places, at.Count);
        }

        public object Call(string name, params object[] arguments) {
            if (!_methods.TryGetValue(name, out MethodInfo method)) {
                _methods.Add(name, method = _runtime.GetType().GetMethods(Any).First(m => m.Name == name));
            }
            // What is left out has a default.
            object[] all = arguments.Concat(Enumerable.Repeat(Type.Missing, method.GetParameters().Length - arguments.Length)).ToArray();
            return method.Invoke(_runtime, Any | BindingFlags.OptionalParamBinding, null, all, null);
        }

        public bool Has(string method) => _runtime.GetType().GetMethods(Any).Any(m => m.Name == method);

        public T Field<T>(string name) => (T)Get(_runtime, name);
        public T Property<T>(string name) => (T)_runtime.GetType().GetProperty(name, Any).GetValue(_runtime);
        public int IndexOf(string light) {
            int index = Lights.FindIndex(l => l.name == light || l.name.EndsWith("/" + light, StringComparison.Ordinal));
            return index >= 0 ? index : throw new InvalidOperationException($"The scene has no light {light}.");
        }
        public void Record(CommandBuffer commands) => Call("Record", commands);
        public void Work() => Call("Work");
        public void Wait() => Call("ReadIncoming");

        // Everything as it stands in the scene, so that no row depends on the one before it.
        public void Reset() {
            if (!_changed) {
                return;
            }
            Swing(s_setup.DoorOpen);
            Sky(1f);
            foreach ((object drawn, object source, _) in Lights) {
                Call("MoveLight", drawn, source);
                Call("SetColour", drawn, Colour(source));
            }
            _changed = false;
        }

        public void Sky(float scale) {
            _changed = true;
            SphericalHarmonicsL2 probe = s_ambient * scale;
            Call("SetSky", new SHCoefficients(probe));
        }

        /// <summary>Turns a light at once, or where <paramref name="slowly"/>, as the sun goes on its way.</summary>
        public void Turn(int light, float degrees, bool slowly = false) {
            _changed = true;
            object source = Lights[light].source;
            object turned = typeof(object).GetMethod("MemberwiseClone", Any).Invoke(source, null);
            FieldInfo forward = turned.GetType().GetField("Forward");
            var old = (Vector3)forward.GetValue(source);
            // Slowly by so much of its own direction, not of the compass: a high sun's hardly changes with that.
            Vector3 axis = slowly ? Vector3.ProjectOnPlane(Vector3.up, old).normalized : Vector3.up;
            forward.SetValue(turned, Quaternion.AngleAxis(degrees, axis) * old);
            Call(slowly ? "TurnLight" : "MoveLight", Lights[light].drawn, turned);
        }

        public void Dim(int light, float scale) {
            _changed = true;
            Call("SetColour", Lights[light].drawn, Colour(Lights[light].source) * scale);
        }

        // As a door does: 90 degrees about its hinge from shut to open, the opening's openness with it.
        public void Swing(float open) {
            _changed = true;
            Call("SetOpenness", _door, open);
            Matrix4x4 turn = Matrix4x4.Translate(_hinge) * Matrix4x4.Rotate(Quaternion.Euler(0f, 90f * (s_setup.DoorOpen - open), 0f)) * Matrix4x4.Translate(-_hinge);
            foreach ((object blocker, Mesh mesh, Matrix4x4 matrix) in _leaves) {
                Call("SetBlocker", blocker, mesh, turn * matrix, true);
            }
        }

        // Whether every view draws all of the geometry, as before it was cut into blocks.
        public void WholeMesh(bool on) => _runtime.GetType().GetField("WholeMesh", Any).SetValue(_runtime, on);

        // Has every light a leaf's move reached drawn whole at the next update, as if nothing were kept of it.
        public void DrawWhole() {
            foreach ((object drawn, _, _) in Lights) {
                Type type = drawn.GetType();
                if ((bool)type.GetField("HasMoved", Any).GetValue(drawn)) {
                    type.GetField("Draw", Any).SetValue(drawn, true);
                }
            }
        }

        static Vector3 Colour(object source) {
            var colour = (Color)Get(source, "Colour");
            return new Vector3(colour.r, colour.g, colour.b);
        }

        public void Dispose() => ((IDisposable)_runtime).Dispose();
    }

    // A row: what is recorded once before it (bindings, and what the stage reads), and then so many times over, with the turn.
    sealed class Row {
        public string Name;
        public Rig Rig;
        public Action<CommandBuffer> First;
        public Action<CommandBuffer, int> Each;
        public int Repeats = 20;
        public readonly List<double> Times = new List<double>();
    }

    static void Update(int copies, int rounds, ComputeShader now, ComputeShader before, StringBuilder report) {
        TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
        byte[] bytes;
        List<(Vector3 centre, Vector3 albedo, Vector2Int rooms, string name, object doorway)> scene = Openings(volume), openings = scene;
        if (copies == 1) {
            bytes = volume.BakedData.bytes;
        } else {
            string folder = Path.Combine(Folder, copies.ToString());
            if (!File.Exists(Path.Combine(folder, "openings.txt"))) {
                throw new InvalidOperationException($"Run Prepare with {copies} copies first.");
            }
            bytes = File.ReadAllBytes(Directory.GetFiles(folder, "*.bytes")[0]);
            openings = new List<(Vector3, Vector3, Vector2Int, string, object)>();
            foreach (string line in File.ReadAllLines(Path.Combine(folder, "openings.txt"))) {
                float[] v = line.Split(' ').Select(float.Parse).ToArray();
                var at = new Vector3(v[0], v[1], v[2]);
                openings.Add((at, new Vector3(v[3], v[4], v[5]), new Vector2Int((int)v[6], (int)v[7]), null, CopyOf(scene, at)));
            }
        }
        object data = TypeOf("TexelLinkedGiData").GetMethod("FromBytes", Any).Invoke(null, new object[] { bytes });
        Array leaves = Leaves(openings);
        Vector3 centre = scene.First(o => o.name == s_setup.Door).centre;
        int door = openings.FindIndex(o => (o.centre - centre).sqrMagnitude < 1e-4f);

        var rigs = new List<Rig>();
        try {
            rigs.Add(new Rig(now, data, leaves, volume, copies, door));
            if (before != null) {
                rigs.Add(new Rig(before, data, leaves, volume, copies, door));
            }
            report.AppendLine($"**The update, {copies} {(copies == 1 ? "copy" : "copies")} of the Rooms sample:** {Size(rigs[0], data)}; every room gathers. "
                + "Milliseconds a time, the median and the range.").AppendLine();
            Measure(rigs, new[] { "now", "before" }, rounds, report);
        } finally {
            rigs.ForEach(r => r.Dispose());
        }
    }

    // The doorway in a copy, of the one in the scene it is a copy of.
    static object CopyOf(List<(Vector3 centre, Vector3 albedo, Vector2Int rooms, string name, object doorway)> scene, Vector3 at) {
        foreach ((Vector3 centre, _, _, _, object doorway) in scene) {
            float copies = Mathf.Round((at.x - centre.x) / Spacing);
            if (doorway != null && (at - centre - Vector3.right * (Spacing * copies)).sqrMagnitude < 1e-4f) {
                object copy = typeof(object).GetMethod("MemberwiseClone", Any).Invoke(doorway, null);
                FieldInfo middle = copy.GetType().GetField("Middle");
                middle.SetValue(copy, (Vector3)middle.GetValue(copy) + Vector3.right * (Spacing * copies));
                return copy;
            }
        }
        return null;
    }

    static Array Leaves(List<(Vector3 centre, Vector3 albedo, Vector2Int rooms, string name, object doorway)> openings) {
        Type leafType = TypeOf("TexelLinkedGiRuntime").GetNestedType("Leaf", Any);
        Array leaves = Array.CreateInstance(leafType, openings.Count);
        for (int i = 0; i < openings.Count; i++) {
            object leaf = Activator.CreateInstance(leafType);
            leafType.GetField("Rooms").SetValue(leaf, openings[i].rooms);
            leafType.GetField("Albedo").SetValue(leaf, openings[i].albedo);
            if (openings[i].doorway != null) {
                leafType.GetField("Doorway").SetValue(leaf, openings[i].doorway);
            }
            leaves.SetValue(leaf, i);
        }
        return leaves;
    }

    static string Size(Rig rig, object data) {
        var links = (uint[])Get(data, "Links");
        int used = 0;
        for (int i = 1; i < links.Length; i += 2) {
            used += (links[i] & 0xFFFFu) != 0u ? 1 : 0;
        }
        return $"{rig.Property<int>("TexelCount"):N0} texels, {rig.Property<int>("NodeCount"):N0} nodes, {rig.Property<int>("LinkSlots"):N0} link slots, "
            + $"{used:N0} of them links, {rig.Property<int>("PaddingCount"):N0} padding pixels, {rig.Lights.Count} lights, all on";
    }

    // Every stage and case of every rig, taking turns in each round.
    static void Measure(List<Rig> rigs, string[] names, int rounds, StringBuilder report) {
        var source = RenderTexture.GetTemporary(1024, 1024, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var target = RenderTexture.GetTemporary(1024, 1024, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        try {
            var reference = new Row { Name = "A blit of 1024 x 1024 pixels (reference)", Rig = rigs[0], Each = (c, _) => c.Blit(source, target) };
            List<Row>[] stages = rigs.Select(Stages).ToArray(), cases = rigs.Select(Cases).ToArray();
            var rows = new List<Row> { reference };
            foreach (List<Row>[] table in new[] { stages, cases }) {
                for (int i = 0; i < table[0].Count; i++) {
                    foreach (List<Row> one in table) {
                        rows.Add(one[i]);
                    }
                }
            }
            Directory.CreateDirectory(Folder);
            // Two rounds to warm up and to size each row's batch.
            for (int round = -2; round < rounds; round++) {
                for (int k = 0; k < rows.Count; k++) {
                    Row row = rows[(round & 1) == 0 ? k : rows.Count - 1 - k];
                    // For when the GPU hangs, and the Editor with it.
                    File.WriteAllText(Path.Combine(Folder, "row.txt"), $"round {round}, {row.Name}, {row.Repeats} times");
                    double ms = Time(row);
                    if (round >= 0) {
                        row.Times.Add(ms);
                    } else {
                        row.Repeats = Mathf.Clamp((int)(BatchMs / Math.Max(ms, 1e-4)), 5, MaxRepeats);
                    }
                }
            }
            string clocks = Clocks();

            string columns = $" | {string.Join(" | ", names.Take(rigs.Count))} |", under = "| --- |" + string.Concat(rigs.Select(_ => " --- |"));
            report.AppendLine("| Stage" + columns).AppendLine(under);
            report.AppendLine($"| {reference.Name} | {Cell(reference)} |" + string.Concat(rigs.Skip(1).Select(_ => " |")));
            for (int i = 0; i < stages[0].Count; i++) {
                report.AppendLine($"| {stages[0][i].Name} | {string.Join(" | ", stages.Select(s => Cell(s[i])))} |");
            }
            report.AppendLine().AppendLine("| The whole update while" + columns).AppendLine(under);
            for (int i = 0; i < cases[0].Count; i++) {
                report.AppendLine($"| {cases[0][i].Name} | {string.Join(" | ", cases.Select(s => Cell(s[i])))} |");
            }
            report.AppendLine().AppendLine($"Nothing changing: {string.Join(" ", rigs.Select(Still))} {Drift(reference)} {clocks}").AppendLine();
        } finally {
            RenderTexture.ReleaseTemporary(source);
            RenderTexture.ReleaseTemporary(target);
        }
    }

    // Each stage's dispatches alone, repeated: an update recorded before them leaves every kernel's bindings on the shader.
    static List<Row> Stages(Rig rig) {
        ComputeShader compute = rig.Compute;
        int texels = rig.Property<int>("TexelCount"), nodes = rig.Property<int>("NodeCount");
        int[] levels = rig.Field<int[]>("_levelFirst");
        int Groups(int threads) => Mathf.Max(1, (threads + 63) / 64);
        void Bind(CommandBuffer c) {
            rig.Reset();
            rig.Work();
            rig.Record(c);
        }
        // All of one light's drawing and scattering, which leaves its view and its bindings behind.
        void Draw(CommandBuffer c, int light) {
            Array one = Array.CreateInstance(rig.Lights[light].source.GetType(), 1);
            one.SetValue(rig.Lights[light].source, 0);
            // A drawing is an object of its own since 2026-12-24.
            object drawn = rig.Lights[light].drawn, drawing = drawn.GetType().GetField("Drawn", Any)?.GetValue(drawn) ?? drawn;
            rig.Call("RecordDraw", c, Get(drawing, "Direct"), one, true);
        }
        Row Kernel(string name, string kernel, int groups) {
            int index = compute.FindKernel(kernel);
            return new Row { Name = name, Rig = rig, First = c => { Bind(c); Draw(c, 0); }, Each = (c, _) => c.DispatchCompute(compute, index, groups, 1, 1) };
        }
        Row Levels(string name, string kernel, bool down) {
            int index = compute.FindKernel(kernel);
            return new Row {
                Name = name, Rig = rig, First = c => { Bind(c); Draw(c, 0); },
                Each = (c, _) => {
                    for (int i = 1; i + 1 < levels.Length; i++) {
                        int level = down ? levels.Length - 1 - i : i;
                        if (levels[level + 1] > levels[level]) {
                            c.SetComputeIntParam(compute, "_LevelFirst", levels[level]);
                            c.SetComputeIntParam(compute, "_LevelEnd", levels[level + 1]);
                            c.DispatchCompute(compute, index, Groups(levels[level + 1] - levels[level]), 1, 1);
                        }
                    }
                },
            };
        }
        int padding = compute.FindKernel("CSPadding"), inject = compute.FindKernel("CSInject");
        var rows = new List<Row> {
            new Row {
                Name = "A dispatch that does nothing (the floor)", Rig = rig,
                First = c => { Bind(c); c.SetComputeIntParam(compute, "_PaddingCount", 0); },
                Each = (c, _) => c.DispatchCompute(compute, padding, 1, 1, 1),
            },
        };
        foreach ((string name, string light, int views) in s_setup.Lights) {
            int index = rig.IndexOf(light);
            object source = rig.Lights[index].source;
            bool sun = light == "Sun";
            rows.Add(new Row {
                Name = "Drawing " + name, Rig = rig, First = c => Draw(c, index),
                Each = (c, _) => rig.Call(sun ? "DrawSun" : "DrawFromPoint", sun ? new[] { c, source, false, 0f } : new[] { c, source, views, false }),
            });
            int side = 0;
            rows.Add(new Row {
                Name = "Scattering " + name, Rig = rig,
                First = c => {
                    Draw(c, index);
                    // A lamp's views are 128 pixels a side, side by side in one target.
                    side = Groups((sun ? rig.Field<RenderTexture>("_sunIds").width : 128) * 8);
                },
                Each = (c, _) => c.DispatchCompute(compute, inject, side, side, views),
            });
        }
        rows.Add(Kernel("Clearing a light's flux", "CSClearFlux", Groups(nodes)));
        rows.Add(Levels("Pushing it down, all levels", "CSPushDown", true));
        rows.Add(Kernel("A light's direct light", "CSDirect", Groups(texels)));
        rows.Add(new Row { Name = $"Summing the lights, {rig.Lights.Count} on", Rig = rig, First = Bind, Each = (c, _) => rig.Call("RecordCombine", c) });
        rows.Add(Kernel("Sky through the openings", "CSSky", Groups(texels)));
        rows.Add(Kernel("The rooms' mean light and doorways", "CSRoomLight", rig.Field<int>("_rooms")));
        // Bound by the runtime only where there are such walls: dispatched without, it reads what a volume before left bound, and hangs the GPU.
        if (compute.HasKernel("CSDoorLight") && rig.Field<bool[]>("_sideHasWall").Contains(true)) {
            int walls = rig.Field<bool[]>("_sideHasWall").Count(wall => wall);
            rows.Add(new Row {
                Name = $"The light on {walls} walls round doors", Rig = rig, First = Bind, Each = (c, _) => rig.Call("RecordDoorLight", c),
            });
        }
        rows.Add(Kernel("Outgoing", "CSOutgoing", Groups(texels)));
        rows.Add(Levels("Pyramid, all levels", "CSLevel", false));
        rows.Add(Kernel("Gather", "CSGather", Groups(texels)));
        rows.Add(Kernel("Filter", "CSFilter", Groups(texels)));
        rows.Add(Kernel("Padding", "CSPadding", Groups(rig.Property<int>("PaddingCount"))));
        int sites = rig.Property<int>("ProbeCount"), readers = rig.Property<int>("ReaderCount");
        // Since 2026-12-25 one more for each opening that a site sees.
        int probes = rig.Field<int>("_probeCount");
        rows.Add(Kernel($"Probes, {sites} sites", "CSProbes", Groups(probes)));
        rows.Add(Kernel($"Their light to {readers} readers, {rig.BesideOpenings} of them beside openings", "CSReaders", Groups(readers)));
        return rows;
    }

    // The whole update, something changing every time.
    static List<Row> Cases(Rig rig) {
        Row Case(string name, Action<int> change, bool wholeMesh = false) => new Row {
            Name = wholeMesh ? name + ", all the geometry in every view" : name, Rig = rig,
            First = c => {
                rig.WholeMesh(wholeMesh);
                rig.Reset();
                rig.Work();
                rig.Record(c);
            },
            Each = (c, i) => {
                change(i);
                rig.Record(c);
            },
        };
        float Flicker(int i) => i % 2 == 0 ? 0.95f : 1f;
        var cases = new List<Row> { Case("the light bounces on, no light changing", _ => rig.Work()) };
        Action<int>[] flickers = s_setup.Flicker.Select(f => {
            int[] lights = f.lights.Select(rig.IndexOf).ToArray();
            return (Action<int>)(i => Array.ForEach(lights, l => rig.Dim(l, Flicker(i))));
        }).ToArray();
        cases.AddRange(s_setup.Flicker.Select((f, n) => Case(f.name, flickers[n])));
        cases.Add(Case("the sky changes", i => rig.Sky(Flicker(i))));
        if (s_setup != s_rooms) {
            cases.Add(Case($"{s_setup.Flicker.Last().name} and the sky changes", i => {
                flickers.Last()(i);
                rig.Sky(Flicker(i));
            }));
        }
        foreach ((string name, string light) in s_setup.Turn) {
            int index = rig.IndexOf(light);
            float degrees = light == "Sun" ? 25f : 30f;
            foreach (bool wholeMesh in new[] { false, true }) {
                cases.Add(Case(name, i => rig.Turn(index, Mathf.Lerp(-degrees, degrees, PingPong(i))), wholeMesh));
            }
            if (light == "Sun" && rig.Has("TurnLight")) {
                // An eighth of a degree a time, each a step of its light: a bounce, and a drawing in every sixteenth.
                cases.Add(Case(name + " on its way, a step a time", i => rig.Turn(index, 0.125f * i, true)));
                // Its leaf is drawn in both of the sun's drawings.
                cases.Add(Case(name + " on its way, and a door swings", i => {
                    rig.Turn(index, 0.125f * i, true);
                    rig.Swing(1f - PingPong(i + 1));
                }));
            }
        }
        foreach (bool wholeMesh in new[] { false, true }) {
            cases.Add(Case("a door swings", i => rig.Swing(1f - PingPong(i + 1)), wholeMesh));
            cases.Add(Case("a door swings, its lights drawn whole", i => {
                rig.Swing(1f - PingPong(i + 1));
                rig.DrawWhole();
            }, wholeMesh));
        }
        return cases;
    }

    // Recorded on the CPU first, then timed from the submission to the GPU's end. Milliseconds a repeat; the one update that
    // binds everything is in it, spread over the repeats.
    static double Time(Row row) {
        using var commands = new CommandBuffer();
        row.First?.Invoke(commands);
        for (int i = 0; i < row.Repeats; i++) {
            row.Each(commands, i);
        }
        row.Rig.Wait();
        var watch = Stopwatch.StartNew();
        Graphics.ExecuteCommandBuffer(commands);
        row.Rig.Wait();
        return watch.Elapsed.TotalMilliseconds / row.Repeats;
    }

    // Lets the light settle, then records updates with nothing changed: they must gather and draw nothing.
    static string Still(Rig rig) {
        using var commands = new CommandBuffer();
        void Once() {
            commands.Clear();
            rig.Record(commands);
            Graphics.ExecuteCommandBuffer(commands);
            AsyncGPUReadback.WaitAllRequests();
        }
        rig.Reset();
        for (int i = 0; i < 200 && (i < 3 || rig.Property<int>("WorkLeft") > 0); i++) {
            Once();
        }
        int gathers = rig.Property<int>("Gathers"), draws = rig.Property<int>("Draws");
        for (int i = 0; i < 100; i++) {
            Once();
        }
        gathers = rig.Property<int>("Gathers") - gathers;
        draws = rig.Property<int>("Draws") - draws;
        return gathers == 0 && draws == 0 ? "100 updates gathered and drew nothing." : $"**100 updates gathered {gathers} times and drew {draws} lights.**";
    }

    // ---- Reading the light, per pixel ----

    static void Pixels(int rounds, StringBuilder report) {
        TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
        var made = new List<Object>();
        int occlusion = Shader.PropertyToID("_TexelLinkedGiAoOn"), reflections = Shader.PropertyToID("_TexelLinkedGiReflectionsFollowLight");
        int originalOcclusion = Shader.GetGlobalInteger(occlusion), originalReflections = Shader.GetGlobalInteger(reflections);
        GraphicsBuffer readers = null;
        const int width = 1920, height = 1080, few = 4, many = 24, layer = 31;
        try {
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf);
            made.Add(target);
            var host = new GameObject("Texel Linked GI Cost") { hideFlags = HideFlags.HideAndDontSave };
            made.Add(host);
            host.transform.position = new Vector3(0f, 500f, 0f);
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(host.transform, false);
            camera.targetTexture = target;
            camera.cullingMask = 1 << layer;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.fieldOfView = 60f;
            camera.enabled = false;

            // The receiver with the most texels, across the screen: its whole rect of the light texture and of contact occlusion.
            var rects = (Vector4[])Get(volume, "_receiverRects");
            int receiver = Enumerable.Range(0, rects.Length).OrderByDescending(i => rects[i].x * rects[i].y).First();
            // Two objects without texels, one with its room's light alone and one with an opening before it that fills all of its view, so that it reads both lights.
            int vectors = ReaderVectors();
            var light = new Vector4[2 * vectors];
            for (int i = 0; i < light.Length; i++) {
                int vector = i % vectors;
                light[i] = vector < 6 ? new Vector4(0.1f, 0.2f, 0f, 1f) : vector == 6 && i > vectors ? new Vector4(0f, 0f, -0.5f, 0.5f) : Vector4.zero;
            }
            readers = new GraphicsBuffer(GraphicsBuffer.Target.Structured, light.Length, 16);
            readers.SetData(light);
            GameObject[] Pile(string shader, uint value) {
                var pile = new GameObject[many];
                for (int i = 0; i < many; i++) {
                    GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    Object.DestroyImmediate(quad.GetComponent<Collider>());
                    quad.layer = layer;
                    quad.transform.SetParent(host.transform, false);
                    quad.transform.localPosition = new Vector3(0f, 0f, 5f - 0.02f * i);
                    quad.transform.localScale = new Vector3(11.5f, 6.5f, 1f);
                    Mesh mesh = Object.Instantiate(quad.GetComponent<MeshFilter>().sharedMesh);
                    mesh.uv2 = mesh.uv;
                    made.Add(mesh);
                    quad.GetComponent<MeshFilter>().sharedMesh = mesh;
                    // A queue each, later for the nearer, so that every layer is shaded.
                    var material = new Material(Shader.Find(shader)) { renderQueue = 2000 + i };
                    made.Add(material);
                    var renderer = quad.GetComponent<MeshRenderer>();
                    renderer.sharedMaterial = material;
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.SetShaderUserValue(value);
                    quad.SetActive(false);
                    pile[i] = quad;
                }
                return pile;
            }
            uint own = (uint)receiver + 1u, past = (uint)rects.Length + 1u;
            GameObject[] lit = Pile("Universal Render Pipeline/Lit", own), linked = Pile("Texel Linked GI/Lit", own), ambient = Pile("Texel Linked GI/Lit", 0u),
                inRoom = Pile("Texel Linked GI/Lit", past), atOpening = Pile("Texel Linked GI/Lit", past + 1u);
            // Through a one pixel target, as a readback of the whole one is slow and keeps its memory.
            void Wait() {
                RenderTexture one = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32);
                Graphics.Blit(target, one);
                AsyncGPUReadback.Request(one).WaitForCompletion();
                RenderTexture.ReleaseTemporary(one);
            }
            double Render(GameObject[] pile, int count) {
                for (int i = 0; i < many; i++) {
                    pile[i].SetActive(i < count);
                }
                var times = new List<double>();
                for (int i = 0; i < 4; i++) {
                    var watch = Stopwatch.StartNew();
                    camera.Render();
                    Wait();
                    if (i > 0) {
                        times.Add(watch.Elapsed.TotalMilliseconds);
                    }
                }
                foreach (GameObject quad in pile) {
                    quad.SetActive(false);
                }
                return Median(times);
            }
            // The light settled first: the volume then records nothing while these are drawn.
            for (int i = 0, quiet = 0, last = -1; i < 600 && quiet < 60; i++) {
                camera.Render();
                AsyncGPUReadback.WaitAllRequests();
                quiet = volume.Counts.Bounces == last ? quiet + 1 : 0;
                last = volume.Counts.Bounces;
            }
            int bounces = volume.Counts.Bounces;
            Shader.SetGlobalBuffer("_TexelLinkedGiReaders", readers);
            Shader.SetGlobalInteger("_TexelLinkedGiReaderCount", 2);

            var cases = new (string name, GameObject[] pile, bool gi, bool occlusion, bool reflections)[] {
                ("URP Lit (reference)", lit, false, false, false),
                ("Texel Linked GI/Lit, GI off", linked, false, false, false),
                ("The light only", linked, true, false, false),
                ("The light and Reflections Follow Light", linked, true, false, true),
                ("The light and contact occlusion", linked, true, true, false),
                ("All", linked, true, true, true),
                ("An object without texels, outdoors: URP's ambient light", ambient, true, true, true),
                ("in a room, no opening near", inRoom, true, true, true),
                ("with an opening before it", atOpening, true, true, true),
            };
            List<double>[] results = cases.Select(_ => new List<double>()).ToArray();
            for (int round = -1; round < rounds; round++) {
                for (int k = 0; k < cases.Length; k++) {
                    int i = (round & 1) == 0 ? k : cases.Length - 1 - k;
                    Shader.SetKeyword(GlobalKeyword.Create(TexelLinkedGiVolume.Keyword), cases[i].gi);
                    Shader.SetGlobalInteger(occlusion, cases[i].occlusion ? 1 : 0);
                    Shader.SetGlobalInteger(reflections, cases[i].reflections ? 1 : 0);
                    double ms = (Render(cases[i].pile, many) - Render(cases[i].pile, few)) / (many - few);
                    if (round >= 0) {
                        results[i].Add(ms);
                    }
                }
            }
            string clocks = Clocks();
            report.AppendLine($"**Reading the light, per pixel:** a layer filling {width} x {height}, the sun the only light that reaches it; the receiver with the "
                + "most texels across the screen, with its contact occlusion. Milliseconds a screen, the median and the range."
                + (volume.Counts.Bounces == bounces ? "" : " **The light was still bouncing meanwhile.**")).AppendLine();
            report.AppendLine("| Case | A screen | Over GI off |").AppendLine("| --- | --- | --- |");
            double off = Median(results[1]);
            for (int i = 0; i < cases.Length; i++) {
                report.AppendLine($"| {cases[i].name} | {Median(results[i]):F3} ({results[i].Min():F3} to {results[i].Max():F3}) | "
                    + (i < 2 ? "|" : $"{Median(results[i]) - off:F3} |"));
            }
            report.AppendLine().AppendLine(clocks).AppendLine();
        } finally {
            Shader.SetGlobalInteger(occlusion, originalOcclusion);
            Shader.SetGlobalInteger(reflections, originalReflections);
            // The volume's own readers again.
            typeof(TexelLinkedGiVolume).GetMethod("BindGlobals", Any).Invoke(null, null);
            readers?.Release();
            RenderTexture.active = null;
            foreach (Object thing in made) {
                Object.DestroyImmediate(thing);
            }
        }
    }

    // ---- The volume's CPU time a frame ----

    static void Cpu(StringBuilder report) {
        TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
        object runtime = Get(volume, "_runtime"), lights = Get(volume, "_lights"), doors = Get(volume, "_doors"), readers = Get(volume, "_readers");
        Action updateDoors = Method<Action>(doors, "Update"), updateReaders = Method<Action>(readers, "Update");
        // Since 2026-12-24 it takes whether the sun goes on its way, as in Play mode.
        bool goes = lights.GetType().GetMethod("Update", Any).GetParameters().Length > 0, slowly = false;
        Action<bool> updateSlowly = goes ? Method<Action<bool>>(lights, "Update") : null;
        Action updateLights = goes ? () => updateSlowly(slowly) : Method<Action>(lights, "Update");
        var rooms = Method<Func<List<Camera>, bool[]>>(volume, "RoomsInView");
        var inView = Method<Action<bool[]>>(runtime, "SetRoomsInView");
        var record = Method<Action<CommandBuffer>>(runtime, "Record");
        MethodInfo workLeft = runtime.GetType().GetProperty("WorkLeft", Any).GetMethod;
        FieldInfo sinceSearch = lights.GetType().GetField("_sinceSearch", Any), readersSinceSearch = readers.GetType().GetField("_sinceSearch", Any);
        var cameras = new List<Camera> { Object.FindObjectsByType<Camera>().First(c => c.gameObject.scene == volume.gameObject.scene) };
        Light[] all = Object.FindObjectsByType<Light>(FindObjectsInactive.Include);
        Light flashlight = all.First(l => l.name == "Flashlight"), lamp = all.First(l => l.name == "Lamp"), sun = all.First(l => l.name == "Sun");
        TexelLinkedGiOpening door = ((TexelLinkedGiOpening[])Get(volume, "_openings")).First(o => o.name == s_setup.Door);
        Transform hinge = door.Leaf[0].transform.parent;
        Quaternion flashlightRotation = flashlight.transform.localRotation, sunRotation = sun.transform.rotation;
        float intensity = lamp.intensity;
        // The sample's own script would set the door back.
        foreach (MonoBehaviour script in hinge.GetComponentsInParent<MonoBehaviour>().Where(s => s.GetType().Name == "RoomsDoor")) {
            script.enabled = false;
        }
        flashlight.enabled = true;
        using var commands = new CommandBuffer();

        // Both find what there is first.
        sinceSearch.SetValue(lights, 1000);
        readersSinceSearch.SetValue(readers, 1000);
        updateLights();
        updateReaders();
        report.AppendLine("**The volume's CPU time a frame,** one copy, in edit mode: 301 frames a case, each method timed by itself; the render thread's work is not in it. "
            + "Milliseconds, the median and the 95th percentile.").AppendLine();
        report.AppendLine("| Case | Lights | Doors | Objects without texels | Rooms in view | Recording the update | In all |").AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
        void Case(string name, Action<int> change, bool search = false) {
            var watch = new Stopwatch();
            var parts = new double[6];
            void Frame() {
                sinceSearch.SetValue(lights, search ? 1000 : 0);
                readersSinceSearch.SetValue(readers, search ? 1000 : 0);
                watch.Restart();
                updateLights();
                parts[0] = watch.Elapsed.TotalMilliseconds;
                updateDoors();
                parts[1] = watch.Elapsed.TotalMilliseconds;
                updateReaders();
                parts[2] = watch.Elapsed.TotalMilliseconds;
                inView(rooms(cameras));
                parts[3] = watch.Elapsed.TotalMilliseconds;
                commands.Clear();
                record(commands);
                parts[5] = watch.Elapsed.TotalMilliseconds;
                parts[4] = parts[5] - parts[3];
                for (int p = 3; p > 0; p--) {
                    parts[p] -= parts[p - 1];
                }
                Graphics.ExecuteCommandBuffer(commands);
                AsyncGPUReadback.WaitAllRequests();
            }
            // Warm, and where nothing changes, settled.
            for (int i = 0; i < 300 && (i < 20 || (change == null && (int)workLeft.Invoke(runtime, null) > 0)); i++) {
                change?.Invoke(i);
                Frame();
            }
            List<double>[] times = parts.Select(_ => new List<double>()).ToArray();
            for (int i = 0; i < 301; i++) {
                change?.Invoke(i);
                Frame();
                for (int p = 0; p < parts.Length; p++) {
                    times[p].Add(parts[p]);
                }
            }
            report.AppendLine($"| {name} | {string.Join(" | ", times.Select(t => $"{Median(t):F3}, {t.OrderBy(v => v).ElementAt(t.Count * 95 / 100):F3}"))} |");
        }
        Case("Nothing changing", null);
        Case("Nothing changing, a frame that searches for lights and objects (every 30th)", null, search: true);
        Case("A lamp flickering", i => lamp.intensity = intensity * (i % 2 == 0 ? 0.95f : 1f));
        lamp.intensity = intensity;
        Case("The flashlight turning", i => flashlight.transform.localRotation = flashlightRotation * Quaternion.Euler(0f, Mathf.Lerp(-30f, 30f, PingPong(i)), 0f));
        Case("The sun turning", i => sun.transform.rotation = Quaternion.Euler(0f, Mathf.Lerp(-25f, 25f, PingPong(i)), 0f) * sunRotation);
        if (goes) {
            slowly = true;
            Vector3 axis = Vector3.ProjectOnPlane(Vector3.up, sunRotation * Vector3.forward).normalized;
            Case("The sun on its way, a step of its light a frame", i => sun.transform.rotation = Quaternion.AngleAxis(0.125f * i, axis) * sunRotation);
            slowly = false;
        }
        sun.transform.rotation = sunRotation;
        Case("A door swinging", i => {
            door.Open = PingPong(i);
            hinge.localRotation = Quaternion.Euler(0f, -90f * PingPong(i), 0f);
        });
        report.AppendLine();
    }

    // ---- Helpers ----

    static float PingPong(int i) => Mathf.PingPong(i, 60) / 60f;

    static string Cell(Row row) => $"{Median(row.Times):F4} ({row.Times.Min():F4} to {row.Times.Max():F4})";

    static string Drift(Row reference) {
        int half = reference.Times.Count / 2;
        double drift = Median(reference.Times.Skip(half).ToList()) / Median(reference.Times.Take(half).ToList()) - 1.0;
        return $"Drift of the reference, the second half of the rounds against the first: {drift * 100.0:+0.0;-0.0} %.";
    }

    static double Median(List<double> values) {
        List<double> sorted = values.OrderBy(v => v).ToList();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
    }

    // The GPU's clocks just after a load, where NVIDIA's tool is installed.
    static string Clocks() {
        try {
            string system = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string tool = Directory.GetDirectories(Path.Combine(system, "DriverStore", "FileRepository"), "nv*").Prepend(system)
                .Select(folder => Path.Combine(folder, "nvidia-smi.exe")).FirstOrDefault(File.Exists);
            if (tool == null) {
                return "The GPU's clocks were not read.";
            }
            string[] values = Output(tool, "--query-gpu=clocks.gr,clocks.mem,temperature.gpu --format=csv,noheader,nounits").Split(',');
            return $"Clocks just after: GPU {values[0].Trim()} MHz, memory {values[1].Trim()} MHz, at {values[2].Trim()} C.";
        } catch (Exception e) {
            return "The GPU's clocks were not read: " + e.Message;
        }
    }

    static string Output(string tool, string arguments) {
        using var process = Process.Start(new ProcessStartInfo(tool, arguments) { UseShellExecute = false, RedirectStandardOutput = true, CreateNoWindow = true });
        string output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return output;
    }

    static void RefuseUnsaved() {
        for (int i = 0; i < UnityEngine.SceneManagement.SceneManager.sceneCount; i++) {
            var open = UnityEngine.SceneManagement.SceneManager.GetSceneAt(i);
            if (open.isDirty) {
                throw new InvalidOperationException("Unsaved changes in " + open.path);
            }
        }
    }

    // The package's internal types, in its runtime or its Editor assembly.
    static Type TypeOf(string name) =>
        typeof(TexelLinkedGiVolume).Assembly.GetType("Acurati.TexelLinkedGi." + name)
        ?? typeof(TexelLinkedGiBaker).Assembly.GetType("Acurati.TexelLinkedGi.Editor." + name, true);

    static object Get(object of, string name) => of.GetType().GetField(name, Any).GetValue(of);

    static T Method<T>(object of, string name) where T : Delegate => (T)Delegate.CreateDelegate(typeof(T), of, of.GetType().GetMethod(name, Any));
}
