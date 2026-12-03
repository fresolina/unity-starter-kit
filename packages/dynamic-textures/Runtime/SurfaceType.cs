using System;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>A surface to give objects, such as Red Brick or Pine Floor: a generator and its settings.</summary>
    [CreateAssetMenu(menuName = "Dynamic Textures/Surface Type", fileName = "Surface Type")]
    public class SurfaceType : ScriptableObject {
        [SerializeReference] SurfaceGenerator _generator = new BrickGenerator();

        /// <summary>Raised when a type's settings change.</summary>
        public event Action Changed;

        public SurfaceGenerator Generator {
            get => _generator;
            set {
                _generator = value;
                NotifyChanged();
            }
        }

        /// <summary>Tells the surfaces using this type that its generator's settings were changed in code.</summary>
        public void NotifyChanged() => Changed?.Invoke();

        void OnValidate() => NotifyChanged();
    }
}
