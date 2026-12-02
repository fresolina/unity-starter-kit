using System;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Every quality level exists twice: for the starter kit's scenes ("PC") and for the GI packages' ("GI PC"), which are
    /// lit for other pipeline settings. This finds one's counterpart. By name, not by index: a build leaves out the levels
    /// its platform excludes.
    /// </summary>
    public static class DemoQuality {
        const string GiPrefix = "GI ";

        public static bool IsGi(string level) => level.StartsWith(GiPrefix, StringComparison.Ordinal);

        /// <summary>The level to use for a scene, as close to <paramref name="current"/> as there is.</summary>
        public static int LevelFor(bool gi, int current) {
            string[] names = QualitySettings.names;
            current = Mathf.Clamp(current, 0, names.Length - 1);
            string name = names[current];
            if (IsGi(name) == gi) return current;
            int counterpart = Array.IndexOf(names, gi ? GiPrefix + name : name.Substring(GiPrefix.Length));
            return counterpart >= 0 ? counterpart : Mathf.Max(0, Array.FindIndex(names, n => IsGi(n) == gi));
        }
    }
}
