using System;
using System.Collections.Generic;
using System.Linq;
using Acurati.ProceduralMaterials;
using Acurati.TexelLinkedGi;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using Solution = Acurati.Demo.GiSelector.Solution;

namespace Acurati.Demo {
    /// <summary>
    /// Puts the materials that read a GI solution's light on a scene's renderers, and takes them off again. What the scene
    /// itself holds are the original materials: the others are copies of them with the solution's Lit shader, made as they are
    /// needed and shared by every renderer with the same original. <see cref="Hide"/> goes by which original a copy was made of, not by
    /// a list of renderers, so one duplicated or changed by hand meanwhile comes out right too.
    /// </summary>
    public sealed class GiMaterials : IDisposable {
        readonly HideFlags _flags;
        readonly Dictionary<(Material, Solution), Material> _copies = new Dictionary<(Material, Solution), Material>();
        // Every copy's original, whoever made it: a build prepares a scene whose copies the Editor's hooks have put on already, and
        // would else take those for originals, which are not saved. Kept on entering Play mode, as the copies are.
        [NoAutoStaticsCleanup] static readonly Dictionary<Material, Material> s_sources = new Dictionary<Material, Material>();
        readonly HashSet<string> _lit = new HashSet<string>();

        /// <param name="flags">
        /// The copies' flags: unsaved and not editable, unless they are to become a part of the scene, as in a build.
        /// </param>
        public GiMaterials(HideFlags flags = HideFlags.HideAndDontSave) {
            _flags = flags;
            foreach (Solution solution in Enum.GetValues(typeof(Solution))) {
                _lit.Add(LitShader(solution));
            }
        }

        /// <summary>The shader of a solution's Lit materials.</summary>
        public static string LitShader(Solution solution) => solution switch {
            Solution.Urp => "Universal Render Pipeline/Lit",
            Solution.BakedGi => "Baked GI/Lit",
            Solution.TexelLinkedGi => "Texel Linked GI/Lit",
            _ => throw new ArgumentOutOfRangeException(nameof(solution)),
        };

        /// <summary>Shows a solution, in place of the one shown before, if any.</summary>
        /// <param name="perPixel">As <see cref="GiSelector.PerPixelSurfaces"/>.</param>
        public void Show(Solution solution, GameObject[] roots, bool perPixel = false) {
            Shader shader = Shader.Find(LitShader(solution));
            if (shader == null) {
                throw new InvalidOperationException($"Missing shader {LitShader(solution)}.");
            }
            Hide(roots);
            foreach (Renderer renderer in In<Renderer>(roots)) {
                Swap(renderer, material => Copy(material, solution, shader));
            }
            TexelLinkedGiVolume volume = perPixel && solution == Solution.TexelLinkedGi ? In<TexelLinkedGiVolume>(roots).FirstOrDefault() : null;
            foreach (ProceduralSurface surface in In<ProceduralSurface>(roots)) {
                // Not its own settings, which are saved with the scene.
                surface.ShownLighting = LightingOf(surface, solution, shader, volume);
                surface.Resume();
            }
        }

        /// <summary>
        /// Makes a solution's materials the scene's own, to be saved with it: for a build's copy of a scene. The copies must have no flags.
        /// </summary>
        public void Keep(Solution solution, GameObject[] roots, bool perPixel = false) {
            Show(solution, roots, perPixel);
            Shader shader = Shader.Find(LitShader(solution));
            foreach (ProceduralSurface surface in In<ProceduralSurface>(roots)) {
                ProceduralSurface.Lighting shown = surface.ShownLighting;
                surface.Suspend();
                surface.ShownLighting = null;
                surface.Template = shown.Template;
                surface.BakedGi = shown.BakedGi;
                surface.PerPixelRenderers.Clear();
                if (shown.PerPixelRenderers != null) {
                    surface.PerPixelRenderers.AddRange(shown.PerPixelRenderers);
                }
                for (int i = 0; i < surface.Exceptions.Count; i++) {
                    ProceduralSurface.MaterialException entry = surface.Exceptions[i];
                    entry.Material = Copy(entry.Material, solution, shader);
                    surface.Exceptions[i] = entry;
                }
                surface.Resume();
            }
        }

        /// <summary>
        /// Puts the originals back. Procedural surfaces are left suspended, showing theirs, until <see cref="Show"/> or whoever saves
        /// the scene resumes them.
        /// </summary>
        public void Hide(GameObject[] roots) {
            // They cover the materials they were given with generated ones.
            foreach (ProceduralSurface surface in In<ProceduralSurface>(roots)) {
                surface.Suspend();
                surface.ShownLighting = null;
            }
            var restored = new List<Renderer>();
            foreach (Renderer renderer in In<Renderer>(roots)) {
                if (Swap(renderer, Source)) {
                    restored.Add(renderer);
                }
            }
            if (ListOriginals(restored)) {
                // Their instances were made again, and with them enabled.
                foreach (ProceduralSurface surface in In<ProceduralSurface>(roots)) {
                    surface.Suspend();
                }
            }
        }

        /// <summary>Destroys the copies: after <see cref="Hide"/>, or with the scene.</summary>
        public void Dispose() {
            foreach (Material copy in _copies.Values) {
                if (ReferenceEquals(copy, null)) {
                    continue;
                }
                s_sources.Remove(copy);
                if (copy == null) {
                    continue;
                }
                if (Application.isPlaying) {
                    UnityEngine.Object.Destroy(copy);
                } else {
                    UnityEngine.Object.DestroyImmediate(copy);
                }
            }
            _copies.Clear();
        }

        static IEnumerable<T> In<T>(GameObject[] roots) where T : Component => roots.SelectMany(root => root.GetComponentsInChildren<T>(true));

        Material Source(Material material) => material != null && s_sources.TryGetValue(material, out Material source) ? source : material;

        // A Lit material's copy for a solution. Any other, such as a flame's or an unlit one, keeps its own lighting.
        Material Copy(Material source, Solution solution, Shader shader) {
            if (source == null || source.shader == shader || !_lit.Contains(source.shader.name)) {
                return source;
            }
            if (_copies.TryGetValue((source, solution), out Material copy) && copy != null) {
                return copy;
            }
            copy = new Material(source) {
                name = $"{source.name} ({solution})", shader = shader, shaderKeywords = source.shaderKeywords, renderQueue = source.rawRenderQueue, hideFlags = _flags,
            };
            _copies[(source, solution)] = copy;
            s_sources.Add(copy, source);
            return copy;
        }

        static bool Swap(Renderer renderer, Func<Material, Material> to) {
            Material[] materials = renderer.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < materials.Length; i++) {
                Material given = to(materials[i]);
                changed |= given != materials[i];
                materials[i] = given;
            }
            if (changed) {
                renderer.sharedMaterials = materials;
            }
            return changed;
        }

        ProceduralSurface.Lighting LightingOf(ProceduralSurface surface, Solution solution, Shader shader, TexelLinkedGiVolume perPixelBy) {
            Material template = surface.Template;
            // An explicit Lit template reads all of Texel Linked GI's light, also where textures are cached. The per pixel shaders read
            // it as a lightmap, which only what has texels has.
            MeshRenderer[] perPixel = template == null && perPixelBy != null
                ? surface.GetComponentsInChildren<MeshRenderer>(true).Where(perPixelBy.HasTexels).ToArray() : null;
            if (template == null && solution == Solution.TexelLinkedGi) {
                SurfaceType[] types = surface.Exceptions.Select(e => e.Type).Append(surface.Type).Where(t => t != null && t.Generator != null).ToArray();
                string suffix = types.Any(t => t.Generator.ExtraMap != ExtraMap.None) ? " Maps" : types.Any(t => t.HeightMap) ? " Height" : "";
                template = Resources.Load<Material>("ProceduralMaterials/Surface Template" + suffix);
                if (template == null) {
                    throw new InvalidOperationException($"Missing procedural template{suffix}.");
                }
            }
            return new ProceduralSurface.Lighting {
                BakedGi = solution == Solution.BakedGi, Template = Copy(template, solution, shader), PerPixelRenderers = perPixel,
                // Its exceptions name the original materials.
                Original = Source,
            };
        }

        // A prefab instance lists what differs from its prefab, and is saved and, when the prefab is imported, made again from that list. The
        // Editor lists the copies by itself while they are on. Once the originals are back the list must not name a copy, nor a material
        // that is the prefab's own again: that would hide a later change of the prefab, and fill the scene. True if an instance was made again.
        static bool ListOriginals(List<Renderer> restored) {
            bool remade = false;
#if UNITY_EDITOR
            if (Application.isPlaying) {
                return false;
            }
            var instances = new HashSet<GameObject>();
            foreach (Renderer renderer in restored) {
                if (UnityEditor.PrefabUtility.IsPartOfPrefabInstance(renderer)) {
                    UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
                    instances.Add(UnityEditor.PrefabUtility.GetOutermostPrefabInstanceRoot(renderer));
                }
            }
            // All at once, as each change of the list makes the instance again from it.
            foreach (GameObject instance in instances) {
                UnityEditor.PropertyModification[] listed = UnityEditor.PrefabUtility.GetPropertyModifications(instance);
                UnityEditor.PropertyModification[] differing = listed.Where(m => !IsPrefabsOwn(m)).ToArray();
                if (differing.Length < listed.Length) {
                    UnityEditor.PrefabUtility.SetPropertyModifications(instance, differing);
                    remade = true;
                }
            }
#endif
            return remade;
        }

#if UNITY_EDITOR
        // Whether an entry gives a renderer the material that its prefab has in that slot.
        static bool IsPrefabsOwn(UnityEditor.PropertyModification entry) {
            const string path = "m_Materials.Array.data[";
            if (!(entry.target is Renderer renderer) || !entry.propertyPath.StartsWith(path, StringComparison.Ordinal)
                || !int.TryParse(entry.propertyPath.Substring(path.Length).TrimEnd(']'), out int slot)) {
                return false;
            }
            Material[] own = renderer.sharedMaterials;
            return slot < own.Length && entry.objectReference == own[slot];
        }
#endif
    }
}
