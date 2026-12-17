// The mipmaps of a baked set (TextureMips.cs). Averaging normals that disagree gives a shorter one: how much shorter
// says how rough the surface under that texel is, which goes into the smoothness, so that distant bumps do not glitter.
Shader "Hidden/Procedural Materials/Mips" {
    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #pragma vertex Vertex

        Texture2D<float4> _Source;      // what is averaged, or read
        Texture2D<float4> _Smooth;      // mip 0 of the colour, smoothness in alpha
        Texture2D<float4> _Moments;     // the mean normal, not unit length, and the mean smoothness
        float4 _Last;                   // the last texel of what is averaged, across and up

        float4 Vertex(uint id : SV_VertexID) : SV_Position {
            return float4(float2((id << 1) & 2, id & 2) * 2.0 - 1.0, 0.0, 1.0);
        }
        ENDHLSL

        // 0: the first moments, from the normal map and the colour's smoothness.
        Pass {
            HLSLPROGRAM
            #pragma fragment Fragment
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                int3 at = int3((int2)position.xy, 0);
                float4 stored = _Source.Load(at);
            #if defined(UNITY_ASTC_NORMALMAP_ENCODING)
                float2 xy = stored.ag * 2.0 - 1.0;
                float3 normal = float3(xy, sqrt(saturate(1.0 - dot(xy, xy))));
            #else
                float3 normal = stored.rgb * 2.0 - 1.0;
            #endif
                return float4(normalize(normal), _Smooth.Load(at).a);
            }
            ENDHLSL
        }

        // 1: the mean of two by two texels. The source's size comes from the script: asked of the texture itself
        // (GetDimensions), this pass drew black on Vulkan, and so every mip after the first level.
        Pass {
            HLSLPROGRAM
            #pragma fragment Fragment
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                int2 last = (int2)_Last.xy;
                int2 from = (int2)position.xy * 2;
                float4 sum = 0.0;
                [unroll] for (int i = 0; i < 4; i++) {
                    sum += _Source.Load(int3(min(from + int2(i & 1, i >> 1), last), 0));
                }
                return sum * 0.25;
            }
            ENDHLSL
        }

        // 2: a colour mip: the mean colour, with the smoothness that the normals under it allow.
        Pass {
            HLSLPROGRAM
            #pragma fragment Fragment
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                int3 at = int3((int2)position.xy, 0);
                float4 moments = _Moments.Load(at);
                float length_ = clamp(length(moments.xyz), 1e-4, 1.0);
                // Toksvig: the spread of the normals, added to the roughness.
                float roughness = 1.0 - moments.a;
                float alpha = roughness * roughness;
                float spread = (1.0 - length_) / length_;
                float widened = sqrt(sqrt(saturate(alpha * alpha + spread)));
                return float4(_Source.Load(at).rgb, 1.0 - widened);
            }
            ENDHLSL
        }

        // 3: a normal mip, stored as URP's UnpackNormalScale reads it on this platform.
        Pass {
            HLSLPROGRAM
            #pragma fragment Fragment
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float3 n = normalize(_Moments.Load(int3((int2)position.xy, 0)).xyz) * 0.5 + 0.5;
            #if defined(UNITY_ASTC_NORMALMAP_ENCODING)
                return float4(1.0, n.y, 1.0, n.x);
            #else
                return float4(n, 1.0);
            #endif
            }
            ENDHLSL
        }
    }
}
