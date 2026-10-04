using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>Materials the kit creates at run time, so the package ships no material assets.</summary>
    static class KitMaterials {
        static Material s_line;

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
