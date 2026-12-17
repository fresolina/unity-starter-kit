using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The lights whose light bounces, each a layer of the runtime (Docs/texel-linked-realtime-gi/design.md, Layers): enabled
    /// directional, point and spot lights with an Indirect Multiplier above 0, not marked constant. Switching, dimming,
    /// recolouring and flickering a light change only its layer's multiplier, a switch fading over <see cref="SwitchFade"/>;
    /// a light that moves is drawn again and its layer worked on, the sun cross-faded from its old layer to its new one.
    /// Emission groups' scales set their layers. Cookies are ignored.
    /// </summary>
    sealed class TexelLinkedGiLights {
        // How often the scene is searched for lights again, in updates; a light's own changes are read every update.
        const int SearchInterval = 30;
        // A light has moved when its position moved by this much, in metres, or it turned by SunStep degrees.
        const float MoveDistance = 0.01f;
        /// <summary>A directional light is drawn again when it turned by this much, in degrees: two minutes of a real day.</summary>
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

        // A light and its layer: its switch fade, and the sun's old layer while the new one settles.
        sealed class Tracked {
            public Light Light;
            public TexelLinkedGiLayer Layer;
            public TexelLinkedGiLayer Old;
            public Source Drawn;
            public Color Colour;
            public float Fade;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly Light[] _baked;
        readonly TexelLinkedGiEmission[] _groups;
        readonly List<Light> _found = new List<Light>();
        readonly List<Tracked> _tracked = new List<Tracked>();
        int _sinceSearch = SearchInterval;

        /// <param name="baked">The volume's lights whose layers the bake settled, in the order of the data's.</param>
        /// <param name="groups">The volume's emission groups, group 1 first.</param>
        public TexelLinkedGiLights(TexelLinkedGiRuntime runtime, Light[] baked, TexelLinkedGiEmission[] groups) {
            _runtime = runtime;
            _baked = baked ?? System.Array.Empty<Light>();
            _groups = groups ?? System.Array.Empty<TexelLinkedGiEmission>();
        }

        /// <summary>Seconds a switched light takes to fade in or out (Docs/texel-linked-realtime-gi/design.md, Layers).</summary>
        public float SwitchFade { get; set; } = 0.15f;

        /// <summary>The lights with a layer.</summary>
        public int Count => _tracked.Count;

        /// <summary>A light's layer, if it has one: for tests.</summary>
        public TexelLinkedGiLayer LayerOf(Light light) {
            foreach (Tracked tracked in _tracked) {
                if (tracked.Light == light) {
                    return tracked.Layer;
                }
            }
            return null;
        }

        /// <summary>
        /// Reads the lights and emission groups into the runtime's layers: their multipliers, and their layers drawn again
        /// where they moved. <paramref name="deltaTime"/> moves the switch fades and is the time since the last update.
        /// </summary>
        public void Update(float deltaTime) {
            if (++_sinceSearch >= SearchInterval) {
                _sinceSearch = 0;
                Search();
            }
            float step = SwitchFade > 0f ? deltaTime / SwitchFade : 1f;
            for (int i = _tracked.Count - 1; i >= 0; i--) {
                Tracked tracked = _tracked[i];
                Light light = tracked.Light;
                bool on = light != null && Lights(light);
                if (on) {
                    Source source = Read(light);
                    tracked.Colour = source.Colour;
                    if (source.MovedFrom(tracked.Drawn)) {
                        Move(tracked, source);
                    }
                }
                float fade = Mathf.MoveTowards(tracked.Fade, on ? 1f : 0f, step);
                bool faded = fade != tracked.Fade && (fade == 0f || fade == 1f);
                tracked.Fade = fade;
                if (light == null && fade == 0f) {
                    _runtime.RemoveLayer(tracked.Layer);
                    _runtime.RemoveLayer(tracked.Old);
                    _tracked.RemoveAt(i);
                    continue;
                }
                Vector3 multiplier = new Vector3(tracked.Colour.r, tracked.Colour.g, tracked.Colour.b) * fade;
                if (tracked.Old != null) {
                    // The sun's new layer fades in as it settles, from its old one.
                    if (tracked.Layer.Settled) {
                        _runtime.RemoveLayer(tracked.Old);
                        tracked.Old = null;
                        _runtime.SetMultiplier(tracked.Layer, multiplier, true);
                    } else {
                        float share = Mathf.Clamp01((float)tracked.Layer.BouncesDone / Mathf.Max(_runtime.SettleBounces, 1));
                        _runtime.SetMultiplier(tracked.Old, multiplier * (1f - share), true);
                        _runtime.SetMultiplier(tracked.Layer, multiplier * share, true);
                    }
                } else {
                    _runtime.SetMultiplier(tracked.Layer, multiplier, faded);
                }
            }
            TexelLinkedGiLayer[] emission = _runtime.EmissionLayers;
            for (int g = 0; g < _groups.Length && g + 1 < emission.Length; g++) {
                if (emission[g + 1] != null) {
                    float scale = _groups[g] != null && _groups[g].isActiveAndEnabled ? _groups[g].Scale : 0f;
                    _runtime.SetMultiplier(emission[g + 1], Vector3.one * scale);
                }
            }
        }

        // A light that moved: drawn again from where it is. The sun keeps its old layer until the new one settles.
        void Move(Tracked tracked, Source source) {
            if (source.Kind == Kind.Directional && tracked.Old == null && tracked.Layer.Settled) {
                tracked.Old = tracked.Layer;
                tracked.Layer = _runtime.AddLight(source);
            } else {
                _runtime.MoveLight(tracked.Layer, source);
            }
            tracked.Drawn = source;
        }

        // Finds the lights, and gives each new one a layer: its baked one where the bake settled it from where it still is.
        void Search() {
            _found.Clear();
            _found.AddRange(Object.FindObjectsByType<Light>(FindObjectsInactive.Include));
            foreach (Light light in _found) {
                if (light == null || Tracks(light) || !Bounces(light)) {
                    continue;
                }
                if (light.TryGetComponent(out TexelLinkedGiLight settings) && settings.Constant && ConstantBaked) {
                    continue; // in the constant layer
                }
                Source source = Read(light);
                var tracked = new Tracked { Light = light, Colour = source.Colour, Fade = Lights(light) ? 1f : 0f, Drawn = source };
                int baked = System.Array.IndexOf(_baked, light);
                TexelLinkedGiLayer layer = baked >= 0 && baked < _runtime.BakedLightLayers.Length ? _runtime.BakedLightLayers[baked] : null;
                if (layer != null && layer.Index >= 0 && !Claimed(layer)) {
                    tracked.Layer = layer;
                    tracked.Drawn = layer.Lights[0];
                    if (source.MovedFrom(tracked.Drawn)) {
                        _runtime.MoveLight(layer, source);
                        tracked.Drawn = source;
                    }
                } else {
                    tracked.Layer = _runtime.AddLight(source);
                }
                _tracked.Add(tracked);
            }
        }

        // Constant lights are in the constant layer, if the bake settled it; else each has a layer of its own.
        bool ConstantBaked => _runtime.EmissionLayers.Length > 0 && _runtime.EmissionLayers[0] != null && _runtime.EmissionLayers[0].Baked;

        bool Tracks(Light light) {
            foreach (Tracked tracked in _tracked) {
                if (tracked.Light == light) {
                    return true;
                }
            }
            return false;
        }

        bool Claimed(TexelLinkedGiLayer layer) {
            foreach (Tracked tracked in _tracked) {
                if (tracked.Layer == layer || tracked.Old == layer) {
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

        /// <summary>A light as the injection draws it, in its colour.</summary>
        public static Source Read(Light light) {
            Transform t = light.transform;
            Color colour = LightColour(light) * light.bounceIntensity;
            return light.type switch {
                LightType.Directional => Source.Directional(t.forward, colour),
                LightType.Spot => Source.Spot(t.position, t.forward, colour, light.range, light.spotAngle, light.innerSpotAngle),
                _ => Source.Point(t.position, colour, light.range),
            };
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
