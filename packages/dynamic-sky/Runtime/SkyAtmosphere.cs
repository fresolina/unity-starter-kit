using System;
using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The air the sky is looked through, after Hillaire (2020): Rayleigh scattering, Mie scattering and absorption by
    /// aerosols, and ozone absorption, in kilometres. Its constants are Earth's. The look-up tables (SkyLuts) are
    /// built from it and cached until <see cref="Signature"/> changes; the same medium is integrated on the CPU for the
    /// colour of the sun's and the moon's light.
    /// </summary>
    [Serializable]
    public struct SkyAtmosphere {
        public const float PlanetRadius = 6360f;
        public const float TopRadius = 6460f;
        public const float RayleighScaleHeight = 8f;
        public const float MieScaleHeight = 1.2f;
        public static readonly Vector3 RayleighScattering = new Vector3(0.005802f, 0.013558f, 0.0331f);
        public const float MieScattering = 0.003996f;
        public const float MieAbsorption = 0.00444f;
        public static readonly Vector3 OzoneAbsorption = new Vector3(0.00065f, 0.001881f, 0.000085f);
        public const float OzoneCentre = 25f;
        public const float OzoneHalfWidth = 15f;

        [Min(0f), Tooltip("Aerosols (haze, dust, fog) relative to a clear day: 1 is clear air with a little haze, 0 none, " +
            "above 3 a thick haze. Changing it rebuilds the look-up tables.")]
        public float Haze;
        [Min(0.1f), Tooltip("Air density relative to the standard atmosphere: more makes the sky bluer and sunsets redder.")]
        public float AirDensity;
        [Min(0f), Tooltip("Ozone relative to the standard atmosphere: it gives the blue of the twilight sky.")]
        public float Ozone;
        [Range(0f, 0.95f), Tooltip("How forward the aerosols scatter: the size of the glow round the sun.")]
        public float MieAnisotropy;
        [Range(0f, 1f), Tooltip("The ground's albedo: the sky below the horizon, and the light bounced into the air.")]
        public float GroundAlbedo;
        [Range(0f, 8f), Tooltip("The observer's height above the ground in kilometres. The tables are built for one height.")]
        public float ObserverAltitude;

        public static SkyAtmosphere Default => new SkyAtmosphere {
            Haze = 1f, AirDensity = 1f, Ozone = 1f, MieAnisotropy = 0.8f, GroundAlbedo = 0.3f, ObserverAltitude = 0.05f,
        };

        public float ObserverRadius => PlanetRadius + ObserverAltitude;

        /// <summary>
        /// A hash of what the tables depend on, with the haze rounded to 2 % so that a slowly changing weather rebuilds
        /// them in steps, not every frame.
        /// </summary>
        public int Signature(float hazeMultiplier) {
            unchecked {
                int h = 17;
                h = h * 31 + Mathf.RoundToInt(Haze * hazeMultiplier * 50f);
                h = h * 31 + Mathf.RoundToInt(AirDensity * 100f);
                h = h * 31 + Mathf.RoundToInt(Ozone * 100f);
                h = h * 31 + Mathf.RoundToInt(MieAnisotropy * 100f);
                h = h * 31 + Mathf.RoundToInt(GroundAlbedo * 100f);
                h = h * 31 + Mathf.RoundToInt(ObserverAltitude * 100f);
                return h;
            }
        }

        /// <summary>Extinction per kilometre at a distance from the planet's centre, for a haze multiplier.</summary>
        public Vector3 Extinction(float radius, float hazeMultiplier) {
            float h = Mathf.Max(radius - PlanetRadius, 0f);
            float dR = Mathf.Exp(-h / RayleighScaleHeight) * AirDensity;
            float dM = Mathf.Exp(-h / MieScaleHeight) * Haze * hazeMultiplier;
            float dO = Mathf.Max(0f, 1f - Mathf.Abs(h - OzoneCentre) / OzoneHalfWidth) * Ozone;
            return RayleighScattering * dR + Vector3.one * (dM * (MieScattering + MieAbsorption)) + OzoneAbsorption * dO;
        }

        /// <summary>
        /// The share of light that reaches the observer from a body at the given sine of its elevation, per colour; zero
        /// if the planet is in the way. Integrated as the shader's transmittance table is: 64 steps along the ray, closer
        /// together near the observer.
        /// </summary>
        public Vector3 Transmittance(float sinElevation, float hazeMultiplier = 1f) {
            float r0 = ObserverRadius;
            float cosE = Mathf.Sqrt(Mathf.Max(0f, 1f - sinElevation * sinElevation));
            // Ray from (0, r0) in direction (cosE, sinE) in the plane; sphere hits by the quadratic.
            float b = r0 * sinElevation;
            float discPlanet = b * b - (r0 * r0 - PlanetRadius * PlanetRadius);
            if (discPlanet >= 0f && -b - Mathf.Sqrt(discPlanet) > 0f) {
                return Vector3.zero;
            }
            float discTop = b * b - (r0 * r0 - TopRadius * TopRadius);
            float tMax = -b + Mathf.Sqrt(Mathf.Max(discTop, 0f));
            const int steps = 64;
            Vector3 optical = Vector3.zero;
            for (int i = 0; i < steps; i++) {
                float u0 = (float)i / steps, u1 = (float)(i + 1) / steps;
                float s0 = tMax * u0 * u0, s1 = tMax * u1 * u1;
                float s = 0.5f * (s0 + s1);
                float x = cosE * s, y = r0 + sinElevation * s;
                optical += Extinction(Mathf.Sqrt(x * x + y * y), hazeMultiplier) * (s1 - s0);
            }
            return new Vector3(Mathf.Exp(-optical.x), Mathf.Exp(-optical.y), Mathf.Exp(-optical.z));
        }

        /// <summary>Sets the global shader values the tables' passes and the sky read.</summary>
        internal void Apply(float hazeMultiplier) {
            Shader.SetGlobalVector(Ids.Planet, new Vector4(PlanetRadius, TopRadius, ObserverRadius, MieAnisotropy));
            Shader.SetGlobalVector(Ids.Rayleigh, new Vector4(RayleighScattering.x * AirDensity, RayleighScattering.y * AirDensity,
                RayleighScattering.z * AirDensity, RayleighScaleHeight));
            Shader.SetGlobalVector(Ids.Mie, new Vector4(MieScattering * Haze * hazeMultiplier, MieAbsorption * Haze * hazeMultiplier,
                OzoneCentre, OzoneHalfWidth));
            Shader.SetGlobalVector(Ids.Ozone, new Vector4(OzoneAbsorption.x * Ozone, OzoneAbsorption.y * Ozone,
                OzoneAbsorption.z * Ozone, MieScaleHeight));
            Shader.SetGlobalFloat(Ids.GroundAlbedo, GroundAlbedo);
        }

        static class Ids {
            public static readonly int Planet = Shader.PropertyToID("_DSky_Planet");
            public static readonly int Rayleigh = Shader.PropertyToID("_DSky_Rayleigh");
            public static readonly int Mie = Shader.PropertyToID("_DSky_Mie");
            public static readonly int Ozone = Shader.PropertyToID("_DSky_Ozone");
            public static readonly int GroundAlbedo = Shader.PropertyToID("_DSky_GroundAlbedo");
        }
    }
}
