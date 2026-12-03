using System;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>A surface to give objects, such as Red Brick or Pine Floor: a generator and its settings.</summary>
    [CreateAssetMenu(menuName = "Dynamic Textures/Surface Type", fileName = "Surface Type")]
    public class SurfaceType : ScriptableObject {
        [SerializeReference] SurfaceGenerator _generator = new BrickGenerator();

        [SerializeField, Tooltip("Work the pattern out in every pixel instead of baking it into textures: sharp at any distance. " +
            "Only for generators that can, and only where the Dynamic Surface has no Template.")]
        bool _perPixel = true;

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

        /// <summary>Tells the surfaces using this type that its generator's settings were changed in code.</summary>
        public void NotifyChanged() => Changed?.Invoke();

        void OnValidate() => NotifyChanged();
    }
}
