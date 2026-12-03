using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>Where the sun and the moon are, and how the stars turn, at a time and a place.</summary>
    public struct SkyBodies {
        /// <summary>Unit vectors to the sun and the moon in world space: x east, y up, z north.</summary>
        public Vector3 SunDirection;
        public Vector3 MoonDirection;
        /// <summary>The share of the moon's disc that is lit, 0 (new) to 1 (full).</summary>
        public float MoonIllumination;
        /// <summary>The moon's age in days since the new moon, 0 to the synodic month.</summary>
        public float MoonAge;
        /// <summary>
        /// Rotates a direction in the equatorial frame (x to the vernal equinox, z to the north celestial pole) into the
        /// world. The sky's drawn stars do not use it: they stand still.
        /// </summary>
        public Matrix4x4 EquatorialToWorld;
    }

    /// <summary>
    /// The sky's astronomy, simplified but right in its geometry: the sun on the ecliptic through the year, the moon on
    /// an orbit 5 degrees inclined to it going round once in a synodic month, and the turn of the celestial sphere with
    /// the hour. World axes are x east, y up, z north, so a sun at noon in the northern hemisphere is at negative z.
    /// A pure function of its arguments.
    /// </summary>
    public static class SkyCalendar {
        public const float SynodicMonth = 29.530588f;
        const float Obliquity = 23.4393f * Mathf.Deg2Rad;
        const float MoonInclination = 5.145f * Mathf.Deg2Rad;
        const float MoonNode = 125f * Mathf.Deg2Rad;
        // The day of the year (1 = January 1) on which the sun is at the vernal equinox.
        const float EquinoxDay = 79.5f;

        /// <param name="dayOfYear">1 for January 1; the fraction is ignored (the hour carries it).</param>
        /// <param name="hours">Local solar time in hours: 12 is noon, the sun due south at its highest.</param>
        /// <param name="latitudeDegrees">North positive.</param>
        /// <param name="moonAgeAtDayZero">The moon's age in days at the start of the year; it ages a day per day.</param>
        public static SkyBodies Compute(double dayOfYear, double hours, float latitudeDegrees, float moonAgeAtDayZero) {
            double day = System.Math.Floor(dayOfYear);
            double total = day + hours / 24.0;
            float lambdaSun = Mathf.Repeat((float)(2.0 * System.Math.PI * (day - EquinoxDay) / 365.25), 2f * Mathf.PI);

            float age = Mathf.Repeat((float)((moonAgeAtDayZero + total) % SynodicMonth), SynodicMonth);
            float elongation = 2f * Mathf.PI * age / SynodicMonth;
            float lambdaMoon = lambdaSun + elongation;
            float betaMoon = MoonInclination * Mathf.Sin(lambdaMoon - MoonNode);

            Vector3 sunEq = EclipticToEquatorial(lambdaSun, 0f);
            Vector3 moonEq = EclipticToEquatorial(lambdaMoon, betaMoon);

            // Local sidereal angle: the hour angle of the sun plus the sun's right ascension.
            float rightAscension = Mathf.Atan2(sunEq.y, sunEq.x);
            float lst = (float)((hours - 12.0) * 15.0 * Mathf.Deg2Rad) + rightAscension;

            Matrix4x4 m = EquatorialMatrix(lst, latitudeDegrees * Mathf.Deg2Rad);
            var bodies = new SkyBodies {
                SunDirection = m.MultiplyVector(sunEq).normalized,
                MoonDirection = m.MultiplyVector(moonEq).normalized,
                MoonAge = age,
                EquatorialToWorld = m,
            };
            bodies.MoonIllumination = 0.5f * (1f - Vector3.Dot(bodies.SunDirection, bodies.MoonDirection));
            return bodies;
        }

        static Vector3 EclipticToEquatorial(float lambda, float beta) {
            float cb = Mathf.Cos(beta);
            float x = Mathf.Cos(lambda) * cb;
            float y = Mathf.Cos(Obliquity) * Mathf.Sin(lambda) * cb - Mathf.Sin(Obliquity) * Mathf.Sin(beta);
            float z = Mathf.Sin(Obliquity) * Mathf.Sin(lambda) * cb + Mathf.Cos(Obliquity) * Mathf.Sin(beta);
            return new Vector3(x, y, z);
        }

        // world.x (east)  = -sin L * cx + cos L * cy
        // world.y (up)    = cos phi * (cos L * cx + sin L * cy) + sin phi * cz
        // world.z (north) = -sin phi * (cos L * cx + sin L * cy) + cos phi * cz
        static Matrix4x4 EquatorialMatrix(float lst, float latitude) {
            float sl = Mathf.Sin(lst), cl = Mathf.Cos(lst), sp = Mathf.Sin(latitude), cp = Mathf.Cos(latitude);
            var m = Matrix4x4.identity;
            m.SetRow(0, new Vector4(-sl, cl, 0f, 0f));
            m.SetRow(1, new Vector4(cp * cl, cp * sl, sp, 0f));
            m.SetRow(2, new Vector4(-sp * cl, -sp * sl, cp, 0f));
            return m;
        }

        /// <summary>The elevation of a direction above the horizon, in degrees.</summary>
        public static float Elevation(Vector3 direction) => Mathf.Asin(Mathf.Clamp(direction.y, -1f, 1f)) * Mathf.Rad2Deg;

        /// <summary>The compass bearing of a direction in degrees, 0 north, 90 east.</summary>
        public static float Azimuth(Vector3 direction) => Mathf.Repeat(Mathf.Atan2(direction.x, direction.z) * Mathf.Rad2Deg, 360f);
    }
}
