using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>Materials the kit creates at run time, so the package ships no material assets.</summary>
    static class KitMaterials {
        // Kept: a reset would drop the materials without destroying them, and make new ones each session.
        [NoAutoStaticsCleanup]
        static Material s_line;
        [NoAutoStaticsCleanup]
        static Material s_cursor;

        /// <summary>
        /// The line material, drawn later in the transparent queue: for markers that lie on
        /// transparent surfaces, such as the pointer cursor on a world-space UI Toolkit panel, which
        /// would otherwise draw over them. Still depth-tested, so walls in front hide it.
        /// </summary>
        public static Material Cursor {
            get {
                if (s_cursor != null) return s_cursor;
                s_cursor = new Material(Line) {
                    name = "Starter Kit Cursor",
                    hideFlags = HideFlags.DontSave,
                    renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent + 500,
                };
                return s_cursor;
            }
        }

        /// <summary>
        /// Unlit, transparent and coloured through vertex colours: for rays, arcs and markers (XRI's
        /// line visuals, the teleport reticle). Sprites/Default, which every player build includes.
        /// </summary>
        public static Material Line {
            get {
                if (s_line != null) return s_line;
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) {
                    Debug.LogWarning("[StarterKit] Sprites/Default shader not found; lines draw with the error shader. Assign a material instead.");
                    shader = Shader.Find("Hidden/InternalErrorShader");
                }
                s_line = new Material(shader) { name = "Starter Kit Line", hideFlags = HideFlags.DontSave };
                return s_line;
            }
        }
    }
}
