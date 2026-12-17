using UnityEngine;

namespace Acurati.Demo {
    /// <summary>Scene authoring data for the demo's GI Selector Inspector. The player runs only the chosen setup.</summary>
    [DisallowMultipleComponent, AddComponentMenu("")]
    public sealed class GiSelector : MonoBehaviour {
#if UNITY_EDITOR
        public enum Solution { Urp, SimpleGi, PrecomputedRadiosity, TracedSurfaceGi, BakedGi }

        [System.Serializable]
        public struct Variant {
            public Material Source;
            public Material Copy;
        }

        public Solution Selected;
        public Variant[] Variants = System.Array.Empty<Variant>();
#endif
    }
}
