// What Auto Exposure costs, for Docs/dynamic-sky/performance.md. Run it in the open Editor, outside Play mode, with no unsaved scene changes:
//
//   unity command "script run" --file C:/path/to/scripts/ExposureCost.cs --entry ExposureCost.Run --timeout 300
//
// It opens an empty scene (and reopens the one that was open) and prints the log entry.
//
// On the GPU: an empty view of 3840 x 2160 with AgX, whose cost is the table of graded colours and the pass that shows the picture through it;
// 20 views between two waits for the GPU, the median of the rounds, every other round in reverse order. The view without post-processing is the row
// to read the others against. LDR grading is what the demo had until 2026-12-23; HDR grading is what Keep Highlights needs.
// On the CPU: what the eye adapts to in a picture of 64 x 64, how light it is outdoors, and writing the curves, which happens while the exposure moves.
// Not in it: the metering camera, which draws the scene once more every few frames; it depends on the scene.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.DynamicSky;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

public static class ExposureCost {
    const int Width = 3840, Height = 2160, Views = 20, Rounds = 14;

    public static string Run() {
        if (EditorApplication.isPlayingOrWillChangePlaymode) return "Leave Play mode first.";
        for (int i = 0; i < SceneManager.sceneCount; i++) {
            if (SceneManager.GetSceneAt(i).isDirty) return "Save the open scene first: " + SceneManager.GetSceneAt(i).path;
        }
        string scene = SceneManager.GetActiveScene().path;
        var pipeline = (UniversalRenderPipelineAsset)GraphicsSettings.currentRenderPipeline;
        ColorGradingMode grading = pipeline.colorGradingMode;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        try {
            profile.Add<Tonemapping>(true).mode.Override(TonemappingMode.AgX);
            var volume = new GameObject("Tonemapper").AddComponent<Volume>();
            volume.sharedProfile = profile;
            var exposure = new GameObject("Auto Exposure").AddComponent<SkyAutoExposure>();
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.2f, 0.3f, 0.4f);
            camera.targetTexture = target;
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();

            var cases = new (string name, bool post, ColorGradingMode mode)[] {
                ("no post-processing (reference)", false, ColorGradingMode.HighDynamicRange),
                ("AgX, LDR grading", true, ColorGradingMode.LowDynamicRange),
                ("AgX, HDR grading, highlights kept", true, ColorGradingMode.HighDynamicRange),
            };
            List<double>[] times = cases.Select(_ => new List<double>()).ToArray();
            for (int round = -2; round < Rounds; round++) {
                for (int k = 0; k < cases.Length; k++) {
                    int i = (round & 1) == 0 ? k : cases.Length - 1 - k;
                    data.renderPostProcessing = cases[i].post;
                    pipeline.colorGradingMode = cases[i].mode;
                    // The component writes its curves for the grading in use.
                    exposure.enabled = false;
                    exposure.enabled = true;
                    camera.Render();
                    Wait(target);
                    var watch = Stopwatch.StartNew();
                    for (int v = 0; v < Views; v++) camera.Render();
                    Wait(target);
                    if (round >= 0) times[i].Add(watch.Elapsed.TotalMilliseconds / Views);
                }
            }

            var report = new StringBuilder();
            report.AppendLine(FormattableString.Invariant($"{DateTime.Now:yyyy-MM-dd HH:mm}, `scripts/ExposureCost.cs`, {SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, in the Editor, table of {pipeline.colorGradingLutSize}. Median of {Rounds} rounds, and their middle half."));
            report.AppendLine();
            report.AppendLine($"| An empty view, {Width} x {Height} | ms | over the reference |");
            report.AppendLine("|---|---:|---:|");
            double reference = Quantile(times[0], 0.5);
            for (int i = 0; i < cases.Length; i++) {
                double median = Quantile(times[i], 0.5);
                report.AppendLine(FormattableString.Invariant($"| {cases[i].name} | {median:F3} ({Quantile(times[i], 0.25):F3} to {Quantile(times[i], 0.75):F3}) | {(i == 0 ? "" : (median - reference).ToString("F3", CultureInfo.InvariantCulture))} |"));
            }
            report.AppendLine();
            report.AppendLine("| On the CPU | µs |");
            report.AppendLine("|---|---:|");
            pipeline.colorGradingMode = ColorGradingMode.HighDynamicRange;
            foreach ((string name, Action work) in CpuWork()) {
                for (int i = 0; i < 50; i++) work();
                var samples = new List<double>();
                for (int s = 0; s < 40; s++) {
                    var watch = Stopwatch.StartNew();
                    for (int i = 0; i < 20; i++) work();
                    samples.Add(watch.Elapsed.TotalMilliseconds * 1000.0 / 20.0);
                }
                report.AppendLine(FormattableString.Invariant($"| {name} | {Quantile(samples, 0.5):F1} |"));
            }
            return report.ToString();
        } finally {
            pipeline.colorGradingMode = grading;
            if (scene.Length > 0) EditorSceneManager.OpenScene(scene);
            else EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            // Now that no camera draws into it.
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(profile);
        }
    }

    // The package's internal classes, through delegates.
    static IEnumerable<(string, Action)> CpuWork() {
        Assembly assembly = typeof(SkyAutoExposure).Assembly;
        const BindingFlags any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

        Type meterType = assembly.GetType("Acurati.DynamicSky.SkyLightMeter");
        object meter = Activator.CreateInstance(meterType, true);
        var clear = (Action)Delegate.CreateDelegate(typeof(Action), meter, meterType.GetMethod("Clear", any));
        var add = (Action<float, float>)Delegate.CreateDelegate(typeof(Action<float, float>), meter, meterType.GetMethod("Add", any));
        var adapted = (Func<float, float, float>)Delegate.CreateDelegate(typeof(Func<float, float, float>), meter, meterType.GetMethod("Adapted", any));
        // A dim room with a window that fills a tenth of the view.
        var random = new System.Random(1);
        float[] stops = Enumerable.Range(0, 64 * 64).Select(i => (float)random.NextDouble() * 4f + (i % 10 == 0 ? 8f : -3f)).ToArray();
        yield return ("what the eye adapts to, of 64 x 64 pixels", () => {
            clear();
            foreach (float s in stops) add(s, 1f);
            adapted(3f, -6.6f);
        });

        var daylight = (Func<float>)Delegate.CreateDelegate(typeof(Func<float>), typeof(SkyAutoExposure).GetMethod("Daylight", BindingFlags.Static | BindingFlags.NonPublic));
        Light sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        yield return ("how light it is outdoors, every frame", () => daylight());
        Object.DestroyImmediate(sun.gameObject);

        Type responseType = assembly.GetType("Acurati.DynamicSky.SkyEyeResponse");
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        object response = Activator.CreateInstance(responseType, any, null, new object[] { profile }, null);
        var apply = (Action<float, float, float, float, Color, float>)Delegate.CreateDelegate(typeof(Action<float, float, float, float, Color, float>), response, responseType.GetMethod("Apply", any));
        ColorCurves curves = profile.components.OfType<ColorCurves>().First();
        float ev = 0f;
        yield return ("the curves, when the exposure has moved 0.05 EV", () => {
            ev = ev > 8f ? 0f : ev + 0.06f;
            apply(ev, 12000f, 12000f, 0.04f, Color.white, 0f);
            // As URP does before it draws the table.
            curves.master.value.GetTexture();
            curves.lumVsSat.value.GetTexture();
            curves.red.value.GetTexture();
            curves.green.value.GetTexture();
            curves.blue.value.GetTexture();
        });
        yield return ("the curves, when it has not", () => apply(ev, 12000f, 12000f, 0.04f, Color.white, 0f));
        responseType.GetMethod("Release", any).Invoke(response, null);
        Object.DestroyImmediate(profile);
    }

    // Through a one pixel target, as a readback of the whole one is slow.
    static void Wait(RenderTexture target) {
        RenderTexture one = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(target, one);
        AsyncGPUReadback.Request(one).WaitForCompletion();
        RenderTexture.ReleaseTemporary(one);
    }

    static double Quantile(List<double> values, double q) {
        var sorted = values.OrderBy(v => v).ToList();
        double at = q * (sorted.Count - 1);
        int i = (int)at;
        return i + 1 < sorted.Count ? sorted[i] + (sorted[i + 1] - sorted[i]) * (at - i) : sorted[i];
    }
}
