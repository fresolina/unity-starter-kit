using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.DynamicSky {
    /// <summary>
    /// How the eye sees light far brighter or far darker than what it is adapted to, put into a volume's colour grading, so that it
    /// costs no pass of its own (Docs/dynamic-sky/design.md, Exposure):
    ///
    /// Highlights. The eye adapts to each part of a view by itself: from a dim room it sees the landscape outside the window, which one
    /// exposure for the room would show white. From a stop over middle grey up, contrast is reduced as far as it takes to keep the
    /// brightest there is outdoors below white: to a third in a dim room by day, not at all outdoors, and not by night or by a candle in
    /// a cellar, where a flame or a lamp dazzles the eye. Less contrast makes the sky and the wall outside pale, so they get some of their
    /// colour back. It has to happen before the tonemapper, so it needs URP's HDR colour grading.
    ///
    /// Rod vision. Below about 0.04 nits the eye sees with its rods, whose share at a luminance L is r / (r + L) (Krawczyk et al.
    /// 2005): that share of the colour goes away, and the grey that is left is tinted by it.
    /// </summary>
    // Kept on entering play mode: tables of constants.
    [NoAutoStaticsCleanup]
    sealed class SkyEyeResponse {
        const float MiddleGrey = 0.18f;
        // In stops over middle grey: from where contrast is reduced, and where the brightest light is shown. AgX puts 4 stops at 0.89 of
        // the display's range, and white at 6.5.
        const float Knee = 1f, Top = 4f;
        // Where daylight would lie more stops over middle grey than the first, none gets in, and highlights are left to the tonemapper: a candle in a
        // cellar dazzles by day too. Up to the second, which is a dark room with a window, they are kept.
        const float Dazzled = 13.5f, Kept = 12.5f;
        // How much more colour there would be without any contrast left. By eye: with much less the sky outside a window is grey, with twice as much the
        // bricks round it are orange.
        const float ColourBack = 0.65f;
        // URP's table of graded colours ends 8.35 stops over middle grey, less than a bright sky has over a dim room, and cuts each channel
        // off by itself, which turned such a sky green. So colours are looked up this many stops darker, and brightened by as much inside.
        const float TableHeadroom = 2f;
        // Where a curve's last texel lies: what is brighter is all shown at the top.
        const float CurveEnd = 9.46f;
        // How far the exposure moves before the curves are made again, in stops: too little to see.
        const float Step = 0.05f;
        const float HalfTexel = 0.5f / 128f;

        // Where the highlights' curve is sampled, in the texels URP makes of a curve. Its light x lies at x / (1 + x), so the last few hold
        // most of the stops.
        static readonly float[] s_highlightX = Texels(0, 16, 32, 34, 36, 40, 48, 56, 64, 72, 80, 88, 96, 102, 107, 111, 114, 117, 119, 121, 122, 123, 124, 125, 126, 127);
        // Where the curves of colour are, denser in the dark, where the rods come in.
        static readonly float[] s_colourX = { 0f, 0.001f, 0.0025f, 0.005f, 0.01f, 0.02f, 0.04f, 0.07f, 0.12f, 0.2f, 0.35f, 0.6f, 1f };

        readonly ColorCurves _curves;
        readonly ColorAdjustments _adjustments;
        readonly TextureCurve _highlights = Curve(s_highlightX);
        readonly TextureCurve _saturation = Curve(s_colourX), _red = Curve(s_colourX), _green = Curve(s_colourX), _blue = Curve(s_colourX);
        readonly float[] _y = new float[Mathf.Max(s_highlightX.Length, s_colourX.Length)];
        float _madeAt = float.NaN, _madeWithContrast, _madeWithHeadroom;
        bool _madeForHdr;

        public SkyEyeResponse(VolumeProfile profile) {
            _curves = profile.Add<ColorCurves>();
            _adjustments = profile.Add<ColorAdjustments>();
        }

        /// <summary>
        /// Whether URP grades colours before the tonemapper, by the pipeline asset's Grading Mode. After it, what is brighter than white is
        /// gone, and highlights cannot be kept.
        /// </summary>
        public static bool GradesInHdr => GraphicsSettings.currentRenderPipeline is UniversalRenderPipelineAsset pipeline
            && pipeline.supportsHDR && pipeline.colorGradingMode == ColorGradingMode.HighDynamicRange;

        /// <summary>
        /// What light <paramref name="x"/> (nits times 2^-EV) is shown as, before the tonemapper: the same up to a stop over middle grey, and
        /// from there compressed such that the brightest there is outdoors, <paramref name="daylightNits"/>, ends up well below white, up to
        /// <paramref name="brightestNits"/>. Outdoors by day, by night and by a candle in a cellar it is the same all the way.
        /// </summary>
        public static float Highlight(float x, float ev, float brightestNits, float daylightNits) {
            float stops = Mathf.Min(Mathf.Log(Mathf.Max(x, 1e-9f) / MiddleGrey, 2f), CurveEnd);
            return stops <= Knee ? x : MiddleGrey * Mathf.Pow(2f, Knee + (stops - Knee) * Contrast(ev, brightestNits, daylightNits));
        }

        // Of a stop more light, how much more is shown, above the knee.
        static float Contrast(float ev, float brightestNits, float daylightNits) {
            float daylight = Mathf.Log(daylightNits / MiddleGrey, 2f) - ev;
            float brightest = Mathf.Min(Mathf.Min(Mathf.Log(brightestNits / MiddleGrey, 2f) - ev, daylight), CurveEnd);
            float contrast = Mathf.Min((Top - Knee) / Mathf.Max(brightest - Knee, 0.01f), 1f);
            return Mathf.Lerp(1f, contrast, (daylight - Dazzled) / (Kept - Dazzled));
        }

        /// <summary>Has the curves made again the next time, after a setting has changed.</summary>
        public void SetDirty() => _madeAt = float.NaN;

        /// <summary>Sets the volume's grading for an exposure of <paramref name="ev"/>.</summary>
        /// <param name="brightestNits">The brightest light that keeps its detail; 0 leaves highlights to the tonemapper.</param>
        /// <param name="daylightNits">The brightest there is outdoors at this hour.</param>
        /// <param name="rodNits">The luminance at which rods and cones see equally much; 0 leaves rod vision out.</param>
        /// <param name="sceneContrast">Contrast in the scene's own Color Adjustments.</param>
        public void Apply(float ev, float brightestNits, float daylightNits, float rodNits, Color rodTint, float sceneContrast) {
            bool hdr = GradesInHdr;
            // URP applies the scene's contrast to the light as looked up, so many stops darker, which cut the dark parts of a room off to black. Without
            // the headroom only the brightest light loses, some of its colour.
            float headroom = sceneContrast == 0f ? TableHeadroom : 0f;
            bool highlights = hdr && brightestNits > 0f, rods = rodNits > 0f;
            float contrast = highlights ? Contrast(ev, brightestNits, daylightNits) : 1f;
            if (Mathf.Abs(ev - _madeAt) < Step && Mathf.Abs(contrast - _madeWithContrast) < 0.005f && hdr == _madeForHdr && headroom == _madeWithHeadroom) {
                return;
            }
            _madeAt = ev;
            _madeWithContrast = contrast;
            _madeForHdr = hdr;
            _madeWithHeadroom = headroom;

            _adjustments.active = highlights;
            _adjustments.postExposure.Override(-headroom);
            // Colours of a volume are sRGB, also those over 1.
            float gain = Mathf.LinearToGammaSpace(Mathf.Pow(2f, headroom));
            _adjustments.colorFilter.Override(new Color(gain, gain, gain));

            _curves.active = highlights || rods;
            Use(_curves.master, _highlights, highlights);
            Use(_curves.lumVsSat, _saturation, highlights || rods);
            Use(_curves.red, _red, rods);
            Use(_curves.green, _green, rods);
            Use(_curves.blue, _blue, rods);

            if (highlights) {
                for (int i = 0; i < s_highlightX.Length; i++) {
                    float x = s_highlightX[i];
                    _y[i] = Compressed(Highlight(x / (1f - x), ev, brightestNits, daylightNits));
                }
                Write(_highlights, s_highlightX);
            }
            float nits = Mathf.Pow(2f, ev); // of light 1
            if (highlights || rods) {
                // How much colour there is, by luminance; 0.5 leaves it as it is. URP adds half a texel where it looks the other curves up, but not here, so
                // that the first texel, all there is for light under 1/256, answered for no light at all: dark brown was green, by day too.
                // The curve ends at light 1, which stands for all that is brighter.
                float more = ColourBack * (1f - contrast), knee = MiddleGrey * Mathf.Pow(2f, Knee);
                for (int i = 0; i < s_colourX.Length; i++) {
                    float cones = rods ? 1f - RodShare((s_colourX[i] + HalfTexel) * nits, rodNits) : 1f;
                    _y[i] = 0.5f * cones * (1f + more * Mathf.InverseLerp(knee, 1f, s_colourX[i]));
                }
                Write(_saturation, s_colourX);
            }
            if (rods) {
                WriteTint(_red, rodTint.r, nits, rodNits, hdr);
                WriteTint(_green, rodTint.g, nits, rodNits, hdr);
                WriteTint(_blue, rodTint.b, nits, rodNits, hdr);
            }
        }

        /// <summary>Frees the curves' textures.</summary>
        public void Release() {
            _highlights.Release();
            _saturation.Release();
            _red.Release();
            _green.Release();
            _blue.Release();
        }

        static float RodShare(float nits, float rodNits) => rodNits / (rodNits + nits);

        // The channels' curves work on light x at x / (1 + x) in HDR grading, and on what the tonemapper made of it in LDR, which is close
        // to x in the dark, where rods matter.
        void WriteTint(TextureCurve curve, float tint, float nits, float rodNits, bool hdr) {
            for (int i = 0; i < s_colourX.Length; i++) {
                float at = s_colourX[i];
                if (at >= 1f) {
                    _y[i] = 1f;
                    continue;
                }
                float x = hdr ? at / (1f - at) : at;
                float tinted = x * Mathf.Lerp(1f, tint, RodShare(x * nits, rodNits));
                _y[i] = hdr ? Compressed(tinted) : Mathf.Min(1f, tinted);
            }
            Write(curve, s_colourX);
        }

        static float Compressed(float x) => x / (1f + x);

        static void Use(TextureCurveParameter parameter, TextureCurve curve, bool on) {
            parameter.Override(curve);
            parameter.overrideState = on;
        }

        // Piecewise linear through the samples: each key's tangents are the slopes of the segments beside it. The keys are moved, not made
        // anew, so that the curve keeps its texture.
        void Write(TextureCurve curve, float[] x) {
            for (int i = 0; i < x.Length; i++) {
                float before = i > 0 ? (_y[i] - _y[i - 1]) / (x[i] - x[i - 1]) : 0f;
                float after = i < x.Length - 1 ? (_y[i + 1] - _y[i]) / (x[i + 1] - x[i]) : before;
                curve.MoveKey(i, new Keyframe(x[i], _y[i], i > 0 ? before : after, after));
            }
        }

        static TextureCurve Curve(float[] x) {
            var keys = new Keyframe[x.Length];
            for (int i = 0; i < keys.Length; i++) {
                keys[i] = new Keyframe(x[i], x[i], 1f, 1f);
            }
            return new TextureCurve(keys, 0f, false, new Vector2(0f, 1f));
        }

        static float[] Texels(params int[] texels) {
            var x = new float[texels.Length];
            for (int i = 0; i < x.Length; i++) {
                x[i] = texels[i] / 128f;
            }
            return x;
        }
    }
}
