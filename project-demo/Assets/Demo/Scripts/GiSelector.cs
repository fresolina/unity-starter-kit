using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Which GI solution the scene is lit by. The scene holds this choice and its original materials; those that read the
    /// solution's light are put on when it is opened (<see cref="GiMaterials"/>). A build has the chosen setup only.
    /// </summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class GiSelector : MonoBehaviour {
        // Saved with a scene as numbers: add new ones at the end. 1 was Simple GI, 2 Precomputed Radiosity and 3 Traced Surface GI, which are gone.
        public enum Solution { Urp = 0, BakedGi = 4, TexelLinkedGi = 5 }

        public Solution Selected;
        /// <summary>
        /// With Texel Linked GI: procedural surfaces with light texels are drawn per pixel, and read the light through Unity's lightmap slot. Sharp at
        /// any distance, but without contact occlusion, which generated textures on the solution's Lit shader have.
        /// </summary>
        public bool PerPixelSurfaces;
    }
}
