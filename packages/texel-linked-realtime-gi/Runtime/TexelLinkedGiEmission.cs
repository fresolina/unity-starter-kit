using System;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A group of glowing static renderers whose glow changes together (Docs/texel-linked-realtime-gi/design.md, Light
    /// sources): a fire's embers, a lampshade. <see cref="Scale"/> multiplies their emission where the bounce reads it, and a
    /// change to it is bounced over the next updates like any other light. Glowing renderers in no group always glow as
    /// baked. Bake again after changing the renderers.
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
