using System;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>How large a type's baked textures are, against its generator's own size: how many times it is halved.</summary>
    public enum SurfaceResolution {
        Double = -1,
        Full = 0,
        Half = 1,
        Quarter = 2,
    }

    /// <summary>A surface to give objects, such as Red Brick or Pine Floor: a generator and its settings.</summary>
    [CreateAssetMenu(menuName = "Dynamic Textures/Surface Type", fileName = "Surface Type")]
    public class SurfaceType : ScriptableObject {
        [SerializeReference] SurfaceGenerator _generator = new BrickGenerator();

        [SerializeField, Tooltip("Work the pattern out in every pixel instead of baking it into textures: sharp at any distance. " +
            "Only for generators that can, and only where the Dynamic Surface has no Template.")]
        bool _perPixel = true;

        [SerializeField, Tooltip("The size of the baked textures. Phones and headsets halve it again unless the game says " +
            "otherwise. Each step up takes four times the memory and the time to generate.")]
        SurfaceResolution _resolution = SurfaceResolution.Full;

        /// <summary>Raised when a type's settings change.</summary>
        public event Action Changed;

        public SurfaceGenerator Generator {
            get => _generator;
            set {
                _generator = value;
                NotifyChanged();
            }
        }

        public bool PerPixel {
            get => _perPixel;
            set {
                _perPixel = value;
                NotifyChanged();
            }
        }

        /// <summary>The size of the baked textures; per pixel surfaces have none.</summary>
        public SurfaceResolution Resolution {
            get => _resolution;
            set {
                _resolution = value;
                NotifyChanged();
            }
        }

        /// <summary>Tells the surfaces using this type that its generator's settings were changed in code.</summary>
        public void NotifyChanged() => Changed?.Invoke();

        void OnValidate() => NotifyChanged();
    }
}
