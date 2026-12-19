using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// Bounces light along a bake's links on the CPU, as the runtime does on the GPU (Docs/texel-linked-realtime-gi/design.md,
    /// The update): each texel sends its emission and its albedo times what it receives, each node of the pyramid its
    /// children's mean by area, and each texel receives its links' weights times their nodes' light. No sky. To check a bake
    /// without the runtime: for tests and for <see cref="TexelLinkedGiLinkError"/>.
    /// </summary>
    static class TexelLinkedGiCpuSolver {
        /// <summary>
        /// Every texel's incoming light after the given number of bounces, from <paramref name="direct"/> light per texel
        /// (none if null), and the texels' emission unless <paramref name="emission"/> is false.
        /// </summary>
        public static Vector3[] Run(TexelLinkedGiData data, Vector3[] direct, int bounces, bool emission = true) {
            int texels = data.TexelCount;
            var albedo = new Vector3[texels];
            var glow = new Vector3[texels];
            for (int t = 0; t < texels; t++) {
                albedo[t] = Unpack(data.TexelAlbedo, t);
                glow[t] = emission ? Unpack(data.TexelEmission, t) : Vector3.zero;
            }
            var incoming = new Vector3[texels];
            var outgoing = new Vector3[data.NodeCount];
            for (int bounce = 0; bounce < bounces; bounce++) {
                for (int t = 0; t < texels; t++) {
                    Vector3 received = incoming[t] + (direct != null ? direct[t] : Vector3.zero);
                    outgoing[t] = glow[t] + Vector3.Scale(albedo[t], received);
                }
                for (int node = texels; node < data.NodeCount; node++) {
                    Vector3 sum = Vector3.zero;
                    for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                        if (data.Child(node, slot, out int child, out float share)) {
                            sum += share * outgoing[child];
                        }
                    }
                    outgoing[node] = sum;
                }
                var next = new Vector3[texels];
                for (int t = 0; t < texels; t++) {
                    Vector3 sum = Vector3.zero;
                    int slots = data.LinkSlots(t);
                    for (int k = 0; k < slots; k++) {
                        if (data.Link(t, k, out int node, out float weight, out _)) {
                            sum += weight * outgoing[node];
                        }
                    }
                    next[t] = sum;
                }
                incoming = next;
            }
            return incoming;
        }

        /// <summary>
        /// The light every node sends, from what the texels receive (<see cref="Run"/>'s result) and their emission: texels
        /// first, then the pyramid's levels.
        /// </summary>
        public static Vector3[] Senders(TexelLinkedGiData data, Vector3[] incoming) {
            int texels = data.TexelCount;
            var outgoing = new Vector3[data.NodeCount];
            for (int t = 0; t < texels; t++) {
                outgoing[t] = Unpack(data.TexelEmission, t) + Vector3.Scale(Unpack(data.TexelAlbedo, t), incoming[t]);
            }
            for (int node = texels; node < data.NodeCount; node++) {
                for (int slot = 0; slot < TexelLinkedGiData.ChildSlots; slot++) {
                    if (data.Child(node, slot, out int child, out float share)) {
                        outgoing[node] += share * outgoing[child];
                    }
                }
            }
            return outgoing;
        }

        /// <summary>
        /// A white spot light's direct light at every texel, as the runtime's DirectLight works it out: URP's falloff with
        /// distance and across the cone, the cosine at the texel, and the texel's visibility map for shadows.
        /// </summary>
        public static Vector3[] SpotLight(TexelLinkedGiData data, Vector3 position, Vector3 forward, float intensity, float range,
            float spotAngle, float innerSpotAngle) {
            float cosOuter = Mathf.Cos(Mathf.Deg2Rad * spotAngle * 0.5f);
            float cosInner = Mathf.Cos(Mathf.Deg2Rad * innerSpotAngle * 0.5f);
            float scale = 1f / Mathf.Max(0.001f, cosInner - cosOuter);
            var direct = new Vector3[data.TexelCount];
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 normal = data.TexelNormals[t];
                Vector3 toLight = position - (Vector3)data.TexelPositions[t];
                float distanceSqr = Mathf.Max(toLight.sqrMagnitude, 1e-4f);
                float distance = Mathf.Sqrt(distanceSqr);
                Vector3 direction = toLight / distance;
                float factor = distanceSqr / (range * range);
                float smooth = Mathf.Clamp01(1f - factor * factor);
                float attenuation = smooth * smooth / distanceSqr;
                float spot = Mathf.Clamp01(Vector3.Dot(-forward, direction) * scale - cosOuter * scale);
                attenuation *= spot * spot;
                float nDotL = Vector3.Dot(normal, direction);
                if (nDotL <= 0f || attenuation <= 0f) {
                    continue;
                }
                float light = intensity * nDotL * attenuation * Visibility(data, t, normal, direction, distance);
                direct[t] = new Vector3(light, light, light);
            }
            return direct;
        }

        // TexelLinkedGiUpdate.compute's Visibility for a point or spot light: the light counts in a cell of the texel's map
        // if it is nearer than the cell's nearest hit, blended over the four cells nearest its direction.
        static float Visibility(TexelLinkedGiData data, int texel, Vector3 normal, Vector3 direction, float distance) {
            const int cells = TexelLinkedGiData.VisibilityCells;
            Vector2 uv = HemiOct.Encode(direction, normal) * cells - new Vector2(0.5f, 0.5f);
            int x0 = Mathf.Clamp(Mathf.FloorToInt(uv.x), 0, cells - 2), y0 = Mathf.Clamp(Mathf.FloorToInt(uv.y), 0, cells - 2);
            float fx = Mathf.Clamp01(uv.x - x0), fy = Mathf.Clamp01(uv.y - y0);
            float visibility = 0f;
            for (int k = 0; k < 4; k++) {
                int cx = x0 + (k & 1), cy = y0 + (k >> 1);
                int index = texel * TexelLinkedGiData.CellsPerTexel + cy * cells + cx;
                uint value = (data.Visibility[index >> 1] >> ((index & 1) * 16)) & 0xFFFFu;
                float seen = distance < TexelLinkedGiData.DecodeDistance((byte)(value & 0xFFu)) ? 1f : 0f;
                visibility += ((k & 1) != 0 ? fx : 1f - fx) * ((k >> 1) != 0 ? fy : 1f - fy) * seen;
            }
            return visibility;
        }

        static Vector3 Unpack(uint[] words, int index) {
            return new Vector3(Mathf.HalfToFloat((ushort)(words[index * 2] & 0xFFFF)), Mathf.HalfToFloat((ushort)(words[index * 2] >> 16)),
                Mathf.HalfToFloat((ushort)(words[index * 2 + 1] & 0xFFFF)));
        }
    }
}
