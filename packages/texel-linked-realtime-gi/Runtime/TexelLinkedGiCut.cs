using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Holds the pieces Cut At Rooms made of the surface above it, whose own renderer is off meanwhile. Made and removed by
    /// the Editor's tool; it does nothing in a game.
    /// </summary>
    [AddComponentMenu("")]
    [DisallowMultipleComponent]
    public sealed class TexelLinkedGiCut : MonoBehaviour {
        [SerializeField] MeshRenderer _original;

        /// <summary>The surface that was cut: switched off, with its colliders and scripts as they were.</summary>
        public MeshRenderer Original {
            get => _original;
            internal set => _original = value;
        }
    }
}
