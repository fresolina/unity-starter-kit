// Reflection cubemap capture and filtering. Radiance is in nits.
Shader "Hidden/Acurati/DynamicSkyReflection" {
    SubShader {
        Cull Off ZWrite Off ZTest Always Blend Off

        HLSLINCLUDE
        #pragma target 3.5
        #pragma vertex Vert

        float2 _DSky_ReflectionTarget; // the target size in texels

        struct V2F {
            float4 pos : SV_Position;
        };

        V2F Vert(uint id : SV_VertexID) {
            V2F o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(uv * 2.0 - 1.0, 0.0, 1.0);
            return o;
        }
        ENDHLSL

        // 0: a face of the cubemap the reflections are filtered from: the sky without the discs, which are lights, or the
        // stars.
        Pass {
            Name "Face"

            HLSLPROGRAM
            #pragma fragment Frag
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"
            #include "SkyCubeFace.hlsl"

            float4 Frag(V2F i) : SV_Target {
                float3 dir = DSkyCubeDirection(i.pos.xy / _DSky_ReflectionTarget.xy);
                return float4(min(DSkyRadiance(dir), 65000.0), 1.0);
            }
            ENDHLSL
        }

        // 1: a face of a mip of the reflections: the source cubemap blurred as a surface of the mip's roughness blurs what
        // it reflects (GGX, importance sampled, each sample read from the source mip its share of the sphere asks for).
        Pass {
            Name "Filter"

            HLSLPROGRAM
            #pragma fragment Frag
            #include "SkyCubeFace.hlsl"

            TextureCube _DSky_Source;
            SamplerState sampler_DSkyTrilinearClamp;
            float _DSky_Roughness;
            float _DSky_SourceSize;

            float4 Frag(V2F i) : SV_Target {
                float3 n = normalize(DSkyCubeDirection(i.pos.xy / _DSky_ReflectionTarget.xy));
                if (_DSky_Roughness <= 0.0) {
                    return float4(_DSky_Source.SampleLevel(sampler_DSkyTrilinearClamp, n, 0).rgb, 1.0);
                }
                float3 t = normalize(cross(abs(n.y) < 0.99 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0), n));
                float3 b = cross(n, t);
                float a = _DSky_Roughness * _DSky_Roughness;
                float texel = 4.0 * 3.14159265 / (6.0 * _DSky_SourceSize * _DSky_SourceSize);
                float3 sum = 0.0;
                float weight = 0.0;
                const uint count = 32u;
                for (uint s = 0u; s < count; s++) {
                    float2 xi = float2((s + 0.5) / count, frac(0.5 + s * 0.6180339887));
                    float phi = 6.2831853 * xi.x;
                    float cosH = sqrt((1.0 - xi.y) / (1.0 + (a * a - 1.0) * xi.y));
                    float sinH = sqrt(max(0.0, 1.0 - cosH * cosH));
                    float3 h = t * (sinH * cos(phi)) + b * (sinH * sin(phi)) + n * cosH;
                    float3 l = 2.0 * cosH * h - n;
                    float nl = dot(n, l);
                    if (nl > 0.0) {
                        float f = cosH * cosH * (a * a - 1.0) + 1.0;
                        float d = a * a / (3.14159265 * f * f);
                        float solidAngle = 4.0 / (count * d);
                        float mip = max(0.5 * log2(solidAngle / texel) + 1.0, 0.0);
                        sum += _DSky_Source.SampleLevel(sampler_DSkyTrilinearClamp, l, mip).rgb * nl;
                        weight += nl;
                    }
                }
                return float4(sum / max(weight, 1e-4), 1.0);
            }
            ENDHLSL
        }
    }
}
