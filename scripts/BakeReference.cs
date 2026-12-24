// Bakes a reference in full without touching a scene or a committed bake: what it holds, what it took, and the whole
// bake written to VisualChecks/Baked GI references/ for comparing later bakes with.
// From project-demo run unity command "script run" --file <absolute path to this file> --entry BakeReference.Run
// --args "[\"rooms\"]" (rooms, playground, or a number of generated rooms: 8, 32). The open scene must be saved.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.BakedGi;
using Acurati.BakedGi.Editor;
using Acurati.Demo;
using Acurati.Demo.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class BakeReference {
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const string Output = "VisualChecks/Baked GI references";

    public static string Run(string what) {
        var open = SceneManager.GetActiveScene();
        if (SceneManager.sceneCount != 1 || open.isDirty || string.IsNullOrEmpty(open.path))
            throw new InvalidOperationException("Open one saved scene first.");
        string back = open.path;
        try {
            BakedGiVolume volume;
            object data = null;
            var build = System.Diagnostics.Stopwatch.StartNew();
            if (int.TryParse(what, out int rooms)) {
                volume = Fixture(rooms);
                var compute = typeof(BakedGiBuilder).GetMethods(Any).Single(m => m.Name == "Compute" && m.GetParameters().Length == 1);
                build.Restart();
                data = Field(compute.Invoke(null, new object[] { volume }), "Data");
            } else {
                EditorSceneManager.OpenScene(what == "rooms" ? "Assets/_Samples/baked-gi/Rooms/Rooms.unity"
                    : "Assets/Playground/Playground.unity");
                // Playground is saved with the other solution chosen.
                GiSelector selector = UnityEngine.Object.FindAnyObjectByType<GiSelector>();
                if (selector != null) GiSelectorEditor.Switch(selector, GiSelector.Solution.BakedGi);
                volume = UnityEngine.Object.FindObjectsByType<BakedGiVolume>(FindObjectsInactive.Exclude).Single();
                data = typeof(BakedGiBuilder).GetMethod("BuiltData", Any).Invoke(null, new object[] { volume });
            }
            build.Stop();
            return Bake(what, volume, data) + (rooms > 0 ? $"geometry built in {build.Elapsed.TotalSeconds:F1} s\n" : "");
        } finally {
            EditorSceneManager.OpenScene(back);
        }
    }

    // One row of up to eight rooms, else rows of four: a door between neighbours in a row, and a lamp each.
    static BakedGiVolume Fixture(int count) {
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        int across = count <= 8 ? count : 4, deep = (count + across - 1) / across;
        var volume = new GameObject("Volume").AddComponent<BakedGiVolume>();
        volume.transform.position = new Vector3((across - 1) * 2.1f, 1.3f, (deep - 1) * 2.6f);
        for (int i = 0; i < count; i++) {
            var room = new GameObject("Room " + i).AddComponent<RoomShell>();
            room.transform.position = new Vector3(i % across * 4.2f, 0f, i / across * 5.2f);
            if (i % across < across - 1 && i < count - 1) {
                room.Openings.Add(new RoomShell.Opening { Wall = RoomShell.Side.East, Width = 1, Height = 2.1f, Door = true });
            }
            var lamp = new GameObject("Lamp " + i.ToString("00")).AddComponent<Light>();
            lamp.type = LightType.Point;
            lamp.lightmapBakeType = LightmapBakeType.Mixed;
            lamp.range = 6f;
            lamp.intensity = 2f;
            lamp.transform.position = room.transform.position + new Vector3(0.5f, 2f, 0.3f);
        }
        var serialized = new SerializedObject(volume);
        serialized.FindProperty("_size").vector3Value = new Vector3(across * 4.2f + 2f, 5f, deep * 5.2f + 2f);
        serialized.ApplyModifiedPropertiesWithoutUndo();
        RoomShellEditor.RebuildLayout(volume);
        return volume;
    }

    static object Field(object obj, string name) {
        for (var type = obj.GetType(); type != null; type = type.BaseType) {
            var field = type.GetField(name, Any | BindingFlags.DeclaredOnly);
            if (field != null) return field.GetValue(obj);
            var property = type.GetProperty(name, Any | BindingFlags.DeclaredOnly);
            if (property != null) return property.GetValue(obj);
        }
        throw new MissingFieldException(obj.GetType().Name, name);
    }

    static string Bake(string name, BakedGiVolume volume, object data) {
        var bake = typeof(BakedGiBaker).GetMethod("BakeNow", Any).Invoke(null, new object[] { volume, data, null, null, false });
        var times = typeof(BakedGiBaker).GetProperty("LastTimes", Any).GetValue(null);
        times.GetType().GetMethod("Stop", Any).Invoke(times, null);

        var parts = ((Array)Field(bake, "Parts")).Cast<object>().ToArray();
        var switches = parts.Select(p => ((int[])Field(p, "Switches")).Length).ToArray();
        long blocks = parts.Select((p, i) => (long)((int[])Field(p, "Blocks")).Length << switches[i]).Sum();
        var masks = ((Array)Field(bake, "MaskBlocks")).Cast<object>().ToArray();
        long tiles = masks.Sum(m => (long)(((Array)Field(m, "Tiles"))?.Length ?? 0));
        byte[] bytes = (byte[])bake.GetType().GetMethod("ToBytes", Any).Invoke(bake, null);
        Directory.CreateDirectory(Output);
        File.WriteAllBytes($"{Output}/{name}.bakedgi.bytes", bytes);

        var text = new StringBuilder();
        text.AppendLine($"{name}: {((Array)Field(bake, "Layers")).Length} sources, " +
            $"{((System.Collections.ICollection)Field(times, "Passes")).Count} passes, " +
            $"{((Array)Field(bake, "RoomNames")).Length} rooms, {parts.Length} parts");
        text.AppendLine("parts by doors followed (doors: parts): " +
            string.Join(", ", switches.GroupBy(s => s).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}")));
        text.AppendLine($"{blocks:N0} occupied light blocks over all variants, {masks.Length:N0} mask blocks, {tiles:N0} mask tiles");
        text.AppendLine($"bake file {bytes.Length:N0} B");
        text.Append((string)times.GetType().GetMethod("Report", Any).Invoke(times, null));
        return text.ToString();
    }
}
