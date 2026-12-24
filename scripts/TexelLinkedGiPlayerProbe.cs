// Checks Texel Linked Realtime GI in a player (Docs/texel-linked-realtime-gi/performance.md): the first enable, a disable and
// enable, a lost light texture, and the scene unloaded and loaded again must each settle to the same light and the same picture.
// In a disposable project with the package, put this file in Assets and build a development player with the Rooms sample as
// scene 0 and an empty scene as scene 1. The player writes a line "TLGI_PROBE ..." per check to its log and exits: with code 0
// after "TLGI_PROBE completed", with code 1 after "TLGI_PROBE FAILED".
#if DEVELOPMENT_BUILD && !UNITY_EDITOR
using System;
using System.Collections;
using Acurati.TexelLinkedGi;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace Acurati.Demo {
    public sealed class TexelLinkedGiPlayerProbe : MonoBehaviour {
        const string Tag = "TLGI_PROBE";
        // The light settles to within half a percent, from wherever it started: two settled lights differ by about that.
        const float Allowed = 0.01f;
        static readonly int s_light = Shader.PropertyToID("_TexelLinkedGiLight");

        TexelLinkedGiVolume _volume;
        Color[] _light;
        Color[] _picture;
        int _errors;
        int _settledAfter;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot() {
            var probe = new GameObject("Texel Linked GI probe");
            DontDestroyOnLoad(probe);
            probe.AddComponent<TexelLinkedGiPlayerProbe>();
        }

        void Awake() => Application.logMessageReceived += Count;

        void Count(string message, string stack, LogType type) {
            if (type is LogType.Error or LogType.Exception or LogType.Assert) _errors++;
        }

        IEnumerator Start() {
            Application.runInBackground = true;
            Debug.Log($"{Tag} start {SystemInfo.graphicsDeviceName} {SystemInfo.graphicsDeviceType}, {Screen.width} x {Screen.height}, "
                + QualitySettings.names[QualitySettings.GetQualityLevel()]);
            yield return Find();
            yield return Settle("first enable");
            _light = Read(Light());
            _picture = Picture();
            Debug.Log(FormattableString.Invariant(
                $"{Tag} first enable: settled after {_settledAfter} bounces; mean light {Mean(_light):F4}, mean picture {Mean(_picture):F4}"));
            if (Mean(_light) <= 0f || Mean(_picture) <= 0f) Fail("the first light or picture is black");

            _volume.enabled = false;
            yield return null;
            yield return null;
            if (_volume.IsRunning || Shader.IsKeywordEnabled(TexelLinkedGiVolume.Keyword)) Fail("the volume still runs while disabled");
            float without = Difference(Picture(), _picture);
            // Otherwise the pictures below would agree whatever the light did.
            if (without < Allowed * 2f) Fail(FormattableString.Invariant($"switching the volume off changes the picture by only {without:P2}"));
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _volume.enabled = true;
            double enabled = watch.Elapsed.TotalMilliseconds;
            yield return Settle("enable again");
            Compare(FormattableString.Invariant($"disable and enable ({enabled:F1} ms; off, the picture differed by {without:P1})"));

            RenderTexture lost = Light();
            lost.Release();
            yield return null;
            yield return null;
            if (!lost.IsCreated()) Fail("the lost light texture was not made again");
            yield return Settle("lost texture");
            Compare("lost light texture");

            yield return SceneManager.LoadSceneAsync(1);
            yield return null;
            if (FindAnyObjectByType<TexelLinkedGiVolume>() != null || Shader.IsKeywordEnabled(TexelLinkedGiVolume.Keyword)) {
                Fail("the light outlives its scene");
            }
            yield return SceneManager.LoadSceneAsync(0);
            yield return Find();
            // Still bouncing in from dark: if this did not differ, the comparisons would prove nothing.
            float early = Difference(Read(Light()), _light);
            Debug.Log(FormattableString.Invariant($"{Tag} control: just after loading, the light differs by {early:P1}"));
            if (early < Allowed * 2f) Fail("the light is the same before it has bounced");
            yield return Settle("scene loaded again");
            Compare("scene unloaded and loaded again");

            if (_errors > 0) Fail($"{_errors} errors were logged");
            Debug.Log($"{Tag} completed");
            Application.Quit(0);
        }

        IEnumerator Find() {
            _volume = null;
            for (int frame = 0; frame < 300; frame++) {
                _volume = FindAnyObjectByType<TexelLinkedGiVolume>();
                if (_volume != null && _volume.IsRunning) yield break;
                yield return null;
            }
            Fail("no running Texel Linked GI Volume");
        }

        // Until no bounce has been gathered for longer than the volume waits between its searches for lights (30 updates).
        IEnumerator Settle(string what) {
            int bounces = -1, quiet = 0;
            for (int frame = 0; frame < 3000; frame++) {
                yield return null;
                int now = _volume.Counts.Bounces;
                quiet = now == bounces && _volume.Counts.Settled ? quiet + 1 : 0;
                bounces = now;
                if (quiet > 60 && now > 0) {
                    _settledAfter = now;
                    yield break;
                }
            }
            Fail("the light did not settle after: " + what);
        }

        void Compare(string what) {
            float light = Difference(Read(Light()), _light), picture = Difference(Picture(), _picture);
            Debug.Log(FormattableString.Invariant(
                $"{Tag} {what}: settled after {_settledAfter} bounces; the light differs by {light:P3} of its mean, the picture by {picture:P3}"));
            if (light > Allowed || picture > Allowed) Fail("a different light after: " + what);
        }

        static RenderTexture Light() => (RenderTexture)Shader.GetGlobalTexture(s_light);

        // The scene's camera into an HDR target, without the screen's size or the window's state.
        static Color[] Picture() {
            var target = RenderTexture.GetTemporary(640, 360, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            Camera camera = Camera.main;
            var request = new RenderPipeline.StandardRequest { destination = target };
            RenderPipeline.SubmitRenderRequest(camera, request);
            Color[] pixels = Read(target);
            RenderTexture.ReleaseTemporary(target);
            return pixels;
        }

        static Color[] Read(RenderTexture from) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(from, 0, TextureFormat.RGBAFloat);
            request.WaitForCompletion();
            if (request.hasError) throw new InvalidOperationException("The GPU could not be read back.");
            return request.GetData<Color>().ToArray();
        }

        static float Mean(Color[] pixels) {
            double sum = 0.0;
            foreach (Color pixel in pixels) sum += pixel.r + pixel.g + pixel.b;
            return (float)(sum / (3.0 * pixels.Length));
        }

        // The mean difference of a channel, over the mean of the reference.
        static float Difference(Color[] pixels, Color[] reference) {
            if (pixels.Length != reference.Length) return float.PositiveInfinity;
            double sum = 0.0, of = 0.0;
            for (int i = 0; i < pixels.Length; i++) {
                sum += Math.Abs(pixels[i].r - reference[i].r) + Math.Abs(pixels[i].g - reference[i].g) + Math.Abs(pixels[i].b - reference[i].b);
                of += reference[i].r + reference[i].g + reference[i].b;
            }
            return (float)(sum / Math.Max(of, 1e-9));
        }

        static void Fail(string why) {
            Debug.Log($"{Tag} FAILED: {why}");
            Application.Quit(1);
            throw new InvalidOperationException(why);
        }
    }
}
#endif
