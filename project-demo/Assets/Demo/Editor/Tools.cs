using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>Garden tools, for the builders of Playground's cellar and shed: each stands on its foot, its back to -Z, and leans as it is turned.</summary>
    static class Tools {
        static void Handle(Shape wood, Vector3 foot, Quaternion turn, float from, float to, float radius = 0.016f) =>
            wood.Log(foot + turn * (Vector3.up * from), foot + turn * (Vector3.up * to), radius, 8);

        public static void Spade(Shape wood, Shape iron, Vector3 foot, Quaternion turn) {
            Handle(wood, foot, turn, 0.24f, 1.05f, 0.017f);
            wood.Log(foot + turn * new Vector3(-0.06f, 1.06f, 0f), foot + turn * new Vector3(0.06f, 1.06f, 0f), 0.016f, 8);
            // The blade, a little dished: three plates.
            foreach (int s in new[] { -1, 0, 1 }) {
                iron.Box(foot + turn * new Vector3(s * 0.062f, 0.145f, s == 0 ? 0f : 0.006f), new Vector3(0.066f, 0.29f, 0.004f), turn * Quaternion.Euler(0f, s * -12f, 0f));
            }
            iron.Log(foot + turn * new Vector3(0f, 0.27f, 0f), foot + turn * new Vector3(0f, 0.42f, 0f), 0.021f, 8);
        }

        public static void Fork(Shape wood, Shape iron, Vector3 foot, Quaternion turn) {
            Handle(wood, foot, turn, 0.32f, 1.1f, 0.017f);
            wood.Log(foot + turn * new Vector3(-0.06f, 1.11f, 0f), foot + turn * new Vector3(0.06f, 1.11f, 0f), 0.016f, 8);
            for (int k = 0; k < 4; k++) {
                iron.Box(foot + turn * new Vector3((k - 1.5f) * 0.058f, 0.15f, 0f), new Vector3(0.011f, 0.3f, 0.009f), turn);
            }
            iron.Box(foot + turn * new Vector3(0f, 0.3f, 0f), new Vector3(0.19f, 0.014f, 0.014f), turn);
            iron.Log(foot + turn * new Vector3(0f, 0.3f, 0f), foot + turn * new Vector3(0f, 0.46f, 0f), 0.02f, 8);
        }

        /// <summary>Head up, as a rake is kept.</summary>
        public static void Rake(Shape wood, Shape iron, Vector3 foot, Quaternion turn) {
            Handle(wood, foot, turn, 0f, 1.5f);
            iron.Box(foot + turn * new Vector3(0f, 1.5f, 0f), new Vector3(0.38f, 0.022f, 0.012f), turn);
            for (int k = 0; k < 11; k++) {
                iron.Box(foot + turn * new Vector3((k - 5) * 0.036f, 1.5f, 0.035f), new Vector3(0.007f, 0.007f, 0.07f), turn);
            }
        }

        /// <summary>Head up.</summary>
        public static void Hoe(Shape wood, Shape iron, Vector3 foot, Quaternion turn) {
            Handle(wood, foot, turn, 0f, 1.4f);
            iron.Box(foot + turn * new Vector3(0f, 1.38f, 0.07f), new Vector3(0.16f, 0.006f, 0.12f), turn * Quaternion.Euler(18f, 0f, 0f));
            iron.Log(foot + turn * new Vector3(0f, 1.34f, 0f), foot + turn * new Vector3(0f, 1.42f, 0f), 0.02f, 8);
        }
    }
}
