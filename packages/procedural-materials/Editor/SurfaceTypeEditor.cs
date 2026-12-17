using System;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Acurati.ProceduralMaterials.Editor {
    /// <summary>The Generator dropdown, of every kind of surface there is, and the chosen one's settings.</summary>
    [CustomEditor(typeof(SurfaceType))]
    [CanEditMultipleObjects]
    class SurfaceTypeEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            serializedObject.Update();
            SerializedProperty generator = serializedObject.FindProperty("_generator");
            Type[] types = TypeCache.GetTypesDerivedFrom<SurfaceGenerator>().Where(t => !t.IsAbstract)
                .OrderBy(t => t.Name).ToArray();
            var current = generator.managedReferenceValue as SurfaceGenerator;
            int index = current != null ? Array.IndexOf(types, current.GetType()) : -1;
            EditorGUI.showMixedValue = generator.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            index = EditorGUILayout.Popup("Generator", index, types.Select(Label).ToArray());
            if (EditorGUI.EndChangeCheck()) {
                var made = (SurfaceGenerator)Activator.CreateInstance(types[index]);
                made.Seed = current?.Seed ?? made.Seed;
                generator.managedReferenceValue = made;
            }
            EditorGUI.showMixedValue = false;

            if (generator.managedReferenceValue != null && !generator.hasMultipleDifferentValues) {
                SerializedProperty end = generator.GetEndProperty();
                SerializedProperty field = generator.Copy();
                for (bool inside = true; field.NextVisible(inside) && !SerializedProperty.EqualContents(field, end); inside = false) {
                    EditorGUILayout.PropertyField(field, true);
                }
            }
            if (current?.PixelShaderResource != null) {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("_perPixel"));
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_resolution"));
            if (current != null && ProceduralTextureCache.HasHeight(current)) {
                SerializedProperty heightMap = serializedObject.FindProperty("_heightMap");
                EditorGUILayout.PropertyField(heightMap);
                if (heightMap.boolValue) {
                    EditorGUI.indentLevel++;
                    EditorGUILayout.PropertyField(serializedObject.FindProperty("_heightScale"));
                    EditorGUI.indentLevel--;
                }
            }
            serializedObject.ApplyModifiedProperties();

            if (targets.Length == 1 && current != null) {
                EditorGUILayout.HelpBox(Baked((SurfaceType)target), MessageType.None);
            }

            if (current is BrickGenerator bricks && Mathf.Abs(bricks.Brick.x + bricks.Joint - 2f * (bricks.Brick.y + bricks.Joint)) > 0.001f) {
                EditorGUILayout.HelpBox("Length + joint is not twice depth + joint, so these bricks cannot interlock at corners.",
                    MessageType.Warning);
            }
        }

        // What the chosen resolution comes to, on a desktop and where the quality is halved.
        static string Baked(SurfaceType type) {
            string Line(string where, int quality) {
                Vector2Int texels = ProceduralTextureCache.BakedTexels(type, quality);
                float perMetre = texels.x / type.Generator.Pattern.TileSize.x;
                bool height = type.HeightMap && ProceduralTextureCache.HasHeight(type.Generator);
                bool extra = type.Generator.ExtraMap != ExtraMap.None;
                return $"{where}: {texels.x} x {texels.y}, {perMetre:F0} texels a metre, " +
                    $"{ProceduralTextureCache.SetBytes(texels, true, height, extra) / 1048576f:F1} MB compressed, " +
                    $"{ProceduralTextureCache.SetBytes(texels, false, height, extra) / 1048576f:F1} MB where not";
            }
            string when = type.PerPixel && type.Generator.PixelShaderResource != null
                ? "Baked only where a Procedural Surface has a Template.\n" : "";
            if (type.PerPixel && type.HeightMap && type.Generator.PixelShaderResource != null) {
                when += "A per pixel surface has no height map: turn off Per Pixel to see it everywhere.\n";
            }
            return when + Line("Desktop", 0) + "\n" + Line("Phones and headsets", 1);
        }

        static string Label(Type type) => ObjectNames.NicifyVariableName(type.Name.Replace("Generator", ""));
    }

    [CustomEditor(typeof(ProceduralSurface))]
    [CanEditMultipleObjects]
    class ProceduralSurfaceEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            DrawDefaultInspector();
            GameObject[] batched = targets.Cast<ProceduralSurface>().SelectMany(s => s.Covered()).Select(r => r.gameObject)
                .Where(g => GameObjectUtility.AnyStaticEditorFlagsSet(g, StaticEditorFlags.BatchingStatic)).ToArray();
            if (batched.Length > 0) {
                EditorGUILayout.HelpBox($"{batched.Length} objects here are Batching Static. Static batching merges their meshes " +
                    "before they can be fitted, so in Play mode and builds they would keep their own materials.", MessageType.Warning);
                if (GUILayout.Button("Turn Off Batching Static")) {
                    foreach (GameObject g in batched) {
                        Undo.RecordObject(g, "Turn Off Batching Static");
                        GameObjectUtility.SetStaticEditorFlags(g, GameObjectUtility.GetStaticEditorFlags(g) & ~StaticEditorFlags.BatchingStatic);
                    }
                }
            }
            string[] misses = targets.Cast<ProceduralSurface>().SelectMany(s => s.Misses).ToArray();
            if (misses.Length > 0) {
                EditorGUILayout.HelpBox("Edges that cut through the pattern (red in the Scene view):\n" +
                    string.Join("\n", misses.Take(12)) + (misses.Length > 12 ? $"\nand {misses.Length - 12} more" : ""),
                    MessageType.Info);
            }
            int unfitted = targets.Cast<ProceduralSurface>().Sum(s => s.UnfittedFaces);
            if (unfitted > 0) {
                EditorGUILayout.HelpBox($"{unfitted} faces share vertices with other faces, as on rounded shapes, and keep " +
                    "their own UVs.", MessageType.Warning);
            }
        }
    }
}
