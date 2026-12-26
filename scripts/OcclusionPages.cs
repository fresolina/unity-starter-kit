// Contact occlusion in pages against the dense texture (BakedGiVolume.PagedOcclusion): memory, image and frame time.
// From project-demo, with no unsaved scenes:
//   unity command "script run" --file <this file> --entry OcclusionPages.Run --timeout 900
// Views the Rooms sample and Playground, each dense and paged, along walls and from the middle of rooms. Times are of
// whole camera renders in the Editor, waited for by a readback, dense and paged in turn.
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
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

public static class OcclusionPages {
    const int Width = 2560, Height = 1440, Frames = 60, Rounds = 6;
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    static readonly (string scene, Vector3 from, Vector3 to)[] s_views = {
        ("Assets/_Samples/baked-gi/Rooms/Rooms.unity", new Vector3(-11.7f, 1.7f, -5.7f), new Vector3(-9.4f, 1f, -2.6f)),
        ("Assets/_Samples/baked-gi/Rooms/Rooms.unity", new Vector3(-11.7f, 0.5f, -5.7f), new Vector3(-9.4f, 0f, -5.6f)),
        ("Assets/Playground/Playground.unity", new Vector3(-2f, 1.8f, -11f), new Vector3(1f, 0.8f, -13.8f)),
        ("Assets/Playground/Playground.unity", new Vector3(-11.7f, 1.7f, -5.8f), new Vector3(-8.8f, 0.9f, -2.6f)),
        ("Assets/Playground/Playground.unity", new Vector3(-11.7f, 0.5f, -5.8f), new Vector3(-8.8f, 0f, -5.7f)),
    };

    public static string Run() {
        var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (open.isDirty) throw new InvalidOperationException("Save the open scenes first.");
        var report = new StringBuilder();
        try {
            foreach (var scene in s_views.GroupBy(v => v.scene)) {
                EditorSceneManager.OpenScene(scene.Key);
                // Playground is saved with the other solution chosen, and its shed and cellar without any light.
                GiSelector selector = Object.FindAnyObjectByType<GiSelector>();
                if (selector != null) {
                    GiSelectorEditor.Switch(selector, GiSelector.Solution.BakedGi);
                    foreach (string lantern in new[] { "Level/Shed/Lanterns/Lantern 1", "Level/Cellar/Cellar Lantern" }) GameObject.Find(lantern).transform.Find("Light").gameObject.SetActive(true);
                }
                var volume = Object.FindObjectsByType<BakedGiVolume>().Single();
                var paged = typeof(BakedGiVolume).GetProperty("PagedOcclusion", Any);
                void Set(bool pages) {
                    volume.enabled = false;
                    paged.SetValue(volume, pages);
                    volume.enabled = true;
                }
                string Held() {
                    var texture = (Texture2D)typeof(BakedGiVolume).GetField("_ao", Any).GetValue(volume);
                    var buffer = (GraphicsBuffer)typeof(BakedGiVolume).GetField("_aoPages", Any).GetValue(volume);
                    return $"{texture.width} x {texture.height} = {(long)texture.width * texture.height} B + {(long)buffer.count * buffer.stride} B of table";
                }
                report.AppendLine(System.IO.Path.GetFileNameWithoutExtension(scene.Key));
                Set(false);
                report.AppendLine($"  dense {Held()}");
                var dense = scene.Select(v => Capture(v.from, v.to)).ToArray();
                Set(true);
                report.AppendLine($"  paged {Held()}");
                int view = 0;
                foreach (var v in scene) {
                    Color[] other = Capture(v.from, v.to);
                    int off = 0;
                    float worst = 0f;
                    double sum = 0, difference = 0;
                    for (int i = 0; i < other.Length; i++) {
                        Color a = dense[view][i], b = other[i];
                        float value = a.r + a.g + a.b, delta = Mathf.Abs(a.r - b.r) + Mathf.Abs(a.g - b.g) + Mathf.Abs(a.b - b.b);
                        sum += value;
                        difference += delta;
                        worst = Mathf.Max(worst, delta / (value + 0.01f));
                        if (delta > 0.02f * value + 0.002f) off++;
                    }
                    report.AppendLine($"  view {view++}: mean difference {100 * difference / sum:F4} %, worst pixel {100 * worst:F1} %, pixels off by over 2 % {off}");
                }
                // Occlusion off altogether, to see that the views hold some.
                var serializedOff = typeof(BakedGiVolume).GetField("_ambientOcclusion", Any);
                serializedOff.SetValue(volume, false);
                Set(false);
                Color[] without = Capture(scene.First().from, scene.First().to);
                report.AppendLine($"  view 0 without occlusion: {without.Where((c, i) => Mathf.Abs(c.r - dense[0][i].r) > 0.02f * c.r + 0.002f).Count()} pixels differ from dense");
                serializedOff.SetValue(volume, true);

                var first = scene.First();
                var times = new[] { new List<double>(), new List<double>() };
                for (int round = 0; round < Rounds; round++) {
                    foreach (bool pages in round % 2 == 0 ? new[] { false, true } : new[] { true, false }) {
                        Set(pages);
                        times[pages ? 1 : 0].Add(Time(first.from, first.to));
                    }
                }
                foreach (var (name, list) in new[] { ("dense", times[0]), ("paged", times[1]) }) {
                    list.Sort();
                    report.AppendLine($"  {name} view 0 at {Width} x {Height}: median {list[list.Count / 2]:F2} ms a render (min {list[0]:F2}, max {list[^1]:F2})");
                }
            }
        } finally {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }
        return report.ToString();
    }

    static (GameObject, Camera, RenderTexture) Shoot(Vector3 from, Vector3 to) {
        var go = new GameObject("Shot camera") { hideFlags = HideFlags.HideAndDontSave };
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        go.transform.position = from;
        go.transform.rotation = Quaternion.LookRotation(to - from);
        var camera = go.AddComponent<Camera>();
        camera.fieldOfView = 70f;
        camera.allowHDR = true;
        camera.allowMSAA = false;
        camera.targetTexture = target;
        camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
        return (go, camera, target);
    }

    static void Release(GameObject go, Camera camera, RenderTexture target) {
        camera.targetTexture = null;
        Object.DestroyImmediate(go);
        Object.DestroyImmediate(target);
    }

    static Color[] Capture(Vector3 from, Vector3 to) {
        var (go, camera, target) = Shoot(from, to);
        camera.Render();
        camera.Render();
        var image = new Texture2D(Width, Height, TextureFormat.RGBAHalf, false, true);
        var active = RenderTexture.active;
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        RenderTexture.active = active;
        Color[] pixels = image.GetPixels();
        Object.DestroyImmediate(image);
        Release(go, camera, target);
        return pixels;
    }

    static double Time(Vector3 from, Vector3 to) {
        var (go, camera, target) = Shoot(from, to);
        for (int i = 0; i < 10; i++) camera.Render();
        AsyncGPUReadback.Request(target, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < Frames; i++) camera.Render();
        AsyncGPUReadback.Request(target, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
        watch.Stop();
        Release(go, camera, target);
        return watch.Elapsed.TotalMilliseconds / Frames;
    }
}
