using System;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// What one quality tier spends on GI. These are the only settings that differ between PC and Quest
    /// (see docs/design.md, rule 4).
    /// </summary>
    [Serializable]
    public sealed class SimpleGiQuality {
        [Tooltip("Rays traced from a face each time it is updated, in groups of 64. More is less noisy and costs more.")]
        [Range(1, 16)]
        public int RayGroupsPerUpdate = 1;

        [Tooltip("How many faces are updated each frame. When the scene has more faces, the rest wait for later frames, " +
            "so light takes longer to settle.")]
        [Min(1)]
        public int FacesPerFrame = 4096;

        [Tooltip("How many updates a face's light is averaged over. Longer is smoother; shorter reacts faster.")]
        [Range(1, 256)]
        public int HistoryLength = 16;

        [Tooltip("When an object moves or is switched on, its faces keep at most this many updates of history, so their " +
            "light catches up quickly. 0 replaces the old light at once, which looks noisy on an object that keeps moving.")]
        [Range(0, 64)]
        public int HistoryAfterChange = 4;

        [Tooltip("Full passes over every face with nothing changing, after which updating stops until something changes.")]
        [Range(1, 1024)]
        public int ConvergedPasses = 64;
    }
}
