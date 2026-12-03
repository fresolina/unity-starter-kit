using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// The shader values the sky's air and clouds are drawn from, as they were at one moment. A cache that is drawn over
    /// several frames draws all of itself from one, so that its parts agree.
    /// </summary>
    struct SkySnapshot {
        static readonly int[] s_ids = {
            Shader.PropertyToID("_DSky_Sun"), Shader.PropertyToID("_DSky_SunE"), Shader.PropertyToID("_DSky_Moon"),
            Shader.PropertyToID("_DSky_MoonE"), Shader.PropertyToID("_DSky_Flags"), Shader.PropertyToID("_DSky_NightSky"),
            Shader.PropertyToID("_DSky_Cloud0"), Shader.PropertyToID("_DSky_Cloud1"), Shader.PropertyToID("_DSky_CloudWind"),
            Shader.PropertyToID("_DSky_CloudZone"), Shader.PropertyToID("_DSky_CloudLight"), Shader.PropertyToID("_DSky_Ground"),
            Shader.PropertyToID("_DSky_LayersOff"),
        };

        Vector4 _sun, _sunE, _moon, _moonE, _flags, _night, _cloud0, _cloud1, _wind, _zone, _light, _ground, _off;
        int _noise, _air;

        /// <summary>The values as they are now; noise and air say which noise texture and which atmosphere tables they go with.</summary>
        public static SkySnapshot Capture(int noise, int air) {
            var s = new SkySnapshot { _noise = noise, _air = air };
            s._sun = Shader.GetGlobalVector(s_ids[0]);
            s._sunE = Shader.GetGlobalVector(s_ids[1]);
            s._moon = Shader.GetGlobalVector(s_ids[2]);
            s._moonE = Shader.GetGlobalVector(s_ids[3]);
            s._flags = Shader.GetGlobalVector(s_ids[4]);
            s._night = Shader.GetGlobalVector(s_ids[5]);
            s._cloud0 = Shader.GetGlobalVector(s_ids[6]);
            s._cloud1 = Shader.GetGlobalVector(s_ids[7]);
            s._wind = Shader.GetGlobalVector(s_ids[8]);
            s._zone = Shader.GetGlobalVector(s_ids[9]);
            s._light = Shader.GetGlobalVector(s_ids[10]);
            s._ground = Shader.GetGlobalVector(s_ids[11]);
            s._off = Shader.GetGlobalVector(s_ids[12]);
            return s;
        }

        /// <summary>Gives a material these values, which it then draws with whatever the globals have become.</summary>
        public void ApplyTo(Material material) {
            material.SetVector(s_ids[0], _sun);
            material.SetVector(s_ids[1], _sunE);
            material.SetVector(s_ids[2], _moon);
            material.SetVector(s_ids[3], _moonE);
            material.SetVector(s_ids[4], _flags);
            material.SetVector(s_ids[5], _night);
            material.SetVector(s_ids[6], _cloud0);
            material.SetVector(s_ids[7], _cloud1);
            material.SetVector(s_ids[8], _wind);
            material.SetVector(s_ids[9], _zone);
            material.SetVector(s_ids[10], _light);
            material.SetVector(s_ids[11], _ground);
            material.SetVector(s_ids[12], _off);
        }

        /// <summary>Whether a sky drawn from this would be the same as one drawn from the other.</summary>
        public bool Same(in SkySnapshot o) =>
            _noise == o._noise && _air == o._air && Equal(_sun, o._sun) && Equal(_sunE, o._sunE) && Equal(_moon, o._moon)
            && Equal(_moonE, o._moonE) && Equal(_flags, o._flags) && Equal(_night, o._night) && Equal(_cloud0, o._cloud0)
            && Equal(_cloud1, o._cloud1) && Equal(_wind, o._wind) && Equal(_zone, o._zone) && Equal(_light, o._light)
            && Equal(_ground, o._ground) && Equal(_off, o._off);

        // Exactly: Vector4's == lets small differences pass, and a night's values are small.
        static bool Equal(Vector4 a, Vector4 b) => a.x == b.x && a.y == b.y && a.z == b.z && a.w == b.w;

        /// <summary>
        /// Whether the sky has changed so far from this that showing it any longer would be wrong: the time or the weather
        /// set by hand, another seed, or clouds that have moved farther than taking their movement out can follow. Passing
        /// time stays far below it.
        /// </summary>
        public bool JumpedTo(in SkySnapshot now) {
            Vector4 shift = ShiftTo(now);
            return _noise != now._noise
                || Turned(_sun, now._sun, 5f) || (now._moonE.x > 0f && Turned(_moon, now._moon, 5f))
                || Off(_sunE.x, now._sunE.x) || Off(_moonE.x, now._moonE.x)
                || !Equal(_off, now._off) || _flags.x != now._flags.x || _flags.y != now._flags.y || _flags.w != now._flags.w
                || (Vector3)_night != (Vector3)now._night
                || Off(_cloud0.x, now._cloud0.x) || Far(_cloud0.y, now._cloud0.y, 0.05f) || Far(_cloud0.z, now._cloud0.z, 0.5f) || Off(_cloud0.w, now._cloud0.w)
                || Off(_cloud1.x, now._cloud1.x) || Far(_cloud1.y, now._cloud1.y, 0.05f) || Off(_cloud1.w, now._cloud1.w)
                || Off(_zone.x, now._zone.x) || Far(_light.y, now._light.y, 0.02f) || Far(_light.z, now._light.z, 0.05f) || Far(_light.w, now._light.w, 0.05f)
                || new Vector2(shift.x, shift.y).sqrMagnitude > MaxShift * MaxShift
                || new Vector2(shift.z, shift.w).sqrMagnitude > MaxShift * MaxShift;
        }

        // About three degrees overhead.
        const float MaxShift = 0.05f;

        /// <summary>How far the sun has moved from this, in degrees.</summary>
        public float SunMovedTo(in SkySnapshot now) => Vector3.Angle(_sun, now._sun);

        static bool Turned(Vector4 a, Vector4 b, float degrees) => Vector3.Angle(a, b) > degrees;

        static bool Off(float a, float b) => Mathf.Abs(a - b) > 0.05f * Mathf.Max(Mathf.Abs(a), Mathf.Abs(b));

        static bool Far(float a, float b, float by) => Mathf.Abs(a - b) > by;

        /// <summary>
        /// How the clouds have moved from this to now, as the shift of a direction per unit of its height (SkyCacheSample.hlsl):
        /// xy the cumulus layer, zw the cirrus layer.
        /// </summary>
        public Vector4 ShiftTo(in SkySnapshot now) {
            // The layer's drift is in noise tiles, wrapped at 1024.
            Vector2 low = Wrapped(now._wind.x - _wind.x, now._wind.y - _wind.y) / (now._cloud0.x * now._cloud0.w);
            Vector2 high = Wrapped(now._wind.z - _wind.z, now._wind.w - _wind.w) / (now._cloud1.x * now._cloud1.w);
            // The cirrus' drift is along its streaks, which are turned to the wind.
            float cos = Mathf.Cos(now._light.y), sin = Mathf.Sin(now._light.y);
            return new Vector4(low.x, low.y, cos * high.x - sin * high.y, sin * high.x + cos * high.y);
        }

        static Vector2 Wrapped(float x, float y) => new Vector2(x - 1024f * Mathf.Round(x / 1024f), y - 1024f * Mathf.Round(y / 1024f));

        /// <summary>What light is multiplied by to be stored in half floats: a day's clouds overflow them, a night's fall below them.</summary>
        public float StorageScale => _sun.y > 0f ? 1f / 16f : _sun.y > -0.12f ? 1f : 64f;
    }
}
