using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Gives each loaded volume's light texture to Unity as a lightmap, so that URP Lit, Shader Graph and any other shader that reads
    /// lightmaps takes its light (Docs/texel-linked-realtime-gi/design.md, Unity's lightmap slot): the texture shared with no copy and added
    /// after the scene's own lightmaps, which stay, and each receiver's lightmap index and scale and offset set to it, until the volume
    /// unloads. Texel Linked GI/Lit reads the light texture itself, and ignores these. Set in code, they mark no scene changed and are not
    /// saved with it.
    /// </summary>
    [AutoStaticsCleanup]
    static partial class TexelLinkedGiLightmaps {
        /// <summary>A volume's lightmap and the renderers that read it.</summary>
        internal sealed class Entry {
            public RenderTexture Light;
            public Texture2D Shared;
            public MeshRenderer[] Renderers;
            public Vector4[] Rects;
            /// <summary>Per renderer, its lightmap index and scale and offset before, given back when the volume unloads.</summary>
            public int[] IndexBefore;
            public Vector4[] RectBefore;
            /// <summary>The lightmap's index, and a renderer whose own index shows when something else has moved it.</summary>
            public int Index = -1;
            public MeshRenderer Probe;
        }

        static readonly List<Entry> s_entries = new List<Entry>();
        static Texture2D s_direction;
        static LightmapsMode? s_modeBefore;
        static bool s_sceneLoaded;

        /// <summary>
        /// Adds a volume's light texture as a lightmap for the renderers, each at its rect (UV1's scale in xy, its offset in zw). The renderers
        /// must already read the volume's UV1 (TexelLinkedGiStreams).
        /// </summary>
        public static Entry Add(RenderTexture light, MeshRenderer[] renderers, Vector4[] rects) {
            var entry = new Entry {
                Light = light,
                Renderers = renderers,
                Rects = rects,
                IndexBefore = new int[renderers.Length],
                RectBefore = new Vector4[renderers.Length],
            };
            for (int i = 0; i < renderers.Length; i++) {
                if (renderers[i] != null) {
                    entry.IndexBefore[i] = renderers[i].lightmapIndex;
                    entry.RectBefore[i] = renderers[i].lightmapScaleOffset;
                }
            }
            Share(entry);
            if (s_entries.Count == 0) {
                SceneManager.sceneLoaded += SceneLoaded;
            }
            s_entries.Add(entry);
            Apply(null);
            return entry;
        }

        /// <summary>Takes a volume's lightmap out again, and gives its renderers back the lightmap they had.</summary>
        public static void Remove(Entry entry) {
            if (entry == null || !s_entries.Remove(entry)) {
                return;
            }
            if (s_entries.Count == 0) {
                SceneManager.sceneLoaded -= SceneLoaded;
            }
            Apply(entry.Shared);
            for (int i = 0; i < entry.Renderers.Length; i++) {
                if (entry.Renderers[i] != null) {
                    entry.Renderers[i].lightmapIndex = entry.IndexBefore[i];
                    entry.Renderers[i].lightmapScaleOffset = entry.RectBefore[i];
                }
            }
            Destroy(entry.Shared);
        }

        /// <summary>
        /// Shares the light texture again where it was made again, with the device: its memory is not the one shared before. Told, not looked
        /// up: asking for the native pointer waits for the render thread, 0.08 ms a frame on Quest 3.
        /// </summary>
        public static void Refresh(Entry entry, bool lightMadeAgain) {
            if (entry == null || entry.Shared == null) {
                return;
            }
            // A player loading a scene additively appends its lightmaps and adds the count before them to its renderers' indices, after the
            // volume has set them: put back. Only then, so that game code may still take a renderer off its lightmap.
            if (s_sceneLoaded) {
                s_sceneLoaded = false;
                if (entry.Probe != null && entry.Probe.lightmapIndex != entry.Index) {
                    Apply(null);
                }
            }
            if (lightMadeAgain) {
                entry.Shared.UpdateExternalTexture(entry.Light.GetNativeTexturePtr());
            }
        }

        static void Share(Entry entry) {
            entry.Shared = Texture2D.CreateExternalTexture(entry.Light.width, entry.Light.height, TextureFormat.RGBAHalf, false, true,
                entry.Light.GetNativeTexturePtr());
            entry.Shared.name = "Texel Linked GI Lightmap";
            entry.Shared.filterMode = FilterMode.Bilinear;
            entry.Shared.wrapMode = TextureWrapMode.Clamp;
            entry.Shared.hideFlags = HideFlags.HideAndDontSave;
        }

        // The scene's own lightmaps, then each volume's; and the renderers' indices to them. Leaves out one being removed.
        static void Apply(Texture2D removed) {
            // Every other slot stays where it is, an empty one too: a player gives each scene loaded additively one, and its renderers' indices
            // count them.
            var lightmaps = new List<LightmapData>();
            bool own = false;
            foreach (LightmapData data in LightmapSettings.lightmaps) {
                Texture colour = data?.lightmapColor;
                if (!IsOurs(colour) && (removed == null || colour != removed)) {
                    lightmaps.Add(data);
                    own |= colour != null;
                }
            }
            int first = lightmaps.Count;
            foreach (Entry entry in s_entries) {
                // A directional lightmap needs its direction, and the scene's may ask for one: (0.5, 0.5, 0.5, 0.5) leaves the light as it is
                // (URP's DecodeDirectionalLightmap), exactly in halves, where a byte's 0.502 would dim it by 0.4 %.
                lightmaps.Add(new LightmapData { lightmapColor = entry.Shared, lightmapDir = Direction() });
            }
            // With no lightmaps of the scene's own, read the light non-directionally: the direction adds nothing, and builds then need
            // only the plain lightmap variants (TexelLinkedGiBuildSettings). The scene's mode comes back with the last volume.
            if (!own && s_entries.Count > 0) {
                s_modeBefore ??= LightmapSettings.lightmapsMode;
                LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
            } else if (s_modeBefore is LightmapsMode before) {
                LightmapSettings.lightmapsMode = before;
                s_modeBefore = null;
            }
            LightmapSettings.lightmaps = lightmaps.ToArray();
            for (int e = 0; e < s_entries.Count; e++) {
                Entry entry = s_entries[e];
                entry.Index = first + e;
                entry.Probe = null;
                for (int i = 0; i < entry.Renderers.Length; i++) {
                    if (entry.Renderers[i] != null) {
                        entry.Probe ??= entry.Renderers[i];
                        entry.Renderers[i].lightmapIndex = first + e;
                        entry.Renderers[i].lightmapScaleOffset = entry.Rects[i];
                    }
                }
            }
        }

        /// <summary>Marks that a scene has loaded, so the next refresh looks whether it moved the renderers.</summary>
        internal static void SceneLoaded(Scene scene, LoadSceneMode mode) {
            s_sceneLoaded = true;
        }

        static bool IsOurs(Texture texture) {
            if (texture == null) {
                return false;
            }
            foreach (Entry entry in s_entries) {
                if (entry.Shared == texture) {
                    return true;
                }
            }
            return false;
        }

        static Texture2D Direction() {
            if (s_direction == null) {
                s_direction = new Texture2D(1, 1, TextureFormat.RGBAHalf, false, true) {
                    name = "Texel Linked GI Lightmap Direction",
                    hideFlags = HideFlags.HideAndDontSave,
                };
                s_direction.SetPixel(0, 0, new Color(0.5f, 0.5f, 0.5f, 0.5f));
                s_direction.Apply(false, true);
            }
            return s_direction;
        }

        static void Destroy(Object o) {
            if (o == null) {
                return;
            }
            if (Application.isPlaying) {
                Object.Destroy(o);
            } else {
                Object.DestroyImmediate(o);
            }
        }
    }
}
