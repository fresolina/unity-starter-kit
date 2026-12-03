// The atmosphere's look-up tables (Docs/dynamic-sky/design.md, Atmosphere): transmittance, multiple scattering, the sky-view of a
// light and the air map, each drawn with one full-screen triangle into a scratch target at its own size, then copied into
// its place in the atlas (a pass reads the atlas, so it cannot draw into it). Fragment shaders only: it runs wherever the
// sky does, WebGL and Quest included. A table is built again only when what it depends on changes (SkyLuts.cs).
Shader "Hidden/Acurati/DynamicSkyLut" {
    SubShader {
        Cull Off ZWrite Off ZTest Always Blend Off

        HLSLINCLUDE
        #pragma target 3.5
        #pragma vertex Vert
        #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyCommon.hlsl"

        float4 _DSky_PassSize;  // xy the size of the table being drawn, in texels
        float _DSky_LightElevation;  // the light's elevation in radians, for the sky-view
        float _DSky_SkyViewSteps;

        struct V2F {
            float4 pos : SV_Position;
        };

        V2F Vert(uint id : SV_VertexID) {
            V2F o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(uv * 2.0 - 1.0, 0.0, 1.0);
            return o;
        }

        // The table's uv at a texel's centre: 0 at its first texel, 1 at its last, as DSkyFetch reads it.
        float2 TableUv(float4 svPos) {
            return (svPos.xy - 0.5) / max(_DSky_PassSize.xy - 1.0, 1.0);
        }
        ENDHLSL

        // 0: transmittance, from a height and a view angle to the top of the atmosphere.
        Pass {
            HLSLPROGRAM
            #pragma fragment FragTransmittance

            float4 FragTransmittance(V2F i) : SV_Target {
                float r, mu;
                DSkyTransUvToParams(TableUv(i.pos), r, mu);
                float3 ro = float3(0.0, r, 0.0);
                float3 rd = float3(sqrt(max(0.0, 1.0 - mu * mu)), mu, 0.0);
                float tMax = DSkyRaySphere(ro, rd, _DSky_Planet.y);
                float3 optical = 0.0;
                const int steps = 48;
                for (int s = 0; s < steps; s++) {
                    float ds;
                    float t = DSkyStep(s, steps, max(tMax, 0.0), ds);
                    float3 p = ro + rd * t;
                    optical += DSkySampleMedium(length(p)).ext * ds;
                }
                return float4(exp(-optical), 1.0);
            }
            ENDHLSL
        }

        // 1: multiple scattering (Hillaire 2020, section 5.5): the light scattered more than once, taken as isotropic,
        // as a function of the sun's zenith angle and the height. 64 directions over the sphere from each point.
        Pass {
            HLSLPROGRAM
            #pragma fragment FragMultiScatter

            float4 FragMultiScatter(V2F i) : SV_Target {
                float2 uv = TableUv(i.pos);
                float cosSun = uv.x * 2.0 - 1.0;
                float viewHeight = _DSky_Planet.x + clamp(uv.y, 0.0001, 0.9999) * (_DSky_Planet.y - _DSky_Planet.x);
                float3 sunDir = float3(sqrt(max(0.0, 1.0 - cosSun * cosSun)), cosSun, 0.0);
                float3 ro = float3(0.0, viewHeight, 0.0);

                float3 lumTotal = 0.0;
                float3 fmsTotal = 0.0;
                const int side = 8;
                const int steps = 20;
                for (int a = 0; a < side; a++) {
                    for (int b = 0; b < side; b++) {
                        float cz = 1.0 - 2.0 * (a + 0.5) / side;
                        float phi = 2.0 * DSKY_PI * (b + 0.5) / side;
                        float sz = sqrt(max(0.0, 1.0 - cz * cz));
                        float3 rd = float3(sz * cos(phi), cz, sz * sin(phi));
                        float tGround = DSkyRaySphere(ro, rd, _DSky_Planet.x);
                        float tTop = DSkyRaySphere(ro, rd, _DSky_Planet.y);
                        float tMax = tGround > 0.0 ? tGround : tTop;
                        float3 throughput = 1.0;
                        float3 lum = 0.0;
                        float3 fms = 0.0;
                        for (int s = 0; s < steps; s++) {
                            float ds;
                            float t = DSkyStep(s, steps, tMax, ds);
                            float3 p = ro + rd * t;
                            float r = length(p);
                            DSkyMedium m = DSkySampleMedium(r);
                            float3 stepT = exp(-m.ext * ds);
                            float3 up = p / r;
                            float3 sunT = DSkyTransmittance(r, dot(up, sunDir));
                            float shadow = DSkyRaySphere(p, sunDir, _DSky_Planet.x) > 0.0 ? 0.0 : 1.0;
                            float3 sint = (1.0 - stepT) / max(m.ext, 1e-6);
                            lum += throughput * sint * m.scat * (shadow * sunT) * (1.0 / (4.0 * DSKY_PI));
                            fms += throughput * sint * m.scat;
                            throughput *= stepT;
                        }
                        if (tGround > 0.0) {
                            float3 p = ro + rd * tGround;
                            float r = length(p);
                            float3 n = p / r;
                            float3 sunT = DSkyTransmittance(r, dot(n, sunDir));
                            lum += throughput * sunT * saturate(dot(n, sunDir)) * _DSky_GroundAlbedo / DSKY_PI;
                        }
                        lumTotal += lum;
                        fmsTotal += fms;
                    }
                }
                float count = side * side;
                float3 l2 = lumTotal / count;
                float3 f = fmsTotal / count;
                return float4(min(l2 / (1.0 - f) * DSKY_TABLE_SCALE, 65000.0), 1.0);
            }
            ENDHLSL
        }

        // 2: the sky-view of a light: the sky's radiance per unit of the light's irradiance, from the observer, as a
        // function of the angle above the horizon and the angle round from the light. The light's elevation is a
        // uniform; the table is symmetric about the light's vertical plane, so half of it is drawn.
        Pass {
            HLSLPROGRAM
            #pragma fragment FragSkyView

            float4 FragSkyView(V2F i) : SV_Target {
                float elevation, azimuth;
                DSkyViewUvToParams(TableUv(i.pos), elevation, azimuth);
                float e = _DSky_LightElevation;
                float3 lightDir = float3(cos(e), sin(e), 0.0);
                float ce = cos(elevation);
                float3 rd = float3(ce * cos(azimuth), sin(elevation), ce * sin(azimuth));
                float3 ro = float3(0.0, _DSky_Planet.z, 0.0);
                float tMax = DSkyRaySphere(ro, rd, _DSky_Planet.y);
                float tGround = DSkyRaySphere(ro, rd, _DSky_Planet.x);
                if (tGround > 0.0) {
                    tMax = tGround;
                }
                float cosView = dot(rd, lightDir);
                float phaseR = DSkyPhaseRayleigh(cosView);
                float phaseM = DSkyPhaseMie(cosView, _DSky_Planet.w);
                float3 throughput = 1.0;
                float3 lum = 0.0;
                const int maxSteps = 40;
                int steps = (int)clamp(_DSky_SkyViewSteps, 8.0, (float)maxSteps);
                for (int s = 0; s < maxSteps; s++) {
                    if (s >= steps) {
                        break;
                    }
                    float ds;
                    float t = DSkyStep(s, steps, tMax, ds);
                    float3 p = ro + rd * t;
                    float r = length(p);
                    float3 up = p / r;
                    DSkyMedium m = DSkySampleMedium(r);
                    float3 stepT = exp(-m.ext * ds);
                    float cosSun = dot(up, lightDir);
                    float3 sunT = DSkyTransmittance(r, cosSun);
                    float shadow = DSkyRaySphere(p, lightDir, _DSky_Planet.x) > 0.0 ? 0.0 : 1.0;
                    float3 psi = DSkyFetch(DSKY_RECT_MULTISCATTER, DSkyMultiScatterUv(cosSun, r)).rgb * (1.0 / DSKY_TABLE_SCALE);
                    float3 light = shadow * sunT * (m.scatR * phaseR + m.scatM * phaseM) + psi * m.scat;
                    float3 sint = (light - light * stepT) / max(m.ext, 1e-6);
                    lum += throughput * sint;
                    throughput *= stepT;
                }
                return float4(min(lum * DSKY_TABLE_SCALE, 65000.0), 1.0);
            }
            ENDHLSL
        }

        // 3: the air map: the air towards every direction of the upper hemisphere, in nits, from the sun's and the moon's
        // sky views and the night sky, laid out as DSkyAirMapUv says.
        Pass {
            HLSLPROGRAM
            #pragma fragment FragAirMap
            #include "Packages/com.acurati.dynamic-sky/ShaderLibrary/SkyRender.hlsl"

            float4 FragAirMap(V2F i) : SV_Target {
                // Below the largest a half float holds.
                return float4(min(DSkyAirFromViews(DSkyAirMapDirection(TableUv(i.pos))), 65000.0), 1.0);
            }
            ENDHLSL
        }
    }
}
