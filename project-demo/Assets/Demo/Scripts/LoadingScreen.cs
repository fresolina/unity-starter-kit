using System.Collections;
using UnityEngine;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif

namespace Acurati.Demo {
    /// <summary>
    /// The web page's loading screen (WebGLTemplates/AcuratiPwa), which stays up after the player has started until
    /// <see cref="Done"/>: a browser has one thread, so while a scene is set up nothing else moves on the page. Elsewhere,
    /// and on a page without it, <see cref="IsShown"/> is false and the rest does nothing.
    /// </summary>
    static class LoadingScreen {
        /// <summary>How far the page's bar is when the player has started; the page knows the same number.</summary>
        public const float Started = 0.5f;

#if UNITY_WEBGL && !UNITY_EDITOR
        [DllImport("__Internal")] static extern int DemoLoadingIsShown();
        [DllImport("__Internal")] static extern void DemoLoadingStep(string text, float fraction);
        [DllImport("__Internal")] static extern void DemoLoadingDone();

        public static bool IsShown => DemoLoadingIsShown() != 0;
        static void Tell(string text, float fraction) => DemoLoadingStep(text, fraction);
        public static void Done() => DemoLoadingDone();
#else
        public static bool IsShown => false;
        static void Tell(string text, float fraction) { }
        public static void Done() { }
#endif

        /// <summary>
        /// Shows what comes next and how far it is, 0 to 1, then waits until the page has drawn it: what follows may hold the
        /// browser for seconds.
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
