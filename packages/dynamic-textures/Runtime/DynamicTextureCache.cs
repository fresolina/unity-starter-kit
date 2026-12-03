using System;
using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.DynamicTextures {
    /// <summary>
    /// Generates each surface type's textures once, keeps them, and hands out the materials that show them. Every
    /// <see cref="Acquire"/> is matched by a <see cref="Release"/>. A texture set that nobody holds stays until the cache is
    /// over <see cref="BudgetBytes"/>, and then the longest unused goes first.
    /// </summary>
    // Kept on entering play mode: it owns GPU objects, which are freed by count and budget, and cleared before a
    // script reload. Resetting the fields would leak them.
    [NoAutoStaticsCleanup]
    public static class DynamicTextureCache {
        const string TemplateResource = "DynamicTextures/Surface Template";

        class TextureSet {
            public string Key;
            public Texture BaseMap, NormalMap;
            public long Bytes;
            public int Holders;
            public long LastUsed;
            public readonly Dictionary<Material, Material> Materials = new Dictionary<Material, Material>();
        }

        static readonly Dictionary<string, TextureSet> s_sets = new Dictionary<string, TextureSet>();
        static readonly Dictionary<Material, TextureSet> s_materials = new Dictionary<Material, TextureSet>();
        static long s_clock;
        static int s_generated;

        /// <summary>0 for full size textures, 1 for half, and so on. Half on phones and headsets unless set.</summary>
        public static int Quality { get; set; } = Application.isMobilePlatform ? 1 : 0;

        /// <summary>The texture memory above which sets that nobody holds are freed.</summary>
        public static long BudgetBytes { get; set; } = 256L << 20;

        /// <summary>The texture memory of all sets.</summary>
        public static long Bytes { get; private set; }

        /// <summary>How many texture sets have been generated since the scripts were loaded.</summary>
        internal static int Generated => s_generated;

        internal static int Count => s_sets.Count;

        /// <summary>The material showing a type, made from a template material (the package's own when none is given).</summary>
        public static Material Acquire(SurfaceType type, Material template = null) {
            if (type == null || type.Generator == null) {
                throw new ArgumentException("A surface type with a generator is needed.", nameof(type));
            }
            if (template == null) {
                template = Resources.Load<Material>(TemplateResource);
            }
            SurfaceGenerator generator = type.Generator;
            Vector2Int texels = generator.Pattern.TileTexels;
            texels = new Vector2Int(Mathf.Max(4, texels.x >> Quality), Mathf.Max(4, texels.y >> Quality));
            string key = generator.KeyText() + ":" + texels.x + "x" + texels.y;
            if (!s_sets.TryGetValue(key, out TextureSet set)) {
                set = Generate(generator, texels, type.name);
                set.Key = key;
                s_sets.Add(key, set);
                Bytes += set.Bytes;
                s_generated++;
            }
            if (!set.Materials.TryGetValue(template, out Material material) || material == null) {
                material = new Material(template) { name = type.name, hideFlags = HideFlags.HideAndDontSave };
                material.SetTexture("_BaseMap", set.BaseMap);
                material.SetTextureScale("_BaseMap", Vector2.one);
                material.SetTextureOffset("_BaseMap", Vector2.zero);
                material.SetTexture("_BumpMap", set.NormalMap);
                set.Materials[template] = material;
                s_materials[material] = set;
            }
            set.Holders++;
            set.LastUsed = ++s_clock;
            Trim();
            return material;
        }

        /// <summary>Gives back a material from <see cref="Acquire"/>. A material the cache no longer has is ignored.</summary>
        public static void Release(Material material) {
            // Ignored rather than an error: Clear destroys materials that are still held.
            if (ReferenceEquals(material, null) || !s_materials.TryGetValue(material, out TextureSet set)) {
                return;
            }
            set.Holders = Mathf.Max(0, set.Holders - 1);
            set.LastUsed = ++s_clock;
            Trim();
        }

        /// <summary>Frees everything, held or not.</summary>
        public static void Clear() {
            foreach (TextureSet set in new List<TextureSet>(s_sets.Values)) {
                Free(set);
            }
        }

        static void Trim() {
            while (Bytes > BudgetBytes) {
                TextureSet oldest = null;
                foreach (TextureSet set in s_sets.Values) {
                    if (set.Holders == 0 && (oldest == null || set.LastUsed < oldest.LastUsed)) {
                        oldest = set;
                    }
                }
                if (oldest == null) {
                    return;
                }
                Free(oldest);
            }
        }

        static void Free(TextureSet set) {
            foreach (Material material in set.Materials.Values) {
                s_materials.Remove(material);
                Destroy(material);
            }
            Destroy(set.BaseMap);
            Destroy(set.NormalMap);
            s_sets.Remove(set.Key);
            Bytes -= set.Bytes;
        }

        static TextureSet Generate(SurfaceGenerator generator, Vector2Int texels, string name) {
            Shader shader = Resources.Load<Shader>(generator.ShaderResource);
            if (shader == null) {
                throw new InvalidOperationException($"No shader in Resources at '{generator.ShaderResource}'.");
            }
            SurfacePattern pattern = generator.Pattern;
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            material.SetVector("_Tile", new Vector4(pattern.TileSize.x, pattern.TileSize.y, texels.x, texels.y));
            material.SetFloat("_Seed", generator.Seed);
            generator.SetProperties(material);

            RenderTexture height = Target(texels, GraphicsFormat.R16G16B16A16_SFloat, false);
            RenderTexture colour = Target(texels, GraphicsFormat.R8G8B8A8_SRGB, true);
            RenderTexture normal = Target(texels, GraphicsFormat.R8G8B8A8_UNorm, true);
            var surface = new MaterialPropertyBlock();
            surface.SetTexture("_Height", height);
            using (var commands = new CommandBuffer { name = "Dynamic Textures" }) {
                commands.SetRenderTarget(height);
                commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                // With no depth buffer named for two colour targets, only a corner of them was drawn.
                commands.SetRenderTarget(new RenderTargetIdentifier[] { colour, normal }, colour.depthBuffer);
                commands.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, 3, 1, surface);
                commands.GenerateMips(colour);
                commands.GenerateMips(normal);
                RenderTexture previous = RenderTexture.active;
                Graphics.ExecuteCommandBuffer(commands);
                RenderTexture.active = previous;
            }
            Destroy(height);
            Destroy(material);

            var set = new TextureSet {
                BaseMap = Keep(colour, name + " Base"),
                NormalMap = Keep(normal, name + " Normal"),
                // Two RGBA8 textures, and a third more for their mipmaps.
                Bytes = (long)texels.x * texels.y * 4 * 2 * 4 / 3,
            };
            return set;
        }

        static RenderTexture Target(Vector2Int size, GraphicsFormat format, bool mips) {
            var descriptor = new RenderTextureDescriptor(size.x, size.y, format, GraphicsFormat.None) {
                useMipMap = mips,
                autoGenerateMips = false,
            };
            var target = new RenderTexture(descriptor) { hideFlags = HideFlags.HideAndDontSave };
            target.Create();
            return target;
        }

        // The generated target's content as an ordinary texture, or the target itself where the GPU cannot copy it into one.
        static Texture Keep(RenderTexture source, string name) {
            Texture result = source;
            if ((SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0) {
                var texture = new Texture2D(source.width, source.height, source.graphicsFormat,
                    TextureCreationFlags.MipChain | TextureCreationFlags.DontInitializePixels);
                texture.Apply(false, true);
                Graphics.CopyTexture(source, texture);
                Destroy(source);
                result = texture;
            }
            result.name = name;
            result.hideFlags = HideFlags.HideAndDontSave;
            result.wrapMode = TextureWrapMode.Repeat;
            result.filterMode = FilterMode.Trilinear;
            result.anisoLevel = 8;
            return result;
        }

        static void Destroy(UnityEngine.Object target) {
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(target);
            } else {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
        static void ClearBeforeReload() => UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Clear;
#endif
    }
}
