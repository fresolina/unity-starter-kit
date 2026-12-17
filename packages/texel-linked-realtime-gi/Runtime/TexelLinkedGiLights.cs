using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The lights whose light bounces: enabled directional, point and spot lights with an Indirect Multiplier above 0,
    /// at most <see cref="MaxLights"/>, packed for TexelLinkedGiUpdate.compute's _Lights as URP lights a surface with them.
    /// </summary>
    sealed class TexelLinkedGiLights {
        public const int MaxLights = 8;
        public const int VectorsPerLight = 4;
        // How often the scene is searched for lights again, in updates; a light's own changes are read every update.
        const int SearchInterval = 30;

        readonly List<Light> _lights = new List<Light>();
        readonly Vector4[] _data = new Vector4[MaxLights * VectorsPerLight];
        int _sinceSearch = SearchInterval;

        public Vector4[] Data => _data;

        /// <summary>Packs the lights into <see cref="Data"/> and returns how many there are.</summary>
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
                Pack(light, count++);
            }
            return count;
        }

        void Pack(Light light, int index) {
            Color colour = LightColour(light) * light.bounceIntensity;
            Transform t = light.transform;
            int i = index * VectorsPerLight;
            if (light.type == LightType.Directional) {
                Vector3 towards = -t.forward;
                _data[i] = new Vector4(towards.x, towards.y, towards.z, 0f);
                _data[i + 1] = new Vector4(colour.r, colour.g, colour.b, 0f);
                _data[i + 2] = Vector4.zero;
                _data[i + 3] = Vector4.zero;
                return;
            }
            Vector3 position = t.position;
            float range = Mathf.Max(light.range, 0.01f);
            _data[i] = new Vector4(position.x, position.y, position.z, light.type == LightType.Point ? 1f : 2f);
            _data[i + 1] = new Vector4(colour.r, colour.g, colour.b, 1f / (range * range));
            if (light.type == LightType.Spot) {
                // URP's spot attenuation: (cos angle - cos outer) / (cos inner - cos outer), squared.
                float cosOuter = Mathf.Cos(Mathf.Deg2Rad * light.spotAngle * 0.5f);
                float cosInner = Mathf.Cos(Mathf.Deg2Rad * light.innerSpotAngle * 0.5f);
                float scale = 1f / Mathf.Max(0.001f, cosInner - cosOuter);
                Vector3 spotDirection = -t.forward;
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
