// Draws the textures of MossGenerator. See ProceduralMaterialsDerive.hlsl for what the two passes write.
Shader "Hidden/Procedural Materials/Moss" {
    // The colours are declared as colours, so that their sRGB values arrive in the shader as linear ones.
    Properties {
        [HideInInspector] _Green("Green", Color) = (1, 1, 1, 1)
        [HideInInspector] _Brown("Brown", Color) = (1, 1, 1, 1)
        [HideInInspector] _Grey("Grey", Color) = (1, 1, 1, 1)
    }

    SubShader {
        Cull Off ZWrite Off ZTest Always

        HLSLINCLUDE
        #pragma target 3.5
        #pragma editor_sync_compilation
        #include "Packages/com.acurati.procedural-materials/ShaderLibrary/ProceduralMaterialsDerive.hlsl"

        float _Dry;
        float4 _Green, _Brown, _Grey;

        // Shoots: short curved strokes, one in each cell of a few millimetres, over one another. How high the topmost one is at a
        // point, 0 where there is none, and its own random value.
        float2 Shoots(float2 p, float cellSize, uint salt) {
            int2 count = DtCells(_Tile.xy, cellSize);
            float2 size = _Tile.xy / count;
            int2 at = (int2)floor(p / size);
            float2 top = 0.0;
            for (int y = -2; y <= 2; y++) {
                for (int x = -2; x <= 2; x++) {
                    int2 cell = at + int2(x, y);
                    float3 h = DtHash(DtWrap(cell, count), salt), h2 = DtHash(DtWrap(cell, count), salt + 1);
                    float angle = h2.x * 6.2831853;
                    float2 along = float2(cos(angle), sin(angle));
                    float2 d = p - (cell + h.xy) * size;
                    float reach = cellSize * (0.8 + 0.9 * h2.y);
                    float t = clamp(dot(d, along), -reach, reach);
                    float2 aside = d - along * t;
                    aside += float2(-along.y, along.x) * (h.z - 0.5) * t * t / reach;
                    float tip = 1.0 - 0.6 * saturate(t / reach);
                    float cover = smoothstep(cellSize * 0.36 * tip, 0.0, length(aside));
                    float height = cover * (0.35 + 0.65 * h2.z) * (0.7 + 0.3 * t / reach);
                    if (height > top.x) top = float2(height, h.z);
                }
            }
            return top;
        }
        ENDHLSL

        Pass {
            Name "Height"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            // Height; then how high on a shoot, the shoot's own value, and how dry the clump is.
            float4 Fragment(float4 position : SV_Position) : SV_Target {
                float2 uv = DtUv(position);
                float2 p = uv * _Tile.xy;
                float2 shoot = Shoots(p, 0.006, 11);
                float2 fine = Shoots(p, 0.004, 31);
                if (fine.x * 0.8 > shoot.x) shoot = float2(fine.x * 0.8, fine.y);
                float clump = DtFbm(uv, DtCells(_Tile.xy, 0.06), 41, 3);
                float tuft = DtNoise(uv, DtCells(_Tile.xy, 0.022), 47);
                float height = 0.012 * clump + 0.004 * tuft + 0.0014 * shoot.x;
                float dry = saturate(_Dry + 1.3 * DtFbm(uv, DtCells(_Tile.xy, 0.12), 53, 3));
                return float4(height, shoot.x, shoot.y, dry);
            }
            ENDHLSL
        }

        Pass {
            Name "Surface"
            HLSLPROGRAM
            #pragma vertex DtVertex
            #pragma fragment Fragment

            DtSurface Fragment(float4 position : SV_Position) {
                int2 texel = (int2)position.xy;
                float2 uv = DtUv(position);
                float4 s = _Height.Load(int3(texel, 0));
                float3 colour = lerp(_Green.rgb, _Brown.rgb, smoothstep(0.3, 0.7, s.w));
                // Pale old tips here and there, and every shoot its own shade.
                colour = lerp(colour, _Grey.rgb, smoothstep(0.72, 0.95, s.z) * smoothstep(0.35, 0.75, s.y));
                colour *= 0.65 + 0.7 * s.z;
                // Between the shoots, shadow.
                colour *= 0.35 + 0.65 * smoothstep(0.0, 0.5, s.y);
                colour *= 1.0 + 0.35 * DtFbm(uv, DtCells(_Tile.xy, 0.05), 61, 3);
                return DtWrite(texel, s.x, colour, 0.04);
            }
            ENDHLSL
        }
    }
}
