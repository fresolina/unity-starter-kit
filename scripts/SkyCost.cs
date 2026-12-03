// What Dynamic Sky costs on the GPU. Run it in the open Editor, outside play mode, with no unsaved scene changes:
//
//   unity command "script run" --file C:/path/to/scripts/SkyCost.cs --entry SkyCost.Run --timeout 900
//
// It opens an empty scene with a sky of its own (and reopens the scene that was open), and draws the skybox shader on a
// cube round the viewer into a 1920 x 1080 half-float target, many times between two waits for the GPU, so that every
// pixel is sky. The time of a frame is the CPU's from submitting the draws to a 4-byte readback after them. The cases
// are run in turn, several rounds, and the best round of each is reported: GPU timings drift within a session.
// A flat colour, a cubemap skybox and Unity's Default-Skybox (its procedural sky, on a sphere, since it works out its air
// in the vertices) are drawn the same way for comparison. Dynamic Sky's cases draw its discs' and stars' quads after the
// skybox, as it does for a camera.
// Some parts are switched off through the sky's own shader values. Then it times the work that is not per pixel: the
// tables and the ambient probe.
// An image of every case is written to the folder given by RunWithImages, to see that each one drew what it says.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text;
using Acurati.DynamicSky;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

public static class SkyCost {
    const int Width = 1920, Height = 1080;
    const int Draws = 60;
    const int Rounds = 9;
    const float Fov = 60f;

    sealed class Case {
        public string Name;
        public Material Material;
        public Mesh Mesh;
        public Action Setup;
        public float Pitch, Yaw;
        public DynamicSky Bodies; // the sky whose discs and stars are drawn after the skybox, or none
        public double Best = double.MaxValue;
        public double Worst;
    }

    static RenderTexture s_target;
    static GraphicsBuffer s_fence;
    static Mesh s_cube;

    public static string Run() => RunWithImages("");

    public static string RunWithImages(string imageFolder) {
        if (EditorApplication.isPlaying) {
            return "Stop play mode first.";
        }
        for (int i = 0; i < SceneManager.sceneCount; i++) {
            if (SceneManager.GetSceneAt(i).isDirty) {
                return "Save the open scene first: " + SceneManager.GetSceneAt(i).path;
            }
        }
        string oldScene = SceneManager.GetActiveScene().path;
        int oldQuality = QualitySettings.GetQualityLevel();
        bool oldAsync = ShaderUtil.allowAsyncCompilation;
        ShaderUtil.allowAsyncCompilation = false;
        var garbage = new List<UnityEngine.Object>();
        try {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            s_target = new RenderTexture(Width, Height, 0, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
            s_target.Create();
            garbage.Add(s_target);
            s_fence = new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 4);
            s_cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");

            var go = new GameObject("Sky Cost");
            garbage.Add(go);
            var sky = go.AddComponent<DynamicSky>();
            sky.UseTimeOfDay = false;
            sky.DriveReflections = false;
            sky.DriveAmbient = true;
            sky.Seed = 1234;

            var report = new StringBuilder();
            report.AppendLine($"{SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}; {Width} x {Height} of sky, {Draws} draws a sample, best of {Rounds} rounds");
            report.AppendLine(MeasureShader(sky, garbage, imageFolder));
            report.AppendLine(MeasureUpdates(sky));
            return report.ToString();
        } finally {
            ShaderUtil.allowAsyncCompilation = oldAsync;
            if (!string.IsNullOrEmpty(oldScene)) {
                EditorSceneManager.OpenScene(oldScene, OpenSceneMode.Single);
            } else {
                EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects, NewSceneMode.Single);
            }
            QualitySettings.SetQualityLevel(oldQuality);
            foreach (UnityEngine.Object o in garbage) {
                if (o != null) {
                    UnityEngine.Object.DestroyImmediate(o);
                }
            }
            s_fence?.Dispose();
            s_fence = null;
        }
    }

    static void OneLayer(DynamicSky sky, SkyCloudLayers layers) {
        Day(sky, SkyWeather.PartlyCloudy);
        sky.CloudLayers = layers;
        sky.Evaluate();
        sky.UpdateAmbientNow();
    }

    static void Cheap(DynamicSky sky, bool night, SkyWeather weather) {
        if (night) {
            Night(sky, weather);
        } else {
            Day(sky, weather);
        }
        sky.Quality = SkyQuality.SuperCheap;
        sky.Evaluate();
        sky.UpdateAmbientNow();
    }

    static void Cached(DynamicSky sky) {
        sky.UseSkyCache = true;
        sky.UpdateCachesNow();
    }

    static void Day(DynamicSky sky, SkyWeather weather) {
        sky.UseSkyCache = false;
        sky.Quality = SkyQuality.Full;
        sky.CloudLayers = SkyCloudLayers.Both;
        sky.DayOfYear = 172;
        sky.TimeOfDay = 15f;
        sky.ClockSeconds = 100;
        sky.MoonAgeAtYearStart = Mathf.Repeat(SkyCalendar.SynodicMonth / 2f - 300f, SkyCalendar.SynodicMonth);
        sky.Weather = weather;
        sky.Evaluate();
        sky.UpdateAmbientNow();
    }

    static void Night(DynamicSky sky, SkyWeather weather) {
        sky.UseSkyCache = false;
        sky.Quality = SkyQuality.Full;
        sky.DayOfYear = 300;
        sky.TimeOfDay = 0f;
        sky.ClockSeconds = 100;
        // A full moon at that midnight.
        sky.MoonAgeAtYearStart = Mathf.Repeat(SkyCalendar.SynodicMonth / 2f - 300f, SkyCalendar.SynodicMonth);
        sky.Weather = weather;
        sky.Evaluate();
        sky.UpdateAmbientNow();
    }

    static SkyWeather Cloudless() {
        SkyWeather weather = SkyWeather.Clear;
        weather.CloudCoverage = 0f;
        weather.Cirrus = 0f;
        return weather;
    }

    static void SetFlag(int component, float value) {
        Vector4 f = Shader.GetGlobalVector("_DSky_Flags");
        f[component] = value;
        Shader.SetGlobalVector("_DSky_Flags", f);
    }

    static void SetComponent(string name, int component, float value) {
        Vector4 v = Shader.GetGlobalVector(name);
        v[component] = value;
        Shader.SetGlobalVector(name, v);
    }

    static string MeasureShader(DynamicSky sky, List<UnityEngine.Object> garbage, string imageFolder) {
        var flat = new Material(Shader.Find("Hidden/Internal-Colored"));
        flat.SetInt("_Cull", 0);
        flat.SetInt("_ZWrite", 0);
        flat.SetInt("_ZTest", (int)CompareFunction.Always);
        flat.color = Color.gray;
        garbage.Add(flat);
        var cubemap = new Cubemap(1024, TextureFormat.RGBAHalf, true);
        garbage.Add(cubemap);
        for (int face = 0; face < 6; face++) {
            var pixels = new Color[1024 * 1024];
            for (int i = 0; i < pixels.Length; i++) {
                pixels[i] = new Color((i % 1024) / 1024f, face / 6f, (i / 1024) / 1024f, 1f);
            }
            cubemap.SetPixels(pixels, (CubemapFace)face);
        }
        cubemap.Apply();
        var cubeSky = new Material(Shader.Find("Skybox/Cubemap"));
        garbage.Add(cubeSky);
        cubeSky.SetTexture("_Tex", cubemap);

        Material s = sky.SkyMaterial;
        var cases = new List<Case>();
        void Add(string name, Material material, Action setup, float pitch = -35f, float yaw = 0f) =>
            cases.Add(new Case { Name = name, Material = material, Setup = setup, Pitch = pitch, Yaw = yaw });

        Add("flat colour", flat, () => { });
        Add("cubemap 1024, half float", cubeSky, () => { });
        Material unity = AssetDatabase.GetBuiltinExtraResource<Material>("Default-Skybox.mat");
        Mesh sphere = Sphere(180, 90);
        garbage.Add(sphere);
        // Its sun is the scene's main light, which nothing sets for a draw of one's own.
        Action unityDay = () => {
            Day(sky, SkyWeather.PartlyCloudy);
            Shader.SetGlobalVector("_WorldSpaceLightPos0", sky.Bodies.SunDirection);
            Shader.SetGlobalVector("_LightColor0", Color.white);
        };
        Add("Unity Default-Skybox", unity, unityDay);
        cases[cases.Count - 1].Mesh = sphere;
        Add("Unity Default-Skybox, level view", unity, unityDay, 0f);
        cases[cases.Count - 1].Mesh = sphere;
        Add("day: air only", s, () => Day(sky, Cloudless()));
        Add("day: air + cloud layers at coverage 0", s, () => {
            Day(sky, SkyWeather.PartlyCloudy);
            SetComponent("_DSky_Cloud0", 1, 0f);
            SetComponent("_DSky_Cloud1", 1, 0f);
        });
        Add("day: clear weather", s, () => Day(sky, SkyWeather.Clear));
        Add("day: fair weather", s, () => Day(sky, SkyWeather.Fair));
        Add("day: partly cloudy", s, () => Day(sky, SkyWeather.PartlyCloudy));
        Add("day: overcast", s, () => Day(sky, SkyWeather.Overcast));
        Add("day: partly cloudy, cumulus only", s, () => OneLayer(sky, SkyCloudLayers.CumulusOnly));
        Add("day: partly cloudy, cirrus only", s, () => OneLayer(sky, SkyCloudLayers.CirrusOnly));
        Add("day: partly cloudy, level view (half ground)", s, () => Day(sky, SkyWeather.PartlyCloudy), 0f);
        Add("day: partly cloudy, looking down (ground)", s, () => Day(sky, SkyWeather.PartlyCloudy), 45f);
        Add("night: moon air only", s, () => Night(sky, Cloudless()));
        Add("night: moon air + stars", s, () => Night(sky, Cloudless()));
        Add("night: partly cloudy", s, () => Night(sky, SkyWeather.PartlyCloudy));

        Add("day: partly cloudy, from the sky cache", s, () => { Day(sky, SkyWeather.PartlyCloudy); Cached(sky); });
        Add("day: overcast, from the sky cache", s, () => { Day(sky, SkyWeather.Overcast); Cached(sky); });
        Add("night: partly cloudy, from the sky cache", s, () => { Night(sky, SkyWeather.PartlyCloudy); Cached(sky); });

        sky.Quality = SkyQuality.SuperCheap;
        Material cheap = sky.SkyMaterial;
        sky.Quality = SkyQuality.Full;
        Add("super cheap: day, air only", cheap, () => Cheap(sky, false, Cloudless()));
        Add("super cheap: day, partly cloudy", cheap, () => Cheap(sky, false, SkyWeather.PartlyCloudy));
        Add("super cheap: day, overcast", cheap, () => Cheap(sky, false, SkyWeather.Overcast));
        Add("super cheap: night, partly cloudy", cheap, () => Cheap(sky, true, SkyWeather.PartlyCloudy));

        foreach (Case c in cases) {
            if (c.Material == s || c.Material == cheap) {
                c.Bodies = sky;
            }
        }

        var commands = new CommandBuffer { name = "Sky Cost" };
        // A first round that is thrown away: shaders compile, the GPU clocks up.
        for (int round = -1; round < Rounds; round++) {
            foreach (Case c in cases) {
                c.Setup();
                double ms = Draw(commands, c, Draws) / Draws;
                if (round >= 0) {
                    c.Best = Math.Min(c.Best, ms);
                    c.Worst = Math.Max(c.Worst, ms);
                }
            }
        }
        if (!string.IsNullOrEmpty(imageFolder)) {
            Directory.CreateDirectory(imageFolder);
            for (int i = 0; i < cases.Count; i++) {
                cases[i].Setup();
                Draw(commands, cases[i], 1);
                Save(Path.Combine(imageFolder, $"{i:00}.png"), cases[i].Name.StartsWith("night") ? 0.01f : cases[i].Name.StartsWith("day") ? 8000f : 1f);
            }
        }
        commands.Release();

        var report = new StringBuilder("case | ms a frame (best) | worst round | ns a pixel\n");
        foreach (Case c in cases) {
            report.AppendLine($"{c.Name} | {c.Best:F3} | {c.Worst:F3} | {c.Best * 1e6 / (Width * Height):F3}");
        }
        return report.ToString();
    }

    // A finely divided sphere: a skybox that colours its vertices shows the facets of a coarse one.
    static Mesh Sphere(int around, int down) {
        var vertices = new Vector3[(around + 1) * (down + 1)];
        for (int y = 0; y <= down; y++) {
            float polar = Mathf.PI * y / down;
            for (int x = 0; x <= around; x++) {
                float turn = 2f * Mathf.PI * x / around;
                vertices[y * (around + 1) + x] = new Vector3(Mathf.Sin(polar) * Mathf.Cos(turn), Mathf.Cos(polar), Mathf.Sin(polar) * Mathf.Sin(turn));
            }
        }
        var triangles = new int[around * down * 6];
        for (int y = 0, i = 0; y < down; y++) {
            for (int x = 0; x < around; x++) {
                int a = y * (around + 1) + x, b = a + around + 1;
                triangles[i++] = a; triangles[i++] = a + 1; triangles[i++] = b;
                triangles[i++] = a + 1; triangles[i++] = b + 1; triangles[i++] = b;
            }
        }
        return new Mesh { name = "Sky Cost Sphere", vertices = vertices, triangles = triangles };
    }

    static double Draw(CommandBuffer commands, Case c, int draws) {
        commands.Clear();
        commands.SetRenderTarget(s_target);
        Matrix4x4 view = Matrix4x4.Scale(new Vector3(1f, 1f, -1f)) * Matrix4x4.Rotate(Quaternion.Inverse(Quaternion.Euler(c.Pitch, c.Yaw, 0f)));
        commands.SetViewProjectionMatrices(view, Matrix4x4.Perspective(Fov, (float)Width / Height, 0.1f, 100f));
        // From inside, the cube (or the sphere) covers every pixel exactly once.
        Matrix4x4 model = Matrix4x4.Scale(Vector3.one * 10f);
        for (int i = 0; i < draws; i++) {
            commands.DrawMesh(c.Mesh != null ? c.Mesh : s_cube, model, c.Material, 0, 0);
            if (c.Bodies != null) {
                DrawBodies(commands, c.Bodies);
            }
        }
        Wait();
        var watch = Stopwatch.StartNew();
        Graphics.ExecuteCommandBuffer(commands);
        Wait();
        return watch.Elapsed.TotalMilliseconds;
    }

    // The sky's discs and stars, as it draws them for a camera: their meshes and materials are its own affair.
    static void DrawBodies(CommandBuffer commands, DynamicSky sky) {
        commands.SetGlobalVector("_ScaledScreenParams", new Vector4(Width, Height, 1f + 1f / Width, 1f + 1f / Height));
        foreach (var (shown, quads) in new[] { ("_discsShow", "_discs"), ("_starsShow", "_stars") }) {
            if ((bool)Private(sky, shown)) {
                object field = Private(sky, quads);
                commands.DrawMesh((Mesh)Private(field, "_mesh"), Matrix4x4.identity, (Material)Private(field, "_material"), 0, 0);
            }
        }
    }

    static object Private(object of, string name) =>
        of.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(of);

    static void Wait() {
        AsyncGPUReadback.Request(s_fence, 4, 0).WaitForCompletion();
    }

    static void Save(string path, float white) {
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = s_target;
        var half = new Texture2D(Width, Height, TextureFormat.RGBAHalf, false, true);
        half.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        RenderTexture.active = previous;
        Color[] pixels = half.GetPixels();
        var small = new Texture2D(Width / 4, Height / 4, TextureFormat.RGB24, false);
        for (int y = 0; y < small.height; y++) {
            for (int x = 0; x < small.width; x++) {
                Color c = pixels[y * 4 * Width + x * 4] / white;
                c = new Color(c.r / (1f + c.r), c.g / (1f + c.g), c.b / (1f + c.b), 1f);
                small.SetPixel(x, y, c.gamma);
            }
        }
        File.WriteAllBytes(path, small.EncodeToPNG());
        UnityEngine.Object.DestroyImmediate(half);
        UnityEngine.Object.DestroyImmediate(small);
    }

    // The time of an action, the GPU's work for it included: the median and the worst of several runs, in ms.
    static string Time(string name, Action prepare, Action action) {
        var times = new List<double>();
        for (int i = 0; i < 16; i++) {
            prepare?.Invoke();
            Wait();
            var watch = Stopwatch.StartNew();
            action();
            Wait();
            if (i > 0) {
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
        }
        times.Sort();
        return $"{name} | {times[times.Count / 2]:F3} | {times[times.Count - 1]:F3}";
    }

    static string MeasureUpdates(DynamicSky sky) {
        var report = new StringBuilder("work that is not per pixel | ms median (CPU and GPU) | worst\n");
        Day(sky, SkyWeather.PartlyCloudy);
        FieldInfo lutsField = typeof(DynamicSky).GetField("_luts", BindingFlags.NonPublic | BindingFlags.Instance);
        object luts = lutsField.GetValue(sky);
        MethodInfo invalidate = luts.GetType().GetMethod("Invalidate");
        MethodInfo renderProbe = typeof(DynamicSky).GetMethod("RenderProbe", BindingFlags.NonPublic | BindingFlags.Instance);
        // The ambient probe has its own rows: keep Evaluate from starting one.
        sky.DriveAmbient = false;
        sky.Evaluate();
        report.AppendLine(Time("an empty wait (the method's floor)", null, () => { }));
        report.AppendLine(Time("Evaluate, nothing changed", null, () => sky.Evaluate()));
        float hour = 15f;
        report.AppendLine(Time("Evaluate, the sun's sky-view redrawn", () => { hour += 0.1f; sky.TimeOfDay = hour; }, () => sky.Evaluate()));
        report.AppendLine(Time("Evaluate, every table redrawn", () => invalidate.Invoke(luts, null), () => sky.Evaluate()));
        report.AppendLine(Time("ambient probe render (32 x 32)", null, () => renderProbe.Invoke(sky, null)));
        var rgba = new float[SkyAmbient.Resolution * SkyAmbient.Resolution * 4];
        for (int i = 0; i < rgba.Length; i++) {
            rgba[i] = 1000f;
        }
        report.AppendLine(Time("ambient probe projection (CPU)", null, () => SkyAmbient.Project(rgba)));
        // The caches: all of one drawn at once, and a frame's share of it.
        sky.DriveReflections = true;
        sky.UseSkyCache = true;
        sky.Evaluate();
        object cache = typeof(DynamicSky).GetField("_cache", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sky);
        object reflection = typeof(DynamicSky).GetField("_reflection", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(sky);
        MethodInfo step = typeof(DynamicSky).GetMethod("StepCaches", BindingFlags.NonPublic | BindingFlags.Instance);
        PropertyInfo byHand = typeof(DynamicSky).GetProperty("CachesByHand", BindingFlags.NonPublic | BindingFlags.Instance);
        byHand.SetValue(sky, true);
        sky.SkyCacheInterval = 0f;
        double clock = sky.ClockSeconds;
        report.AppendLine(Time("sky cache and reflections, both drawn whole", () => { clock += 0.02; sky.ClockSeconds = clock; sky.Evaluate(); }, () => sky.UpdateCachesNow()));
        report.AppendLine(Time("one frame's step of both while the clouds drift", () => { clock += 0.02; sky.ClockSeconds = clock; sky.Evaluate(); }, () => step.Invoke(sky, null)));
        return report.ToString();
    }
}
