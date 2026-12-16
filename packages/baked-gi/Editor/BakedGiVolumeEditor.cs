using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// The volume's inspector: its settings; Build Geometry, run in the background with its progress and a Cancel
    /// button, a warning when the build is out of date, and what the built geometry holds; and the bake.
    /// </summary>
    [CustomEditor(typeof(BakedGiVolume))]
    sealed class BakedGiVolumeEditor : UnityEditor.Editor {
        const string StatsFoldoutKey = "Acurati.BakedGi.BuiltGeometryFoldout";
        const string RoomsFoldoutKey = "Acurati.BakedGi.RoomsFoldout";
        const string ShowRoomsKey = "Acurati.BakedGi.ShowRooms";

        // The geometry's staleness and the renderers marked Batching Static, checked at most once a second: the
        // inspector draws far more often.
        List<string> _stale = new List<string>();
        int _batched;
        double _staleChecked = double.NegativeInfinity;
        bool _wasBuilding;
        // The built data's statistics, computed once per data read (BakedGiBuilder.BuiltData caches it by file).
        BakedGiData _statsData;
        string _cutWarning;
        bool _showCuts;
        BakedGiInspection _inspection;
        bool _inspect;
        // What Bake Changes would do, as last asked for.
        string _preview;
        System.Threading.Tasks.Task<Func<string>> _previewing;
        List<(string label, string value)> _stats;

        // A few times a second, so the warnings follow changes made in the scene, not only to the volume.
        void OnInspectorUpdate() => Repaint();

        List<string> GeometryStale(BakedGiVolume volume) {
            if (EditorApplication.timeSinceStartup - _staleChecked >= 1.0) {
                _staleChecked = EditorApplication.timeSinceStartup;
                _batched = BakedGiBuilder.StaticallyBatched(volume).Count;
                // In play mode static batching has swapped the batched renderers' meshes and placements, so every one
                // of them would read as changed; the warning on batching says what is wrong instead.
                _stale = EditorApplication.isPlaying && _batched > 0 ? new List<string>() : BakedGiBuilder.StaleReasons(volume);
            }
            return _stale;
        }

        public override bool RequiresConstantRepaint() => BakedGiBaker.Baking || BakedGiBuildJob.Building || _previewing != null;

        public override void OnInspectorGUI() {
            var volume = (BakedGiVolume)target;
            serializedObject.Update();
            if (volume.ExplicitRooms.Length > 0 || volume.Portals.Length > 0)
                DrawPropertiesExcluding(serializedObject, "m_Script", "_switches");
            else DrawPropertiesExcluding(serializedObject, "m_Script", "_portals");
            serializedObject.ApplyModifiedProperties();
            if (volume.ExplicitRooms.Length > 0 || volume.Portals.Length > 0) {
                try {
                    BakedGiAuthoring.Capture(volume);
                } catch (InvalidOperationException e) {
                    _inspection = null;
                    EditorGUILayout.HelpBox(e.Message, MessageType.Error);
                    return;
                }
            }
            Geometry(volume);
            Inspect(volume);
            Baking(volume);
            Rooms(volume);
            if (volume.ExplicitRooms.Length == 0) Switches(volume);
        }

        void Inspect(BakedGiVolume volume) {
            if (volume.BuiltData == null || BakedGiBuildJob.Building) {
                _inspection = null;
                return;
            }
            _inspect = EditorGUILayout.Foldout(_inspect, "Room and chart diagnostics", true);
            if (!_inspect) {
                if (_inspection != null) SceneView.RepaintAll();
                _inspection = null;
                return;
            }
            BakedGiData data;
            try {
                data = BakedGiBuilder.BuiltData(volume);
            } catch (System.IO.InvalidDataException e) {
                _inspection = null;
                EditorGUILayout.HelpBox(e.Message, MessageType.Error);
                return;
            }
            if (GeometryStale(volume).Count != 0) {
                EditorGUILayout.HelpBox("Showing the last build. Sample positions and assignments may differ from the current scene.", MessageType.Warning);
            }
            if (data.RoomSurfaceIds.Length != data.TexelCount || data.ReceiverUv.Length != volume.Receivers.Count) {
                _inspection = null;
                EditorGUILayout.HelpBox("Build geometry with room assignments first.", MessageType.Warning);
                return;
            }
            if (_inspection?.Data != data) _inspection = new BakedGiInspection(data);
            _inspection.Inspector(volume, Repaint);
        }

        void OnSceneGUI() => _inspection?.Draw((BakedGiVolume)target, Repaint);

        // The doors and doorways whose openness the bake keeps variants for.
        static void Switches(BakedGiVolume volume) {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Switches", EditorStyles.boldLabel);
            if (GUILayout.Button(new GUIContent("Find Switches", "List the Baked GI Switch components in the scene. The light a door changes is baked with it closed and open."))) {
                Undo.RecordObject(volume, "Find Switches");
                volume.SetSwitches(UnityEngine.Object.FindObjectsByType<BakedGiSwitch>(FindObjectsInactive.Include).OrderBy(x => x.name).ToArray());
                EditorUtility.SetDirty(volume);
            }
            EditorGUILayout.LabelField("Found", volume.Switches.Count > 0 ? string.Join(", ", volume.Switches.Where(x => x != null).Select(x => x.name)) : "none");
        }

        static void Rooms(BakedGiVolume volume) {
            EditorGUILayout.Space();
            bool wasOpen = SessionState.GetBool(RoomsFoldoutKey, false);
            bool open = EditorGUILayout.Foldout(wasOpen, "Rooms", true);
            if (open != wasOpen) SessionState.SetBool(RoomsFoldoutKey, open);
            if (!open) return;

            EditorGUILayout.LabelField("Room analysis", EditorStyles.boldLabel);
            if (BakedGiRoomFinder.Running) {
                EditorGUILayout.HelpBox(BakedGiRoomFinder.RunningVolume == volume ? "Finding the rooms..." : "Finding another volume's rooms...",
                    MessageType.None);
            } else if (GUILayout.Button(new GUIContent("Find Rooms", "Voxelise the static geometry, and find the rooms in its empty " +
                    "space and the openings between them and to the outside, in the background. This command displays the analysis."))) {
                BakedGiRoomFinder.Start(volume);
            }
            BakedGiRoomFinder.Result result = BakedGiRoomFinder.ResultOf(volume);
            if (result == null) {
                return;
            }
            if (result.Error != null) {
                EditorGUILayout.HelpBox(result.Error, MessageType.Error);
                return;
            }
            EditorGUILayout.HelpBox(BakedGiRoomFinder.Summary(volume, result), MessageType.Info);
            bool show = SessionState.GetBool(ShowRoomsKey, true);
            bool now = EditorGUILayout.Toggle("Show in Scene view", show);
            if (now != show) {
                SessionState.SetBool(ShowRoomsKey, now);
                SceneView.RepaintAll();
            }
            using (new EditorGUI.IndentLevelScope()) {
                foreach (BakedGiRoomFinder.Room room in result.Rooms) {
                    Vector3 s = room.Box.size;
                    EditorGUILayout.LabelField(room.Name, room.Exterior ? $"{room.Volume:N0} m3"
                        : $"{s.x:F1} x {s.y:F1} x {s.z:F1} m, {room.Volume:N0} m3, {100f * room.Fill:F0} % of its box, widest {2f * room.Radius:F1} m" +
                            (room.Hidden ? $"; hidden: {100f * room.Facing:F0} % of its surface faces into it" : ""));
                }
                foreach (BakedGiRoomFinder.Opening opening in result.Openings) {
                    EditorGUILayout.LabelField($"{result.Rooms[opening.A].Name} - {result.Rooms[opening.B].Name}",
                        $"{opening.Area:F2} m2 at ({opening.Centre.x:F1}, {opening.Centre.y:F1}, {opening.Centre.z:F1})");
                }
            }
        }

        [NoAutoStaticsCleanup]
        static readonly HashSet<BakedGiVolume> s_roomsAskedFor = new HashSet<BakedGiVolume>();

        // Not OnSceneGUI, which runs only while an Inspector shows this editor with the component expanded.
        [InitializeOnLoadMethod]
        static void DrawRoomsInSceneViews() => SceneView.duringSceneGui += DrawRooms;

        // The rooms as coloured boxes, the openings as yellow ones, while the volume is selected. The rooms found are
        // kept in memory only, lost when scripts reload or the scene is loaded again: found anew then.
        static void DrawRooms(SceneView view) {
            GameObject selected = Selection.activeGameObject;
            if (selected == null || !selected.TryGetComponent(out BakedGiVolume volume) || !SessionState.GetBool(ShowRoomsKey, true)) {
                return;
            }
            BakedGiRoomFinder.Result result = BakedGiRoomFinder.ResultOf(volume);
            if (result == null && volume.ExplicitRooms.Length == 0 && volume.Portals.Length == 0 &&
                !BakedGiRoomFinder.Running && !BakedGiBuildJob.Building && s_roomsAskedFor.Add(volume)) {
                BakedGiRoomFinder.Start(volume);
            }
            if (result == null || result.Error != null) {
                return;
            }
            Color was = Handles.color;
            for (int i = 0; i < result.Rooms.Count; i++) {
                BakedGiRoomFinder.Room room = result.Rooms[i];
                if (room.Exterior || room.Hidden) {
                    continue;
                }
                Handles.color = Color.HSVToRGB(i * 0.618034f % 1f, 0.8f, 1f);
                Handles.DrawWireCube(room.Box.center, room.Box.size);
                Handles.Label(room.Box.center, room.Name, EditorStyles.whiteBoldLabel);
            }
            Handles.color = Color.yellow;
            foreach (BakedGiRoomFinder.Opening opening in result.Openings) {
                Handles.DrawWireCube(opening.Box.center, opening.Box.size);
                Handles.Label(opening.Centre, $"{result.Rooms[opening.A].Name} - {result.Rooms[opening.B].Name}, {opening.Area:F1} m2");
            }
            Handles.color = was;
        }

        // Building the static geometry, in the background, and what the built geometry holds.
        void Geometry(BakedGiVolume volume) {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Geometry", EditorStyles.boldLabel);
            bool building = BakedGiBuildJob.Building;
            if (_wasBuilding && !building) {
                _staleChecked = double.NegativeInfinity;
            }
            _wasBuilding = building;
            if (building) {
                bool ours = BakedGiBuildJob.Volume == volume;
                using (new EditorGUILayout.HorizontalScope()) {
                    Rect bar = EditorGUILayout.GetControlRect();
                    EditorGUI.ProgressBar(bar, BakedGiBuildJob.Progress, ours
                        ? $"{BakedGiBuildJob.Stage}, {100f * BakedGiBuildJob.Progress:F0} %" : "Building another volume");
                    if (GUILayout.Button("Cancel", GUILayout.Width(70f))) {
                        BakedGiBuildJob.Cancel();
                    }
                }
                if (ours) {
                    EditorGUILayout.LabelField("Running for", $"{BakedGiBuildJob.Elapsed.TotalSeconds:F0} s");
                }
            } else {
                List<string> stale = GeometryStale(volume);
                if (stale.Count > 0) {
                    EditorGUILayout.HelpBox("The built geometry is out of date: " + string.Join("; ", stale) + ". Build it again; " +
                        "a bake made on the old build is then out of date too.", MessageType.Warning);
                }
                if (_batched > 0 && volume.BuiltData != null) {
                    EditorGUILayout.HelpBox($"{_batched} of the renderers the build takes {(_batched == 1 ? "is" : "are")} marked " +
                        "Batching Static. Static batching draws them as one combined mesh, which drops their baked GI light; " +
                        "building turns it off.", MessageType.Warning);
                    using (new EditorGUI.DisabledScope(EditorApplication.isPlaying)) {
                        if (GUILayout.Button("Turn Off Batching Static")) {
                            BakedGiBuilder.StopStaticBatching(volume);
                            _staleChecked = double.NegativeInfinity;
                        }
                    }
                }
                using (new EditorGUI.DisabledScope(BakedGiBaker.Baking)) {
                    if (GUILayout.Button(new GUIContent("Build Geometry", "Derive everything the static geometry decides, and no " +
                            "light, in the background: the charts and their texel grids, tiles and islands, the texels' sample " +
                            "points, the light texture's atlas and each renderer's UV1 in it, the probes, contact occlusion and the " +
                            "hierarchy rays are traced against."))) {
                        try {
                            BakedGiBuildJob.Start(volume);
                        } catch (Exception e) when (e is InvalidOperationException) {
                            Debug.LogError(e.Message, volume);
                        }
                    }
                }
            }
            string summary = BakedGiBuildJob.LastSummary(volume);
            if (!string.IsNullOrEmpty(summary)) {
                EditorGUILayout.HelpBox(summary, MessageType.Info);
            }
            if (volume.BuiltData == null) {
                if (!building) {
                    EditorGUILayout.HelpBox("Not built: renderers in the box keep URP's ambient light.", MessageType.Warning);
                }
                return;
            }
            bool open = SessionState.GetBool(StatsFoldoutKey, true);
            bool now = EditorGUILayout.Foldout(open, "Built geometry", true);
            if (now != open) {
                SessionState.SetBool(StatsFoldoutKey, now);
            }
            if (!now) {
                return;
            }
            List<(string label, string value)> stats = Stats(volume);
            using (new EditorGUI.IndentLevelScope()) {
                if (_cutWarning != null) {
                    EditorGUILayout.HelpBox(_cutWarning, MessageType.Warning);
                    _showCuts = EditorGUILayout.Foldout(_showCuts, "Cut meshes", true);
                    if (_showCuts) {
                        foreach (var cut in _statsData.RenderMeshes) {
                            using var row = new EditorGUILayout.HorizontalScope();
                            EditorGUILayout.LabelField($"{cut.SourceCount:N0} → {_statsData.ReceiverUv[cut.Receiver].Length:N0} vertices",
                                GUILayout.Width(155f));
                            if (cut.Receiver < volume.Receivers.Count)
                                EditorGUILayout.ObjectField(volume.Receivers[cut.Receiver], typeof(MeshRenderer), true);
                            else EditorGUILayout.LabelField("Missing receiver");
                        }
                    }
                }
                foreach ((string label, string value) in stats) {
                    EditorGUILayout.LabelField(label, value);
                }
                if (volume.IsLoaded) {
                    EditorGUILayout.LabelField("Baked", $"{volume.LayerCount} sources, {volume.RoomCount} rooms, {volume.PartCount} lit pairs, {volume.StoredBlockCount:N0} blocks");
                    if (volume.Bake != null) {
                        EditorGUILayout.LabelField("Last bake took", BakedGiBakeCosts.Total(BakedGiBakeCosts.Load(volume.Bake),
                            BakedGiBaker.DataHash(volume.Bake)));
                    }
                }
            }
        }

        // What the built data holds: the static geometry, its texels and records, and what each part of it weighs.
        List<(string label, string value)> Stats(BakedGiVolume volume) {
            BakedGiData data;
            try {
                data = BakedGiBuilder.BuiltData(volume);
            } catch (System.IO.InvalidDataException e) {
                _statsData = null;
                _cutWarning = null;
                return new List<(string, string)> { ("Data", e.Message) };
            }
            if (data == _statsData && _stats != null) {
                return _stats;
            }
            int triangles = data.SceneTriangles;
            int occluding = 0;
            for (int t = 0; t < triangles; t++) {
                occluding += data.TriangleChart[t] == BakedGiData.NoRecord ? 1 : 0;
            }
            int refined = 0;
            foreach (BakedGiData.Chart chart in data.Charts) {
                refined += chart.Refined ? 1 : 0;
            }
            int[] perLevel = BakedGiBuilder.RecordsPerLevel(data);
            long bvh = data.BvhNodes.LongLength * 4 + data.BvhTriangles.LongLength * 16;
            long triangleData = data.TriangleChart.LongLength * 4 + data.TriangleGrid.LongLength * 8;
            long records = 4L * (data.RecordPlace.LongLength + data.RecordTile.LongLength + data.RecordChart.LongLength
                + data.RecordParent.LongLength + data.RecordAlbedo.LongLength + data.RecordEmission.LongLength
                + data.RecordArea.LongLength + data.RecordNeighbours.LongLength);
            long texels = data.TexelPixels.LongLength * 4 + data.TexelCells.LongLength * 4 + data.TexelSampleCount.LongLength
                + (data.SamplePositions.LongLength + data.SampleNormals.LongLength) * 12 + data.TileTexels.LongLength * 4;
            long uvs = 0;
            foreach (Vector2[] uv in data.ReceiverUv) {
                uvs += uv.LongLength * 8;
            }
            long ao = data.AoTexels.LongLength * 4 + data.AoBlocks.LongLength + data.AoPixels.LongLength * 4 + data.AoPixelBlocks.LongLength;
            long other = data.Padding.LongLength * 4 + data.Refined.LongLength * 4 + data.HitTexels.LongLength * 4 + data.ProbeGrid.LongLength * 4
                + data.ProbePositions.LongLength * 12 + data.Blocks.LongLength * 4;
            _statsData = data;
            _cutWarning = BakedGiBuilder.CutWarning(data);
            _stats = new List<(string, string)> {
                ("Receivers", $"{volume.Receivers.Count:N0}"),
                ("Triangles", occluding > 0 ? $"{triangles:N0}, {occluding:N0} of them occluders" : $"{triangles:N0}"),
                ("Hierarchy (BVH)", data.CellNames.Length > 0
                    ? $"{data.SceneNodes:N0} nodes for the scene and {data.BvhNodes.Length / 8 - data.SceneNodes:N0} for the cells, {Megabytes(bvh)}"
                    : $"{data.BvhNodes.Length / 8:N0} nodes, {Megabytes(bvh)}"),
                ("Cells", data.CellNames.Length > 0 ? CellSummary(data) : "none (Split Into Rooms is off, or fewer than two rooms)"),
                ("Charts", refined > 0 ? $"{data.Charts.Length:N0}, {refined:N0} refined under walls" : $"{data.Charts.Length:N0}"),
                ("Tiles", $"{data.TileCount:N0}"),
                ("Records", $"{perLevel[0]:N0} / {perLevel[1]:N0} / {perLevel[2]:N0} / {perLevel[3]:N0} (25 cm / 50 cm / 1 m / 2 m)"),
                ("Light texture", $"{data.AtlasWidth} x {data.AtlasHeight}"),
                ("Probes", $"{data.ProbePositions.Length:N0}"),
                ("Contact occlusion", $"{data.AoTexels.Length:N0} texels and {data.AoPixels.Length:N0} refined pixels, {Megabytes(ao)}"),
                ("Data", $"{Megabytes(volume.BuiltData.dataSize)}: hierarchy {Megabytes(bvh)}, triangles' charts {Megabytes(triangleData)}, " +
                    $"texels {Megabytes(texels)}, records {Megabytes(records)}, UV1 {Megabytes(uvs)}, contact occlusion {Megabytes(ao)}, " +
                    $"other {Megabytes(other)}"),
            };
            return _stats;
        }

        // Each cell's name, texels and triangles, from the built data.
        static string CellSummary(BakedGiData data) {
            var texels = new int[data.CellNames.Length];
            foreach (int cell in data.TexelCell) {
                if (cell >= 0) {
                    texels[cell]++;
                }
            }
            int unassigned = data.TexelCell.Count(c => c < 0);
            string cells = string.Join(", ", data.CellNames.Select((name, c) => $"{name} {texels[c]:N0} texels"));
            return unassigned > 0 ? $"{cells}; {unassigned:N0} texels in none" : cells;
        }

        static string Megabytes(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / (1024f * 1024f):F1} MB" : $"{bytes / 1024f:F0} KB";

        // Baking the static light: the sky and emission and the lights whose Mode is Mixed (Docs/baked-gi/design.md, Baked lights).
        void Baking(BakedGiVolume volume) {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Baked Light", EditorStyles.boldLabel);
            if (BakedGiBaker.Baking) {
                bool ours = BakedGiBaker.Volume == volume;
                using (new EditorGUILayout.HorizontalScope()) {
                    Rect bar = EditorGUILayout.GetControlRect();
                    EditorGUI.ProgressBar(bar, BakedGiBaker.Progress, ours ? $"Baking, {100f * BakedGiBaker.Progress:F0} %" : "Baking another volume");
                    if (GUILayout.Button("Cancel", GUILayout.Width(70f))) {
                        BakedGiBaker.Cancel();
                    }
                }
                return;
            }
            Light[] lights = BakedGiBaker.StaticLights();
            List<string> stale = BakedGiBaker.StaleReasons(volume);
            if (stale.Count > 0) {
                EditorGUILayout.HelpBox("The bake is out of date: " + string.Join("; ", stale) + ". Lights and a sky that changed " +
                    "converge at runtime until it is baked again.", MessageType.Warning);
            }
            using (new EditorGUI.DisabledScope(volume.BuiltData == null || BakedGiBuildJob.Building)) {
                if (GUILayout.Button(new GUIContent(stale.Count > 0 ? "Bake Again" : "Bake", "Converge the sky and emission and the lights whose Mode is Mixed, " +
                        "with Bake Rays Per Texel and no frame budget, in the background, and save them next to the built data. " +
                        "They start solved; the other lights converge at runtime."))) {
                    try {
                        BakedGiBaker.Start(volume);
                        _preview = null;
                    } catch (Exception e) when (e is InvalidOperationException) {
                        Debug.LogError(e.Message, volume);
                    }
                }
            }
            using (new EditorGUI.DisabledScope(volume.BuiltData == null || BakedGiBuildJob.Building || BakedGiBaker.Baking))
            using (new EditorGUILayout.HorizontalScope()) {
                try {
                    if (GUILayout.Button(new GUIContent("Bake Changes", "As Bake, but trace only what changed since the last bake on " +
                            "this machine. The result is the same as a full bake's."))) {
                        BakedGiBaker.StartChanges(volume);
                        _preview = null;
                    }
                    if (GUILayout.Button(new GUIContent("Preview Changes", "List what Bake Changes would trace."))) {
                        _preview = "Reading what the last bake kept...";
                        _previewing = BakedGiBaker.PreviewChanges(volume);
                    }
                } catch (InvalidOperationException e) {
                    Debug.LogError(e.Message, volume);
                }
            }
            if (_previewing != null && _previewing.IsCompleted) {
                _preview = _previewing.IsFaulted ? _previewing.Exception.InnerException.Message : _previewing.Result();
                _previewing = null;
            }
            if (_preview != null) {
                EditorGUILayout.HelpBox(_preview, MessageType.Info);
            }
            EditorGUILayout.LabelField("Static lights", lights.Length > 0
                ? string.Join(", ", Array.ConvertAll(lights, l => l.name)) : "none (set a light's Mode to Mixed to bake it)");
            if (volume.Bake != null) {
                string loaded = string.IsNullOrEmpty(volume.Status) ? "" : $" At load: {volume.Status}";
                EditorGUILayout.HelpBox((stale.Count == 0 ? "The bake is up to date." : "") + loaded, MessageType.None);
            } else if (lights.Length > 0) {
                EditorGUILayout.HelpBox("Not baked: every light converges at runtime.", MessageType.None);
            }
        }
    }
}
