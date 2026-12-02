using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace Acurati.SimpleGi.Editor {
    /// <summary>
    /// Views of a scene and sun angles to render them under, so a change to the lighting can be judged from the same
    /// places every time: <see cref="VisualChecks"/> renders every view under the scene's own sun and each angle, to
    /// PNGs and a contact sheet. Create one with Assets > Create > Simple GI > Visual Check Set.
    /// </summary>
    [CreateAssetMenu(fileName = "Visual Checks", menuName = "Simple GI/Visual Check Set", order = 400)]
    public sealed class VisualCheckSet : ScriptableObject {
        [Serializable]
        public struct View {
            [Tooltip("Names its images.")]
            public string Name;

            public Vector3 Position;

            [Tooltip("The camera's rotation as Euler angles in degrees: pitch (positive looks down), yaw, roll.")]
            public Vector3 Rotation;
        }

        [Serializable]
        public struct SunAngle {
            [Tooltip("Names its images.")]
            public string Name;

            [Tooltip("The sun's height above the horizon, in degrees.")]
            [Range(0f, 90f)] public float Elevation;

            [Tooltip("The direction the sunlight travels towards, in degrees around the up axis: 0 is +Z, 90 is +X.")]
            public float Azimuth;
        }

        [Tooltip("The scene to render, opened first if another scene without unsaved changes is open. Empty renders " +
            "the open scene.")]
        public SceneAsset Scene;

        [Tooltip("Where to render from, with the scene's main camera. Add Scene View Pose (below) adds where the Scene " +
            "view looks from.")]
        public List<View> Views = new List<View>();

        [Tooltip("Renders every view with the sun as the scene has it, before the angles below.")]
        public bool IncludeSceneSun = true;

        [Tooltip("Sun directions to render every view under. The sun Simple GI uses is turned for the renders and turned " +
            "back afterwards; its colour and intensity stay as they are.")]
        public List<SunAngle> Suns = new List<SunAngle>();

        [Min(16)] public int Width = 1280;

        [Min(16)] public int Height = 720;

        [Tooltip("Where the images go, relative to the project folder, in a folder named after this set. Keep it outside " +
            "Assets, so Unity does not import them.")]
        public string OutputFolder = "VisualChecks";
    }
}
