using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Adds textured materials to the boxes' albedo on the GPU: base colour times the texture's average colour, so a
    /// brick wall with a white base colour bounces brick-red light. Runs when the boxes are collected, after
    /// <see cref="FaceCache.SetSurfaces"/> has uploaded the untextured part; textures need not be readable.
    /// </summary>
    static class SurfaceAlbedo {
        public const string ComputeResourcePath = "SimpleGi/SimpleGiAlbedo";
        /// <summary>Below 1, so light bouncing back and forth between two boxes always fades out.</summary>
        public const float MaxAlbedo = 0.98f;
        const int GroupSize = 64;
        const int EntryStride = 16;
        /// <summary>SG_ALBEDO_GRID in SimpleGiAlbedo.compute: texels per side averaged.</summary>
        const int Grid = 8;

        /// <summary>A textured material on a box: its texture and linear base colour, divided by the material count.</summary>
        public struct TexturedSurface {
            public Texture Texture;
            public int Box;
            public Vector3 Color;
        }

        /// <summary>Adds the textured surfaces to the cache's box albedo and clamps it, on the GPU, now.</summary>
        public static void Apply(ComputeShader compute, FaceCache cache, List<TexturedSurface> surfaces) {
            if (cache.BoxCount == 0) {
                return;
            }
            var commands = new CommandBuffer { name = "Simple GI Albedo" };
            GraphicsBuffer buffer = null;
            int addKernel = compute.FindKernel("CSAddTextureAlbedo");
            int clampKernel = compute.FindKernel("CSClampAlbedo");
            List<(Texture texture, List<Entry> entries)> groups = GroupByTexture(surfaces);

            int total = 0;
            foreach ((Texture _, List<Entry> entries) in groups) {
                total += entries.Count;
            }
            if (total > 0) {
                var data = new Entry[total];
                buffer = new GraphicsBuffer(GraphicsBuffer.Target.Structured, total, EntryStride);
                int start = 0;
                foreach ((Texture texture, List<Entry> entries) in groups) {
                    entries.CopyTo(data, start);
                    commands.SetComputeTextureParam(compute, addKernel, Ids.Texture, texture);
                    commands.SetComputeFloatParam(compute, Ids.Mip, Mathf.Max(0, texture.mipmapCount - 1 - Log2(Grid)));
                    commands.SetComputeIntParam(compute, Ids.EntryStart, start);
                    commands.SetComputeIntParam(compute, Ids.EntryCount, entries.Count);
                    commands.SetComputeBufferParam(compute, addKernel, Ids.Entries, buffer);
                    commands.SetComputeBufferParam(compute, addKernel, Ids.Surfaces, cache.SurfaceBuffer);
                    commands.DispatchCompute(compute, addKernel, CeilDiv(entries.Count, GroupSize), 1, 1);
                    start += entries.Count;
                }
                buffer.SetData(data);
            }
            commands.SetComputeIntParam(compute, Ids.BoxCount, cache.BoxCount);
            commands.SetComputeFloatParam(compute, Ids.MaxAlbedo, MaxAlbedo);
            commands.SetComputeBufferParam(compute, clampKernel, Ids.Surfaces, cache.SurfaceBuffer);
            commands.DispatchCompute(compute, clampKernel, CeilDiv(cache.BoxCount, GroupSize), 1, 1);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
            // Unity frees a released buffer only once the GPU has finished the commands that read it.
            buffer?.Release();
        }

        /// <summary>One group per texture, each box at most once in it (two materials sharing a texture merge).</summary>
        static List<(Texture, List<Entry>)> GroupByTexture(List<TexturedSurface> surfaces) {
            var groups = new List<(Texture, List<Entry>)>();
            var index = new Dictionary<Texture, int>();
            foreach (TexturedSurface surface in surfaces) {
                if (surface.Texture == null || surface.Texture.dimension != TextureDimension.Tex2D) {
                    continue;
                }
                if (!index.TryGetValue(surface.Texture, out int group)) {
                    group = groups.Count;
                    index.Add(surface.Texture, group);
                    groups.Add((surface.Texture, new List<Entry>()));
                }
                List<Entry> entries = groups[group].Item2;
                int existing = entries.FindIndex(e => e.Box == (uint)surface.Box);
                if (existing >= 0) {
                    Entry merged = entries[existing];
                    merged.Color += surface.Color;
                    entries[existing] = merged;
                } else {
                    entries.Add(new Entry { Box = (uint)surface.Box, Color = surface.Color });
                }
            }
            return groups;
        }

        static int Log2(int value) => (int)Math.Round(Math.Log(value, 2));

        static int CeilDiv(int value, int divisor) => (value + divisor - 1) / divisor;

        /// <summary>SgTextureEntry in SimpleGiAlbedo.compute.</summary>
        struct Entry {
            public uint Box;
            public Vector3 Color;
        }

        static class Ids {
            public static readonly int Surfaces = Shader.PropertyToID("_SgBoxSurfaces");
            public static readonly int Entries = Shader.PropertyToID("_SgTextureEntries");
            public static readonly int Texture = Shader.PropertyToID("_SgAlbedoTexture");
            public static readonly int EntryStart = Shader.PropertyToID("_SgEntryStart");
            public static readonly int EntryCount = Shader.PropertyToID("_SgEntryCount");
            public static readonly int BoxCount = Shader.PropertyToID("_SgBoxCount");
            public static readonly int Mip = Shader.PropertyToID("_SgAlbedoMip");
            public static readonly int MaxAlbedo = Shader.PropertyToID("_SgMaxAlbedo");
        }
    }
}
