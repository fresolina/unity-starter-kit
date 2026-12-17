using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using Acurati.TexelLinkedGi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// How long Texel Linked Realtime GI's bake takes on copies of its Rooms sample (Docs/texel-linked-realtime-gi/performance.md).
// Opens Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity (it refuses while the open scene has unsaved changes),
// copies its rooms, openings and static geometry side by side, 20 m apart, bakes them at the rays per texel given without
// writing anything, and opens the scene again as it was saved. In the open Editor:
//   unity command "script run" --file C:/path/to/scripts/TexelLinkedGiBakeTime.cs --entry TexelLinkedGiBakeTime.Run --args "[3, 4096]" --timeout 1800
// Prints a log entry: the copies, texels and rays, the GPU's tracing (its records read back included) and the bake in all.
// RunOnCpu traces on the CPU instead, as the bake does on a machine without compute shaders.
public static class TexelLinkedGiBakeTime {
    const string ScenePath = "Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity";
    const float Spacing = 20f;

    public static string Run(int copies, int rays) => Measure(copies, rays, true);

    public static string RunOnCpu(int copies, int rays) => Measure(copies, rays, false);

    static string Measure(int copies, int rays, bool gpu) {
        var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (open.isDirty) {
            return "refused: unsaved changes in " + open.path;
        }
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        try {
            TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
            List<GameObject> roots = scene.GetRootGameObjects().Where(root => root != volume.gameObject && Baked(root)).ToList();
            for (int c = 1; c < copies; c++) {
                foreach (GameObject root in roots) {
                    GameObject copy = Object.Instantiate(root, root.transform.position + Vector3.right * (Spacing * c), root.transform.rotation);
                    copy.name = $"{root.name} ({c})";
                }
            }
            var serialized = new SerializedObject(volume);
            Vector3 size = serialized.FindProperty("_size").vector3Value;
            serialized.FindProperty("_size").vector3Value = size + Vector3.right * (Spacing * (copies - 1));
            serialized.FindProperty("_raysPerTexel").intValue = rays;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            volume.transform.position += Vector3.right * (Spacing * (copies - 1) * 0.5f);

            System.Type baker = System.Type.GetType("Acurati.TexelLinkedGi.Editor.TexelLinkedGiBaker, Acurati.TexelLinkedGi.Editor");
            MethodInfo compute = baker.GetMethod("Compute", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            object result = compute.Invoke(null, new object[] { volume, false, gpu, 0 });
            double total = watch.Elapsed.TotalSeconds;
            object data = result.GetType().GetField("Data").GetValue(result);
            int texels = (int)data.GetType().GetField("TexelCount").GetValue(data);
            double trace = (double)result.GetType().GetField("TraceSeconds").GetValue(result);
            int triangles = (int)result.GetType().GetField("Triangles").GetValue(result);
            long rayCount = (long)texels * rays;
            return string.Format(CultureInfo.InvariantCulture,
                "{0} {1} of the Rooms sample: {2:N0} triangles, {3:N0} texels at {4:N0} rays, {5:N0} rays. " + (gpu ? "Traced on the GPU in {6:N2} s " +
                "({7:N0} million rays a second, records read back included); the bake in all {8:N1} s. " : "Traced on the CPU: the bake in all {8:N1} s. ") +
                "{9}, {10}.",
                copies, copies == 1 ? "copy" : "copies", triangles, texels, rays, rayCount, trace, rayCount / trace / 1e6, total,
                SystemInfo.graphicsDeviceName, SystemInfo.processorType);
        } finally {
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        }
    }

    // A root the bake reads: one with static geometry that contributes to GI, a room or an opening.
    static bool Baked(GameObject root) {
        return root.GetComponentsInChildren<TexelLinkedGiRoom>(true).Length > 0
            || root.GetComponentsInChildren<TexelLinkedGiOpening>(true).Length > 0
            || root.GetComponentsInChildren<MeshRenderer>(true)
                .Any(r => GameObjectUtility.AnyStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI));
    }
}
