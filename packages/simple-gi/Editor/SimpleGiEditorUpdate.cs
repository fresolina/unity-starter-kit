using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Editor {
    /// <summary>
    /// Keeps the Editor updating outside Play Mode while a <see cref="SimpleGiSystem"/> still has light to
    /// settle, so the light converges in the Scene view without anyone moving the mouse. It stops asking
    /// once every system has converged.
    /// </summary>
    [InitializeOnLoad]
    static class SimpleGiEditorUpdate {
        static SimpleGiEditorUpdate() {
            EditorApplication.update += Tick;
        }

        static void Tick() {
            if (Application.isPlaying || !SimpleGiSystem.AnyWorkPending) {
                return;
            }
            EditorApplication.QueuePlayerLoopUpdate();
            SceneView.RepaintAll();
        }
    }
}
