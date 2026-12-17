using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Optional settings of a light for Texel Linked GI (Docs/texel-linked-realtime-gi/design.md, Layers). A constant light
    /// never moves, switches or changes: its bounce is baked into the constant layer with the glow of surfaces in no emission
    /// group, and costs nothing at runtime. Bake again after changing it.
    /// </summary>
    [RequireComponent(typeof(Light))]
    [AddComponentMenu("Rendering/Texel Linked GI Light")]
    public sealed class TexelLinkedGiLight : MonoBehaviour {
        [Tooltip("The light never moves, switches or changes: its bounce is baked into the constant layer and costs nothing at " +
            "runtime. Off, it has a layer of its own, settled in the bake if it is Mixed, and switching it costs no bounce either.")]
        [SerializeField] bool _constant;

        public bool Constant {
            get => _constant;
            set => _constant = value;
        }
    }
}
