using System;
using System.Collections.Generic;
using System.Linq;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEngine;
using Solution = Acurati.Demo.GiSelector.Solution;

namespace Acurati.Demo.Editor {
    // Copies are embedded in this scene. The next switch always starts from the original material,
    // including after saving and reopening a scene with another solution selected.
    sealed class GiMaterialResolver {
        static string Lit(Solution solution) => solution switch {
            Solution.Urp => "Universal Render Pipeline/Lit",
            Solution.SimpleGi => "Simple GI/Lit",
            Solution.PrecomputedRadiosity => "Precomputed Radiosity/Lit",
            Solution.TracedSurfaceGi => "Traced Surface GI/Lit",
            Solution.BakedGi => "Baked GI/Lit",
            Solution.TexelLinkedGi => "Texel Linked GI/Lit",
            _ => throw new ArgumentOutOfRangeException(nameof(solution))
        };

        readonly Solution _solution;
        readonly Shader _shader;
        readonly Dictionary<Material, Material> _sources = new();
        readonly Dictionary<Material, Material> _copies = new();
        readonly HashSet<string> _lit = new();

        public GiMaterialResolver(GiSelector selector, Solution solution) {
            _solution = solution;
            _shader = Shader.Find(Lit(solution));
            if (!_shader) throw new InvalidOperationException($"Missing shader {Lit(solution)}.");
            foreach (Solution choice in Enum.GetValues(typeof(Solution))) _lit.Add(Lit(choice));
            foreach (var pair in selector.Variants) {
                if (!pair.Copy) continue;
                if (!pair.Source) throw new InvalidOperationException($"Missing original for {pair.Copy.name}.");
                _sources.Add(pair.Copy, pair.Source);
            }
        }

        Material Resolve(Material material) {
            if (!material) return null;
            if (!_sources.TryGetValue(material, out Material source)) source = material;
            if (source.shader == _shader || !_lit.Contains(source.shader.name)) return source;
            if (_copies.TryGetValue(source, out Material copy)) return copy;
            copy = new Material(source) {
                name = $"{source.name} ({_solution})", shader = _shader,
                shaderKeywords = source.shaderKeywords, renderQueue = source.rawRenderQueue
            };
            Undo.RegisterCreatedObjectUndo(copy, "Create GI material");
            _copies.Add(source, copy);
            return copy;
        }

        public GiSelector.Variant[] Apply(GameObject[] roots) {
            var surfaces = roots.SelectMany(r => r.GetComponentsInChildren<ProceduralSurface>(true)).ToArray();
            var enabled = surfaces.Where(s => s.isActiveAndEnabled).ToArray();
            // Return fitted meshes and generated materials before touching the slots they cover.
            foreach (var surface in enabled) surface.enabled = false;
            try {
                foreach (var renderer in roots.SelectMany(r => r.GetComponentsInChildren<Renderer>(true))) {
                    Material[] materials = renderer.sharedMaterials;
                    Material[] resolved = materials.Select(Resolve).ToArray();
                    if (materials.SequenceEqual(resolved)) continue;
                    Undo.RecordObject(renderer, "Resolve GI materials");
                    renderer.sharedMaterials = resolved;
                    RecordOverrides(renderer, "m_Materials");
                }
                foreach (var surface in surfaces) Configure(surface);
                Undo.FlushUndoRecordObjects();
            } finally {
                foreach (var surface in enabled) {
                    surface.enabled = true;
                    RecordOverrides(surface, "m_Enabled");
                }
            }
            return _copies.Select(p => new GiSelector.Variant { Source = p.Key, Copy = p.Value }).ToArray();
        }

        void Configure(ProceduralSurface surface) {
            Material template = surface.Template;
            if (template && _sources.TryGetValue(template, out var original) && IsDefault(original))
                template = null;
            // Simple GI and Texel Linked GI have no per-pixel generators. Traced GI's default cached maps use URP Lit,
            // so give them an explicit Lit template that still reads the selected GI on Mobile.
            if (!template && _solution is Solution.SimpleGi or Solution.TracedSurfaceGi or Solution.TexelLinkedGi) {
                var types = surface.Exceptions.Select(e => e.Type).Append(surface.Type).Where(t => t && t.Generator != null);
                string suffix = types.Any(t => t.Generator.ExtraMap != ExtraMap.None) ? " Maps"
                    : types.Any(t => t.HeightMap) ? " Height" : "";
                template = Resources.Load<Material>("ProceduralMaterials/Surface Template" + suffix);
                if (!template) throw new InvalidOperationException($"Missing procedural template{suffix}.");
            }
            // RegisterCreatedObjectUndo flushes pending RecordObject calls. Create all new materials
            // before recording the surface, or Undo misses the first surface using a new template.
            template = Resolve(template);
            var matches = surface.Exceptions.Select(e => Resolve(e.Material)).ToArray();
            Undo.RecordObject(surface, "Resolve procedural materials");
            // Exceptions match the original renderer slots by reference, including on multi-material meshes.
            for (int i = 0; i < matches.Length; i++) {
                var entry = surface.Exceptions[i];
                entry.Material = matches[i];
                surface.Exceptions[i] = entry;
            }
            surface.BakedGi = _solution == Solution.BakedGi;
            surface.Radiosity = _solution == Solution.PrecomputedRadiosity;
            surface.Template = template;
            RecordOverrides(surface, "_exceptions", "_bakedGi", "_radiosity", "_template");
        }

        // A round trip to a prefab's original shader must let later prefab edits through again.
        // Leave unrelated overrides alone, including material arrays with any other changed slot.
        static void RecordOverrides(Component component, params string[] paths) {
            var source = PrefabUtility.GetCorrespondingObjectFromSource(component);
            if (!source) return;
            PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            using var instance = new SerializedObject(component);
            using var prefab = new SerializedObject(source);
            foreach (string path in paths) {
                var property = instance.FindProperty(path);
                if (SerializedProperty.DataEquals(property, prefab.FindProperty(path)))
                    PrefabUtility.RevertPropertyOverride(property, InteractionMode.AutomatedAction);
            }
        }

        static bool IsDefault(Material material) => AssetDatabase.GetAssetPath(material).StartsWith(
            "Packages/com.acurati.procedural-materials/Runtime/Resources/ProceduralMaterials/Surface Template",
            StringComparison.Ordinal);
    }
}
