using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.BakedGi {
    /// <summary>
    /// Where a light is and how it reaches: what a baked layer is valid for (Docs/baked-gi/design.md, Layers). A light that has
    /// moved since the bake lights the scene otherwise than its layer does, and the Inspector says so.
    /// </summary>
    public struct BakedGiPlacement {
        // A light moved when its position moves this far, in metres, or its direction or spot angles this much, in degrees.
        const float MoveThreshold = 0.01f;
        const float TurnThreshold = 0.25f;

        public LightType Type;
        public Vector3 Position;
        public Vector3 Forward;
        public float Range;
        public float SpotAngle;
        public float InnerSpotAngle;

        public static BakedGiPlacement Of(Light light) {
            Transform t = light.transform;
            return new BakedGiPlacement {
                Type = light.type, Position = t.position, Forward = t.forward, Range = light.range,
                SpotAngle = light.spotAngle, InnerSpotAngle = light.innerSpotAngle,
            };
        }

        /// <summary>Whether a light placed at <paramref name="b"/> lights the scene otherwise than at <paramref name="a"/>.</summary>
        public static bool Moved(BakedGiPlacement a, BakedGiPlacement b) =>
            a.Type != b.Type
            || (a.Type != LightType.Directional && (a.Position - b.Position).sqrMagnitude > MoveThreshold * MoveThreshold)
            || (a.Type != LightType.Point && Vector3.Angle(a.Forward, b.Forward) > TurnThreshold)
            || (a.Type != LightType.Directional && Mathf.Abs(a.Range - b.Range) > MoveThreshold)
            || (a.Type == LightType.Spot && (Mathf.Abs(a.SpotAngle - b.SpotAngle) > TurnThreshold
                || Mathf.Abs(a.InnerSpotAngle - b.InnerSpotAngle) > TurnThreshold));

        /// <summary>Whether a light takes part in the GI: a directional, point or spot light with an Indirect Multiplier above 0.</summary>
        public static bool InGi(Light light) =>
            light.bounceIntensity > 0f
            && (light.type == LightType.Directional || light.type == LightType.Point || light.type == LightType.Spot);

        /// <summary>
        /// What a light's layer, baked at unit strength, is multiplied by: the light's colour as URP lights a surface with it
        /// (linear, times intensity and colour temperature) times its Indirect Multiplier; zero while it is off.
        /// </summary>
        public static Vector3 Multiplier(Light light) =>
            light == null || !light.isActiveAndEnabled ? Vector3.zero : Strength(light);

        /// <summary>The same, whether the light is on or off: what the bake stores, and what a baked light gives while it is on.</summary>
        public static Vector3 Strength(Light light) {
            if (light == null || !InGi(light)) {
                return Vector3.zero;
            }
            Color colour = GraphicsSettings.lightsUseLinearIntensity
                ? light.color.linear * light.intensity
                : (light.color * light.intensity).linear;
            if (GraphicsSettings.lightsUseColorTemperature && light.useColorTemperature) {
                colour *= Mathf.CorrelatedColorTemperatureToRGB(light.colorTemperature);
            }
            colour *= light.bounceIntensity;
            return new Vector3(colour.r, colour.g, colour.b);
        }
    }
}
