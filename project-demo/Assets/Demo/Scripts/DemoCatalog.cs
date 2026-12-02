using System;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>Who plays a demo scene.</summary>
    public enum DemoPlayer {
        /// <summary>The scene has a player and a menu of its own.</summary>
        InScene,
        /// <summary>The starter kit's player is added where the scene's camera stands.</summary>
        StarterKit,
        /// <summary>The scene brings its own camera and controls; only the menu is added.</summary>
        MenuOnly,
    }

    /// <summary>One scene of the demo, and what it needs.</summary>
    [Serializable]
    public class DemoScene {
        [Tooltip("Name shown in the menu.")]
        public string Label;
        [Tooltip("Path of the scene, as listed in the build profile.")]
        public string Scene;
        public DemoPlayer Player = DemoPlayer.StarterKit;
        [Tooltip("The starter kit's player starts at Start instead of below the scene's camera, for a camera that looks in from outside.")]
        public bool HasStart;
        public Vector3 Start;
        [Tooltip("The scene is lit for the GI quality levels (4x MSAA, Forward, larger shadow maps) rather than the starter kit's.")]
        public bool GiQuality = true;
        [Tooltip("The most storage buffers one of its compute passes uses; 0 when it needs no compute shaders.")]
        public int StorageBuffers;
        [Tooltip("The scene uses the starter kit's native network plugin, which is built for Windows and the web only.")]
        public bool NeedsNetworkPlugin;

        /// <summary>Why this device cannot run the scene, or null when it can.</summary>
        public string Unavailable() {
            if (StorageBuffers > 0) {
                if (!SystemInfo.supportsComputeShaders) return "needs compute shaders";
                int limit = SystemInfo.maxComputeBufferInputsCompute;
                if (limit < StorageBuffers) return $"needs {StorageBuffers} storage buffers, and there are {limit}";
            }
            if (NeedsNetworkPlugin && Application.platform == RuntimePlatform.Android) return "has no network plugin for Android";
            return null;
        }
    }

    /// <summary>The demo's scenes, in menu order. The first is the default.</summary>
    [CreateAssetMenu(menuName = "Demo/Catalog", fileName = "Demo Catalog")]
    public class DemoCatalog : ScriptableObject {
        [SerializeField] DemoScene[] _scenes = Array.Empty<DemoScene>();

        public DemoScene[] Scenes => _scenes;

        public DemoScene Find(string path) => Array.Find(_scenes, s => s.Scene == path);
    }
}
