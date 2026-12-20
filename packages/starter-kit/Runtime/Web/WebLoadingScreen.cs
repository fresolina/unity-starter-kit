using System.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Acurati.StarterKit {
    /// <summary>
    /// The loading screen of the kit's web page (the AcuratiPwa template, which <b>Tools > Acurati Starter Kit > Set Up
    /// Project</b> adds). It goes by itself when the first scene is loaded. A game whose first scene only loads another
    /// calls <see cref="Hold"/> in an Awake of that scene, and <see cref="Done"/> when there is something to see.
    /// Elsewhere, and on a page without it, <see cref="IsShown"/> is false and the rest does nothing.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class WebLoadingScreen {
        /// <summary>How far the page's bar is when the player has started; the page knows the same number.</summary>
        public const float Started = 0.5f;

        static bool s_held;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern int StarterKitLoading_IsShown();
        [DllImport("__Internal")] static extern void StarterKitLoading_Step(string text, float fraction);
        [DllImport("__Internal")] static extern void StarterKitLoading_Done();

        public static bool IsShown => StarterKitLoading_IsShown() != 0;
        static void Tell(string text, float fraction) => StarterKitLoading_Step(text, fraction);
        /// <summary>Takes the loading screen down.</summary>
        public static void Done() => StarterKitLoading_Done();
#else
        public static bool IsShown => false;
        static void Tell(string text, float fraction) { }
        /// <summary>Takes the loading screen down.</summary>
        public static void Done() { }
#endif

        /// <summary>
        /// Keeps the loading screen up after the first scene is loaded, until <see cref="Done"/>. Call it in Awake or
        /// OnEnable of an object in the first scene; later is too late.
        /// </summary>
        public static void Hold() => s_held = true;

        // After the Awake and OnEnable of the first scene, where Hold is called.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void OnFirstScene() {
            if (!s_held) Done();
        }

        /// <summary>
        /// Shows what comes next and how far it is, 0 to 1, then waits until the page has drawn it: what follows may hold the
        /// browser, which has one thread, for seconds.
        /// </summary>
        public static IEnumerator Step(string text, float fraction) {
            if (!IsShown) yield break;
            Tell(text, fraction);
            // The browser draws the page after the frame that changed it.
            yield return null;
            yield return null;
        }

        /// <summary>The same without waiting, for work that is spread over frames.</summary>
        public static void Progress(string text, float fraction) {
            if (IsShown) Tell(text, fraction);
        }
    }
}
