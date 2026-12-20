using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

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
            public System.IntPtr Pointer;
            public MeshRenderer[] Renderers;
            public Vector4[] Rects;
            /// <summary>Per renderer, its lightmap index and scale and offset before, given back when the volume unloads.</summary>
            public int[] IndexBefore;
            public Vector4[] RectBefore;
        }

        static readonly List<Entry> s_entries = new List<Entry>();
        static Texture2D s_direction;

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
            s_entries.Add(entry);
            Apply(null);
            return entry;
        }

        /// <summary>Takes a volume's lightmap out again, and gives its renderers back the lightmap they had.</summary>
        public static void Remove(Entry entry) {
            if (entry == null || !s_entries.Remove(entry)) {
                return;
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

        /// <summary>Shares the light texture again where it was made again, with the device: its memory is not the one shared before.</summary>
        public static void Refresh(Entry entry) {
            if (entry == null || entry.Shared == null || entry.Light.GetNativeTexturePtr() == entry.Pointer) {
                return;
            }
            entry.Pointer = entry.Light.GetNativeTexturePtr();
            entry.Shared.UpdateExternalTexture(entry.Pointer);
        }

        static void Share(Entry entry) {
            entry.Pointer = entry.Light.GetNativeTexturePtr();
            entry.Shared = Texture2D.CreateExternalTexture(entry.Light.width, entry.Light.height, TextureFormat.RGBAHalf, false, true, entry.Pointer);
            entry.Shared.name = "Texel Linked GI Lightmap";
            entry.Shared.filterMode = FilterMode.Bilinear;
            entry.Shared.wrapMode = TextureWrapMode.Clamp;
            entry.Shared.hideFlags = HideFlags.HideAndDontSave;
        }

        // The scene's own lightmaps, then each volume's; and the renderers' indices to them. Leaves out one being removed.
        static void Apply(Texture2D removed) {
            var lightmaps = new List<LightmapData>();
            foreach (LightmapData data in LightmapSettings.lightmaps) {
                if (data == null || (data.lightmapColor != removed && !IsOurs(data.lightmapColor))) {
                    lightmaps.Add(data);
                }
            }
            int first = lightmaps.Count;
            foreach (Entry entry in s_entries) {
                // A directional lightmap needs its direction, and the scene's may ask for one: (0.5, 0.5, 0.5, 0.5) leaves the light as it is
                // (URP's DecodeDirectionalLightmap), exactly in halves, where a byte's 0.502 would dim it by 0.4 %.
                lightmaps.Add(new LightmapData { lightmapColor = entry.Shared, lightmapDir = Direction() });
            }
            LightmapSettings.lightmaps = lightmaps.ToArray();
            for (int e = 0; e < s_entries.Count; e++) {
                Entry entry = s_entries[e];
                for (int i = 0; i < entry.Renderers.Length; i++) {
                    if (entry.Renderers[i] != null) {
                        entry.Renderers[i].lightmapIndex = first + e;
                        entry.Renderers[i].lightmapScaleOffset = entry.Rects[i];
                    }
                }
            }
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
