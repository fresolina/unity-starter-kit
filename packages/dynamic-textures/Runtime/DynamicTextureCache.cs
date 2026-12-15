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
        const string HeightTemplateResource = "DynamicTextures/Surface Template Height";
        // For surfaces with a map of their own, metal or glow: both keywords are on, and both maps black unless drawn.
        const string MapsTemplateResource = "DynamicTextures/Surface Template Maps";
        // Added to a template's name for the one whose shader reads Baked GI's light.
        const string BakedGiSuffix = " Baked GI";
        const string HeightResource = "DynamicTextures/Height";
        const string ParallaxKeyword = "_PARALLAXMAP";
        const string MetallicKeyword = "_METALLICSPECGLOSSMAP", EmissionKeyword = "_EMISSION";
        const string DetailResource = "DynamicTextures/Detail";
        // DT_DETAIL_METRES in the per pixel shaders.
        const float DetailMetres = 0.4f;
        const int DetailTexels = 1024;

        class TextureSet {
            public string Key;
            public Texture BaseMap, NormalMap, HeightMap, Extra;
            // A per pixel surface's field, which its shader reads: SurfaceGenerator.FieldShaderResource.
            public Texture Field;
            // What Extra is, if anything.
            public ExtraMap Kind;
            public long Bytes;
            public int Holders;
            // Made only because of CacheTextures: freed with it.
            public bool Caching;
            public long LastUsed;
            // By what each was made from, a template material or a per pixel shader, and how deep its height map looks.
            public readonly Dictionary<(UnityEngine.Object, float), Material> Materials =
                new Dictionary<(UnityEngine.Object, float), Material>();
            // Generating its textures, while that goes on; until then BaseMap is a placeholder.
            public IEnumerator<int> Work;
        }

        static readonly Dictionary<string, TextureSet> s_sets = new Dictionary<string, TextureSet>();
        static readonly Dictionary<Material, TextureSet> s_materials = new Dictionary<Material, TextureSet>();
        // The sets still to be generated, in the order they were asked for.
        static readonly List<TextureSet> s_pending = new List<TextureSet>();
        static bool s_ticking;
        // Templates already said to lack parallax.
        static readonly HashSet<Material> s_flatTemplates = new HashSet<Material>();
        // And those said to lack the map a surface has.
        static readonly HashSet<Material> s_plainTemplates = new HashSet<Material>();
        static bool s_cacheTextures;
        // The grain textures by their shader in Resources, and their memory.
        static readonly Dictionary<string, Texture> s_grains = new Dictionary<string, Texture>();
        static long s_grainBytes;
        static long s_clock;
        static int s_generated;
        // Textures shown uncompressed while their blocks come back from the GPU.
        static int s_compressing;

        /// <summary>0 for full size textures, 1 for half, and so on. Half on phones and headsets unless set.</summary>
        public static int Quality { get; set; } = Application.isMobilePlatform ? 1 : 0;

        /// <summary>Whether baked textures are block compressed, where the device can. On unless set.</summary>
        public static bool Compression { get; set; } = true;

        /// <summary>
        /// Whether types that ask for a height map get one. On unless set; turning it off, for a low quality setting,
        /// holds for materials acquired afterwards.
        /// </summary>
        public static bool HeightMaps { get; set; } = true;

        /// <summary>
        /// Whether Dynamic Surfaces that would work their pattern out per pixel show baked textures instead. Off unless
        /// set, and may be switched at any time: switched on, each surface stays per pixel until its textures have been
        /// generated (see <see cref="TexelsPerFrame"/>); switched off, it is per pixel again, and the textures that were
        /// generated for this are destroyed, finished or not, as soon as nobody holds them. Surfaces follow in their next
        /// Update. Materials from <see cref="Acquire(SurfaceType, Material)"/> are not affected, nor their textures.
        /// </summary>
        public static bool CacheTextures {
            get => s_cacheTextures;
            set {
                s_cacheTextures = value;
                if (value) {
                    return;
                }
                // What surfaces still hold goes as they release it.
                foreach (TextureSet set in new List<TextureSet>(s_sets.Values)) {
                    if (set.Caching && set.Holders == 0) {
                        Free(set);
                    }
                }
            }
        }

        /// <summary>The texture memory above which sets that nobody holds are freed.</summary>
        public static long BudgetBytes { get; set; } = 256L << 20;

        /// <summary>
        /// How many texels of a texture are drawn a frame, so that a type first met in the middle of a game does not stall
        /// it: until its set is ready, its material shows the type's mean colour. 0, as it is unless set, generates at once.
        /// 262,144 spreads a 2048 x 2048 set over some thirty frames.
        /// </summary>
        public static int TexelsPerFrame { get; set; }

        /// <summary>Whether sets are still being generated.</summary>
        public static bool Generating => s_pending.Count > 0;

        /// <summary>
        /// Done when everything asked for has been generated, and compressed where that takes frames (WebGPU): what a
        /// loading screen waits for.
        /// </summary>
        public static async Awaitable Ready() {
            while (Generating || Compressing) {
                await Awaitable.NextFrameAsync();
            }
        }

        /// <summary>Whether textures shown uncompressed still wait for their blocks.</summary>
        internal static bool Compressing => s_compressing > 0;

        /// <summary>Generates everything that is pending now.</summary>
        public static void Finish() {
            while (Generating) {
                Advance(int.MaxValue);
            }
        }

        /// <summary>The texture memory of all sets.</summary>
        public static long Bytes { get; private set; }

        /// <summary>How many texture sets have been generated since the scripts were loaded.</summary>
        internal static int Generated => s_generated;

        internal static int Count => s_sets.Count;

        /// <summary>
        /// The material showing a type. A per pixel type without a template gets its generator's own lit shader; with <paramref name="bakedGi"/> the one that reads Baked GI's light; otherwise
        /// the textures are baked, into a copy of the template material (when none is given, the package's URP Lit one, or
        /// with <paramref name="bakedGi"/> its one that reads Baked GI's light). A type with a height map needs a template with a height map of its own, which has URP's parallax switched on.
        /// Likewise a surface with a metal or emission map needs a template with that map.
        /// </summary>
        public static Material Acquire(SurfaceType type, Material template = null, bool bakedGi = false) {
            if (type == null || type.Generator == null) {
                throw new ArgumentException("A surface type with a generator is needed.", nameof(type));
            }
            return Acquire(type, template, !IsPerPixel(type, template), false, bakedGi);
        }

        /// <summary>Whether <see cref="Acquire(SurfaceType, Material)"/> gives a type, with a template, a per pixel material.</summary>
        internal static bool IsPerPixel(SurfaceType type, Material template) =>
            template == null && type.PerPixel && type.Generator.PixelShaderResource != null;

        /// <summary>The baked material of a type that is otherwise per pixel. To be released like any other.</summary>
        internal static Material AcquireBaked(SurfaceType type, bool bakedGi) => Acquire(type, null, true, true, bakedGi);

        /// <summary>Whether a baked material's textures have been generated.</summary>
        internal static bool IsReady(Material material) => s_materials.TryGetValue(material, out TextureSet set) && set.Work == null;

        static Material Acquire(SurfaceType type, Material template, bool bake, bool caching, bool bakedGi = false) {
            SurfaceGenerator generator = type.Generator;
            bool perPixel = !bake;
            UnityEngine.Object source;
            string key;
            Vector2Int texels = default;
            bool compress = false;
            bool height = false;
            if (perPixel) {
                source = Load<Shader>(bakedGi ? generator.BakedGiPixelShaderResource : generator.PixelShaderResource);
                key = (bakedGi ? "pixel-bakedgi:" : "pixel:") + generator.KeyText();
            } else {
                height = HeightMaps && type.HeightMap && HasHeight(generator) && TakesHeight(template);
                CheckTakesExtra(template, generator.ExtraMap);
                string own = height ? HeightTemplateResource
                    : generator.ExtraMap != ExtraMap.None ? MapsTemplateResource : TemplateResource;
                source = template != null ? template : Load<Material>(own + (bakedGi ? BakedGiSuffix : ""));
                texels = BakedTexels(type, Quality);
                compress = Compression && TextureCompressor.Supported;
                key = generator.KeyText() + ":" + texels.x + "x" + texels.y + (compress ? ":bc" : "") + (height ? ":height" : "");
            }
            if (!s_sets.TryGetValue(key, out TextureSet set)) {
                if (perPixel) {
                    set = PerPixelSet(generator, type.name);
                } else {
                    set = Begin(generator, texels, compress, height, type.name);
                    s_generated++;
                }
                set.Key = key;
                set.Caching = caching;
                s_sets.Add(key, set);
                Bytes += set.Bytes;
            }
            // Wanted for its own sake too: it stays when caching ends.
            set.Caching &= caching;
            float depth = height ? type.HeightScale : 0f;
            if (!set.Materials.TryGetValue((source, depth), out Material material) || material == null) {
                if (perPixel) {
                    material = PerPixelMaterial(generator, (Shader)source, set);
                } else {
                    material = new Material((Material)source);
                    material.SetTexture("_BaseMap", set.BaseMap);
                    material.SetTextureScale("_BaseMap", Vector2.one);
                    material.SetTextureOffset("_BaseMap", Vector2.zero);
                    // Still generating: the template's own flat normal map stays until then.
                    if (set.NormalMap != null) {
                        material.SetTexture("_BumpMap", set.NormalMap);
                    }
                    SetExtra(material, set, generator);
                    if (height) {
                        material.SetFloat("_Parallax", Parallax(generator, depth));
                        if (set.HeightMap != null) {
                            material.SetTexture("_ParallaxMap", set.HeightMap);
                        }
                    }
                }
                material.name = type.name;
                material.hideFlags = HideFlags.HideAndDontSave;
                set.Materials[(source, depth)] = material;
                s_materials[material] = set;
            }
            set.Holders++;
            set.LastUsed = ++s_clock;
            Trim();
            return material;
        }

        // A surface with a map of its own has no height map: the templates have the one or the other.
        internal static bool HasHeight(SurfaceGenerator generator) =>
            generator.ExtraMap == ExtraMap.None && generator.HeightRange.y > generator.HeightRange.x;

        // Gives a new material the extra map of a set, black until it is drawn, and black for the map it does not have.
        static void SetExtra(Material material, TextureSet set, SurfaceGenerator generator) {
            if (set.Kind == ExtraMap.None) {
                return;
            }
            material.SetTexture("_MetallicGlossMap", Texture2D.blackTexture);
            material.SetTexture("_EmissionMap", Texture2D.blackTexture);
            float glow = set.Kind == ExtraMap.Emission ? generator.Glow : 0f;
            material.SetColor("_EmissionColor", new Color(glow, glow, glow, 1f));
            if (set.Extra != null) {
                material.SetTexture(Property(set.Kind), set.Extra);
            }
        }

        static string Property(ExtraMap map) => map == ExtraMap.Metallic ? "_MetallicGlossMap" : "_EmissionMap";

        // A template without the keyword shows the surface without its map. It is not switched on from here, for the
        // same reason as parallax.
        static void CheckTakesExtra(Material template, ExtraMap map) {
            if (template == null || map == ExtraMap.None
                || template.IsKeywordEnabled(map == ExtraMap.Metallic ? MetallicKeyword : EmissionKeyword)
                || !s_plainTemplates.Add(template)) {
                return;
            }
            Debug.LogWarning(map == ExtraMap.Metallic
                ? $"{template.name} has no metal map, so surfaces using it as their template show no metal: assign any " +
                    "texture to its Metallic Map."
                : $"{template.name} has no emission, so surfaces using it as their template do not glow: tick its Emission.",
                template);
        }

        // Whether a template can show a height map. The keyword is not switched on from here: a build would not have the
        // shader variant.
        static bool TakesHeight(Material template) {
            if (template == null || template.IsKeywordEnabled(ParallaxKeyword)) {
                return true;
            }
            if (s_flatTemplates.Add(template)) {
                Debug.LogWarning($"{template.name} has no height map, so surfaces using it as their template get none: " +
                    "assign any texture to its Height Map.", template);
            }
            return false;
        }

        // URP's _Parallax: how far in UV, here in tiles, the whole range of the height map is.
        static float Parallax(SurfaceGenerator generator, float scale) {
            Vector2 range = generator.HeightRange, tile = generator.Pattern.TileSize;
            return (range.y - range.x) / Mathf.Sqrt(tile.x * tile.y) * scale;
        }

        /// <summary>The size of a type's baked textures at a quality, within what the device can hold.</summary>
        internal static Vector2Int BakedTexels(SurfaceType type, int quality) {
            Vector2Int full = type.Generator.Pattern.TileTexels;
            int halvings = quality + (int)type.Resolution;
            // Both sides alike, so that the larger one stays within the device's limit without changing the shape.
            while (Mathf.Max(Halved(full.x, halvings), Halved(full.y, halvings)) > SystemInfo.maxTextureSize) {
                halvings++;
            }
            return new Vector2Int(Mathf.Max(4, Halved(full.x, halvings)), Mathf.Max(4, Halved(full.y, halvings)));
        }

        static int Halved(int texels, int times) => times >= 0 ? texels >> times : texels << -times;

        /// <summary>A height map's size beside textures of a size: a quarter of it each way.</summary>
        internal static Vector2Int HeightTexels(Vector2Int texels) =>
            new Vector2Int(Mathf.Max(4, texels.x / 4), Mathf.Max(4, texels.y / 4));

        // The memory of a set: two maps, a third for metal or glow, and a smaller height map where there is one, of one
        // byte a texel compressed, four uncompressed, and a third more for mipmaps.
        internal static long SetBytes(Vector2Int texels, bool compressed, bool height = false, bool extra = false) {
            long all = (long)texels.x * texels.y * (extra ? 3 : 2);
            if (height) {
                Vector2Int small = HeightTexels(texels);
                all += (long)small.x * small.y;
            }
            return all * (compressed ? 1 : 4) * 4 / 3;
        }

        static T Load<T>(string resource) where T : UnityEngine.Object {
            T loaded = Resources.Load<T>(resource);
            if (loaded == null) {
                throw new InvalidOperationException($"No {typeof(T).Name} in Resources at '{resource}'.");
            }
            return loaded;
        }

        // A per pixel set: its field, when the generator has one, drawn at once, as it is small and per pixel surfaces
        // have to show from the first frame.
        static TextureSet PerPixelSet(SurfaceGenerator generator, string name) {
            var set = new TextureSet();
            if (generator.FieldShaderResource == null) {
                return set;
            }
            var texels = new Vector2Int(generator.FieldTexels, generator.FieldTexels);
            var material = new Material(Load<Shader>(generator.FieldShaderResource)) { hideFlags = HideFlags.HideAndDontSave };
            SetValues(material, generator, texels);
            RenderTexture target = Target(texels, GraphicsFormat.R8G8B8A8_UNorm, true);
            using (var commands = new CommandBuffer { name = "Dynamic Textures Field" }) {
                commands.BeginSample(commands.name);
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                commands.GenerateMips(target);
                Execute(commands);
            }
            Destroy(material);
            bool compress = Compression && TextureCompressor.Supported;
            set.Field = Finished(target, false, compress, name + " Field");
            set.Bytes = (long)texels.x * texels.y * (compress ? 1 : 4) * 4 / 3;
            return set;
        }

        static Material PerPixelMaterial(SurfaceGenerator generator, Shader shader, TextureSet set) {
            var material = new Material(shader);
            SetValues(material, generator, Vector2Int.one);
            material.SetTexture("_Detail", Grain(DetailResource));
            if (generator.GrainShaderResource != null) {
                material.SetTexture("_Grain", Grain(generator.GrainShaderResource));
            }
            material.SetColor("_BaseColor", generator.MeanColour);
            if (set.Field != null) {
                material.SetTexture("_Field", set.Field);
            }
            return material;
        }

        static void SetValues(Material material, SurfaceGenerator generator, Vector2Int texels) {
            Vector2 tile = generator.Pattern.TileSize;
            material.SetVector("_Tile", new Vector4(tile.x, tile.y, texels.x, texels.y));
            material.SetFloat("_Seed", generator.Seed);
            generator.SetProperties(material);
        }

        // A small texture of grain that per pixel shaders read: the one they all share, or a generator's own. Made when
        // first needed and kept until Clear.
        static Texture Grain(string resource) {
            if (s_grains.TryGetValue(resource, out Texture made) && made != null) {
                return made;
            }
            var material = new Material(Load<Shader>(resource)) { hideFlags = HideFlags.HideAndDontSave };
            var size = new Vector2Int(DetailTexels, DetailTexels);
            material.SetVector("_Tile", new Vector4(DetailMetres, DetailMetres, size.x, size.y));
            material.SetFloat("_Seed", 1f);
            RenderTexture target = Target(size, GraphicsFormat.R8G8B8A8_UNorm, true);
            using (var commands = new CommandBuffer { name = "Dynamic Textures Detail" }) {
                commands.BeginSample(commands.name);
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3);
                commands.GenerateMips(target);
                Execute(commands);
            }
            Destroy(material);
            bool compress = Compression && TextureCompressor.Supported;
            Texture grain = Finished(target, false, compress,
                resource == DetailResource ? "Surface Detail" : "Surface Grain");
            s_grains[resource] = grain;
            long bytes = (long)DetailTexels * DetailTexels * (compress ? 1 : 4) * 4 / 3;
            s_grainBytes += bytes;
            Bytes += bytes;
            if (compress && TextureCompressor.ThroughCpu) {
                CompressGrainLater(resource, grain);
            }
            return grain;
        }

        // Puts a compressed copy of a grain texture in its place, once its blocks are back.
        static async void CompressGrainLater(string resource, Texture shown) {
            s_compressing++;
            try {
                Texture2D compressed = await TextureCompressor.CompressThroughCpu(shown, false);
                // Freed meanwhile.
                if (shown == null || !s_grains.TryGetValue(resource, out Texture current) || current != shown) {
                    Destroy(compressed);
                    return;
                }
                Configure(compressed, shown.name);
                foreach (Material material in s_materials.Keys) {
                    foreach (string property in new[] { "_Detail", "_Grain" }) {
                        if (material.HasProperty(property) && material.GetTexture(property) == shown) {
                            material.SetTexture(property, compressed);
                        }
                    }
                }
                s_grains[resource] = compressed;
                Destroy(shown);
            } finally {
                s_compressing--;
            }
        }

        static void Execute(CommandBuffer commands) {
            RenderTexture previous = RenderTexture.active;
            commands.EndSample(commands.name);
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
            if (set.Caching && set.Holders == 0 && !CacheTextures) {
                Free(set);
            }
            Trim();
        }

        /// <summary>Frees everything, held or not.</summary>
        public static void Clear() {
            foreach (TextureSet set in new List<TextureSet>(s_sets.Values)) {
                Free(set);
            }
            foreach (Texture grain in s_grains.Values) {
                if (grain != null) {
                    Destroy(grain);
                }
            }
            s_grains.Clear();
            Bytes -= s_grainBytes;
            s_grainBytes = 0;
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
            if (set.Work != null) {
                // Disposing it releases its targets.
                set.Work.Dispose();
                set.Work = null;
                s_pending.Remove(set);
            }
            foreach (Material material in set.Materials.Values) {
                s_materials.Remove(material);
                Destroy(material);
            }
            // A per pixel set has at most its field, and an unfinished one only its placeholder.
            if (set.Field != null) {
                Destroy(set.Field);
            }
            if (set.BaseMap != null) {
                Destroy(set.BaseMap);
            }
            if (set.NormalMap != null) {
                Destroy(set.NormalMap);
            }
            if (set.HeightMap != null) {
                Destroy(set.HeightMap);
            }
            if (set.Extra != null) {
                Destroy(set.Extra);
            }
            s_sets.Remove(set.Key);
            Bytes -= set.Bytes;
        }

        // A set with its textures generated, or, when generating is spread over frames, with a placeholder and the work.
        static TextureSet Begin(SurfaceGenerator generator, Vector2Int texels, bool compress, bool withHeight,
            string name) {
            var set = new TextureSet {
                Bytes = SetBytes(texels, compress, withHeight, generator.ExtraMap != ExtraMap.None),
                Kind = generator.ExtraMap,
            };
            bool spread = TexelsPerFrame > 0;
            // Rows drawn before each pause.
            int rows = spread ? Mathf.Max(4, TexelsPerFrame / texels.x) : texels.y;
            IEnumerator<int> work = Generate(set, generator, texels, compress, withHeight, name, rows);
            if (spread) {
                set.BaseMap = Placeholder(generator, name);
                set.Work = work;
                s_pending.Add(set);
                Tick();
            } else {
                while (work.MoveNext()) {
                }
            }
            return set;
        }

        // Draws a set's textures, pausing after each strip of rows with the number of texels it drew.
        static IEnumerator<int> Generate(TextureSet set, SurfaceGenerator generator, Vector2Int texels, bool compress,
            bool withHeight, string name, int rows) {
            var material = new Material(Load<Shader>(generator.ShaderResource)) { hideFlags = HideFlags.HideAndDontSave };
            SetValues(material, generator, texels);
            RenderTexture height = Target(texels, GraphicsFormat.R16G16B16A16_SFloat, false);
            RenderTexture colour = Target(texels, GraphicsFormat.R8G8B8A8_SRGB, true);
            RenderTexture normal = Target(texels, GraphicsFormat.R8G8B8A8_UNorm, true);
            RenderTexture relief = withHeight ? Target(HeightTexels(texels), GraphicsFormat.R8G8B8A8_UNorm, true) : null;
            // Metal is a number and glow a colour.
            RenderTexture extra = set.Kind == ExtraMap.None ? null : Target(texels,
                set.Kind == ExtraMap.Emission ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm, true);
            RenderTargetIdentifier[] surfaces = extra == null ? new RenderTargetIdentifier[] { colour, normal }
                : new RenderTargetIdentifier[] { colour, normal, extra };
            var surface = new MaterialPropertyBlock();
            surface.SetTexture("_Height", height);
            bool done = false;
            try {
                // All of the height first: the surface reads round each texel.
                for (int pass = 0; pass < 2; pass++) {
                    for (int row = 0; row < texels.y; row += rows) {
                        var strip = new Rect(0f, row, texels.x, Mathf.Min(rows, texels.y - row));
                        using (var commands = new CommandBuffer { name = "Dynamic Textures Generate" }) {
                            commands.BeginSample(commands.name);
                            if (pass == 0) {
                                commands.SetRenderTarget(height);
                            } else {
                                // With no depth buffer named for two colour targets, only a corner of them was drawn.
                                commands.SetRenderTarget(surfaces, colour.depthBuffer);
                            }
                            commands.EnableScissorRect(strip);
                            commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1,
                                pass == 0 ? null : surface);
                            commands.DisableScissorRect();
                            Execute(commands);
                        }
                        yield return texels.x * (int)strip.height;
                    }
                }
                TextureMips.Fill(colour, normal);
                if (extra != null) {
                    // Metal and glow average as they are.
                    extra.GenerateMips();
                }
                yield return texels.x * texels.y / 4;
                if (withHeight) {
                    FillHeight(material, height, relief, generator.HeightRange);
                    yield return texels.x * texels.y / 4;
                }
                Texture placeholder = set.BaseMap;
                set.BaseMap = Finished(colour, false, compress, name + " Base");
                set.NormalMap = Finished(normal, true, compress, name + " Normal");
                if (withHeight) {
                    set.HeightMap = Finished(relief, false, compress, name + " Height");
                }
                if (extra != null) {
                    set.Extra = Finished(extra, false, compress, name + " " + set.Kind);
                }
                done = true;
                Show(set);
                if (placeholder != null) {
                    Destroy(placeholder);
                }
                if (compress && TextureCompressor.ThroughCpu) {
                    CompressLater(set);
                }
            } finally {
                // Given up part way, the targets are still this method's.
                if (!done) {
                    Destroy(colour);
                    Destroy(normal);
                    if (withHeight) {
                        Destroy(relief);
                    }
                    if (extra != null) {
                        Destroy(extra);
                    }
                }
                Destroy(height);
                Destroy(material);
            }
        }

        // Gives a set's materials its textures.
        static void Show(TextureSet set) {
            foreach (Material shown in set.Materials.Values) {
                shown.SetTexture("_BaseMap", set.BaseMap);
                shown.SetTexture("_BumpMap", set.NormalMap);
                if (set.HeightMap != null) {
                    shown.SetTexture("_ParallaxMap", set.HeightMap);
                }
                if (set.Extra != null) {
                    shown.SetTexture(Property(set.Kind), set.Extra);
                }
            }
        }

        // Puts compressed copies of a set's textures in their places, one after the other, as their blocks come back.
        static async void CompressLater(TextureSet set) {
            s_compressing++;
            Texture colour = set.BaseMap, normal = set.NormalMap, height = set.HeightMap, extra = set.Extra;
            try {
                if (!await Replace(set, colour, false, compressed => set.BaseMap = compressed)
                    || !await Replace(set, normal, true, compressed => set.NormalMap = compressed)) {
                    return;
                }
                if (height != null) {
                    await Replace(set, height, false, compressed => set.HeightMap = compressed);
                }
                if (extra != null) {
                    await Replace(set, extra, false, compressed => set.Extra = compressed);
                }
            } finally {
                s_compressing--;
            }
        }

        // False when the set was freed meanwhile, and its textures with it.
        static async Awaitable<bool> Replace(TextureSet set, Texture shown, bool normal, Action<Texture> keep) {
            if (shown == null) {
                return false;
            }
            Texture2D compressed = await TextureCompressor.CompressThroughCpu(shown, normal);
            if (shown == null || !s_sets.TryGetValue(set.Key, out TextureSet current) || current != set) {
                Destroy(compressed);
                return false;
            }
            Configure(compressed, shown.name);
            keep(compressed);
            Show(set);
            Destroy(shown);
            return true;
        }

        // The height map: the generator's height in metres as 0 to 1 over its range, in every channel, since URP reads
        // green. Heights average as they are, so Unity's own mipmaps do.
        static void FillHeight(Material generating, RenderTexture height, RenderTexture target, Vector2 range) {
            var material = new Material(Load<Shader>(HeightResource)) { hideFlags = HideFlags.HideAndDontSave };
            material.SetVector("_Tile", generating.GetVector("_Tile"));
            material.SetVector("_Range", range);
            material.SetVector("_Shrink", new Vector4(height.width / target.width, height.height / target.height));
            var values = new MaterialPropertyBlock();
            values.SetTexture("_Height", height);
            using (var commands = new CommandBuffer { name = "Dynamic Textures Height" }) {
                commands.BeginSample(commands.name);
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, 0, MeshTopology.Triangles, 3, 1, values);
                commands.GenerateMips(target);
                Execute(commands);
            }
            Destroy(material);
        }

        // One texel of the type's mean colour, with little smoothness: what reads a base map's mean already finds it.
        static Texture Placeholder(SurfaceGenerator generator, string name) {
            var texture = new Texture2D(1, 1, TextureFormat.RGBA32, false, false) { name = name + " Placeholder", hideFlags = HideFlags.HideAndDontSave };
            Color mean = generator.MeanColour;
            mean.a = 0.15f;
            texture.SetPixel(0, 0, mean);
            texture.Apply(false, true);
            return texture;
        }

        // Does pending work until about so many texels have been drawn.
        internal static void Advance(int texels) {
            while (texels > 0 && s_pending.Count > 0) {
                TextureSet set = s_pending[0];
                if (set.Work.MoveNext()) {
                    texels -= set.Work.Current;
                } else {
                    set.Work = null;
                    s_pending.RemoveAt(0);
                }
            }
        }

        // Calls Advance every frame while there is work.
        static async void Tick() {
            if (s_ticking) {
                return;
            }
#if UNITY_EDITOR
            // Outside Play mode there are no frames to spread over: finished at the Editor's next turn.
            if (!Application.isPlaying) {
                UnityEditor.EditorApplication.delayCall += Finish;
                return;
            }
#endif
            s_ticking = true;
            try {
                while (Generating && Application.isPlaying) {
                    Advance(Mathf.Max(1, TexelsPerFrame));
                    await Awaitable.NextFrameAsync();
                }
            } finally {
                s_ticking = false;
            }
        }

        // A generated target as the texture to show: compressed at once where the GPU can copy the blocks, otherwise as it
        // is, to be compressed later where they go through the CPU.
        static Texture Finished(RenderTexture source, bool normal, bool compress, string name) {
            if (!compress || TextureCompressor.ThroughCpu) {
                return Keep(source, name);
            }
            Texture2D result = TextureCompressor.Compress(source, normal);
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
        static void ClearBeforeReload() {
            UnityEditor.AssemblyReloadEvents.beforeAssemblyReload += Clear;
            // Sets left half made when Play mode stops would keep their placeholders.
            UnityEditor.EditorApplication.playModeStateChanged += state => {
                if (state == UnityEditor.PlayModeStateChange.ExitingPlayMode) {
                    Finish();
                }
            };
        }
#endif
    }
}
