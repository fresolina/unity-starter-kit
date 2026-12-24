using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The lights whose light bounces (Docs/texel-linked-realtime-gi/design.md, Direct light): enabled directional, point and
    /// spot lights with an Indirect Multiplier above 0. Each is drawn once and kept; it is drawn again only when it moves, and
    /// switching, dimming, recolouring or flickering it changes only the colour it is summed in. Emission groups' scales are
    /// read too. Cookies are ignored.
    /// </summary>
    sealed class TexelLinkedGiLights {
        // How often the scene is searched for lights again, in updates; a light's own changes are read every update.
        const int SearchInterval = 30;
        // A light has moved when its position moved by this much, in metres, or it turned by SunStep degrees.
        const float MoveDistance = 0.01f;
        /// <summary>
        /// A directional light or a spot is drawn again when it turned by this much, in degrees; but for a sun on its way
        /// (<see cref="TexelLinkedGiTurning"/>).
        /// </summary>
        public const float SunStep = 0.5f;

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

            /// <summary>Whether its light falls elsewhere than <paramref name="drawn"/>'s: it moved, turned, or changed its range or cone.</summary>
            public bool MovedFrom(Source drawn) {
                if (Kind != drawn.Kind) {
                    return true;
                }
                if (Kind != Kind.Point && Vector3.Angle(Forward, drawn.Forward) > SunStep) {
                    return true;
                }
                if (Kind == Kind.Directional) {
                    return false;
                }
                return (Position - drawn.Position).sqrMagnitude > MoveDistance * MoveDistance
                    || Mathf.Abs(Range - drawn.Range) > 0.01f * Mathf.Max(drawn.Range, 0.01f)
                    || (Kind == Kind.Spot && (Mathf.Abs(SpotAngle - drawn.SpotAngle) > 0.1f || Mathf.Abs(InnerSpotAngle - drawn.InnerSpotAngle) > 0.1f));
            }
        }

        // A light and what the runtime keeps of it.
        sealed class Tracked {
            public Light Light;
            /// <summary>What holds its bounce steady, or null.</summary>
            public TexelLinkedGiSteadyLight Steady;
            public TexelLinkedGiRuntime.DrawnLight Drawn;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiEmission[] _groups;
        readonly List<Light> _found = new List<Light>();
        readonly List<Tracked> _tracked = new List<Tracked>();
        int _sinceSearch = SearchInterval;

        /// <param name="groups">The volume's emission groups, group 1 first.</param>
        public TexelLinkedGiLights(TexelLinkedGiRuntime runtime, TexelLinkedGiEmission[] groups) {
            _runtime = runtime;
            _groups = groups ?? System.Array.Empty<TexelLinkedGiEmission>();
        }

        /// <summary>The lights the runtime keeps.</summary>
        public int Count => _tracked.Count;

        /// <summary>
        /// Reads the lights and emission groups into the runtime: a light that moved is drawn again, and a switch, a dimming or
        /// a new colour changes only the colour its kept light is summed in. Either way the bounce follows over the next updates.
        /// </summary>
        /// <param name="slowly">
        /// Whether directional lights turn and change as a sun does, so that their bounce glides with them. Not where no frames pass, as in Edit mode.
        /// </param>
        public void Update(bool slowly = false) {
            if (++_sinceSearch >= SearchInterval) {
                _sinceSearch = 0;
                Search();
            }
            for (int i = _tracked.Count - 1; i >= 0; i--) {
                Tracked tracked = _tracked[i];
                Light light = tracked.Light;
                if (light == null) {
                    _runtime.RemoveLight(tracked.Drawn);
                    _tracked.RemoveAt(i);
                    continue;
                }
                bool on = Lights(light);
                Source source = Read(light, tracked.Steady);
                bool sun = slowly && source.Kind == Kind.Directional;
                if (on && sun && tracked.Drawn.Source.Kind == Kind.Directional) {
                    _runtime.TurnLight(tracked.Drawn, source);
                } else if (on && source.MovedFrom(tracked.Drawn.Source)) {
                    _runtime.MoveLight(tracked.Drawn, source);
                }
                _runtime.SetColour(tracked.Drawn, on ? new Vector3(source.Colour.r, source.Colour.g, source.Colour.b) : Vector3.zero, sun);
            }
            for (int g = 0; g < _groups.Length; g++) {
                _runtime.SetGroupScale(g + 1, _groups[g] != null && _groups[g].isActiveAndEnabled ? _groups[g].Scale : 0f);
            }
        }

        // Finds the lights, and gives each new one to the runtime.
        void Search() {
            foreach (Tracked tracked in _tracked) {
                tracked.Steady = tracked.Light != null ? tracked.Light.GetComponent<TexelLinkedGiSteadyLight>() : null;
            }
            _found.Clear();
            _found.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Include));
            foreach (Light light in _found) {
                if (light == null || Tracks(light) || !Bounces(light)) {
                    continue;
                }
                var steady = light.GetComponent<TexelLinkedGiSteadyLight>();
                TexelLinkedGiRuntime.DrawnLight drawn = _runtime.AddLight(Read(light, steady));
                if (!Lights(light)) {
                    _runtime.SetColour(drawn, Vector3.zero);
                }
                _tracked.Add(new Tracked { Light = light, Steady = steady, Drawn = drawn });
            }
        }

        bool Tracks(Light light) {
            foreach (Tracked tracked in _tracked) {
                if (tracked.Light == light) {
                    return true;
                }
            }
            return false;
        }

        /// <summary>Whether a light can bounce at all: its type, and an Indirect Multiplier above 0.</summary>
        public static bool Bounces(Light light) =>
            light.bounceIntensity > 0f && (light.type == LightType.Directional || light.type == LightType.Point || light.type == LightType.Spot);

        // Whether it lights now: on, bright, and bouncing.
        static bool Lights(Light light) => light.isActiveAndEnabled && light.intensity > 0f && Bounces(light);

        /// <summary>A light as the injection draws it, in its colour, at the intensity of what holds it steady, if anything does.</summary>
        public static Source Read(Light light, TexelLinkedGiSteadyLight steady = null) {
            Transform t = light.transform;
            Color colour = LightColour(light, steady != null && steady.isActiveAndEnabled ? steady.Intensity : light.intensity) * light.bounceIntensity;
            return light.type switch {
                LightType.Directional => Source.Directional(t.forward, colour),
                LightType.Spot => Source.Spot(t.position, t.forward, colour, light.range, light.spotAngle, light.innerSpotAngle),
                _ => Source.Point(t.position, colour, light.range),
            };
        }

        /// <summary>The light's colour as URP lights a surface with it: linear, times intensity and colour temperature.</summary>
        static Color LightColour(Light light, float intensity) {
            Color colour = GraphicsSettings.lightsUseLinearIntensity
                ? light.color.linear * intensity
                : (light.color * intensity).linear;
            if (GraphicsSettings.lightsUseColorTemperature && light.useColorTemperature) {
                colour *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            }
            return colour;
        }
    }
}
