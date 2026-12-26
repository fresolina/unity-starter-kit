// CPU time of what a Baked GI volume does in an update: composing after a change, and the searches it makes every so many
// frames. From project-demo, with no unsaved scenes:
//   unity command "script run" --file <this file> --entry UpdateCost.Run --timeout 600
// Edit mode, on the laptop: each figure is the median of many calls of the method alone, the GPU's work not waited for.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.BakedGi;
using Acurati.Demo;
using Acurati.Demo.Editor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

public static class UpdateCost {
    const int Calls = 101;
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    public static string Run() {
        var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (open.isDirty) throw new InvalidOperationException("Save the open scenes first.");
        var report = new StringBuilder();
        try {
            foreach (string scene in new[] { "Assets/_Samples/baked-gi/Rooms/Rooms.unity", "Assets/Playground/Playground.unity" }) {
                EditorSceneManager.OpenScene(scene);
                // Playground is saved with the other solution chosen, and none of its baked lamps on.
                GiSelector selector = Object.FindAnyObjectByType<GiSelector>();
                if (selector != null) {
                    GiSelectorEditor.Switch(selector, GiSelector.Solution.BakedGi);
                    foreach (string lantern in new[] { "Level/Shed/Lanterns/Lantern 1", "Level/Cellar/Cellar Lantern" }) GameObject.Find(lantern).transform.Find("Light").gameObject.SetActive(true);
                }
                Measure(Object.FindObjectsByType<BakedGiVolume>().Single(), report);
            }
        } finally {
            // Nothing is saved: what the measuring changed goes with the scene.
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return report.ToString();
    }

    static bool BakedGiVolumeReads(Material material) => material != null && material.GetTag("BakedGi", false) == "Lit";

    static void Measure(BakedGiVolume volume, StringBuilder report) {
        object Get(string name) => typeof(BakedGiVolume).GetField(name, Any).GetValue(volume);
        void SetField(string name, object value) => typeof(BakedGiVolume).GetField(name, Any).SetValue(volume, value);
        Action Method(string name) =>
            (Action)Delegate.CreateDelegate(typeof(Action), volume, typeof(BakedGiVolume).GetMethod(name, Any, null, Type.EmptyTypes, null));
        Action compose = Method("Compose"), readers = Method("FindReaders"), casters = Method("SortShadowCasters");

        object data = Get("_data");
        int Count(string name) => ((Array)data.GetType().GetField(name, Any).GetValue(data)).Length;
        report.AppendLine($"{volume.gameObject.scene.name}: {Count("RoomNames")} rooms, {Count("Parts")} parts, {Count("Layers")} layers, " +
            $"{volume.MaskTileCount} mask tiles, {Object.FindObjectsByType<Renderer>().Length} renderers");

        void Time(string what, Action change, Action work) {
            var times = new List<double>();
            long blocks = 0, composes = volume.Counts.Composes, before = volume.Counts.Blocks;
            var watch = new System.Diagnostics.Stopwatch();
            for (int i = 0; i < Calls; i++) {
                change?.Invoke();
                watch.Restart();
                work();
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
            composes = volume.Counts.Composes - composes;
            blocks = composes > 0 ? (volume.Counts.Blocks - before) / composes : 0;
            times.Sort();
            report.AppendLine($"  {what}: median {times[Calls / 2]:F3} ms, max {times[^1]:F3}" + (composes > 0 ? $", {blocks} blocks composed" : ""));
        }

        compose();
        Time("compose, nothing changed", null, compose);
        var ambient = RenderSettings.ambientProbe;
        bool up = false;
        Time("compose, sky only", () => {
            var probe = new SphericalHarmonicsL2();
            probe.AddAmbientLight((up = !up) ? new Color(0.5f, 0.6f, 0.8f) : new Color(0.3f, 0.3f, 0.4f));
            RenderSettings.ambientProbe = probe;
        }, compose);
        RenderSettings.ambientProbe = ambient;
        compose();
        var lamp = volume.BakedLights.FirstOrDefault(l => l != null && l.type != LightType.Directional && l.isActiveAndEnabled);
        if (lamp != null) {
            Time("compose, one lamp switched", () => lamp.enabled = !lamp.enabled, compose);
            lamp.enabled = true;
            compose();
        }
        BakedGiSwitch door = volume.Switches.FirstOrDefault(s => s != null);
        if (door != null) {
            float open = 0f;
            Time("compose, one door moved", () => door.Open = open = (open + 0.13f) % 1f, compose);
        }
        Time("reader frame with a search", () => SetField("_sinceReaderSearch", 1000), readers);
        Time("reader frame between searches", () => SetField("_sinceReaderSearch", 0), readers);
        var readerList = ((System.Collections.IEnumerable)Get("_readers")).Cast<MeshRenderer>().ToArray();
        var receiverSet = (MeshRenderer[])Get("_receivers");
        Time("  of a search: find the renderers", null, () => Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude));
        Time("  of a search: hash the receivers", null, () => new HashSet<MeshRenderer>(receiverSet));
        Time("  of a search: materials of every renderer", null, () => { foreach (var r in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) Array.Exists(r.sharedMaterials, BakedGiVolumeReads); });
        report.AppendLine($"  {((System.Collections.ICollection)Get("_readers")).Count} probe readers");
        volume.GetType().GetProperty("SortsInEditMode", Any).SetValue(volume, true);
        casters();
        Time("shadow casters, frame between searches", () => SetField("_sinceCasterSearch", 0), casters);
        Time("shadow casters, frame with a search", () => SetField("_sinceCasterSearch", 1000), casters);
        report.AppendLine($"  {((HashSet<Renderer>)Get("_casters")).Count} moving shadow casters (0: the volume has no moving shadow layer)");
    }
}
