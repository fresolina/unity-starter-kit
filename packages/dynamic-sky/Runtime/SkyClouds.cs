using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>The cloud layers' numbers for a frame, which the sky shader reads and <see cref="SkyClouds"/> mirrors.</summary>
    public struct SkyCloudState {
        /// <summary>Cumulus: its coverage and optical depth scale, its altitude and tile size in km, and its drift in noise tiles.</summary>
        public float Coverage, Opacity, Altitude, TileKm;
        public Vector2 Offset;
        /// <summary>
        /// The zone map: how many cumulus tiles one tile of the map covers (the map's features are that much larger than
        /// the clouds'), and its drift in map tiles.
        /// </summary>
        public float ZoneSize;
        public Vector2 ZoneOffset;
        /// <summary>Cirrus, the same, and the angle of its streaks in radians: it is rotated to run along the wind.</summary>
        public float CirrusCoverage, CirrusOpacity, CirrusAltitude, CirrusTileKm, CirrusAngle;
        public Vector2 CirrusOffset;
        public float EdgeFade;
        /// <summary>A layer the sky leaves out.</summary>
        public bool CumulusOff, CirrusOff;
    }

    /// <summary>
    /// The clouds, on the CPU: the shapes and the plane mapping of the sky shader's cloud layers (SkyRender.hlsl, change them
    /// together), so that the sun and the moon can be dimmed by the cloud that is in front of them. The sky is two layers of
    /// noise on planes above the observer, a cumulus layer and a high cirrus layer; this reads them at mip 0, the shader at
    /// the mip its screen footprint needs.
    ///
    /// The cumulus layer has two scales. A **zone map**, noise several tiles to one, says where cloud masses are: coverage
    /// sets how high the map must be for a zone, so a low coverage leaves a few separate zones in a clear sky and a high one
    /// joins them. A zone's core is solid, a big cloud, and its edge breaks up into smaller ones, as the cloud shape noise is
    /// cut by a threshold that falls from the edge to the core. The map is read at its own scale and drifts with the same wind.
    /// </summary>
    public static class SkyClouds {
        /// <summary>The cumulus density, 0 to 1, from the zone map, the shape and billow channels and the coverage.</summary>
        public static float Shape(float map, float shape, float billow, float coverage) {
            float zoneThreshold = Mathf.Lerp(0.8f, 0.22f, coverage);
            float z = Mathf.Clamp01((map - zoneThreshold) / 0.08f);
            float coreThreshold = Mathf.Lerp(0.28f, 0.12f, coverage);
            float thr = Mathf.Lerp(1.05f, coreThreshold, z);
            float d = Mathf.Clamp01((shape - thr) * 4f);
            float e = 1f - billow;
            return Mathf.Clamp01(d * 1.4f - e * 0.8f + 0.1f);
        }

        /// <summary>The cirrus density, 0 to 1.</summary>
        public static float CirrusShape(float a, float coverage) {
            return Mathf.Clamp01((a - Mathf.Lerp(0.78f, 0.38f, coverage)) * 3.5f);
        }

        /// <summary>The position on a cloud plane of a view direction, in tiles of the layer.</summary>
        public static Vector2 PlaneUv(Vector3 dir, float altitudeKm, float tileKm) {
            float k = altitudeKm / Mathf.Max(dir.y, 0.04f) / tileKm;
            return new Vector2(dir.x * k, dir.z * k);
        }

        public static Vector2 CirrusUv(Vector3 dir, in SkyCloudState s) {
            Vector2 p = PlaneUv(dir, s.CirrusAltitude, s.CirrusTileKm);
            float c = Mathf.Cos(s.CirrusAngle), sn = Mathf.Sin(s.CirrusAngle);
            return new Vector2(c * p.x + sn * p.y, -sn * p.x + c * p.y) + s.CirrusOffset;
        }

        /// <summary>The cumulus density along a direction (before its optical depth scale).</summary>
        public static float Cumulus(SkyNoise noise, Vector3 dir, in SkyCloudState s) {
            Vector2 baseUv = PlaneUv(dir, s.Altitude, s.TileKm);
            Vector2 uv = baseUv + s.Offset;
            Vector2 zone = baseUv / s.ZoneSize + s.ZoneOffset;
            float map = noise.Sample(zone.x, zone.y).x;
            Vector4 n = noise.Sample(uv.x, uv.y);
            return Shape(map, n.y, n.z, s.Coverage);
        }

        /// <summary>The cumulus and cirrus densities along a direction (before their optical depth scales).</summary>
        public static Vector2 Densities(SkyNoise noise, Vector3 dir, in SkyCloudState s) {
            Vector2 cu = CirrusUv(dir, s);
            Vector4 c = noise.Sample(cu.x, cu.y);
            return new Vector2(s.CumulusOff ? 0f : Cumulus(noise, dir, s), s.CirrusOff ? 0f : CirrusShape(c.w, s.CirrusCoverage));
        }

        /// <summary>
        /// The share of a body's light that gets through the clouds towards a direction, averaged over a few points
        /// across a disc of the sun's size (a cloud edge is soft at that scale), 1 below the horizon limit's fade.
        /// </summary>
        public static float Transmittance(SkyNoise noise, Vector3 dir, in SkyCloudState s) {
            if (dir.y <= 0f) {
                return 1f;
            }
            Vector3 right = Vector3.Cross(Vector3.up, dir);
            right = right.sqrMagnitude > 1e-6f ? right.normalized : Vector3.right;
            Vector3 up = Vector3.Cross(dir, right);
            const float radius = 0.02f;
            float sum = 0f;
            for (int i = 0; i < 5; i++) {
                Vector3 d = i == 0 ? dir : (dir + (i == 1 ? right : i == 2 ? -right : i == 3 ? up : -up) * radius).normalized;
                Vector2 dens = Densities(noise, d, s);
                sum += Mathf.Exp(-dens.x * s.Opacity) * Mathf.Exp(-dens.y * s.CirrusOpacity);
            }
            float t = sum / 5f;
            float f = Mathf.Clamp01(dir.y / s.EdgeFade);
            float fade = f * f * (3f - 2f * f);
            return Mathf.Lerp(1f, t, fade);
        }
    }
}
