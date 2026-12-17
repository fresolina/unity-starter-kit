using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Acurati.TexelLinkedGi;
using Acurati.TexelLinkedGi.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// How long Texel Linked Realtime GI's bake takes on copies of its Rooms sample (Docs/texel-linked-realtime-gi/performance.md).
// Opens Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity (it refuses while the open scene has unsaved changes),
// copies its rooms, openings and static geometry side by side, 20 m apart, and bakes them at the rays per texel given
// without writing anything, in the Editor's updates (TexelLinkedGiBaker.StartMeasuredBake), so the Editor stays responsive;
// then opens the scene again as it was saved. In the open Editor:
//   unity command "script run" --file C:/path/to/scripts/TexelLinkedGiBakeTime.cs --entry TexelLinkedGiBakeTime.Run --args "[3, 4096]"
//   ... --entry TexelLinkedGiBakeTime.Result     until it gives the log entry's line
public static class TexelLinkedGiBakeTime {
    const string ScenePath = "Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity";
    const float Spacing = 20f;

    // In the Editor's session state: every script run compiles this file anew, with statics of its own.
    const string ResultKey = "TexelLinkedGiBakeTime.Result";

    public static string Result() => SessionState.GetString(ResultKey, "Not run.");

    public static string Run(int copies, int rays) {
        var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (open.isDirty) {
            return "refused: unsaved changes in " + open.path;
        }
        var scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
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
        serialized.ApplyModifiedPropertiesWithoutUndo();
        volume.transform.position += Vector3.right * (Spacing * (copies - 1) * 0.5f);
        SessionState.SetString(ResultKey, "running");
        TexelLinkedGiBaker.StartMeasuredBake(volume, rays, summary => {
            SessionState.SetString(ResultKey, string.Format(CultureInfo.InvariantCulture, "{0} {1} of the Rooms sample: {2} {3}, {4}.", copies,
                copies == 1 ? "copy" : "copies", summary, SystemInfo.graphicsDeviceName, SystemInfo.processorType));
            EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        });
        return "started";
    }

    // A root the bake reads: one with static geometry that contributes to GI, a room or an opening.
    static bool Baked(GameObject root) {
        return root.GetComponentsInChildren<TexelLinkedGiRoom>(true).Length > 0
            || root.GetComponentsInChildren<TexelLinkedGiOpening>(true).Length > 0
            || root.GetComponentsInChildren<MeshRenderer>(true)
                .Any(r => GameObjectUtility.AnyStaticEditorFlagsSet(r.gameObject, StaticEditorFlags.ContributeGI));
    }
}
