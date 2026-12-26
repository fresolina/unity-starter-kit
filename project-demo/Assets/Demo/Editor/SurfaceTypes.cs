using System;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Acurati.Demo.Editor {
    /// <summary>Makes the demo's own surface types, as a ready type of the package with a setting or two changed.</summary>
    static class SurfaceTypes {
        /// <summary>Makes or updates the type at <paramref name="path"/>: a copy of <paramref name="source"/>, changed.</summary>
        public static SurfaceType Make<T>(string path, string source, Action<T> change) where T : SurfaceGenerator {
            var from = AssetDatabase.LoadAssetAtPath<SurfaceType>(source);
            if (from == null) throw new InvalidOperationException($"No surface type at {source}.");
            var type = AssetDatabase.LoadAssetAtPath<SurfaceType>(path);
            if (type == null) {
                type = ScriptableObject.CreateInstance<SurfaceType>();
                AssetDatabase.CreateAsset(type, path);
            }
            // Through a copy, as the generator is an object that two types would otherwise share.
            SurfaceType copy = Object.Instantiate(from);
            copy.name = type.name;
            change((T)copy.Generator);
            EditorUtility.CopySerialized(copy, type);
            Object.DestroyImmediate(copy);
            EditorUtility.SetDirty(type);
            AssetDatabase.SaveAssetIfDirty(type);
            return type;
        }
    }
}
