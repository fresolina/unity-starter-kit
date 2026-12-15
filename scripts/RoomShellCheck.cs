// From project-demo run unity command "script run" --file <absolute path to this file> --entry RoomShellCheck.Run
using System;
using System.Linq;
using System.Reflection;
using Acurati.BakedGi;
using Acurati.BakedGi.Editor;
using Acurati.Demo;
using Acurati.Demo.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class RoomShellCheck {
    public static string Run() {
        var previous = SceneManager.GetActiveScene();
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
        SceneManager.SetActiveScene(scene);
        try {
            var volume = new GameObject("Test").AddComponent<BakedGiVolume>();
            volume.transform.position = Vector3.up * 1.3f;
            var west = new GameObject("West").AddComponent<RoomShell>();
            var east = new GameObject("East").AddComponent<RoomShell>();
            west.Openings.Add(new RoomShell.Opening { Wall = RoomShell.Side.East, Offset = 1, Width = 1, Height = 2.1f, Door = true });
            west.Openings.Add(new RoomShell.Opening { Wall = RoomShell.Side.East, Offset = -1, Width = 1, Height = 2.1f });
            east.Openings.Add(new RoomShell.Opening { Wall = RoomShell.Side.North, Width = 1, Height = 1, Sill = 1 });
            west.transform.position = Vector3.left * 2.1f;
            east.transform.position = Vector3.right * 2.1f;
            RoomShellEditor.RebuildLayout(volume);
            var door = west.GetComponentInChildren<BakedGiSwitch>();
            var passage = west.transform.Find("Baked GI Passage 1");
            string equal = Check(volume, 0);
            var settings = new SerializedObject(east);
            settings.FindProperty("_wall").floatValue = 0.2f;
            settings.ApplyModifiedPropertiesWithoutUndo();
            east.transform.position = Vector3.right * 2.2f;
            RoomShellEditor.RebuildLayout(volume);
            if (!door || !passage || door != west.GetComponentInChildren<BakedGiSwitch>() ||
                passage != west.transform.Find("Baked GI Passage 1"))
                throw new Exception("Rebuilding replaced a portal anchor.");
            string unequal = Check(volume, 0.05f);
            var timings = new System.Collections.Generic.List<string>();
            var timer = new System.Diagnostics.Stopwatch();
            for (int i = 0; i < 6; i++) {
                foreach (int side in new[] { i % 2, 1 - i % 2 }) {
                    settings.Update();
                    settings.FindProperty("_wall").floatValue = side == 0 ? 0.1f : 0.2f;
                    settings.ApplyModifiedPropertiesWithoutUndo();
                    east.transform.position = Vector3.right * (side == 0 ? 2.1f : 2.2f);
                    timer.Restart();
                    RoomShellEditor.RebuildLayout(volume);
                    timer.Stop();
                    double layout = timer.Elapsed.TotalMilliseconds;
                    Check(volume, side * 0.05f, ms => timings.Add(
                        FormattableString.Invariant($"wall {side + 1} layout {layout:F2} compute {ms:F2} ms")));
                }
            }
            return equal + " / " + unequal + "\n" + string.Join("\n", timings);
        } finally {
            SceneManager.SetActiveScene(previous);
            EditorSceneManager.CloseScene(scene, true);
        }
    }

    // Use the real geometry builder without saving a scene or writing a bake.
    static string Check(BakedGiVolume volume, float split, Action<double> report = null) {
        var portals = new SerializedObject(volume).FindProperty("_portals");
        if (portals.arraySize != 3) throw new Exception("Expected three portals.");
        var compute = typeof(BakedGiBuilder).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(m => m.Name == "Compute" && m.GetParameters().Length == 1);
        object Field(object obj, string name) => obj.GetType().GetField(name,
            BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).GetValue(obj);
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var built = compute.Invoke(null, new object[] { volume });
        timer.Stop();
        report?.Invoke(timer.Elapsed.TotalMilliseconds);
        var data = Field(built, "Data");
        var receivers = (MeshRenderer[])Field(built, "Receivers");
        var charts = (Array)Field(data, "Charts");
        var owners = (int[])Field(data, "ChartRooms");
        if (((Array)Field(data, "RenderMeshes")).Length != 0 || owners.Length != receivers.Length ||
            owners.Distinct().Count() != 3) throw new Exception("Expected one uncut chart per face and three owners.");
        int thresholds = 0, floors = 0, sills = 0;
        for (int i = 0; i < charts.Length; i++) {
            var face = receivers[(int)Field(charts.GetValue(i), "Receiver")].transform;
            Vector3 p = face.position;
            if (Vector3.Dot(-face.forward, Vector3.up) < 0.99f) continue;
            int expected;
            if (face.name == "Floor Top") {
                floors++;
                expected = p.x < 0 ? 0 : 1;
            } else if (Mathf.Abs(p.y) < 0.001f && Mathf.Abs(p.x) < 0.25f) {
                thresholds++;
                expected = p.x < split ? 0 : 1;
            } else if (Mathf.Abs(p.y - 1) < 0.001f && p.z > 2) {
                sills++;
                expected = p.z < 2.05f + split ? 1 : 2;
            } else continue;
            if (owners[i] != expected) throw new Exception($"Wrong chart owner at {p}. Got {owners[i]}, expected {expected}.");
        }
        if (floors != 2 || thresholds < 4 || sills != 2) throw new Exception("Missing floor, threshold or sill.");
        return $"{receivers.Length} faces, {owners.Length} charts, zero cuts";
    }
}
