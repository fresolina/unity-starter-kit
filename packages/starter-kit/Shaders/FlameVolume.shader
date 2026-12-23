Shader "Acurati/Flame Volume"
{
    // Raymarched volumetric flame. A box mesh is the bounding volume; the flame itself is an
    // analytic tapered profile in OBJECT space, eroded by a tiling 3D noise texture that scrolls
    // upward, integrated front-to-back with a temperature -> blackbody colour ramp.
    //
    // Object space throughout, so the effect is correct from every angle and from inside the box -
    // which is the whole reason it replaces the old two-quad Shader Graph fire.
    Properties
    {
        [Header(Shape)]
        _Radius ("Base Radius", Range(0.02, 0.5)) = 0.42
        _Taper ("Tip Taper", Range(0.5, 4)) = 1.6
        _BaseFade ("Base Pinch", Range(1, 20)) = 9.0
        _TopFade ("Top Dissipation", Range(1, 10)) = 4.0
        _Sharpness ("Edge Sharpness", Range(0.5, 8)) = 1.9

        [Header(Motion)]
        _NoiseTex ("Noise (RGBA = 4 octaves)", 3D) = "grey" {}
        _NoiseScale ("Noise Scale", Range(0.25, 8)) = 3.2
        _NoiseAspect ("Noise Vertical Stretch", Range(0.1, 1)) = 0.45
        _Wobble ("Silhouette Wobble", Range(0, 1.5)) = 0.45
        _RiseSpeed ("Rise Speed", Range(0, 3)) = 0.5
        _Swirl ("Swirl", Range(0, 4)) = 1.2
        _Erosion ("Erosion", Range(0, 2)) = 0.55
        _Sway ("Sway", Range(0, 0.3)) = 0.05
        _SwaySpeed ("Sway Speed", Range(0, 6)) = 1.6
        _Twist ("Sway Twist", Range(0, 8)) = 3.0

        [Header(Colour)]
        [HDR] _ColorCore ("Core (hottest)", Color) = (2.4, 1.9, 1.0, 1)
        [HDR] _ColorMid ("Mid", Color) = (1.8, 0.72, 0.12, 1)
        [HDR] _ColorTip ("Tip (coolest flame)", Color) = (0.9, 0.16, 0.02, 1)
        [HDR] _SmokeColor ("Smoke", Color) = (0.006, 0.005, 0.0045, 1)
        [HDR] _ColorBase ("Base (blue zone)", Color) = (0.05, 0.16, 1.0, 1)
        _BaseHeight ("Base Zone Height", Range(0.01, 0.6)) = 0.4
        _BaseBlend ("Base Zone Strength", Range(0, 1)) = 0
        // Not a slider: with physical light units (a light's intensity its lux / pi, URP's Use
        // Exposure on) the flame is in nits, and a wood flame's core is about 10,000 - about 4,000
        // here, times the core colour. Scenes lit on an arbitrary scale stay around 1-5.
        _Intensity ("Intensity", Float) = 1.6
        _HeatGain ("Heat Gain", Range(0.2, 6)) = 0.9
        _CoolRate ("Cool With Height", Range(0, 2)) = 1.7

        [Header(Density)]
        _Extinction ("Extinction", Range(0, 40)) = 18.0
        _Opacity ("Opacity", Range(0, 1)) = 0.95
        _CoreAdditive ("Core Additive", Range(0, 1)) = 0.3
        _SmokeFade ("Smoke Visibility", Range(0.5, 8)) = 3.0

        [Header(Quality)]
        [KeywordEnum(Low, Medium, High)] _Steps ("Ray Steps (8 / 12 / 16)", Float) = 2
        [Toggle(_DETAILNOISE_ON)] _DetailNoise ("Detail Noise (2nd tap)", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent" "RenderType" = "Transparent" }

        Pass
        {
            Name "FlameVolume"
            Tags { "LightMode" = "UniversalForward" }

            // Cull Off, with the fragment picking the face it wants (see kInsideMargin). Which face
            // rasterizes decides WHICH DEPTH the hardware test uses, and that is the whole story:
            // culling front faces tests the box's FAR side, so any geometry in front of that - the
            // far rim of the vase the flame sits in - kills the entire pixel and gets drawn over the
            // fire. Testing the NEAR side instead is the conservative choice: the flame is occluded
            // by anything in front of the volume and draws over geometry that
            // merely intersects it. The march never uses the rasterized point as its start (it
            // re-derives entry and exit analytically), so this only ever changes the depth test.
            Cull Off
            ZWrite Off
            // Depth-tested against opaque so scenery occludes the fire while the camera
            // orbits. The cost is that the box must not intersect geometry - the back face is what
            // gets tested - which is an authoring constraint on the prefab, not a shader one. (There
            // is deliberately no _CameraDepthTexture read to soften this with: a URP asset with the
            // depth texture off would break it, and turning it on adds a depth prepass on Quest.)
            ZTest LEqual
            // Premultiplied alpha, not straight additive: the hot core comes out near-additive (it
            // writes almost no alpha) while the cool smoke tips actually occlude what is behind
            // them. Pure additive cannot occlude, and that is most of what makes a volume read as a
            // volume rather than a glow decal when you walk around it.
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            // 3.5 is enough: this pass reads no StructuredBuffer, only a Texture3D.
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag
            // XR single-pass instanced (VR is a primary consumer). This is also what
            // makes _WorldSpaceCameraPos resolve to the correct EYE inside the vertex stage.
            #pragma multi_compile_instancing

            // Display transform, COMPILE-TIME, and deliberately the same global keyword group the
            // Lotec Voxel Lighting package's VoxelLit declares, so this shader inherits that scene's
            // choice for free. It must never enable the keyword itself. The reason it has to apply
            // the transform at all: VoxelLit tonemaps IN-SHADER and there is no post stack, so a
            // transparent pass drawn afterwards into the same target would otherwise clip its
            // highlights on a completely different curve from the scene behind it. Without that
            // package nothing sets the group, TONEMAP_OFF (the first) is active, and URP's own
            // post-processing tonemaps the flame along with everything else.
            #pragma multi_compile TONEMAP_OFF TONEMAP_REINHARD TONEMAP_AGX TONEMAP_ACES
            // Step count as a KEYWORD, never a uniform: a fragment kernel's register allocation
            // covers every path it contains, so a runtime step count would size the 8-step Quest
            // variant for the 16-step desktop one - on a fill-rate bound volume shader that is the
            // occupancy that pays for the whole effect.
            #pragma shader_feature_local_fragment _STEPS_LOW _STEPS_MEDIUM _STEPS_HIGH
            // Second noise tap. Doubles the texture cost per step, so it is off on mobile.
            #pragma shader_feature_local_fragment _DETAILNOISE_ON
            // URP 6.7's pre-exposure (Use Exposure in the Graphics settings): every shader multiplies
            // its own output by the exposure, and URP applies none afterwards. Without this the
            // flame ignored the exposure and stayed the same brightness while the scene around it
            // went from EV -3 to 6: white on white at night, dark against a day-lit room.
            #pragma multi_compile_fragment _ _EXPOSURE

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareExposureTexture.hlsl"

            // The helpers below are copies of the Lotec Voxel Lighting package's Math.hlsl and
            // Tonemap.hlsl (same maths, Flame-prefixed names), so the kit does not depend on it.

            // Interleaved gradient noise: a cheap, spatially balanced 0..1 per pixel.
            float FlameIgn(float3 position, int frame) {
                float3 p = position + float(frame) * 5.588238f;
                return frac(52.9829189f * frac(0.06711056f * p.x + 0.00583715f * p.y + 0.0123456f * p.z));
            }

            struct FlameAabbHit {
                bool hit;
                float tEnter;
                float tExit;
            };

            // Intersect ray (ro + rd * t) with the unit AABB [0,1]^3.
            FlameAabbHit FlameRayIntersectUnitAabb(float3 ro, float3 rd) {
                float3 invRd = rcp(rd);
                float3 t0 = (0.0 - ro) * invRd;
                float3 t1 = (1.0 - ro) * invRd;
                float3 tMin3 = min(t0, t1);
                float3 tMax3 = max(t0, t1);

                FlameAabbHit result = (FlameAabbHit)0;
                result.tEnter = max(max(tMin3.x, tMin3.y), tMin3.z);
                result.tExit = min(min(tMax3.x, tMax3.y), tMax3.z);
                result.hit = result.tExit >= result.tEnter;
                return result;
            }

            #if defined(TONEMAP_REINHARD)
                half3 FlameTonemap(half3 color) {
                    return color / (1.0h + color);
                }
            #elif defined(TONEMAP_AGX)
                // Minimal AgX (Benjamin Wrensch,
                // https://iolite-engine.com/blog_posts/minimal_agx_implementation). Linear in, linear
                // out: the inverse transform linearizes so the pipeline's sRGB-on-write lands it.
                half3 FlameAgxContrastApprox(half3 x) {
                    half3 x2 = x * x;
                    half3 x4 = x2 * x2;
                    return + 15.5h * x4 * x2 - 40.14h * x4 * x + 31.96h * x4
                           - 6.868h * x2 * x + 0.4298h * x2 + 0.1191h * x - 0.00232h;
                }

                half3 FlameTonemap(half3 color) {
                    const half3x3 agxMat = half3x3(
                        0.842479062253094h, 0.0423282422610123h, 0.0423756549057051h,
                        0.0784335999999992h, 0.878468636469772h,  0.0784336h,
                        0.0792237451477643h, 0.0791661274605434h, 0.879142973793104h);
                    const half3x3 agxMatInv = half3x3(
                         1.19687900512017h,   -0.0528968517574562h, -0.0529716355144438h,
                        -0.0980208811401368h,  1.15190312990417h,   -0.0980434501171241h,
                        -0.0990297440797205h, -0.0989611768448433h,  1.15107367264116h);
                    const half minEv = -12.47393h;
                    const half maxEv = 4.026069h;

                    color = mul(color, agxMat);
                    // 6.1e-5 is fp16's smallest normal; anything smaller underflows log2 to -INF.
                    color = clamp(log2(max(color, 6.1e-5h)), minEv, maxEv);
                    color = (color - minEv) / (maxEv - minEv);
                    color = FlameAgxContrastApprox(color);
                    color = mul(color, agxMatInv);
                    return pow(max(color, 0.0h), 2.2h);
                }
            #elif defined(TONEMAP_ACES)
                // ACES filmic curve, Krzysztof Narkowicz's fit. Linear in, linear out.
                half3 FlameTonemap(half3 color) {
                    // Clamped before squaring: past ~256 the square overflows fp16 to INF.
                    color = min(color, 240.0h);
                    return saturate((color * (2.51h * color + 0.03h)) / (color * (2.43h * color + 0.59h) + 0.14h));
                }
            #endif

            #if defined(_STEPS_HIGH)
                #define FLAME_STEPS 16
            #elif defined(_STEPS_MEDIUM)
                #define FLAME_STEPS 12
            #else
                #define FLAME_STEPS 8
            #endif

            // The four packed octaves resolve to fBm with one dot product. Weights sum to 1, so the
            // result stays in 0..1 with 0.5 meaning "no signal" (each channel stores -1..1 noise remapped to 0..1).
            static const half4 kOctaveWeights = half4(0.5h, 0.25h, 0.15h, 0.10h);

            // Advection direction through the noise, in tiles per unit of _RiseSpeed. Mostly up, with
            // sideways rates chosen to be irrational multiples of the vertical one so the sampled
            // field never returns to a previous state. The second tap drifts the other way, so the
            // two never lock together either.
            static const float3 kScrollDir = float3(0.1137, -1.0, 0.0871);
            static const float3 kScrollDir2 = float3(-0.0729, -1.618, 0.1051);

            // How far outside the unit box the camera still counts as "inside", in object space.
            // The swap to back faces has to happen BEFORE the near plane starts clipping the front
            // faces away, or a camera pressed right up against the volume would punch a hole in it.
            static const float kInsideMargin = 0.15;

            // Textures live outside UnityPerMaterial - only the scalars/vectors belong in the
            // constant buffer for the SRP batcher.
            TEXTURE3D(_NoiseTex);
            SAMPLER(sampler_NoiseTex);

            // Colours and 0..1 factors are `half`, matching voxel lighting's precision policy: the
            // constants arrive in fp16 registers and the per-step shading chain never gets promoted
            // back to fp32 by a stray float operand. Positions and the ray parameter stay fp32.
            CBUFFER_START(UnityPerMaterial)
                half _Radius;
                half _Taper;
                half _BaseFade;
                half _TopFade;
                half _Sharpness;
                float _NoiseScale;
                float _NoiseAspect;
                half _Wobble;
                float _RiseSpeed;
                float _Swirl;
                half _Erosion;
                float _Sway;
                float _SwaySpeed;
                float _Twist;
                half4 _ColorCore;
                half4 _ColorMid;
                half4 _ColorTip;
                half4 _SmokeColor;
                half4 _ColorBase;
                half _BaseHeight;
                half _BaseBlend;
                half _Intensity;
                half _HeatGain;
                half _CoolRate;
                half _Extinction;
                half _Opacity;
                half _CoreAdditive;
                half _SmokeFade;
            CBUFFER_END

            // Scene-wide exposure as a LINEAR multiplier, published by AutoExposure (exp2(EV)
            // precomputed on the CPU) in the Lotec Voxel Lighting package. Same global VoxelLit reads.
            float _ExposureLinear;

            struct v {
                float4 positionOS : POSITION;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f {
                float4 positionHCS : SV_POSITION;
                float3 positionOS  : TEXCOORD0;
                // Camera position in OBJECT space, resolved in the vertex stage. Two reasons it is
                // not recomputed in the fragment: UNITY_SETUP_INSTANCE_ID has run here (so both
                // unity_WorldToObject and the stereo eye index are the right ones), and it saves a
                // matrix multiply per pixel. It is constant across the triangle, so interpolating
                // it is exact.
                float3 camPosOS    : TEXCOORD1;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(v IN) {
                v2f OUT;
                UNITY_SETUP_INSTANCE_ID(IN);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(OUT);

                OUT.positionOS = IN.positionOS.xyz;
                OUT.positionHCS = TransformObjectToHClip(IN.positionOS.xyz);
                OUT.camPosOS = mul(GetWorldToObjectMatrix(), float4(GetCameraPositionWS(), 1.0)).xyz;
                return OUT;
            }

            // Density and heat at one point of the unit box. `p` is in [0,1]^3 with y up.
            void SampleFlame(float3 p, out half density, out half heat) {
                half h = (half)p.y;

                // One tap, four octaves. Y is scaled by _NoiseAspect so the features come out
                // TALLER than they are wide - that anisotropy is what reads as rising licks of
                // flame rather than drifting blobs. The shear on xz (rather than a real rotation)
                // buys the twisting-plume look for two ALU instead of a sincos per step.
                float3 uvw = float3(p.x, p.y * _NoiseAspect, p.z) * _NoiseScale;
                uvw.xz += p.y * _Swirl;
                // Advect on ALL THREE axes, at rates with no common measure. Scrolling only in Y
                // makes the entire field repeat every 1/_RiseSpeed seconds - a two-second loop that
                // the eye picks up immediately as "the same flame again". With the sideways rates
                // added, the field only repeats when all three axes complete a whole tile at once,
                // which for these ratios is never. The x/z rates are small enough to read as the
                // plume being pushed around rather than as the texture sliding.
                uvw += kScrollDir * (_Time.y * _RiseSpeed);
                half4 n = (half4)SAMPLE_TEXTURE3D_LOD(_NoiseTex, sampler_NoiseTex, uvw, 0);
                #if defined(_DETAILNOISE_ON)
                    // Second tap at an incommensurate scale and a faster scroll, so the fine wisps
                    // never beat against the base octaves. Cheap when the noise texture is small
                    // enough to sit in cache - the 16-cubed bake is 16 KB.
                    float3 uvw2 = uvw * 2.7 + kScrollDir2 * (_Time.y * _RiseSpeed) + float3(0.37, 0.0, 0.11);
                    n = lerp(n, (half4)SAMPLE_TEXTURE3D_LOD(_NoiseTex, sampler_NoiseTex, uvw2, 0), 0.35h);
                #endif

                // The two octave bands do different jobs, which is the whole reason for packing them
                // separately: the coarse one throws whole tongues off the body, the fbm frays their
                // edges. Both are recentred to +-1 - they DISPLACE the boundary, they do not dim
                // the interior.
                half coarse = (n.r - 0.5h) * 2.0h;
                half fine = dot(n, kOctaveWeights) * 2.0h - 1.0h;

                // The plume leans and wanders. Quadratic in height so the base stays anchored to the
                // logs while the tip is free to whip around - a linear sway slides the whole flame
                // off its source.
                float phase = _Time.y * _SwaySpeed + p.y * _Twist;
                float2 sway = (_Sway * p.y * p.y) * float2(sin(phase), cos(phase * 0.83));

                // Teardrop profile: rounded where it sits on the fuel (sqrt flares the base out
                // instead of coming to a point), widest just above it, tapering to a tip (_Taper).
                half profile = _Radius * pow(saturate(1.0h - h), _Taper) * sqrt(saturate(h * _BaseFade));
                half radial = (half)length(p.xz - 0.5 - sway);

                // The noise DISPLACES the boundary rather than eroding the interior. That
                // distinction is the whole look: a ray integrates hundreds of samples, so noise
                // that only modulates interior density averages straight back out into a smooth
                // cone - only moving the SILHOUETTE survives the integral. Faded in over the first
                // fraction of the height so the fire stays rooted in the fuel.
                half turbulence = (coarse * _Wobble + fine * _Erosion) * saturate(h * _BaseFade);
                // Signed distance to the boundary, in units of the base radius so _Sharpness means
                // the same thing at every height. Deliberately NOT normalised by the local profile:
                // dividing by a radius that shrinks to nothing would keep the axis "inside" all the
                // way up and grow a needle out of the tip. Here the profile falls below the
                // turbulence amplitude near the top, so the flame breaks into wisps instead.
                half field = (profile - radial) * _Sharpness * rcp(max(_Radius, 1e-3h)) + turbulence;
                // Squared: pulls the result away from a uniform haze and towards defined tongues
                // with a bright core, for one multiply.
                half eroded = saturate(field * _Sharpness);
                density = eroded * eroded;
                // Dissipate towards the lid of the box. Without this the smoke column is sliced off
                // flat where the volume ends - a hard horizontal edge in mid-air, and the one
                // artifact that gives the bounding box away.
                density *= saturate((1.0h - h) * _TopFade);
                // Hot where the flame is dense and low; cooling as it rises is what gives the
                // white-hot core -> orange body -> dark smoke gradient without a LUT texture.
                heat = saturate(density * _HeatGain * (1.0h - h * _CoolRate));
            }

            half4 frag(v2f IN, bool isFrontFace : SV_IsFrontFace) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(IN);

                // Pick one face per pixel out of the Cull Off pair, so the hardware depth test runs
                // against the near side of the volume whenever there IS a near side to test.
                // Outside the box the front face is that; once the camera is inside (or close
                // enough that the near plane is eating the front faces) only the back face is left.
                // The rejected half returns zero, which is a no-op under premultiplied blending.
                bool inside = all(abs(IN.camPosOS) < 0.5 + kInsideMargin);
                if (isFrontFace == inside) return 0.0h;

                // Object space, remapped so the unit cube mesh's [-0.5,0.5] becomes [0,1]^3 and
                // FlameRayIntersectUnitAabb applies directly. `t` is in object-space units, which is
                // what keeps the flame's shape tied to the box rather than to its world scale.
                float3 ro = IN.camPosOS + 0.5;
                float3 rd = normalize(IN.positionOS - IN.camPosOS);

                FlameAabbHit box = FlameRayIntersectUnitAabb(ro, rd);
                // max(tEnter, 0) is the camera-inside-the-box case, handled with no branch.
                float t = max(box.tEnter, 0.0);
                if (!box.hit || box.tExit <= t) return 0.0h;

                float stepLen = (box.tExit - t) / FLAME_STEPS;
                // Jitter the ray start by up to one step so the fixed step count dissolves into
                // noise instead of banding. Frame-invariant (frame 0) like VoxelLit's output
                // dither: there is no TAA here to resolve a per-frame pattern, so an animated
                // jitter would just crawl.
                t += stepLen * FlameIgn(IN.positionHCS.xyz, 0);

                half3 acc = 0.0h;   // premultiplied colour
                half alpha = 0.0h;  // occlusion, from the cool/smoky part only
                half trans = 1.0h;
                half stepH = (half)stepLen;
                // Exposed before the march, in float: an unexposed physical flame (about 10,000
                // nits) summed in half and multiplied afterwards would overflow at night's exposure.
                // 1 without pre-exposure.
                #if defined(_EXPOSURE)
                    // All channels alike: a tonemapper, and a bloom's clamp, cut each channel off on
                    // its own and make a flame exposed for the dark room it lights white all through.
                    // At 8 its core is as good as white and its edges keep their orange.
                    const float brightest = 8.0;
                #else
                    const float brightest = 20000.0; // keeps the sum in half range
                #endif
                half intensity = (half)min(_Intensity * GetPreExposureMultiplier(), brightest);

                [loop]
                for (int i = 0; i < FLAME_STEPS; i++) {
                    float3 p = ro + rd * t;
                    half density, heat;
                    SampleFlame(p, density, heat);

                    if (density > 0.0h) {
                        // The blue zone at the root of a candle flame: where the fuel burns
                        // cleanly there is no glowing soot, only the blue of the gas itself. Heat
                        // cannot express it - the root is as hot as the core - so it is a separate
                        // mask by height. Solid blue up to half the zone, then a smoothstep into
                        // the yellow: a fade over the whole zone mixed most of it with the core
                        // colour, which reads as lavender. The zone reaches higher where the
                        // flame is thin, so it wraps the outside like a cup while the dense core
                        // stays yellow lower down - density stands in for distance from the axis.
                        half baseTop = _BaseHeight * (1.5h - density);
                        half baseZone = saturate(2.0h - (half)p.y * 2.0h * rcp(baseTop));
                        baseZone = baseZone * baseZone * (3.0h - 2.0h * baseZone) * _BaseBlend;

                        // Beer-Lambert over the step. exp2 rather than exp, so _Extinction is an
                        // optical depth in base 2 - the constant folds into the property and the
                        // GPU keeps its native instruction.
                        half a = 1.0h - exp2(-density * _Extinction * stepH);

                        // Three overlapping segments rather than a LUT tap. The first is the
                        // widest on purpose: the flame -> smoke handover is the one place a short
                        // ramp shows as a hard line across the plume.
                        half3 c = lerp(_SmokeColor.rgb, _ColorTip.rgb, saturate(heat * 1.8h));
                        c = lerp(c, _ColorMid.rgb, saturate(heat * 2.0h - 0.5h));
                        c = lerp(c, _ColorCore.rgb, saturate(heat * 2.0h - 1.0h));
                        c = lerp(c, _ColorBase.rgb, baseZone);

                        half w = trans * a;
                        acc += w * c * intensity;
                        // Alpha tracks the SAME extinction the colour does - a fire is optically
                        // thick, and a core that wrote no alpha let a sunlit wall show straight
                        // through the brightest part of the flame and washed it out. Two
                        // corrections on top: _CoreAdditive pulls the hot core part-way back
                        // towards additive for the glow, and _SmokeFade takes the alpha off the
                        // COLD tail, whose emission is nearly black - left occluding at full
                        // strength it painted a solid grey column up the wall.
                        alpha += w * _Opacity * saturate(heat * _SmokeFade) * (1.0h - heat * _CoreAdditive);
                        trans *= (1.0h - a);
                        // Most rays die inside the core - stopping there is the single biggest
                        // saving in the loop.
                        if (trans < 0.02h) break;
                    }

                    t += stepLen;
                }

                #if !defined(TONEMAP_OFF)
                    #if !defined(_EXPOSURE) // pre-exposed above already
                        // AutoExposure publishes _ExposureLinear globally; a scene without that
                        // component leaves the global at 0, which would black the flame out - so fall
                        // back to 1. One scalar compare on a uniform, outside the loop.
                        half exposure = _ExposureLinear > 0.0 ? (half)_ExposureLinear : 1.0h;
                        acc *= exposure;
                    #endif
                    acc = FlameTonemap(acc);
                #endif

                return half4(acc, saturate(alpha));
            }
            ENDHLSL
        }
    }

    Fallback Off
}
