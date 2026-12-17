using System;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A group of glowing static renderers whose glow changes together (Docs/texel-linked-realtime-gi/design.md, Layers): a
    /// fire's embers, a lampshade. Their emission is its own layer, settled in the bake, and <see cref="Scale"/> multiplies
    /// it, so flickering a fire costs no bounce. Glowing renderers in no group are in the constant layer, which never changes.
    /// Bake again after changing the renderers.
    /// </summary>
    [AddComponentMenu("Rendering/Texel Linked GI Emission")]
    public sealed class TexelLinkedGiEmission : MonoBehaviour {
        [Tooltip("The static renderers whose glow this group scales. Each must be a receiver of the volume, with an emissive material.")]
        [SerializeField] MeshRenderer[] _renderers = Array.Empty<MeshRenderer>();

        [Tooltip("What the group's baked glow is multiplied by in the bounce: 0 dark, 1 as baked. The renderers' own glow, as the " +
            "camera sees it, is their materials'; set both together, as a flicker script does.")]
        [SerializeField, Min(0f)] float _scale = 1f;

        public MeshRenderer[] Renderers {
            get => _renderers;
            set => _renderers = value ?? Array.Empty<MeshRenderer>();
        }

        /// <summary>What the group's baked glow is multiplied by in the bounce.</summary>
        public float Scale {
            get => _scale;
            set => _scale = Mathf.Max(value, 0f);
        }
    }
}
