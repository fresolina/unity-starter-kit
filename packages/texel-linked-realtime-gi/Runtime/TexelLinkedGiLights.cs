using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The lights whose light bounces: enabled directional, point and spot lights with an Indirect Multiplier above 0, at
    /// most <see cref="MaxLights"/>, as the injection draws them (TexelLinkedGiRuntime.RecordInjection). Cookies are ignored.
    /// </summary>
    sealed class TexelLinkedGiLights {
        public const int MaxLights = 8;
        // How often the scene is searched for lights again, in updates; a light's own changes are read every update.
        const int SearchInterval = 30;

        public enum Kind {
            Directional,
            Point,
            Spot,
        }

        /// <summary>A light as the injection draws it.</summary>
        public struct Source {
            public Kind Kind;
            public Vector3 Position;
            /// <summary>Where it shines: a spot light's axis, a directional light's direction.</summary>
            public Vector3 Forward;
            /// <summary>Its colour as URP lights a surface with it, linear, times intensity and the Indirect Multiplier.</summary>
            public Color Colour;
            public float Range;
            /// <summary>A spot light's outer and inner cone angles, in degrees.</summary>
            public float SpotAngle;
            public float InnerSpotAngle;

            public static Source Point(Vector3 position, Color colour, float range) =>
                new Source { Kind = Kind.Point, Position = position, Forward = Vector3.forward, Colour = colour, Range = range };

            public static Source Spot(Vector3 position, Vector3 forward, Color colour, float range, float angle, float innerAngle) =>
                new Source {
                    Kind = Kind.Spot, Position = position, Forward = forward.normalized, Colour = colour, Range = range, SpotAngle = angle,
                    InnerSpotAngle = innerAngle,
                };

            public static Source Directional(Vector3 forward, Color colour) =>
                new Source { Kind = Kind.Directional, Forward = forward.normalized, Colour = colour };
        }

        readonly List<Light> _lights = new List<Light>();
        readonly Source[] _sources = new Source[MaxLights];
        int _sinceSearch = SearchInterval;

        public Source[] Sources => _sources;

        /// <summary>Reads the lights into <see cref="Sources"/> and returns how many there are.</summary>
        public int Update() {
            if (++_sinceSearch >= SearchInterval) {
                _sinceSearch = 0;
                _lights.Clear();
                _lights.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude));
            }
            int count = 0;
            foreach (Light light in _lights) {
                if (count == MaxLights) {
                    break;
                }
                if (light == null || !light.isActiveAndEnabled || light.bounceIntensity <= 0f || light.intensity <= 0f
                    || (light.type != LightType.Directional && light.type != LightType.Point && light.type != LightType.Spot)) {
                    continue;
                }
                Transform t = light.transform;
                Color colour = LightColour(light) * light.bounceIntensity;
                _sources[count++] = light.type switch {
                    LightType.Directional => Source.Directional(t.forward, colour),
                    LightType.Spot => Source.Spot(t.position, t.forward, colour, light.range, light.spotAngle, light.innerSpotAngle),
                    _ => Source.Point(t.position, colour, light.range),
                };
            }
            return count;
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
