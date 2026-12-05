using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Acurati.TracedGi.Editor {
    /// <summary>
    /// The volume's inspector: its settings; Build Geometry, run in the background with its progress and a Cancel
    /// button, a warning when the build is out of date, and what the built geometry holds; and the bake.
    /// </summary>
    [CustomEditor(typeof(TracedGiVolume))]
    sealed class TracedGiVolumeEditor : UnityEditor.Editor {
        const string StatsFoldoutKey = "Acurati.TracedGi.BuiltGeometryFoldout";

        // The geometry's staleness and the renderers marked Batching Static, checked at most once a second: the
        // inspector draws far more often.
        List<string> _stale = new List<string>();
        int _batched;
        double _staleChecked = double.NegativeInfinity;
        bool _wasBuilding;
        // The built data's statistics, computed once per data read (TracedGiBuilder.BuiltData caches it by file).
        TracedGiData _statsData;
        List<(string label, string value)> _stats;

        // A few times a second, so the warnings follow changes made in the scene, not only to the volume.
        void OnInspectorUpdate() => Repaint();

        List<string> GeometryStale(TracedGiVolume volume) {
            if (EditorApplication.timeSinceStartup - _staleChecked >= 1.0) {
                _staleChecked = EditorApplication.timeSinceStartup;
                _batched = TracedGiBuilder.StaticallyBatched(volume).Count;
                // In play mode static batching has swapped the batched renderers' meshes and placements, so every one
                // of them would read as changed; the warning on batching says what is wrong instead.
                _stale = EditorApplication.isPlaying && _batched > 0 ? new List<string>() : TracedGiBuilder.StaleReasons(volume);
            }
            return _stale;
        }

        // Repaint while a build or a bake runs, so their progress bars follow them.
        public override bool RequiresConstantRepaint() => TracedGiBaker.Baking || TracedGiBuildJob.Building;

        public override void OnInspectorGUI() {
            var volume = (TracedGiVolume)target;
            bool waited = volume.WaitForParents;
            DrawDefaultInspector();
            // Waiting for parents changes the order the levels arrive in from the first frame: start again to show it.
            if (volume.WaitForParents != waited && volume.Runtime != null) {
                volume.Restart();
            }
            Geometry(volume);
            Baking(volume);
            Rooms(volume);
        }

        const string ShowRoomsKey = "Acurati.TracedGi.ShowRooms";

        // Finding the rooms (an analysis: nothing the light uses changes), and what was found.
        static void Rooms(TracedGiVolume volume) {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Rooms (analysis)", EditorStyles.boldLabel);
            if (TracedGiRoomFinder.Running) {
                EditorGUILayout.HelpBox(TracedGiRoomFinder.RunningVolume == volume ? "Finding the rooms..." : "Finding another volume's rooms...",
                    MessageType.None);
            } else if (GUILayout.Button(new GUIContent("Find Rooms", "Voxelise the static geometry, and find the rooms in its empty " +
                    "space and the openings between them and to the outside, in the background. Shown here and in the Scene view; " +
                    "the light does not use it yet."))) {
                TracedGiRoomFinder.Start(volume);
            }
            using (new EditorGUI.DisabledScope(TracedGiRoomFinder.Running)) {
                if (GUILayout.Button(new GUIContent("Place Reflection Probes", "Find the rooms, and add a reflection probe to each " +
                    "that has none: type Custom without a cubemap, which this volume captures. Ordinary probes, to move, resize " +
                    "or delete at will."))) {
                    TracedGiRoomFinder.Start(volume, found => TracedGiProbePlacer.Place(volume, found));
                }
            }
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.ResultOf(volume);
            if (result == null) {
                return;
            }
            if (result.Error != null) {
                EditorGUILayout.HelpBox(result.Error, MessageType.Error);
                return;
            }
            EditorGUILayout.HelpBox(TracedGiRoomFinder.Summary(volume, result), MessageType.Info);
            bool show = SessionState.GetBool(ShowRoomsKey, true);
            bool now = EditorGUILayout.Toggle("Show in Scene view", show);
            if (now != show) {
                SessionState.SetBool(ShowRoomsKey, now);
                SceneView.RepaintAll();
            }
            using (new EditorGUI.IndentLevelScope()) {
                foreach (TracedGiRoomFinder.Room room in result.Rooms) {
                    Vector3 s = room.Box.size;
                    EditorGUILayout.LabelField(room.Name, room.Exterior ? $"{room.Volume:N0} m3"
                        : $"{s.x:F1} x {s.y:F1} x {s.z:F1} m, {room.Volume:N0} m3, {100f * room.Fill:F0} % of its box, widest {2f * room.Radius:F1} m" +
                            (room.Hidden ? $"; hidden: {100f * room.Facing:F0} % of its surface faces into it" : ""));
                }
                foreach (TracedGiRoomFinder.Opening opening in result.Openings) {
                    EditorGUILayout.LabelField($"{result.Rooms[opening.A].Name} - {result.Rooms[opening.B].Name}",
                        $"{opening.Area:F2} m2 at ({opening.Centre.x:F1}, {opening.Centre.y:F1}, {opening.Centre.z:F1})");
                }
            }
        }

        // The rooms as coloured boxes, the openings as yellow ones, while the volume is selected.
        void OnSceneGUI() {
            var volume = (TracedGiVolume)target;
            TracedGiRoomFinder.Result result = TracedGiRoomFinder.ResultOf(volume);
            if (result == null || result.Error != null || !SessionState.GetBool(ShowRoomsKey, true)) {
                return;
            }
            Color was = Handles.color;
            for (int i = 0; i < result.Rooms.Count; i++) {
                TracedGiRoomFinder.Room room = result.Rooms[i];
                if (room.Exterior || room.Hidden) {
                    continue;
                }
                Handles.color = Color.HSVToRGB(i * 0.618034f % 1f, 0.8f, 1f);
                Handles.DrawWireCube(room.Box.center, room.Box.size);
                Handles.Label(room.Box.center, room.Name, EditorStyles.whiteBoldLabel);
            }
            Handles.color = Color.yellow;
            foreach (TracedGiRoomFinder.Opening opening in result.Openings) {
                Handles.DrawWireCube(opening.Box.center, opening.Box.size);
                Handles.Label(opening.Centre, $"{result.Rooms[opening.A].Name} - {result.Rooms[opening.B].Name}, {opening.Area:F1} m2");
            }
            Handles.color = was;
        }

        // Building the static geometry, in the background, and what the built geometry holds.
        void Geometry(TracedGiVolume volume) {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Geometry", EditorStyles.boldLabel);
            bool building = TracedGiBuildJob.Building;
            if (_wasBuilding && !building) {
                _staleChecked = double.NegativeInfinity;
            }
            _wasBuilding = building;
            if (building) {
                bool ours = TracedGiBuildJob.Volume == volume;
                using (new EditorGUILayout.HorizontalScope()) {
                    Rect bar = EditorGUILayout.GetControlRect();
                    EditorGUI.ProgressBar(bar, TracedGiBuildJob.Progress, ours
                        ? $"{TracedGiBuildJob.Stage}, {100f * TracedGiBuildJob.Progress:F0} %" : "Building another volume");
                    if (GUILayout.Button("Cancel", GUILayout.Width(70f))) {
                        TracedGiBuildJob.Cancel();
                    }
                }
                if (ours) {
                    EditorGUILayout.LabelField("Running for", $"{TracedGiBuildJob.Elapsed.TotalSeconds:F0} s");
                }
            } else {
                List<string> stale = GeometryStale(volume);
                if (stale.Count > 0) {
                    EditorGUILayout.HelpBox("The built geometry is out of date: " + string.Join("; ", stale) + ". Build it again; " +
                        "a bake made on the old build is then out of date too.", MessageType.Warning);
                }
                if (_batched > 0 && volume.BuiltData != null) {
                    EditorGUILayout.HelpBox($"{_batched} of the renderers the build takes {(_batched == 1 ? "is" : "are")} marked " +
                        "Batching Static. Static batching draws them as one combined mesh, which drops their traced GI light; " +
                        "building turns it off.", MessageType.Warning);
                    using (new EditorGUI.DisabledScope(EditorApplication.isPlaying)) {
                        if (GUILayout.Button("Turn Off Batching Static")) {
                            TracedGiBuilder.StopStaticBatching(volume);
                            _staleChecked = double.NegativeInfinity;
                        }
                    }
                }
                using (new EditorGUI.DisabledScope(TracedGiBaker.Baking)) {
                    if (GUILayout.Button(new GUIContent("Build Geometry", "Derive everything the static geometry decides, and no " +
                            "light, in the background: the charts and their texel grids, tiles and islands, the texels' sample " +
                            "points, the light texture's atlas and each renderer's UV1 in it, the probes, contact occlusion and the " +
                            "hierarchy rays are traced against."))) {
                        try {
                            TracedGiBuildJob.Start(volume);
                        } catch (Exception e) when (e is InvalidOperationException) {
                            Debug.LogError(e.Message, volume);
                        }
                    }
                }
            }
            string summary = TracedGiBuildJob.LastSummary(volume);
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
                foreach ((string label, string value) in stats) {
                    EditorGUILayout.LabelField(label, value);
                }
                TracedGiRuntime runtime = volume.Runtime;
                if (runtime != null) {
                    EditorGUILayout.LabelField("On the GPU", $"{Megabytes(runtime.GpuBytes)}, with the layers' working sets");
                }
            }
        }

        // What the built data holds: the static geometry, its texels and records, and what each part of it weighs.
        List<(string label, string value)> Stats(TracedGiVolume volume) {
            TracedGiData data;
            try {
                data = TracedGiBuilder.BuiltData(volume);
            } catch (System.IO.InvalidDataException e) {
                return new List<(string, string)> { ("Data", e.Message) };
            }
            if (data == _statsData && _stats != null) {
                return _stats;
            }
            int triangles = data.SceneTriangles;
            int occluding = 0;
            for (int t = 0; t < triangles; t++) {
                occluding += data.TriangleChart[t] == TracedGiData.NoRecord ? 1 : 0;
            }
            int refined = 0;
            foreach (TracedGiData.Chart chart in data.Charts) {
                refined += chart.Refined ? 1 : 0;
            }
            int[] perLevel = TracedGiBuilder.RecordsPerLevel(data);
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
            long other = data.Padding.LongLength * 4 + data.Refined.LongLength * 4 + data.ProbeGrid.LongLength * 4
                + data.ProbePositions.LongLength * 12 + data.Blocks.LongLength * 4;
            _statsData = data;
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
        static string CellSummary(TracedGiData data) {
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

        // Baking the static light: the sky and emission and the lights whose Mode is Mixed (Docs/traced-surface-gi/design.md, Baked lights).
        static void Baking(TracedGiVolume volume) {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField("Baked Light", EditorStyles.boldLabel);
            if (TracedGiBaker.Baking) {
                bool ours = TracedGiBaker.Volume == volume;
                using (new EditorGUILayout.HorizontalScope()) {
                    Rect bar = EditorGUILayout.GetControlRect();
                    EditorGUI.ProgressBar(bar, TracedGiBaker.Progress, ours ? $"Baking, {100f * TracedGiBaker.Progress:F0} %" : "Baking another volume");
                    if (GUILayout.Button("Cancel", GUILayout.Width(70f))) {
                        TracedGiBaker.Cancel();
                    }
                }
                return;
            }
            Light[] lights = TracedGiBaker.StaticLights();
            List<string> stale = TracedGiBaker.StaleReasons(volume);
            if (stale.Count > 0) {
                EditorGUILayout.HelpBox("The bake is out of date: " + string.Join("; ", stale) + ". Lights and a sky that changed " +
                    "converge at runtime until it is baked again.", MessageType.Warning);
            }
            using (new EditorGUI.DisabledScope(volume.BuiltData == null || TracedGiBuildJob.Building)) {
                if (GUILayout.Button(new GUIContent(stale.Count > 0 ? "Bake Again" : "Bake", "Converge the sky and emission and the lights whose Mode is Mixed, " +
                        "with Bake Rays Per Texel and no frame budget, in the background, and save them next to the built data. " +
                        "They start solved; the other lights converge at runtime."))) {
                    try {
                        TracedGiBaker.Start(volume);
                    } catch (Exception e) when (e is InvalidOperationException) {
                        Debug.LogError(e.Message, volume);
                    }
                }
            }
            EditorGUILayout.LabelField("Static lights", lights.Length > 0
                ? string.Join(", ", Array.ConvertAll(lights, l => l.name)) : "none (set a light's Mode to Mixed to bake it)");
            if (volume.Bake != null) {
                string loaded = string.IsNullOrEmpty(volume.BakeStatus) ? "" : $" At load: {volume.BakeStatus}";
                EditorGUILayout.HelpBox((stale.Count == 0 ? "The bake is up to date." : "") + loaded, MessageType.None);
            } else if (lights.Length > 0) {
                EditorGUILayout.HelpBox("Not baked: every light converges at runtime.", MessageType.None);
            }
        }
    }
}
