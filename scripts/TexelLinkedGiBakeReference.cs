using System.IO;
using Acurati.TexelLinkedGi;
using Acurati.TexelLinkedGi.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

// A reference bake of Texel Linked Realtime GI, kept outside the scene (after scripts/BakeReference.cs): opens a scene (it
// refuses while the open scene has unsaved changes), bakes its volume in the Editor's updates without touching the scene,
// and writes the packed data and a summary (texels, links, the file's size, the bytes read back from the GPU, and each
// stage's time) to Logs/TexelLinkedGiReference/<scene>. In the open Editor:
//   unity command "script run" --file C:/path/to/scripts/TexelLinkedGiBakeReference.cs --entry TexelLinkedGiBakeReference.Run --args '["Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity", 4096]'
//   ... --entry TexelLinkedGiBakeReference.Result     until it gives the summary
public static class TexelLinkedGiBakeReference {
    // In the Editor's session state: every script run compiles this file anew, with statics of its own.
    const string ResultKey = "TexelLinkedGiBakeReference.Result";

    public static string Result() => SessionState.GetString(ResultKey, "Not run.");

    public static string Run(string scenePath, int rays) {
        var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (open.isDirty) {
            return "refused: unsaved changes in " + open.path;
        }
        EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
        TexelLinkedGiVolume volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
        string folder = Path.Combine("Logs", "TexelLinkedGiReference", Path.GetFileNameWithoutExtension(scenePath));
        SessionState.SetString(ResultKey, "running");
        TexelLinkedGiBaker.StartMeasuredBake(volume, rays, summary => SessionState.SetString(ResultKey, summary), folder);
        return "started";
    }
}
