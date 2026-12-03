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
        const string DetailResource = "DynamicTextures/Detail";
        // DT_DETAIL_METRES in the per pixel shaders.
        const float DetailMetres = 0.4f;
        const int DetailTexels = 1024;

        class TextureSet {
            public string Key;
            public Texture BaseMap, NormalMap;
            public long Bytes;
            public int Holders;
            public long LastUsed;
            // By what each was made from: a template material, or a per pixel shader.
            public readonly Dictionary<UnityEngine.Object, Material> Materials = new Dictionary<UnityEngine.Object, Material>();
        }

        static readonly Dictionary<string, TextureSet> s_sets = new Dictionary<string, TextureSet>();
        static readonly Dictionary<Material, TextureSet> s_materials = new Dictionary<Material, TextureSet>();
        static Texture s_detail;
        static long s_detailBytes;
        static long s_clock;
        static int s_generated;

        /// <summary>0 for full size textures, 1 for half, and so on. Half on phones and headsets unless set.</summary>
        public static int Quality { get; set; } = Application.isMobilePlatform ? 1 : 0;

        /// <summary>Whether baked textures are block compressed, where the device can. On unless set.</summary>
        public static bool Compression { get; set; } = true;

        /// <summary>The texture memory above which sets that nobody holds are freed.</summary>
        public static long BudgetBytes { get; set; } = 256L << 20;

        /// <summary>The texture memory of all sets.</summary>
        public static long Bytes { get; private set; }

        /// <summary>How many texture sets have been generated since the scripts were loaded.</summary>
        internal static int Generated => s_generated;

        internal static int Count => s_sets.Count;

        /// <summary>
        /// The material showing a type. A per pixel type without a template gets its generator's own lit shader; otherwise
        /// the textures are baked, into a copy of the template material (the package's URP Lit one when none is given).
        /// </summary>
        public static Material Acquire(SurfaceType type, Material template = null) {
            if (type == null || type.Generator == null) {
                throw new ArgumentException("A surface type with a generator is needed.", nameof(type));
            }
            SurfaceGenerator generator = type.Generator;
            bool perPixel = template == null && type.PerPixel && generator.PixelShaderResource != null;
            UnityEngine.Object source;
            string key;
            Vector2Int texels = default;
            bool compress = false;
            if (perPixel) {
                source = Load<Shader>(generator.PixelShaderResource);
                key = "pixel:" + generator.KeyText();
            } else {
                source = template != null ? template : Load<Material>(TemplateResource);
                texels = generator.Pattern.TileTexels;
                texels = new Vector2Int(Mathf.Max(4, texels.x >> Quality), Mathf.Max(4, texels.y >> Quality));
                compress = Compression && TextureCompressor.Supported;
                key = generator.KeyText() + ":" + texels.x + "x" + texels.y + (compress ? ":bc" : "");
            }
            if (!s_sets.TryGetValue(key, out TextureSet set)) {
                if (perPixel) {
                    set = new TextureSet();
                } else {
                    set = Generate(generator, texels, compress, type.name);
                    s_generated++;
                }
                set.Key = key;
                s_sets.Add(key, set);
                Bytes += set.Bytes;
            }
            if (!set.Materials.TryGetValue(source, out Material material) || material == null) {
                if (perPixel) {
                    material = PerPixelMaterial(generator, (Shader)source);
                } else {
                    material = new Material((Material)source);
                    material.SetTexture("_BaseMap", set.BaseMap);
                    material.SetTextureScale("_BaseMap", Vector2.one);
                    material.SetTextureOffset("_BaseMap", Vector2.zero);
                    material.SetTexture("_BumpMap", set.NormalMap);
                }
                material.name = type.name;
                material.hideFlags = HideFlags.HideAndDontSave;
                set.Materials[source] = material;
                s_materials[material] = set;
            }
            set.Holders++;
            set.LastUsed = ++s_clock;
            Trim();
            return material;
        }

        static T Load<T>(string resource) where T : UnityEngine.Object {
            T loaded = Resources.Load<T>(resource);
            if (loaded == null) {
                throw new InvalidOperationException($"No {typeof(T).Name} in Resources at '{resource}'.");
            }
            return loaded;
        }

        static Material PerPixelMaterial(SurfaceGenerator generator, Shader shader) {
            var material = new Material(shader);
            SetValues(material, generator, Vector2Int.one);
            material.SetTexture("_Detail", Detail());
            material.SetColor("_BaseColor", generator.MeanColour);
            return material;
        }

        static void SetValues(Material material, SurfaceGenerator generator, Vector2Int texels) {
            Vector2 tile = generator.Pattern.TileSize;
            material.SetVector("_Tile", new Vector4(tile.x, tile.y, texels.x, texels.y));
            material.SetFloat("_Seed", generator.Seed);
            generator.SetProperties(material);
        }

        // The grain that the per pixel shaders share: one small texture, made when first needed and kept until Clear.
        static Texture Detail() {
            if (s_detail != null) {
                return s_detail;
            }
            var material = new Material(Load<Shader>(DetailResource)) { hideFlags = HideFlags.HideAndDontSave };
            var size = new Vector2Int(DetailTexels, DetailTexels);
            material.SetVector("_Tile", new Vector4(DetailMetres, DetailMetres, size.x, size.y));
            material.SetFloat("_Seed", 1f);
            RenderTexture target = Target(size, GraphicsFormat.R8G8B8A8_UNorm, true);
            using (var commands = new CommandBuffer { name = "Dynamic Textures Detail" }) {
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                commands.GenerateMips(target);
                Execute(commands);
            }
            Destroy(material);
            bool compress = Compression && TextureCompressor.Supported;
            s_detail = compress ? Compressed(target, TextureCompressor.Bc7Pass, "Surface Detail") : Keep(target, "Surface Detail");
            s_detailBytes = (long)DetailTexels * DetailTexels * (compress ? 1 : 4) * 4 / 3;
            Bytes += s_detailBytes;
            return s_detail;
        }

        static void Execute(CommandBuffer commands) {
            RenderTexture previous = RenderTexture.active;
            Graphics.ExecuteCommandBuffer(commands);
            RenderTexture.active = previous;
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
            if (s_detail != null) {
                Destroy(s_detail);
                s_detail = null;
                Bytes -= s_detailBytes;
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
            // A per pixel set has no textures of its own.
            if (set.BaseMap != null) {
                Destroy(set.BaseMap);
                Destroy(set.NormalMap);
            }
            s_sets.Remove(set.Key);
            Bytes -= set.Bytes;
        }

        static TextureSet Generate(SurfaceGenerator generator, Vector2Int texels, bool compress, string name) {
            var material = new Material(Load<Shader>(generator.ShaderResource)) { hideFlags = HideFlags.HideAndDontSave };
            SetValues(material, generator, texels);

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
                Execute(commands);
            }
            Destroy(height);
            Destroy(material);

            long pixels = (long)texels.x * texels.y;
            return new TextureSet {
                BaseMap = compress ? Compressed(colour, TextureCompressor.Bc7Pass, name + " Base") : Keep(colour, name + " Base"),
                NormalMap = compress ? Compressed(normal, TextureCompressor.Bc5Pass, name + " Normal") : Keep(normal, name + " Normal"),
                // Two maps of one byte a texel compressed, four uncompressed, and a third more for their mipmaps.
                Bytes = pixels * 2 * (compress ? 1 : 4) * 4 / 3,
            };
        }

        static Texture Compressed(RenderTexture source, int pass, string name) {
            Texture2D result = TextureCompressor.Compress(source, pass);
            Destroy(source);
            Configure(result, name);
            return result;
        }

        static void Configure(Texture texture, string name) {
            texture.name = name;
            texture.hideFlags = HideFlags.HideAndDontSave;
            texture.wrapMode = TextureWrapMode.Repeat;
            texture.filterMode = FilterMode.Trilinear;
            texture.anisoLevel = 8;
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
            Configure(result, name);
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
