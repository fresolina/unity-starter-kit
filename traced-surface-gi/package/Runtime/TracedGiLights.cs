using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi {
    /// <summary>
    /// The lights in the GI, each in a layer of its own (docs/design.md, Layers): enabled directional, point and spot
    /// lights with an Indirect Multiplier above 0, at most <see cref="MaxLights"/>. Layer 0 is the sky and emission;
    /// light layers are 1 .. MaxLights, a light keeping its layer while it exists. Each frame it packs where each light
    /// is (TracedGiUpdate.compute's _Lights), at unit strength, and its colour × intensity × Indirect Multiplier as its
    /// layer's multiplier. A light that moved beyond a threshold is reported, so its layer converges again; one that
    /// only changed colour, intensity or was switched off changes its multiplier alone.
    /// </summary>
    sealed class TracedGiLights {
        public const int MaxLights = 8;
        public const int Layers = MaxLights + 1;
        public const int VectorsPerLight = 4;
        // How often the scene is searched for lights again, in frames; a known light's own changes are read every frame.
        const int SearchInterval = 30;
        // A light moved when its position moves this far, in metres, or its direction or spot angles this much, in degrees.
        const float MoveThreshold = 0.01f;
        const float TurnThreshold = 0.25f;

        /// <summary>Where a light is and how it reaches: what moving it changes, and what a baked layer is valid for.</summary>
        public struct Placement {
            public LightType Type;
            public Vector3 Position;
            public Vector3 Forward;
            public float Range;
            public float SpotAngle;
            public float InnerSpotAngle;
        }

        readonly Light[] _layers = new Light[Layers];
        readonly Placement[] _placements = new Placement[Layers];
        readonly Vector4[] _data = new Vector4[MaxLights * VectorsPerLight];
        readonly Vector4[] _multipliers = new Vector4[Layers];
        readonly List<Light> _found = new List<Light>();
        readonly System.Func<Light, bool> _include;
        int _sinceSearch = SearchInterval;

        /// <summary>Every light in the GI, or with <paramref name="include"/> only those it accepts (a bake's static lights).</summary>
        public TracedGiLights(System.Func<Light, bool> include = null) {
            _include = include;
        }

        /// <summary>The light a layer holds (1 .. MaxLights), or null.</summary>
        public Light LightOf(int layer) => layer > 0 && layer < Layers ? _layers[layer] : null;

        /// <summary>Per light layer (1 .. MaxLights, at index layer - 1), its place: <see cref="VectorsPerLight"/> vectors.</summary>
        public Vector4[] Data => _data;
        /// <summary>Per layer, what its light at unit strength is multiplied by: layer 0 (sky and emission) is 1.</summary>
        public Vector4[] Multipliers => _multipliers;

        /// <summary>A bit per layer that holds something to trace: layer 0 always, a light layer while it has a light.</summary>
        public uint Occupied {
            get {
                uint occupied = 1u;
                for (int layer = 1; layer < Layers; layer++) {
                    if (_layers[layer] != null) {
                        occupied |= 1u << layer;
                    }
                }
                return occupied;
            }
        }

        /// <summary>
        /// Reads the lights. Returns a bit per layer whose light moved this frame: those layers keep their light and trace
        /// again from it (TracedGiRuntime cuts their history). <paramref name="fresh"/> holds the layers whose light appeared or went away:
        /// those start empty. Sets <paramref name="multipliersChanged"/> when a multiplier changed.
        /// </summary>
        public uint Update(out bool multipliersChanged, out uint fresh) {
            uint moved = 0u;
            fresh = 0u;
            multipliersChanged = false;
            if (++_sinceSearch >= SearchInterval) {
                _sinceSearch = 0;
                _found.Clear();
                _found.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude));
                foreach (Light light in _found) {
                    if (System.Array.IndexOf(_layers, light) >= 0 || !InGi(light) || (_include != null && !_include(light))) {
                        continue;
                    }
                    for (int layer = 1; layer < Layers; layer++) {
                        if (_layers[layer] == null) {
                            _layers[layer] = light;
                            _placements[layer] = Place(light);
                            fresh |= 1u << layer;
                            break;
                        }
                    }
                }
            }
            _multipliers[0] = new Vector4(1f, 1f, 1f, 0f);
            for (int layer = 1; layer < Layers; layer++) {
                Light light = _layers[layer];
                Vector4 multiplier = Vector4.zero;
                if (light == null) {
                    if (!ReferenceEquals(light, null)) {
                        _layers[layer] = null; // destroyed: its layer is free, and black
                        fresh |= 1u << layer;
                    }
                } else {
                    Placement now = Place(light);
                    if (Moved(_placements[layer], now)) {
                        _placements[layer] = now;
                        moved |= 1u << layer;
                    }
                    Pack(layer, now);
                    if (light.isActiveAndEnabled && InGi(light)) {
                        Color colour = LightColour(light) * light.bounceIntensity;
                        multiplier = new Vector4(colour.r, colour.g, colour.b, 0f);
                    }
                }
                if (multiplier != _multipliers[layer]) {
                    multipliersChanged = true;
                    _multipliers[layer] = multiplier;
                }
            }
            return moved;
        }

        /// <summary>Whether a light takes part in the GI: a directional, point or spot light with an Indirect Multiplier above 0.</summary>
        public static bool InGi(Light light) =>
            light.bounceIntensity > 0f
            && (light.type == LightType.Directional || light.type == LightType.Point || light.type == LightType.Spot);

        public static Placement Place(Light light) {
            Transform t = light.transform;
            return new Placement {
                Type = light.type, Position = t.position, Forward = t.forward, Range = light.range,
                SpotAngle = light.spotAngle, InnerSpotAngle = light.innerSpotAngle,
            };
        }

        /// <summary>Whether a light placed at <paramref name="b"/> lights the scene otherwise than at <paramref name="a"/>.</summary>
        public static bool Moved(Placement a, Placement b) =>
            a.Type != b.Type
            || (a.Type != LightType.Directional && (a.Position - b.Position).sqrMagnitude > MoveThreshold * MoveThreshold)
            || (a.Type != LightType.Point && Vector3.Angle(a.Forward, b.Forward) > TurnThreshold)
            || (a.Type != LightType.Directional && Mathf.Abs(a.Range - b.Range) > MoveThreshold)
            || (a.Type == LightType.Spot && (Mathf.Abs(a.SpotAngle - b.SpotAngle) > TurnThreshold
                || Mathf.Abs(a.InnerSpotAngle - b.InnerSpotAngle) > TurnThreshold));

        // As URP lights a surface: (towards the light, 0) for a directional light; (position, 1 or 2), (1 / range², 0, 0,
        // 0), and for a spot its direction and URP's spot attenuation's scale and offset.
        void Pack(int layer, Placement light) {
            int i = (layer - 1) * VectorsPerLight;
            if (light.Type == LightType.Directional) {
                Vector3 towards = -light.Forward;
                _data[i] = new Vector4(towards.x, towards.y, towards.z, 0f);
                _data[i + 1] = Vector4.zero;
                _data[i + 2] = Vector4.zero;
                _data[i + 3] = Vector4.zero;
                return;
            }
            float range = Mathf.Max(light.Range, 0.01f);
            _data[i] = new Vector4(light.Position.x, light.Position.y, light.Position.z, light.Type == LightType.Point ? 1f : 2f);
            _data[i + 1] = new Vector4(1f / (range * range), range, 0f, 0f);
            if (light.Type == LightType.Spot) {
                // URP's spot attenuation: (cos angle - cos outer) / (cos inner - cos outer), squared.
                float cosOuter = Mathf.Cos(Mathf.Deg2Rad * light.SpotAngle * 0.5f);
                float cosInner = Mathf.Cos(Mathf.Deg2Rad * light.InnerSpotAngle * 0.5f);
                float scale = 1f / Mathf.Max(0.001f, cosInner - cosOuter);
                Vector3 spotDirection = -light.Forward;
                _data[i + 2] = new Vector4(spotDirection.x, spotDirection.y, spotDirection.z, scale);
                _data[i + 3] = new Vector4(-cosOuter * scale, 0f, 0f, 0f);
            } else {
                _data[i + 2] = Vector4.zero;
                _data[i + 3] = Vector4.zero;
            }
        }

        /// <summary>The light's colour as URP lights a surface with it: linear, times intensity and colour temperature.</summary>
        static Color LightColour(Light light) {
            Color colour = GraphicsSettings.lightsUseLinearIntensity
                ? light.color.linear * light.intensity
                : (light.color * light.intensity).linear;
            if (GraphicsSettings.lightsUseColorTemperature && light.useColorTemperature) {
                colour *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            }
            return colour;
        }
    }
}
