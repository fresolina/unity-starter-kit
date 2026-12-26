// Pictures of Playground lit by Texel Linked Realtime GI, to compare before and after a change (AGENTS.md, Judging a lighting change).
// From project-demo, in the open Editor, with no unsaved scenes and out of Play mode:
//   unity command "script run" --file <this file> --entry TexelLinkedGiShots.Render --args "[\"before\"]"
// returns at once and plays the scene; the set is done when its views.txt is there, or failed.txt, which says why not. Then
//   unity command "script run" --file <this file> --entry TexelLinkedGiShots.Compare --args "[\"before\",\"after\"]"
// Writes project-demo/VisualChecks/Texel Linked GI/<set>/, per shot
//   .png   what a player sees: the scene's auto exposure, settled, and its post processing. Judge brightness by this one;
//   .half  the light itself, linear and in nits, without either: what Compare counts, as the exposure would hide a change in it.
//          But the sign's text and the lantern's glass are drawn as bright at any exposure, so they differ where the exposure does.
// Compare writes <first> vs <second>/ beside them: the two pictures of a shot and, to their right, where the light differs.
// What moves is held still: the sky's clock, the flames' light (at its mean; the flames themselves are hidden) and the doors.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Acurati.Demo;
using Acurati.DynamicSky;
using Acurati.ProceduralMaterials;
using Acurati.StarterKit.Samples;
using Acurati.TexelLinkedGi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

public static class TexelLinkedGiShots {
    const int Width = 960, Height = 540;
    const float Fov = 70f;
    const string Scene = "Assets/Playground/Playground.unity";
    const string Root = "VisualChecks/Texel Linked GI";
    // Frames in which nothing may change before something counts as settled: more than the volume waits between its searches for
    // lights (30) and the exposure between its measurements (8).
    const int QuietFrames = 45;
    const float Timeout = 60f;

    // Indoors a window or an open door is out of the view or small in it, as the views were chosen when either blacked the room out. The
    // doors swing in, so a view has to be clear of an open leaf too.
    static readonly (string name, Vector3 from, Vector3 to)[] s_views = {
        ("start", new Vector3(-0.29f, 1.65f, -9.08f), new Vector3(-0.29f, 1.3f, 0f)),
        ("cabin outside", new Vector3(-7f, 1.65f, -11.5f), new Vector3(-10f, 1.6f, -5f)),
        ("north room", new Vector3(-4f, 1.7f, 0.6f), new Vector3(4f, 0.8f, 4f)),
        ("window wall", new Vector3(3.6f, 1.6f, 1.4f), new Vector3(5f, 1.5f, 0.2f)),
        ("south room", new Vector3(1.2f, 1.7f, -4.4f), new Vector3(4.6f, 0.9f, -1.2f)),
        ("shed", new Vector3(1.9f, 1.8f, -11f), new Vector3(-1.2f, 0.8f, -14f)),
        ("shed shelves", new Vector3(-1.8f, 1.8f, -13.9f), new Vector3(2.2f, 0.9f, -12.2f)),
        ("cabin bed", new Vector3(-10.6f, 1.8f, -4.4f), new Vector3(-8.8f, 0.8f, -1.6f)),
        ("cabin bookshelf", new Vector3(-9f, 1.8f, -4.4f), new Vector3(-11.8f, 0.9f, -1.9f)),
        ("cabin hatch", new Vector3(-8.7f, 1.7f, -5.7f), new Vector3(-10.2f, 0.1f, -4.1f)),
        ("cabin over the door", new Vector3(-9.9f, 1.7f, -4.4f), new Vector3(-9.2f, 2.5f, -6.5f)),
        ("cellar", new Vector3(-10.3f, -0.8f, -3.2f), new Vector3(-9.9f, -1.35f, 1.4f)),
        ("cellar ladder", new Vector3(-9.95f, -0.8f, 0.9f), new Vector3(-10.3f, -1.4f, -5f)),
        ("shed outside", new Vector3(4.2f, 1.7f, -6.8f), new Vector3(0f, 1.6f, -12f)),
    };

    static readonly (string name, float hour, bool open)[] s_cases = {
        ("day shut", 13f, false), ("day open", 13f, true), ("night shut", 23f, false),
    };

    static IEnumerator s_run;
    static int s_frame;
    static string s_folder;
    static string[] s_only = Array.Empty<string>();

    /// <summary>All views, or with a comma separated list of names only those.</summary>
    public static string Render(string set) => RenderOnly(set, "");

    public static string RenderOnly(string set, string names) {
        s_only = names.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries);
        if (EditorApplication.isPlayingOrWillChangePlaymode) throw new InvalidOperationException("Leave Play mode first.");
        for (int i = 0; i < EditorSceneManager.sceneCount; i++) {
            if (EditorSceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save the open scenes first.");
        }
        // Entering Play mode would otherwise load the scripts anew, and this run with them.
        if (!EditorSettings.enterPlayModeOptionsEnabled || (EditorSettings.enterPlayModeOptions & EnterPlayModeOptions.DisableDomainReload) == 0) {
            throw new InvalidOperationException("Needs Enter Play Mode without a domain reload, as the project has it.");
        }
        s_folder = Path.GetFullPath(Path.Combine(Root, set));
        // A shot left from an earlier run would pass for one of this run's.
        if (Directory.Exists(s_folder)) Directory.Delete(s_folder, true);
        Directory.CreateDirectory(s_folder);
        EditorSceneManager.OpenScene(Scene);
        s_run = Run(EditorSceneManager.GetActiveScene().path);
        s_frame = -1;
        EditorApplication.update += Step;
        EditorApplication.EnterPlaymode();
        return $"Playing {Scene}: {(s_only.Length == 0 ? s_views.Length : s_only.Length) * s_cases.Length} shots to {s_folder}";
    }

    // Once a frame of the game, after it: the Editor updates more often.
    static void Step() {
        if (!EditorApplication.isPlaying) {
            if (s_frame < 0 && EditorApplication.isPlayingOrWillChangePlaymode) return;
            End("Play mode was left before the last shot.");
            return;
        }
        if (Time.frameCount == s_frame) return;
        s_frame = Time.frameCount;
        try {
            if (!s_run.MoveNext()) End(null);
        } catch (Exception exception) {
            End(exception.ToString());
        }
    }

    static void End(string failure) {
        EditorApplication.update -= Step;
        s_run = null;
        if (failure != null) File.WriteAllText(Path.Combine(s_folder, "failed.txt"), failure);
        if (EditorApplication.isPlaying) EditorApplication.ExitPlaymode();
    }

    static IEnumerator Run(string scene) {
        Application.runInBackground = true;
        float deadline = Time.realtimeSinceStartup + Timeout;
        TexelLinkedGiVolume volume = null;
        while (volume == null || !volume.IsRunning || Camera.main == null) {
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException("No running Texel Linked GI Volume and main camera.");
            yield return null;
            volume = Object.FindAnyObjectByType<TexelLinkedGiVolume>();
        }
        SkyAutoExposure exposure = Object.FindAnyObjectByType<SkyAutoExposure>();
        DynamicSky sky = Object.FindAnyObjectByType<DynamicSky>();
        if (exposure == null || sky == null) throw new InvalidOperationException("Playground has no Auto Exposure or no Dynamic Sky.");

        // The game's own camera, with its settings, without the player that moves it.
        Camera camera = Camera.main;
        GameObject player = camera.transform.root.gameObject;
        camera.transform.SetParent(null, true);
        foreach (MonoBehaviour script in camera.GetComponents<MonoBehaviour>()) {
            if (!(script is UniversalAdditionalCameraData)) script.enabled = false;
        }
        if (player != camera.gameObject) player.SetActive(false);
        camera.fieldOfView = Fov;

        sky.ClockSpeed = 0f;
        sky.ClockSeconds = 0.0;
        FlameFlicker[] flickers = Object.FindObjectsByType<FlameFlicker>();
        foreach (FlameFlicker flicker in flickers) {
            flicker.enabled = false;
            flicker.GetComponent<Light>().intensity = new SerializedObject(flicker).FindProperty("_baseIntensity").floatValue;
            foreach (MeshRenderer flame in flicker.transform.parent.GetComponentsInChildren<MeshRenderer>()) flame.enabled = false;
        }
        // The scene leaves the shed and the cellar without any light.
        foreach (string lantern in new[] { "Level/Shed/Lanterns/Lantern 1", "Level/Cellar/Cellar Lantern" }) GameObject.Find(lantern).transform.Find("Light").gameObject.SetActive(true);
        // Nothing is behind the cellar's far door.
        Door[] doors = Object.FindObjectsByType<Door>().Where(d => d.name != "Far Door").ToArray();
        int probes = Object.FindObjectsByType<ReflectionProbe>().Count(p => p.mode == ReflectionProbeMode.Custom && volume.Bounds.Contains(p.transform.position));

        var log = new StringBuilder();
        log.AppendLine(FormattableString.Invariant($"{scene}, pipeline {GraphicsSettings.currentRenderPipeline.name}, ") +
            $"quality {QualitySettings.names[QualitySettings.GetQualityLevel()]}, {SystemInfo.graphicsDeviceType}, {Width}x{Height}, fov {Fov}, " +
            $"{volume.Counts.Texels} texels, {flickers.Length} flames at their mean, {probes} reflection probes");
        foreach (var shot in s_cases) {
            sky.TimeOfDay = shot.hour;
            foreach (Door door in doors) door.SetOpenImmediately(shot.open);
            // The rug lies over the hatch, and slides off it before it opens.
            foreach (SlideAside rug in Object.FindObjectsByType<SlideAside>()) rug.SetAsideImmediately(shot.open);
            // The light follows a door over 0.6 s, and the sky redraws its reflections every 2 s at most.
            float until = Time.realtimeSinceStartup + 3f;
            while (Time.realtimeSinceStartup < until) yield return null;
            // By itself the ambient light may still be on its way there.
            sky.UpdateAmbientNow();
            for (IEnumerator settle = Settle(volume, exposure, shot.name); settle.MoveNext();) yield return null;
            // By themselves they are drawn again only for a light that has changed much.
            int captured = volume.Counts.ReflectionCaptures;
            volume.RecaptureReflectionProbes();
            deadline = Time.realtimeSinceStartup + Timeout;
            while (volume.Counts.ReflectionCaptures < captured + probes) {
                if (Time.realtimeSinceStartup > deadline) throw new TimeoutException($"The reflection probes were not rendered: {shot.name}.");
                yield return null;
            }
            foreach (var view in s_views.Where(v => s_only.Length == 0 || s_only.Contains(v.name))) {
                string name = $"{view.name}, {shot.name}";
                camera.transform.SetPositionAndRotation(view.from, Quaternion.LookRotation(view.to - view.from));
                for (IEnumerator settle = Settle(volume, exposure, name); settle.MoveNext();) yield return null;
                Capture(camera, exposure.Ev, Path.Combine(s_folder, name));
                log.AppendLine(FormattableString.Invariant($"{name}: {shot.hour} h, EV {exposure.Ev:F2}, scene {exposure.SceneLuminance:G4} nits, from {view.from} to {view.to}"));
                yield return null;
            }
        }
        // Last, as it says that the set is whole.
        File.WriteAllText(Path.Combine(s_folder, "views.txt"), log.ToString());
    }

    // Until neither the light nor the exposure has changed for a while.
    static IEnumerator Settle(TexelLinkedGiVolume volume, SkyAutoExposure exposure, string what) {
        float deadline = Time.realtimeSinceStartup + Timeout;
        int bounces = -1, quiet = 0;
        float ev = float.NaN;
        while (quiet < QuietFrames || ProceduralTextureCache.Generating) {
            if (Time.realtimeSinceStartup > deadline) throw new TimeoutException($"The light or the exposure did not settle: {what}, {volume.Counts.Bounces} bounces, EV {exposure.Ev}.");
            yield return null;
            bool same = volume.Counts.Bounces == bounces && volume.Counts.Settled && Mathf.Abs(exposure.Ev - ev) < 0.01f;
            quiet = same ? quiet + 1 : 0;
            // Compared to the first of the quiet frames, so that a slow drift counts too.
            if (!same) ev = exposure.Ev;
            bounces = volume.Counts.Bounces;
        }
    }

    static void Capture(Camera camera, float ev, string path) {
        // Into half floats both: URP renders into an 8-bit target in 8 bits throughout.
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var image = new Texture2D(Width, Height, TextureFormat.RGBAFloat, false, true);
        var picture = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
        bool post = data.renderPostProcessing;
        try {
            picture.SetPixels(Shoot(camera, target, image).Select(c => new Color(Mathf.Clamp01(c.r), Mathf.Clamp01(c.g), Mathf.Clamp01(c.b)).gamma).ToArray());
            File.WriteAllBytes(path + ".png", picture.EncodeToPNG());

            data.renderPostProcessing = false;
            // URP has multiplied the light by 2^-EV. Half floats end at 65504, above all but the sun's disc.
            float nits = Mathf.Pow(2f, ev);
            var light = new ushort[Width * Height * 3];
            Color[] pixels = Shoot(camera, target, image);
            for (int i = 0; i < pixels.Length; i++) {
                for (int c = 0; c < 3; c++) light[i * 3 + c] = Mathf.FloatToHalf(Mathf.Min(pixels[i][c] * nits, 65504f));
            }
            var bytes = new byte[light.Length * 2];
            Buffer.BlockCopy(light, 0, bytes, 0, bytes.Length);
            File.WriteAllBytes(path + ".half", bytes);
        } finally {
            data.renderPostProcessing = post;
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(image);
            Object.DestroyImmediate(picture);
        }
    }

    static Color[] Shoot(Camera camera, RenderTexture target, Texture2D image) {
        RenderPipeline.SubmitRenderRequest(camera, new RenderPipeline.StandardRequest { destination = target });
        RenderTexture active = RenderTexture.active;
        RenderTexture.active = target;
        image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        RenderTexture.active = active;
        return image.GetPixels();
    }

    /// <summary>
    /// Per shot: the mean difference of the light as a share of the first set's, the pixels off by over 2 %, and how much brighter
    /// the second set is. Two sets of the same commit say what counts as no change.
    /// </summary>
    public static string Compare(string first, string second) {
        foreach (string set in new[] { first, second }) {
            if (!File.Exists(Path.Combine(Root, set, "views.txt"))) throw new InvalidOperationException($"The set '{set}' is not there or not whole.");
        }
        string folder = Path.Combine(Root, $"{first} vs {second}");
        Directory.CreateDirectory(folder);
        var rows = new List<string>();
        foreach (string file in Directory.GetFiles(Path.Combine(Root, first), "*.half").OrderBy(f => f, StringComparer.Ordinal)) {
            string name = Path.GetFileNameWithoutExtension(file), other = Path.Combine(Root, second, name);
            if (!File.Exists(other + ".half")) {
                rows.Add($"{name}: not in '{second}'");
                continue;
            }
            float[] a = Light(file), b = Light(other + ".half");
            var shown = new Color[Width * Height];
            double difference = 0, total = 0, signed = 0;
            int off = 0;
            // What is far darker than the view's mean is not seen: a share of it would be noise.
            float dark = 0.02f * a.Average();
            for (int pixel = 0; pixel < shown.Length; pixel++) {
                float delta = 0f, value = 0f, change = 0f;
                for (int c = 0; c < 3; c++) {
                    float x = a[pixel * 3 + c], y = b[pixel * 3 + c];
                    delta += Mathf.Abs(x - y);
                    change += y - x;
                    value += x;
                }
                difference += delta;
                signed += change;
                total += value;
                float share = delta / (value + 3f * dark);
                if (share > 0.02f) off++;
                // Red where the second set is brighter, blue where it is darker, full at 25 %.
                float strength = Mathf.Clamp01(share * 4f);
                shown[pixel] = change > 0f ? new Color(strength, 0f, 0f) : new Color(0f, strength * 0.4f, strength);
            }
            rows.Add(string.Format(CultureInfo.InvariantCulture, "{0}: {1:P2} different, {2:P2} of the pixels, {3:+0.00%;-0.00%;0.00%} brighter",
                name, difference / total, off / (float)shown.Length, signed / total));
            Sheet(Path.Combine(Root, first, name + ".png"), other + ".png", shown, Path.Combine(folder, name + ".png"));
        }
        string result = string.Join("\n", rows);
        File.WriteAllText(Path.Combine(folder, "differences.txt"), result);
        return result;
    }

    static float[] Light(string file) {
        byte[] bytes = File.ReadAllBytes(file);
        var light = new float[bytes.Length / 2];
        for (int i = 0; i < light.Length; i++) light[i] = Mathf.HalfToFloat(BitConverter.ToUInt16(bytes, i * 2));
        return light;
    }

    static void Sheet(string first, string second, Color[] difference, string path) {
        var sheet = new Texture2D(Width * 3, Height, TextureFormat.RGB24, false);
        var picture = new Texture2D(2, 2);
        try {
            picture.LoadImage(File.ReadAllBytes(first));
            sheet.SetPixels(0, 0, Width, Height, picture.GetPixels());
            picture.LoadImage(File.ReadAllBytes(second));
            sheet.SetPixels(Width, 0, Width, Height, picture.GetPixels());
            sheet.SetPixels(Width * 2, 0, Width, Height, difference);
            File.WriteAllBytes(path, sheet.EncodeToPNG());
        } finally {
            Object.DestroyImmediate(sheet);
            Object.DestroyImmediate(picture);
        }
    }
}
