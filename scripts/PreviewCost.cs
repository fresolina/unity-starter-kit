// Run from project-demo with unity command "script run" --file <absolute path> --entry PreviewCost.Run
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Diagnostics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using Acurati.BakedGi;
using Acurati.BakedGi.Editor;

public static class PreviewCost {
    public static string Run() {
        var scene = EditorSceneManager.OpenScene("Assets/_Samples/baked-gi/Rooms/Rooms.unity", OpenSceneMode.Additive);
        try {
            var v = scene.GetRootGameObjects().SelectMany(r => r.GetComponentsInChildren<BakedGiVolume>()).Single();
            var cache = typeof(BakedGiBuilder).Assembly.GetType("Acurati.BakedGi.Editor.BakedGiPreviewCache");
            var flags = BindingFlags.Static | BindingFlags.NonPublic;
            var clear = cache.GetMethod("Clear", flags);
            var asset = new SerializedObject(v).FindProperty("_builtData").objectReferenceValue;
            var path = (string)cache.GetMethod("PathFor", flags).Invoke(null, new object[] { asset });
            var begin = Bind("BeginPreview");
            var end = Bind("EndPreview");
            Action<ScriptableRenderContext, System.Collections.Generic.List<Camera>> Bind(string name) =>
                (Action<ScriptableRenderContext, System.Collections.Generic.List<Camera>>)Delegate.CreateDelegate(
                    typeof(Action<ScriptableRenderContext, System.Collections.Generic.List<Camera>>), v,
                    typeof(BakedGiVolume).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic));
            var lines = new System.Collections.Generic.List<string>();
            var clock = new Stopwatch();
            void Measure(string name, Action action, int count = 1) {
                clock.Restart();
                for (int i = 0; i < count; i++) action();
                clock.Stop();
                lines.Add(FormattableString.Invariant($"{name} {clock.Elapsed.TotalMilliseconds/count:F5} ms"));
            }
            if (!v.IsLoaded || !File.Exists(path)) throw new Exception(v.Status);
            for (int i = 0; i < 13; i++) {
                foreach (int kind in new[] { i % 2, 1 - i % 2, 2 }) {
                    v.enabled = false;
                    if (kind != 2) clear.Invoke(null, null);
                    if (kind == 0) File.Delete(path);
                    Measure(new[] { "miss", "hit", "memory" }[kind], () => v.enabled = true);
                    if (!v.IsLoaded || !File.Exists(path)) throw new Exception(v.Status);
                }
                Measure("bind", () => { begin(default, null); end(default, null); }, 100);
            }
            return string.Join("\n", lines.Skip(4));
        } finally {
            EditorSceneManager.CloseScene(scene, true);
        }
    }
}
