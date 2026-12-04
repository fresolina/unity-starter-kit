using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>
    /// Other shaders to draw per pixel surfaces with, for lighting that the package's own do not read: give it to a
    /// <see cref="DynamicSurface"/>. A replacement takes the same material values as the shader it replaces.
    /// </summary>
    [CreateAssetMenu(menuName = "Dynamic Textures/Pixel Shader Set", fileName = "Pixel Shaders")]
    public sealed class PixelShaderSet : ScriptableObject {
        [Serializable]
        public struct Replacement {
            [Tooltip("Where a surface type would be drawn with this shader, such as Dynamic Textures/Bricks Lit,")]
            public Shader Original;
            [Tooltip("it is drawn with this one.")]
            public Shader Shader;
        }

        [SerializeField] List<Replacement> _replacements = new List<Replacement>();

        /// <summary>Raised when the set changes.</summary>
        public event Action Changed;

        public List<Replacement> Replacements => _replacements;

        /// <summary>The shader to draw with in place of one: that one itself when the set does not replace it.</summary>
        public Shader For(Shader original) {
            foreach (Replacement replacement in _replacements) {
                if (replacement.Original == original && replacement.Shader != null) {
                    return replacement.Shader;
                }
            }
            return original;
        }

        void OnValidate() => Changed?.Invoke();
    }
}
