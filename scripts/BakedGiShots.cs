// Linear HDR captures of the Baked GI views that changes are judged by (Docs/WIP/baked-gi-verification.md).
// From project-demo, with no unsaved scenes:
//   unity command "script run" --file <this file> --entry BakedGiShots.Render --args "[\"before\"]" --timeout 900
//   unity command "script run" --file <this file> --entry BakedGiShots.Compare --args "[\"before\",\"after\"]"
// Writes project-demo/VisualChecks/Baked GI/<set>/: per shot the linear half-float pixels (.half), a preview (.png) and
// views.txt with what each was taken with. Post processing is off, so no exposure is applied to the pixels.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.BakedGi;
using Acurati.Demo;
using Acurati.Demo.Editor;
using Acurati.StarterKit.Samples;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

public static class BakedGiShots {
    const int Width = 960, Height = 540;
    const float Fov = 70f;
    const string Root = "VisualChecks/Baked GI";

    static readonly (string scene, string name, Vector3 from, Vector3 to)[] s_views = {
        ("Assets/_Samples/baked-gi/Rooms/Rooms.unity", "room7", new Vector3(-11.7f, 1.7f, -5.7f), new Vector3(-9.4f, 1f, -2.6f)),
        ("Assets/Playground/Playground.unity", "shed", new Vector3(-2f, 1.8f, -11f), new Vector3(1f, 0.8f, -13.8f)),
        ("Assets/Playground/Playground.unity", "cellar", new Vector3(-10.3f, -0.85f, -3.2f), new Vector3(-9.9f, -1.4f, 1.4f)),
        ("Assets/Playground/Playground.unity", "cabin", new Vector3(-11.7f, 1.7f, -5.8f), new Vector3(-8.8f, 0.9f, -2.6f)),
        ("Assets/Playground/Playground.unity", "shed outside", new Vector3(4.2f, 1.7f, -6.8f), new Vector3(0f, 0.6f, -12f)),
        ("Assets/Playground/Playground.unity", "cabin outside", new Vector3(-5.5f, 1.65f, -1.5f), new Vector3(-8.5f, 0.3f, -5f)),
        ("Assets/Playground/Playground.unity", "ramp", new Vector3(5f, 1.7f, -4.5f), new Vector3(8f, 0.2f, -1.5f)),
    };

    // Every door at one openness, the baked point lamps on or off, without and with multisampling.
    static readonly (float open, bool lamps, int msaa)[] s_cases = {
        (0f, true, 1), (0.5f, true, 1), (1f, true, 1), (0f, false, 1), (1f, false, 1), (0f, true, 4), (1f, true, 4),
    };

    public static string Render(string set) {
        string previous = EditorSceneManager.GetActiveScene().path;
        for (int i = 0; i < EditorSceneManager.sceneCount; i++) {
            if (EditorSceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save the open scenes first.");
        }
        string folder = Path.Combine(Root, set);
        Directory.CreateDirectory(folder);
        var log = new StringBuilder();
        log.AppendLine($"pipeline {UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline.name}, quality {QualitySettings.names[QualitySettings.GetQualityLevel()]}, " +
            $"{Width}x{Height} linear half, fov {Fov}, post processing off (no exposure)");
        try {
            foreach (var group in s_views.GroupBy(v => v.scene)) {
                foreach (var shot in s_cases) {
                    // A fresh scene per case: nothing carries over, and nothing is saved.
                    EditorSceneManager.OpenScene(group.Key);
                    // Playground is saved with the other solution chosen, and its shed and cellar without any light.
                    GiSelector selector = Object.FindAnyObjectByType<GiSelector>();
                    if (selector != null) {
                        GiSelectorEditor.Switch(selector, GiSelector.Solution.BakedGi);
                        foreach (string lantern in new[] { "Level/Shed/Lanterns/Lantern 1", "Level/Cellar/Cellar Lantern" }) GameObject.Find(lantern).transform.Find("Light").gameObject.SetActive(true);
                    }
                    var volume = Object.FindObjectsByType<BakedGiVolume>().Single();
                    SetDoors(shot.open);
                    var baked = Object.FindObjectsByType<Light>().Where(l => l.type != LightType.Directional).ToArray();
                    foreach (Light lamp in baked) lamp.enabled = shot.lamps && lamp.enabled;
                    var update = typeof(BakedGiVolume).GetMethod("Update", BindingFlags.Instance | BindingFlags.NonPublic);
                    update.Invoke(volume, null);
                    log.AppendLine($"{group.Key}: open {shot.open}, lamps {shot.lamps} ({string.Join(", ", baked.Where(l => l.enabled).Select(l => l.name))}), " +
                        $"msaa {shot.msaa}, suns {string.Join(", ", Object.FindObjectsByType<Light>().Where(l => l.type == LightType.Directional && l.enabled).Select(l => FormattableString.Invariant($"{l.name} {l.intensity} at {l.transform.eulerAngles}")))}");
                    foreach (var view in group) {
                        string name = FormattableString.Invariant($"{view.name} open{shot.open * 100:000} lamps{(shot.lamps ? 1 : 0)} msaa{shot.msaa}");
                        Capture(view.from, view.to, shot.msaa, Path.Combine(folder, name));
                        log.AppendLine(FormattableString.Invariant($"  {name}: camera {view.from} looking at {view.to}"));
                    }
                }
            }
        } finally {
            // Never the scene as the last case left it: it would be saved with the other solution chosen.
            if (!string.IsNullOrEmpty(previous)) EditorSceneManager.OpenScene(previous);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        File.WriteAllText(Path.Combine(folder, "views.txt"), log.ToString());
        return log.ToString();
    }

    // The light follows the switch; the leaf is swung by the same share of its door's angle.
    static void SetDoors(float open) {
        // Nothing is behind the cellar's far door, and the rug would lie over its open hatch.
        foreach (var door in Object.FindObjectsByType<Door>().Where(d => d.name != "Far Door")) {
            var serialized = new SerializedObject(door);
            var hinge = serialized.FindProperty("_hinge").objectReferenceValue as Transform;
            if (hinge == null) hinge = door.transform;
            hinge.localRotation *= Quaternion.Euler(0f, serialized.FindProperty("_openAngle").floatValue * open, 0f);
        }
        foreach (var rug in Object.FindObjectsByType<SlideAside>()) {
            foreach (var renderer in rug.GetComponentsInChildren<MeshRenderer>()) renderer.enabled = open == 0f;
        }
        foreach (var item in Object.FindObjectsByType<BakedGiSwitch>()) item.Open = open;
    }

    static void Capture(Vector3 from, Vector3 to, int msaa, string path) {
        var go = new GameObject("Shot camera") { hideFlags = HideFlags.HideAndDontSave };
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) { antiAliasing = msaa };
        var image = new Texture2D(Width, Height, TextureFormat.RGBAHalf, false, true);
        var preview = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        try {
            go.transform.position = from;
            go.transform.rotation = Quaternion.LookRotation(to - from);
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = Fov;
            camera.allowHDR = true;
            camera.allowMSAA = msaa > 1;
            camera.targetTexture = target;
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            camera.Render();
            camera.Render();
            var active = RenderTexture.active;
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = active;
            File.WriteAllBytes(path + ".half", image.GetRawTextureData());
            preview.SetPixels(image.GetPixels().Select(c => new Color(c.r / (1f + c.r), c.g / (1f + c.g), c.b / (1f + c.b)).gamma).ToArray());
            File.WriteAllBytes(path + ".png", preview.EncodeToPNG());
            camera.targetTexture = null;
        } finally {
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(preview);
        }
    }

    /// <summary>Per shot, the mean absolute difference as a share of the first set's mean, and the pixels off by over 2 %.</summary>
    public static string Compare(string first, string second) {
        var rows = new List<string>();
        foreach (string file in Directory.GetFiles(Path.Combine(Root, first), "*.half").OrderBy(f => f, StringComparer.Ordinal)) {
            byte[] a = File.ReadAllBytes(file), b = File.ReadAllBytes(Path.Combine(Root, second, Path.GetFileName(file)));
            double difference = 0, total = 0;
            int off = 0;
            for (int pixel = 0; pixel < a.Length / 8; pixel++) {
                float delta = 0f, value = 0f;
                for (int c = 0; c < 3; c++) {
                    float x = Mathf.HalfToFloat(BitConverter.ToUInt16(a, pixel * 8 + c * 2));
                    float y = Mathf.HalfToFloat(BitConverter.ToUInt16(b, pixel * 8 + c * 2));
                    delta += Mathf.Abs(x - y);
                    value += x;
                }
                difference += delta;
                total += value;
                if (delta > 0.02f * value + 0.002f) off++;
            }
            rows.Add(string.Format(CultureInfo.InvariantCulture, "{0}: {1:P3}, {2} pixels", Path.GetFileNameWithoutExtension(file), difference / total, off));
        }
        return string.Join("\n", rows);
    }
}
