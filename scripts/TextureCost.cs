using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Text;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

// What Procedural Materials costs on this GPU, for Docs/procedural-materials/performance.md. Do not run it by hand for a log entry:
// scripts/compare-cost.sh runs it on two commits in one session, one after the other, and prints the entry.
// Run in the open Editor, in an empty scene; it switches to the "Desktop" quality level and back:
//   unity command "script run" --file C:/path/to/scripts/TextureCost.cs --entry TextureCost.Run --args '[["Red Brick","Moss"], ["URP Lit","Red Brick"], 9, 15]'
// (Generation and Frame alone take one list of names and the rounds.) The result is lines "@@kind|name|numbers", ms, with
// "." as the decimal mark: setup|description, gen|name|best|median, frame|name|median|lowest|highest.
// Generation: a type's baked textures, all at once, then a one pixel readback to wait for the GPU: ms, best and median of
// the rounds, the types in random order each round after one round to warm up.
// Frame: 4 and 24 wall-filling quads on top of each other (back to front, so that every one is shaded), each with the type's
// material, drawn by a camera into a 1920 x 1080 target. The time of Camera.Render and a one pixel readback, the
// difference divided by 20, so ms a screen: the median of the rounds, the cases in random order each round. A name is a
// surface type's (per pixel if it is, else baked), with " baked" after it its baked textures, or "URP Lit" for a material
// without textures. The quads of a solid material (wood) carry the place in the material, as a floor's mesh does. The GPU's clock
// drifts up to twice over a session: judge by ratio to a reference row, within a session.
// How big the surface is: a name alone puts the layers 5 m off with one tile of the surface across the whole layer, which is
// the closest view there is (a pixel is under a millimetre of the surface), where a per pixel surface works out its finest detail
// and costs most. "@" and metres after the name ("Hearth Ash@2") puts the layers that far off with the surface at its true
// size, as in a scene: a pixel is the size it has there, and the finer detail is left out as it is far.
// ", lightmapped" last ("Red Brick@2, lightmapped") gives the layers a lightmap, as Unity's or Texel Linked GI's light in Unity's slot.
public static class TextureCost {
    const string Folder = "Packages/com.acurati.procedural-materials/Runtime/Types/";
    const string Lightmapped = ", lightmapped";
    const int Few = 4;
    const int Many = 24;
    const float Distance = 5f;                  // metres from the camera to the layers, unless a case names another
    const float Width = 11.5f, Height = 6.5f;   // metres, of a quad that fills the screen at that distance

    public static string Generation(string[] names, int rounds) {
        int quality = QualitySettings.GetQualityLevel();
        int desktop = Array.IndexOf(QualitySettings.names, "Desktop");
        if (desktop >= 0) {
            QualitySettings.SetQualityLevel(desktop, true);
        }
        var report = new StringBuilder(Setup()).AppendLine();
        int texels = ProceduralTextureCache.TexelsPerFrame;
        ProceduralTextureCache.TexelsPerFrame = 0;
        try {
            var times = names.ToDictionary(name => name, name => new List<double>());
            var random = new System.Random(1);
            for (int round = 0; round <= rounds; round++) {
                foreach (string name in names.OrderBy(_ => random.Next())) {
                    ProceduralTextureCache.Clear();
                    SurfaceType type = Load(name);
                    var watch = Stopwatch.StartNew();
                    Material material = Bake(type);
                    Wait(material);
                    watch.Stop();
                    if (round > 0) {
                        times[name].Add(watch.Elapsed.TotalMilliseconds);
                    }
                }
            }
            foreach (string name in names) {
                report.AppendLine(Line("gen", name, times[name].Min(), Median(times[name])));
            }
        } finally {
            ProceduralTextureCache.TexelsPerFrame = texels;
            ProceduralTextureCache.Clear();
            QualitySettings.SetQualityLevel(quality, true);
        }
        return report.ToString();
    }

    public static string Frame(string[] names, int rounds) {
        int quality = QualitySettings.GetQualityLevel();
        int desktop = Array.IndexOf(QualitySettings.names, "Desktop");
        if (desktop >= 0) {
            QualitySettings.SetQualityLevel(desktop, true);
        }
        var report = new StringBuilder(Setup()).AppendLine();
        int texels = ProceduralTextureCache.TexelsPerFrame;
        ProceduralTextureCache.TexelsPerFrame = 0;
        var made = new List<UnityEngine.Object>();
        var target = new RenderTexture(1920, 1080, 24, RenderTextureFormat.ARGB32);
        made.Add(target);
        LightmapData[] lightmaps = LightmapSettings.lightmaps;
        LightmapsMode lightmapsMode = LightmapSettings.lightmapsMode;
        bool async = ShaderUtil.allowAsyncCompilation;
        try {
            // Else layers are drawn with a placeholder while their shader compiles.
            ShaderUtil.allowAsyncCompilation = false;
            var lightmap = new Texture2D(64, 64, TextureFormat.RGBAHalf, false, true);
            made.Add(lightmap);
            lightmap.SetPixels(Enumerable.Repeat(new Color(0.5f, 0.45f, 0.4f), 64 * 64).ToArray());
            lightmap.Apply();
            LightmapSettings.lightmapsMode = LightmapsMode.NonDirectional;
            LightmapSettings.lightmaps = new[] { new LightmapData { lightmapColor = lightmap } };
            var host = new GameObject("Texture Cost") { hideFlags = HideFlags.HideAndDontSave };
            made.Add(host);
            var camera = new GameObject("Camera", typeof(Camera)).GetComponent<Camera>();
            camera.transform.SetParent(host.transform);
            camera.targetTexture = target;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.black;
            camera.fieldOfView = 60;
            var sun = new GameObject("Sun", typeof(Light)).GetComponent<Light>();
            sun.transform.SetParent(host.transform);
            sun.type = LightType.Directional;
            sun.shadows = LightShadows.None;
            sun.transform.rotation = Quaternion.Euler(30, 200, 0);

            // A pile of quads for each case; only the case measured is active, and only some of its quads.
            var piles = new Dictionary<string, GameObject[]>();
            foreach (string name in names) {
                string type = TypeOf(name);
                float scale = DistanceOf(name) / Distance;
                Material material = type == "URP Lit" ? new Material(Shader.Find("Universal Render Pipeline/Lit")) : Bake(type);
                Mesh solid = SolidQuad(type, scale);
                if (solid != null) {
                    made.Add(solid);
                }
                // At its true size, a tile of the surface is as many metres as its type says; else one tile covers the layer.
                Vector2 tiles = Vector2.one;
                if (name.Contains('@') && type != "URP Lit") {
                    Vector2 tile = Load(type).Generator.Pattern.TileSize;
                    tiles = new Vector2(Width * scale / tile.x, Height * scale / tile.y);
                }
                var pile = new GameObject[Many];
                for (int i = 0; i < Many; i++) {
                    GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
                    quad.transform.SetParent(host.transform);
                    quad.transform.localPosition = new Vector3(0, 0, scale * (Distance - 0.02f * i));
                    quad.transform.localScale = new Vector3(Width * scale, Height * scale, 1);
                    UnityEngine.Object.DestroyImmediate(quad.GetComponent<Collider>());
                    if (solid != null) {
                        quad.GetComponent<MeshFilter>().sharedMesh = solid;
                    }
                    // Each with a queue of its own, later for the nearer, so that the layers are drawn back to front.
                    var layer = new Material(material) { renderQueue = 2000 + i };
                    layer.SetTextureScale("_BaseMap", tiles);
                    made.Add(layer);
                    quad.GetComponent<Renderer>().sharedMaterial = layer;
                    quad.GetComponent<Renderer>().lightmapIndex = name.EndsWith(Lightmapped) ? 0 : -1;
                    quad.GetComponent<Renderer>().lightmapScaleOffset = new Vector4(1f, 1f, 0f, 0f);
                    quad.SetActive(false);
                    pile[i] = quad;
                }
                piles[name] = pile;
            }
            Wait(Texture2D.blackTexture);

            // A cost "a screen" is that only if one layer covers the whole view: the farthest layer of each case is checked.
            foreach (string name in names) {
                double covered = Covered(camera, target, piles[name][0]);
                if (covered < 100.0) {
                    throw new InvalidOperationException($"{name}: a layer covers {covered:F3} % of the view, not all of it");
                }
                report.AppendLine(Line("covered", name, covered));
            }

            var perScreen = names.ToDictionary(name => name, name => new List<double>());
            var random = new System.Random(1);
            for (int round = -1; round < rounds; round++) {
                foreach (string name in names.OrderBy(_ => random.Next())) {
                    double few = Render(camera, target, piles[name], Few);
                    double many = Render(camera, target, piles[name], Many);
                    if (round >= 0) {
                        perScreen[name].Add((many - few) / (Many - Few));
                    }
                }
            }
            foreach (string name in names) {
                List<double> times = perScreen[name];
                report.AppendLine(Line("frame", name, Median(times), times.Min(), times.Max()));
            }
        } finally {
            foreach (UnityEngine.Object thing in made) {
                UnityEngine.Object.DestroyImmediate(thing);
            }
            ShaderUtil.allowAsyncCompilation = async;
            LightmapSettings.lightmaps = lightmaps;
            LightmapSettings.lightmapsMode = lightmapsMode;
            ProceduralTextureCache.TexelsPerFrame = texels;
            ProceduralTextureCache.Clear();
            QualitySettings.SetQualityLevel(quality, true);
        }
        return report.ToString();
    }

    // Both parts, as compare-cost.sh runs them: generating the types, then the frame cost of the cases.
    public static string Run(string[] generating, string[] drawing, int generatingRounds, int drawingRounds) =>
        Generation(generating, generatingRounds) + Frame(drawing, drawingRounds);

    static string Setup() => Line("setup",
        $"{SystemInfo.graphicsDeviceName}, {SystemInfo.graphicsDeviceType}, build target {EditorUserBuildSettings.activeBuildTarget}, " +
        $"quality level {QualitySettings.names[QualitySettings.GetQualityLevel()]}, Quality {ProceduralTextureCache.Quality}");

    static string Line(string kind, string name, params double[] numbers) =>
        "@@" + kind + "|" + name + string.Concat(numbers.Select(n => "|" + n.ToString("F3", CultureInfo.InvariantCulture)));

    static SurfaceType Load(string name) =>
        AssetDatabase.LoadAssetAtPath<SurfaceType>(Folder + name.Replace(" baked", "") + ".asset");

    // Baked textures for any type: a per pixel type with the package's plain template, which also bakes its own, or the one that
    // takes a map of its own, such as the glow of embers.
    static Material Bake(SurfaceType type) => type.Generator.PixelShaderResource == null
        ? ProceduralTextureCache.Acquire(type)
        : ProceduralTextureCache.Acquire(type, Resources.Load<Material>(type.Generator.ExtraMap == ExtraMap.None
            ? "ProceduralMaterials/Surface Template" : "ProceduralMaterials/Surface Template Maps"));

    static Material Bake(string name) {
        SurfaceType type = Load(name);
        return name.EndsWith(" baked") ? Bake(type) : ProceduralTextureCache.Acquire(type);
    }

    // A per pixel type of a solid material (wood) takes each vertex's place in the material from the mesh's fourth UV, as
    // SurfaceFitter writes it: across the boards, deeper into them, and along them, in metres. A quad that faces the camera is
    // a floor seen from above, the boards running up the screen. On the plain quad every pixel would have the same place: the
    // same board, the same texels and the same branches, which is cheaper than a floor. Null for any other case.
    static Mesh SolidQuad(string type, float scale) {
        if (type == "URP Lit" || type.EndsWith(" baked") || !Load(type).Generator.Pattern.Solid) {
            return null;
        }
        GameObject primitive = GameObject.CreatePrimitive(PrimitiveType.Quad);
        Mesh mesh = UnityEngine.Object.Instantiate(primitive.GetComponent<MeshFilter>().sharedMesh);
        UnityEngine.Object.DestroyImmediate(primitive);
        mesh.SetUVs(3, mesh.vertices.Select(v => new Vector3(v.x * Width * scale, 0, v.y * Height * scale)).ToArray());
        return mesh;
    }

    // A case's name is the type's, and may end in "@" and the distance in metres.
    static string TypeOf(string name) => Plain(name).Split('@')[0];

    static string Plain(string name) => name.EndsWith(Lightmapped) ? name.Substring(0, name.Length - Lightmapped.Length) : name;

    static float DistanceOf(string name) =>
        Plain(name).Contains('@') ? float.Parse(Plain(name).Substring(Plain(name).IndexOf('@') + 1), CultureInfo.InvariantCulture) : Distance;

    // Draws the texture into one pixel and reads it back, which waits for all the GPU work before it.
    static void Wait(Material material) => Wait(material.GetTexture("_BaseMap"));

    static void Wait(Texture texture) {
        RenderTexture one = RenderTexture.GetTemporary(1, 1, 0, RenderTextureFormat.ARGB32);
        Graphics.Blit(texture, one);
        AsyncGPUReadback.Request(one, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();
        RenderTexture.ReleaseTemporary(one);
    }

    // The share of the target that a quad covers, %: it is drawn over a magenta clear and the target's pixels that are not
    // magenta are counted.
    static double Covered(Camera camera, RenderTexture target, GameObject quad) {
        Color background = camera.backgroundColor;
        camera.backgroundColor = Color.magenta;
        quad.SetActive(true);
        camera.Render();
        quad.SetActive(false);
        camera.backgroundColor = background;
        RenderTexture previous = RenderTexture.active;
        RenderTexture.active = target;
        var image = new Texture2D(target.width, target.height, TextureFormat.RGBA32, false);
        image.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0);
        RenderTexture.active = previous;
        Color32[] pixels = image.GetPixels32();
        UnityEngine.Object.DestroyImmediate(image);
        int clear = 0;
        foreach (Color32 pixel in pixels) {
            if (pixel.r > 250 && pixel.g < 5 && pixel.b > 250) {
                clear++;
            }
        }
        return 100.0 * (pixels.Length - clear) / pixels.Length;
    }

    // The median of three renders of the first quads of a pile, ms.
    static double Render(Camera camera, RenderTexture target, GameObject[] pile, int count) {
        for (int i = 0; i < pile.Length; i++) {
            pile[i].SetActive(i < count);
        }
        var times = new List<double>();
        for (int i = 0; i < 4; i++) {
            var watch = Stopwatch.StartNew();
            camera.Render();
            // Through a one pixel target: a readback of the 1080p target itself holds a buffer of its whole size (8 MB) until
            // this script returns, so that 15 cases of 16 rounds fill the GPU's memory (16 GB) and the Editor dies.
            Wait(target);
            watch.Stop();
            if (i > 0) {
                times.Add(watch.Elapsed.TotalMilliseconds);
            }
        }
        foreach (GameObject quad in pile) {
            quad.SetActive(false);
        }
        return Median(times);
    }

    static double Median(List<double> values) {
        List<double> sorted = values.OrderBy(v => v).ToList();
        int n = sorted.Count;
        return n % 2 == 1 ? sorted[n / 2] : 0.5 * (sorted[n / 2 - 1] + sorted[n / 2]);
    }
}
