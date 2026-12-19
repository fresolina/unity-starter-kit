using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Which GI solution the scene is lit by. The scene holds this choice and its original materials; those that read the
    /// solution's light are put on when it is opened (<see cref="GiMaterials"/>). A build has the chosen setup only.
    /// </summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class GiSelector : MonoBehaviour {
        // Saved with the scene by number: add new ones at the end.
        // Saved with a scene as numbers. 2 was Precomputed Radiosity, which is gone.
        public enum Solution { Urp = 0, SimpleGi = 1, TracedSurfaceGi = 3, BakedGi = 4, TexelLinkedGi = 5 }

        public Solution Selected;
    }
}
