using System;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>How large a type's baked textures are, against its generator's own size: how many times it is halved.</summary>
    public enum SurfaceResolution {
        Double = -1,
        Full = 0,
        Half = 1,
        Quarter = 2,
    }

    /// <summary>A surface to give objects, such as Red Brick or Pine Floor: a generator and its settings.</summary>
    [CreateAssetMenu(menuName = "Procedural Materials/Surface Type", fileName = "Surface Type")]
    public class SurfaceType : ScriptableObject {
        [SerializeReference] SurfaceGenerator _generator = new BrickGenerator();

        [SerializeField, Tooltip("Work the pattern out in every pixel instead of baking it into textures: sharp at any distance. " +
            "Only for generators that can, and only where the Procedural Surface has no Template.")]
        bool _perPixel = true;

        [SerializeField, Tooltip("The size of the baked textures. Phones and headsets halve it again unless the game says " +
            "otherwise. Each step up takes four times the memory and the time to generate.")]
        SurfaceResolution _resolution = SurfaceResolution.Full;

        [SerializeField, Tooltip("Also bake a height map, which shifts the texture by the angle it is seen from (parallax), so " +
            "joints look sunk in. Baked textures only. A little more memory, and one more texture read a pixel.")]
        bool _heightMap;

        [SerializeField, Range(0f, 4f), Tooltip("How deep the height map looks. 1 is the surface's true depth.")]
        float _heightScale = 1f;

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

        /// <summary>
        /// Whether baked textures come with a height map, for generators that have a
        /// <see cref="SurfaceGenerator.HeightRange"/>. A per pixel surface has none.
        /// </summary>
        public bool HeightMap {
            get => _heightMap;
            set {
                _heightMap = value;
                NotifyChanged();
            }
        }

        /// <summary>How deep the height map looks: 1 is the surface's true depth.</summary>
        public float HeightScale {
            get => _heightScale;
            set {
                _heightScale = value;
                NotifyChanged();
            }
        }

        /// <summary>Tells the surfaces using this type that its generator's settings were changed in code.</summary>
        public void NotifyChanged() => Changed?.Invoke();

        void OnValidate() => NotifyChanged();
    }
}
