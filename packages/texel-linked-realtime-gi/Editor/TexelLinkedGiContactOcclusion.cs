using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    public static partial class TexelLinkedGiBaker {
        /// <summary>Contact occlusion's subsamples per texel side: each value is the mean of 2 x 2 of them.</summary>
        internal const int AoSubsamples = 8;
        const int AoPoints = AoSubsamples * AoSubsamples;
        /// <summary>Points the GPU traces contact occlusion from at once: 4 million short rays.</summary>
        const int AoSlice = 16384;

        // Contact occlusion's points (Docs/texel-linked-realtime-gi/design.md, Ambient occlusion): per texel, AoSubsamples x
        // AoSubsamples over its pixel of its receiver's rect, each where a triangle covers it (the first, where UVs overlap),
        // relative to the bake's origin as the triangles are; w 0 where none does.
        static void OcclusionPoints(List<Texel> texels, List<Receiver> receivers, out Vector4[] positions, out Vector4[] normals) {
            positions = new Vector4[texels.Count * AoPoints];
            normals = new Vector4[texels.Count * AoPoints];
            var byReceiver = new List<int>[receivers.Count];
            for (int t = 0; t < texels.Count; t++) {
                (byReceiver[texels[t].Receiver] ??= new List<int>()).Add(t);
            }
            const float step = 1f / AoSubsamples;
            for (int r = 0; r < receivers.Count; r++) {
                if (byReceiver[r] == null) {
                    continue;
                }
                Receiver receiver = receivers[r];
                int side = receiver.Side;
                var pixelTexel = new int[side * side];
                Array.Fill(pixelTexel, -1);
                foreach (int t in byReceiver[r]) {
                    pixelTexel[texels[t].Y * side + texels[t].X] = t;
                }
                for (int tri = 0; tri < receiver.Triangles.Count / 3; tri++) {
                    int ia = receiver.Triangles[tri * 3], ib = receiver.Triangles[tri * 3 + 1], ic = receiver.Triangles[tri * 3 + 2];
                    Vector2 a = Border * Vector2.one + receiver.Uv1[ia] * receiver.Size;
                    Vector2 b = Border * Vector2.one + receiver.Uv1[ib] * receiver.Size;
                    Vector2 c = Border * Vector2.one + receiver.Uv1[ic] * receiver.Size;
                    if (Mathf.Abs((b.x - a.x) * (c.y - a.y) - (c.x - a.x) * (b.y - a.y)) < 1e-9f) {
                        continue;
                    }
                    Vector3 pa = receiver.Positions[ia], pb = receiver.Positions[ib], pc = receiver.Positions[ic];
                    Vector3 flat = Vector3.Cross(pb - pa, pc - pa).normalized;
                    int x0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
                    int x1 = Mathf.Min(side - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
                    int y0 = Mathf.Max(0, Mathf.FloorToInt(Mathf.Min(a.y, Mathf.Min(b.y, c.y))));
                    int y1 = Mathf.Min(side - 1, Mathf.FloorToInt(Mathf.Max(a.y, Mathf.Max(b.y, c.y))));
                    for (int py = y0; py <= y1; py++) {
                        for (int px = x0; px <= x1; px++) {
                            int texel = pixelTexel[py * side + px];
                            if (texel < 0) {
                                continue;
                            }
                            for (int s = 0; s < AoPoints; s++) {
                                int at = texel * AoPoints + s;
                                if (positions[at].w != 0f) {
                                    continue;
                                }
                                var point = new Vector2(px + (s % AoSubsamples + 0.5f) * step, py + (s / AoSubsamples + 0.5f) * step);
                                if (!Barycentric(point, a, b, c, out float wa, out float wb, out float wc)) {
                                    continue;
                                }
                                Vector3 p = pa * wa + pb * wb + pc * wc;
                                Vector3 n = (receiver.Normals[ia] * wa + receiver.Normals[ib] * wb + receiver.Normals[ic] * wc).normalized;
                                // Rays leave on the triangle's own side: a smoothed normal across an edge could aim them into it.
                                if (Vector3.Dot(n, flat) < 0.5f) {
                                    n = flat;
                                }
                                positions[at] = new Vector4(p.x, p.y, p.z, 1f);
                                normals[at] = n;
                            }
                        }
                    }
                }
            }
        }

        /// <summary>
        /// Turns the traced points into the data's blocks (<see cref="TexelLinkedGiData.AoPixels"/>): each of a texel's 4 x 4
        /// values the mean of its 2 x 2 subsamples that a triangle covers and that are not buried under geometry; a value with
        /// none takes the mean of its nearest seen values, so the strip of a surface beside a seam keeps the darkness of its own
        /// subsamples nearest the corner rather than going black or open. A padding pixel takes the block of its own chart's nearest texel stretched
        /// outward, per axis, so that filtering across a chart's edge does not reach into the open. Only blocks with some
        /// occlusion are kept.
        /// </summary>
        static void OcclusionBlocks(List<Texel> texels, float[] open, PaddingSet padding, TexelLinkedGiData data) {
            const int side = TexelLinkedGiData.AoSide, parts = side * side, per = AoSubsamples / side;
            var blocks = new byte[texels.Count][];
            var value = new float[parts];
            var seen = new bool[parts];
            for (int t = 0; t < texels.Count; t++) {
                bool any = false;
                for (int part = 0; part < parts; part++) {
                    float sum = 0f;
                    int count = 0;
                    for (int s = 0; s < per * per; s++) {
                        int sub = ((part / side) * per + s / per) * AoSubsamples + (part % side) * per + s % per;
                        float o = open[t * AoPoints + sub];
                        if (o >= 0f) {
                            sum += o;
                            count++;
                        }
                    }
                    seen[part] = count > 0;
                    value[part] = count > 0 ? sum / count : 0f;
                    any |= seen[part];
                }
                if (!any) {
                    continue;
                }
                var block = new byte[parts];
                byte least = 255;
                for (int part = 0; part < parts; part++) {
                    float v = value[part];
                    if (!seen[part]) {
                        int nearest = int.MaxValue, count = 0;
                        float sum = 0f;
                        for (int other = 0; other < parts; other++) {
                            if (!seen[other]) {
                                continue;
                            }
                            int dx = other % side - part % side, dy = other / side - part / side, d = dx * dx + dy * dy;
                            if (d < nearest) {
                                nearest = d;
                                sum = 0f;
                                count = 0;
                            }
                            if (d == nearest) {
                                sum += value[other];
                                count++;
                            }
                        }
                        v = sum / count;
                    }
                    block[part] = (byte)Mathf.RoundToInt(Mathf.Clamp01(v) * 255f);
                    least = Math.Min(least, block[part]);
                }
                if (least < TexelLinkedGiData.AoOpen) {
                    blocks[t] = block;
                }
            }

            var pixels = new List<uint>();
            var bytes = new List<byte>();
            for (int t = 0; t < texels.Count; t++) {
                if (blocks[t] != null) {
                    pixels.Add(data.TexelPixels[t]);
                    bytes.AddRange(blocks[t]);
                }
            }
            var stretched = new byte[parts];
            for (int p = 0; p < padding.Own.Count; p++) {
                uint pixel = padding.Pixels[p * 2], texel = padding.Own[p];
                if (texel >= (uint)texels.Count || blocks[texel] == null) {
                    continue;
                }
                uint own = data.TexelPixels[texel];
                int dx = Math.Sign((int)(own & 0xFFFFu) - (int)(pixel & 0xFFFFu)), dy = Math.Sign((int)(own >> 16) - (int)(pixel >> 16));
                // The texel lies after the pixel: its first column (or row) repeated; before it: its last.
                for (int part = 0; part < parts; part++) {
                    int x = dx > 0 ? 0 : dx < 0 ? side - 1 : part % side;
                    int y = dy > 0 ? 0 : dy < 0 ? side - 1 : part / side;
                    stretched[part] = blocks[texel][y * side + x];
                }
                pixels.Add(pixel);
                bytes.AddRange(stretched);
            }
            data.AoCount = pixels.Count;
            data.AoPixels = pixels.ToArray();
            data.AoBlocks = new uint[pixels.Count * TexelLinkedGiData.AoBlockWords];
            Buffer.BlockCopy(bytes.ToArray(), 0, data.AoBlocks, 0, bytes.Count);
        }
    }
}
