using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Profile;
using UnityEngine;
using UnityEngine.Rendering;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// The project settings the kit recommends, and the web page a web build is made with. Settings and web templates
    /// belong to a project and cannot come with a package, so <see cref="ProjectSetupWindow"/> shows where a project
    /// differs and changes what is ticked. What a project keeps different on purpose is remembered in
    /// <see cref="KeptFile"/>, which is committed with it.
    /// <para>This is the only place the recommended values are written: the demo project is held to them by a test.</para>
    /// </summary>
    public static class ProjectSetup {
        /// <summary>The web template, as the player settings name it.</summary>
        public const string WebTemplate = "PROJECT:AcuratiPwa";
        const string WebPageFolder = "Assets/WebGLTemplates/AcuratiPwa";
        /// <summary>The differences a project keeps on purpose.</summary>
        public const string KeptFile = "ProjectSettings/StarterKitSetup.json";

        /// <summary>One recommended setting, and what the project has.</summary>
        public sealed class Item {
            /// <summary>Names the setting in <see cref="KeptFile"/>; the same in every project.</summary>
            public string Id;
            public string Group;
            public string Label;
            public string Why;
            public string Current;
            public string Recommended;
            /// <summary>Whether the project keeps its own value on purpose.</summary>
            public bool Kept;
            /// <summary>Null when the kit cannot change it.</summary>
            internal Action Change;

            public bool Differs => Current != Recommended;
            public bool CanChange => Change != null;
        }

        [Serializable]
        class KeptList {
            public List<KeptEntry> kept = new List<KeptEntry>();
        }

        [Serializable]
        class KeptEntry {
            public string id;
            /// <summary>Written by hand: the window leaves it alone.</summary>
            public string why;
        }

        /// <summary>Every recommended setting with what the project has now.</summary>
        public static List<Item> Check() {
            var items = new List<Item>();
            AddQuality(items);
            AddPlayer(items);
            AddWebPage(items);
            HashSet<string> kept = LoadKept().kept.Select(k => k.id).ToHashSet();
            foreach (Item item in items) item.Kept = kept.Contains(item.Id);
            return items;
        }

        /// <summary>Gives the project the recommended values of <paramref name="items"/>.</summary>
        public static void Apply(IEnumerable<Item> items) {
            foreach (Item item in items.Where(i => i.Differs && i.CanChange).ToList()) item.Change();
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
        }

        /// <summary>Applies everything the project does not keep on purpose. For -executeMethod.</summary>
        public static void ApplyAll() {
            List<Item> items = Check().Where(i => i.Differs && !i.Kept).ToList();
            Apply(items);
            foreach (Item item in items) {
                Debug.Log($"[Project Setup] {item.Group}: {item.Label}: {item.Current} -> {(item.CanChange ? item.Recommended : "not changed")}");
            }
        }

        /// <summary>Remembers which of <paramref name="items"/> the project keeps different; reasons already written stay.</summary>
        public static void SaveKept(IEnumerable<Item> items) {
            KeptList list = LoadKept();
            // What is not in the list now, such as a build profile's that is gone for a while, stays as it is.
            foreach (Item item in items) {
                bool listed = list.kept.Any(k => k.id == item.Id);
                if (item.Kept && !listed) list.kept.Add(new KeptEntry { id = item.Id });
                if (!item.Kept && listed) list.kept.RemoveAll(k => k.id == item.Id);
            }
            if (list.kept.Count == 0 && !File.Exists(KeptFile)) return;
            File.WriteAllText(KeptFile, JsonUtility.ToJson(list, true) + "\n");
        }

        static KeptList LoadKept() =>
            File.Exists(KeptFile) ? JsonUtility.FromJson<KeptList>(File.ReadAllText(KeptFile)) : new KeptList();

        // Quality and the render pipeline

        static void AddQuality(List<Item> items) {
            var quality = new SerializedObject(Single("ProjectSettings/QualitySettings.asset"));
            int desktop = DefaultLevel(quality, "Standalone");
            int mobile = DefaultLevel(quality, "Android");
            string[] names = QualitySettings.names;
            if (desktop < 0 || desktop >= names.Length) return;

            SerializedProperty web = MapValue(quality.FindProperty("m_PerPlatformDefaultQuality"), "WebGL", false);
            items.Add(new Item {
                Id = "quality.web", Group = "Quality", Label = "Web quality level",
                Why = "The web runs on computers as well: it starts on the level Windows has.",
                Current = web != null && web.intValue < names.Length ? names[web.intValue] : "none",
                Recommended = names[desktop],
                Change = () => {
                    quality.Update();
                    MapValue(quality.FindProperty("m_PerPlatformDefaultQuality"), "WebGL", true).intValue = desktop;
                    Save(quality);
                },
            });

            AddPipeline(items, "desktop", names[desktop], desktop, 100f, new Vector3(0.08f, 0.2f, 0.45f), 3, 4096);
            if (mobile >= 0 && mobile < names.Length && mobile != desktop) {
                AddPipeline(items, "mobile", names[mobile], mobile, 60f, new Vector3(0.12f, 0.3f, 0.6f), 1, 2048);
            }
        }

        static void AddPipeline(List<Item> items, string id, string level, int index, float distance, Vector3 splits, int softQuality, int additionalMap) {
            string group = $"Render pipeline, {level}";
            RenderPipelineAsset pipeline = QualitySettings.GetRenderPipelineAssetAt(index);
            if (pipeline == null) pipeline = GraphicsSettings.defaultRenderPipeline;
            SerializedObject asset = pipeline != null ? new SerializedObject(pipeline) : null;
            // Found by its fields, so that the kit needs no reference to URP.
            if (asset?.FindProperty("m_ShadowCascadeCount") == null) {
                items.Add(new Item {
                    Id = id + ".pipeline", Group = group, Label = "Render pipeline", Why = "The rest of this group is URP's. Give the level a URP asset.",
                    Current = pipeline != null ? pipeline.name : "none", Recommended = "a URP asset",
                });
                return;
            }

            void Add(string field, string label, object value, string why) => items.Add(Field(asset, field, value, $"{id}.{field}", group, label, why));
            const string shadows = "Four soft cascades: sharp near the camera, and shadows as far as one usually looks.";
            const string unused = "Costs time or build size. Keep it on when something in the game uses it.";
            Add("m_MSAA", "Anti-aliasing (MSAA)", 4, "Smooth edges at little cost.");
            Add("m_RenderScale", "Render scale", 1f, "Below 1 the whole picture is blurred.");
            Add("m_MainLightShadowmapResolution", "Main light shadow resolution", 2048, shadows);
            Add("m_AdditionalLightsShadowmapResolution", "Additional lights shadow atlas", additionalMap, "Room for several lights' shadows.");
            Add("m_ShadowDistance", "Shadow distance", distance, shadows);
            Add("m_ShadowCascadeCount", "Shadow cascades", 4, shadows);
            Add("m_Cascade4Split", "Cascade splits", splits, shadows);
            Add("m_CascadeBorder", "Last cascade border", 0.2f, "Shadows fade out at the end instead of being cut.");
            Add("m_ShadowDepthBias", "Shadow depth bias", 0.5f, "For URP's own shaders: 0 stripes walls, 1 loses thin shadows. 0 is right for the GI packages' shaders.");
            Add("m_ShadowNormalBias", "Shadow normal bias", 0.5f, "As the depth bias.");
            Add("m_SoftShadowsSupported", "Soft shadows", true, shadows);
            Add("m_SoftShadowQuality", "Soft shadow quality", softQuality, shadows);
            Add("m_RequireDepthTexture", "Depth texture", false, unused);
            Add("m_RequireOpaqueTexture", "Opaque texture", false, unused);
            Add("m_EnableLODCrossFade", "LOD cross fade", false, unused);
            Add("m_SupportsLightCookies", "Light cookies", false, unused);
            Add("m_ReflectionProbeAtlas", "Reflection probe atlas", false, unused);
            if (id == "mobile") Add("m_ReflectionProbeBlending", "Reflection probe blending", false, unused);
        }

        static int DefaultLevel(SerializedObject quality, string platform) =>
            MapValue(quality.FindProperty("m_PerPlatformDefaultQuality"), platform, false)?.intValue ?? -1;

        // Player settings: the project's, and those of web build profiles that have their own

        static void AddPlayer(List<Item> items) {
            AddPlayer(items, new SerializedObject(Single("ProjectSettings/ProjectSettings.asset")), "player", "Player");
            foreach (string path in AssetDatabase.FindAssets("t:BuildProfile").Select(AssetDatabase.GUIDToAssetPath).OrderBy(p => p, StringComparer.Ordinal)) {
                if (!path.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                SerializedObject own = OwnPlayerSettings(path);
                if (own != null) AddPlayer(items, own, path, $"Build profile {Path.GetFileNameWithoutExtension(path)}");
            }
        }

        static SerializedObject OwnPlayerSettings(string path) {
            var profile = AssetDatabase.LoadAssetAtPath<BuildProfile>(path);
            if (profile == null || new SerializedObject(profile).FindProperty("m_BuildTarget")?.intValue != (int)BuildTarget.WebGL) return null;
            return AssetDatabase.LoadAllAssetsAtPath(path).Where(o => o != null && o != profile)
                .Select(o => new SerializedObject(o)).FirstOrDefault(o => o.FindProperty("webGLTemplate") != null);
        }

        static void AddPlayer(List<Item> items, SerializedObject player, string id, string group) {
            void Add(string field, string label, object value, string why) => items.Add(Field(player, field, value, $"{id}.{field}", group, label, why));
            void AddMap(string field, string label, int value, Func<int, string> name, string why) => items.Add(new Item {
                Id = $"{id}.{field}", Group = group, Label = label, Why = why,
                Current = name(MapValue(player.FindProperty(field), "WebGL", false)?.intValue ?? -1),
                Recommended = name(value),
                Change = () => {
                    player.Update();
                    MapValue(player.FindProperty(field), "WebGL", true).intValue = value;
                    Save(player);
                },
            });

            const string smaller = "A smaller and faster web build.";
            Add("m_ShowUnitySplashScreen", "Unity splash screen", false, "Straight to the game.");
            Add("webGLTemplate", "Web page", WebTemplate, "The kit's page: installable, starts offline, and asks before it downloads a newer build.");
            Add("webGLNameFilesAsHashes", "Web: name files as hashes", true, "The page downloads only the files that changed, which it tells by their names.");
            Add("webGLCompressionFormat", "Web: Brotli compression", 0, smaller);
            Add("webGLDecompressionFallback", "Web: decompression fallback", true, "GitHub Pages does not tell the browser that files are compressed.");
            Add("webGLWebAssemblyTable", "Web: WebAssembly table", true, smaller);
            Add("webGLWebAssemblyBigInt", "Web: WebAssembly BigInt", true, smaller);
            AddMap("il2cppCompilerConfiguration", "Web: C++ compiler configuration", 2,
                v => v switch { 0 => "Debug", 1 => "Release", 2 => "Master", _ => "default" }, smaller);
            AddMap("il2cppCodeGeneration", "Web: IL2CPP code generation", 1,
                v => v switch { 0 => "for speed", 1 => "for size", _ => "default" }, smaller);
            items.Add(new Item {
                Id = $"{id}.webGraphicsApi", Group = group, Label = "Web: graphics API", Why = "Current browsers have WebGPU, and compute shaders need it.",
                Current = WebGraphics(player), Recommended = nameof(GraphicsDeviceType.WebGPU), Change = () => SetWebGpu(player),
            });
        }

        // The name of the web in m_BuildTargetGraphicsAPIs.
        const string WebGraphicsTarget = "WebGLSupport";

        static SerializedProperty WebGraphicsEntry(SerializedObject player) {
            SerializedProperty all = player.FindProperty("m_BuildTargetGraphicsAPIs");
            for (int i = 0; i < all.arraySize; i++) {
                SerializedProperty entry = all.GetArrayElementAtIndex(i);
                if (entry.FindPropertyRelative("m_BuildTarget").stringValue == WebGraphicsTarget) return entry;
            }
            return null;
        }

        static string WebGraphics(SerializedObject player) {
            SerializedProperty entry = WebGraphicsEntry(player);
            if (entry == null || entry.FindPropertyRelative("m_Automatic").boolValue) return "automatic";
            SerializedProperty apis = entry.FindPropertyRelative("m_APIs");
            return string.Join(", ", Enumerable.Range(0, apis.arraySize).Select(i => (GraphicsDeviceType)apis.GetArrayElementAtIndex(i).intValue));
        }

        static void SetWebGpu(SerializedObject player) {
            player.Update();
            SerializedProperty entry = WebGraphicsEntry(player);
            if (entry == null) {
                SerializedProperty all = player.FindProperty("m_BuildTargetGraphicsAPIs");
                all.arraySize++;
                entry = all.GetArrayElementAtIndex(all.arraySize - 1);
                entry.FindPropertyRelative("m_BuildTarget").stringValue = WebGraphicsTarget;
            }
            entry.FindPropertyRelative("m_Automatic").boolValue = false;
            SetSingle(entry.FindPropertyRelative("m_APIs"), (int)GraphicsDeviceType.WebGPU);
            SerializedProperty flags = entry.FindPropertyRelative("m_UGKFlags");
            if (flags != null) SetSingle(flags, 0);
            Save(player);
        }

        static void SetSingle(SerializedProperty array, int value) {
            array.arraySize = 1;
            array.GetArrayElementAtIndex(0).intValue = value;
        }

        // The web page

        static void AddWebPage(List<Item> items) {
            string source = WebPageSource;
            foreach (string file in Directory.GetFiles(source, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)) {
                string name = file.Substring(source.Length + 1).Replace('\\', '/');
                string target = $"{WebPageFolder}/{name}";
                // The pictures and colours are the game's own once they are there.
                bool games = name.StartsWith("TemplateData/", StringComparison.Ordinal);
                bool exists = File.Exists(target);
                items.Add(new Item {
                    Id = "web." + name, Group = "Web page", Label = name,
                    Why = games ? "A picture or colours to replace with the game's own; never overwritten." : "The kit's, replaced when the kit has a newer one.",
                    Current = !exists ? "missing" : games || SameText(file, target) ? "up to date" : "different",
                    Recommended = "up to date",
                    Change = () => {
                        Directory.CreateDirectory(Path.GetDirectoryName(target));
                        File.Copy(file, target, true);
                    },
                });
            }
        }

        // The folder's name ends in ~, so Unity does not import it from the package.
        static string WebPageSource {
            get {
                PackageInfo package = PackageInfo.FindForAssembly(typeof(ProjectSetup).Assembly);
                return Path.GetFullPath(Path.Combine(package.resolvedPath, "Editor/ProjectSetup/WebPage~"));
            }
        }

        // Git may have changed the line endings of either.
        static bool SameText(string a, string b) =>
            File.ReadAllText(a).Replace("\r\n", "\n") == File.ReadAllText(b).Replace("\r\n", "\n");

        // Serialized settings

        static Item Field(SerializedObject target, string field, object value, string id, string group, string label, string why) {
            SerializedProperty property = target.FindProperty(field);
            return new Item {
                Id = id, Group = group, Label = label, Why = why,
                Current = property != null ? Text(Read(property, value)) : "not in this Unity version",
                Recommended = Text(value),
                Change = property == null ? null : () => {
                    target.Update();
                    Write(target.FindProperty(field), value);
                    Save(target);
                },
            };
        }

        static object Read(SerializedProperty property, object like) => like switch {
            // Some switches are stored as numbers.
            bool => property.propertyType == SerializedPropertyType.Boolean ? property.boolValue : property.intValue != 0,
            int => property.intValue,
            float => property.floatValue,
            Vector3 => property.vector3Value,
            string => property.stringValue,
            _ => throw new ArgumentException($"No setting holds a {like.GetType().Name}."),
        };

        static void Write(SerializedProperty property, object value) {
            switch (value) {
                case bool on when property.propertyType == SerializedPropertyType.Boolean: property.boolValue = on; break;
                case bool on: property.intValue = on ? 1 : 0; break;
                case int number: property.intValue = number; break;
                case float number: property.floatValue = number; break;
                case Vector3 vector: property.vector3Value = vector; break;
                case string text: property.stringValue = text; break;
            }
        }

        static string Text(object value) => value switch {
            bool on => on ? "on" : "off",
            float number => number.ToString("0.###", CultureInfo.InvariantCulture),
            Vector3 v => $"{Text(v.x)}, {Text(v.y)}, {Text(v.z)}",
            _ => value.ToString(),
        };

        // A map, such as a value per platform, is an array of pairs.
        static SerializedProperty MapValue(SerializedProperty map, string key, bool add) {
            for (int i = 0; i < map.arraySize; i++) {
                SerializedProperty pair = map.GetArrayElementAtIndex(i);
                if (pair.FindPropertyRelative("first").stringValue == key) return pair.FindPropertyRelative("second");
            }
            if (!add) return null;
            map.arraySize++;
            SerializedProperty added = map.GetArrayElementAtIndex(map.arraySize - 1);
            added.FindPropertyRelative("first").stringValue = key;
            return added.FindPropertyRelative("second");
        }

        static UnityEngine.Object Single(string path) => AssetDatabase.LoadAllAssetsAtPath(path)[0];

        static void Save(SerializedObject target) {
            target.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(target.targetObject);
        }
    }
}
