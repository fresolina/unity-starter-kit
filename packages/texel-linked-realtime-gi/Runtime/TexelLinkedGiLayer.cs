using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// One layer of a volume's light (Docs/texel-linked-realtime-gi/design.md, Layers): a source's light at white and unit
    /// strength, kept in the rooms where it matters, times a multiplier when composed. Light transport is linear in its
    /// sources, so the light texture is the sum of the layers times their multipliers, and switching, dimming or recolouring
    /// a source changes only its multiplier.
    /// </summary>
    sealed class TexelLinkedGiLayer {
        public enum LayerKind {
            /// <summary>One light's light, drawn from it (<see cref="TexelLinkedGiLayer.Lights"/>).</summary>
            Light,
            /// <summary>One of the sky's four patterns: radiance 1, or 1 plus a direction's x, y or z.</summary>
            Sky,
            /// <summary>An emission group's glow, and any lights drawn into it: the constant layer is group 0.</summary>
            Emission,
        }

        /// <summary>Its place in the runtime's tables, while it is the runtime's.</summary>
        internal int Index = -1;
        public LayerKind Kind { get; }
        /// <summary>A sky layer's pattern: 0 uniform, 1 to 3 plus x, y or z.</summary>
        public int Pattern { get; }
        /// <summary>An emission layer's group: 0 for the texels in none, the constant layer.</summary>
        public int Group { get; }
        /// <summary>The lights drawn into it: one for a light's layer, any for the constant layer, at their colours.</summary>
        public TexelLinkedGiLights.Source[] Lights { get; internal set; }
        /// <summary>Per room, then the exterior: whether it is kept there.</summary>
        public bool[] Rooms { get; internal set; }
        /// <summary>Per room, then the exterior: the store's first slot of its texels there, or -1.</summary>
        internal int[] Blocks;
        /// <summary>What its light is multiplied by when composed (rgb), as last set.</summary>
        public Vector3 Multiplier { get; internal set; }
        /// <summary>The multiplier the light texture was composed with.</summary>
        internal Vector3 Composed;
        /// <summary>The change of its multiplier, as a share of it, that composes again: 1 % for most, 10 % for a sun.</summary>
        public float Tolerance { get; internal set; } = 0.01f;
        /// <summary>Below this, a change of the multiplier never composes: a sky pattern's share of the whole sky.</summary>
        internal float Floor;
        /// <summary>Bounces still to work on it; 0 once settled.</summary>
        public int WorkLeft { get; internal set; }
        /// <summary>Bounces worked on it since it last changed.</summary>
        public int BouncesDone { get; internal set; }
        /// <summary>Its working set while it is worked on, else -1.</summary>
        internal int WorkingSet = -1;
        /// <summary>Its direct light must be drawn when it is next worked on.</summary>
        internal bool Draw;
        /// <summary>Whether its rooms are dropped to those where it gives enough light once it settles.</summary>
        public bool Prune { get; internal set; }
        /// <summary>Whether it was loaded settled from the bake.</summary>
        public bool Baked { get; internal set; }
        /// <summary>The readback of its brightest light per room, after it settled, until read.</summary>
        internal GraphicsBuffer RoomMax;
        internal AsyncGPUReadbackRequest RoomMaxRequest;
        internal bool RoomMaxPending;
        internal bool RoomMaxRecorded;

        internal TexelLinkedGiLayer(LayerKind kind, int pattern, int group, TexelLinkedGiLights.Source[] lights) {
            Kind = kind;
            Pattern = pattern;
            Group = group;
            Lights = lights ?? System.Array.Empty<TexelLinkedGiLights.Source>();
        }

        public bool Settled => WorkLeft == 0;

        /// <summary>A light layer of a directional light: its multiplier composes after a 10 % change.</summary>
        public bool Directional => Kind == LayerKind.Light && Lights.Length > 0 && Lights[0].Kind == TexelLinkedGiLights.Kind.Directional;
    }
}
