using System;
using UnityEngine;
using UnityEngine.Serialization;

namespace Acurati.SimpleGi {
    /// <summary>
    /// What one quality tier spends on GI. These are the only settings that differ between PC and Quest
    /// (see Docs/simple-gi/design.md, rule 4).
    /// </summary>
    [Serializable]
    public sealed class SimpleGiQuality {
        [Tooltip("The most texels along one side of a face. A face is divided into texels of the system's Texel Size, " +
            "up to this many per side, so light can vary across it. 1 gives each face a single light value.")]
        [Range(1, FaceTexels.MaxPerSide)]
        public int MaxTexelsPerSide = 8;

        [Tooltip("Rays traced from a texel each time it is updated. Fewer rays, averaged over a longer History Length, " +
            "cost the same per ray but update every texel more often. Below 64, each GPU thread traces its own texel.")]
        [Range(1, 1024)]
        public int RaysPerUpdate = 64;

        [Tooltip("How many texels are updated each frame. When the scene has more texels, the rest wait for later " +
            "frames, so light takes longer to settle.")]
        [Min(1)]
        [FormerlySerializedAs("FacesPerFrame")]
        public int TexelsPerFrame = 4096;

        [Tooltip("How many updates a texel's light is averaged over. Longer is smoother; shorter reacts faster.")]
        [Range(1, 1024)]
        public int HistoryLength = 16;

        [Tooltip("When an object moves or is switched on, its texels keep at most this many updates of history, so " +
            "their light catches up quickly. 0 replaces the old light at once, which looks noisy on an object that keeps " +
            "moving.")]
        [Range(0, 64)]
        public int HistoryAfterChange = 4;

        [Tooltip("Full passes over a box's texels after something near it changes (or the sun or sky does), after which " +
            "it rests until the next change. When every box rests, updating stops.")]
        [Range(1, 1024)]
        public int ConvergedPasses = 64;
    }
}
