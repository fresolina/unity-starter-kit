using System.IO;
using System.Text;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

// How much a surface flickers when the camera moves, for what is worked out in the pixel (Procedural Materials' per pixel shaders),
// which a texture's mipmaps do not filter. It renders the Procedural Materials gallery from a pose several times, the projection
// shifted by a fraction of a pixel each time (the jitter that temporal anti-aliasing uses), and reports, over a region of the picture:
//   shimmer  how much a pixel's value varies over the renders (its standard deviation, in steps of 0 to 255, mean over the region),
//            and the same for the dark, mid and bright pixels (by their mean) on their own;
//   hot      the share of pixels that vary by more than 6 steps;
//   detail   the mean step between neighbouring pixels of the mean of the renders: what a filtered picture keeps.
// A surface that is filtered as it should be has little shimmer and keeps its detail. Beside the output name it writes
// _std.png (the variation, eight times as bright: look at where it is before you trust a number), _mean.png, _f0.png (the
// first render's brightness) and _rgb.png (it in colour).
//
//   unity command "script run" --file scripts/Shimmer.cs --entry Shimmer.Run \
//       --args "[x, y, z, yaw, pitch, fov, 12, x0, y0, x1, y1, \"C:/path/name\"]"
//
// The region is in pixels of the 1280 x 720 picture, from its top left, and should lie inside the surface. Run it from a few
// distances before and after a change, in the same quality level; the renders do not vary, so a difference of a few hundredths
// is a difference. A plain colour on a flat normal measures 0.5 (the pipeline's own: shadows and MSAA), the floor to read a
// surface against. To find which stage shimmers, switch the stages off one at a time (the specular by a constant smoothness,
// the normal by a flat one, the specks, the grain) and read which one brings it down.
// Poses on the Hearth Ash slab of the gallery (x, y, z, yaw, pitch, fov, region), as the log's numbers were measured:
//   1.7 m   -4.9 1.1 -5.0 220 43 60     region 480 300 900 620
//   0.5 m   -5.4 0.5 -5.2 200 62 50     region 100 100 1180 620
//   2.5 m   -4.41 1.6 -4.37 220 38.7 60 region 480 340 760 440
// Refuses to run while a scene has unsaved changes, and opens the gallery.
//
// A type on its own, for any surface type, in an empty scene (which it opens, so not beside unsaved changes): a floor of 4 x 4 m
// with the surface at its true size under a sun, seen 40 degrees down from a distance in metres. "Name baked" shows the type's
// baked textures the same way, which is what the per pixel shader should look like, sharper. The region is the middle of the
// picture.
//   unity command "script run" --file scripts/Shimmer.cs --entry Shimmer.Type --args "[\"Charred Logs\", 1.7, 12, \"C:/path/name\"]"
public static class Shimmer {
    const string ScenePath = "Assets/_Samples/procedural-materials/Surfaces/Gallery.unity";
    const int Width = 1280, Height = 720;

    // A low discrepancy sequence: the offsets cover a pixel evenly however many renders there are.
    static float Halton(int index, int b) {
        float f = 1f, r = 0f;
        while (index > 0) {
            f /= b;
            r += f * (index % b);
            index /= b;
        }
        return r;
    }

    static void Save(string path, float[] values, float scale) {
        var texture = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
        var pixels = new Color32[Width * Height];
        for (int i = 0; i < pixels.Length; i++) {
            byte v = (byte)Mathf.Clamp(Mathf.RoundToInt(values[i] * scale), 0, 255);
            pixels[i] = new Color32(v, v, v, 255);
        }
        texture.SetPixels32(pixels);
        File.WriteAllBytes(path, texture.EncodeToPNG());
        Object.DestroyImmediate(texture);
    }

    public static string Run(float x, float y, float z, float yaw, float pitch, float fov, int frames, int x0, int y0, int x1, int y1, string output) {
        if (Dirty()) return "a scene has unsaved changes";
        Scene scene = SceneManager.GetActiveScene();
        if (scene.path != ScenePath) scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        return Measure(new Vector3(x, y, z), Quaternion.Euler(pitch, yaw, 0), fov, frames, new RectInt(x0, y0, x1 - x0, y1 - y0), output);
    }

    public static string Type(string name, float distance, int frames, string output) {
        if (Dirty()) return "a scene has unsaved changes";
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        var type = AssetDatabase.LoadAssetAtPath<SurfaceType>(
            "Packages/com.acurati.procedural-materials/Runtime/Types/" + name.Replace(" baked", "") + ".asset");
        if (type == null) return "no surface type " + name;
        int texels = ProceduralTextureCache.TexelsPerFrame;
        ProceduralTextureCache.TexelsPerFrame = 0;
        var made = new System.Collections.Generic.List<Object>();
        try {
            // A type with a per pixel shader is baked through a template, the one that takes a map of its own (the glow of embers).
            Material material = !name.EndsWith(" baked") || type.Generator.PixelShaderResource == null
                ? ProceduralTextureCache.Acquire(type)
                : ProceduralTextureCache.Acquire(type, Resources.Load<Material>(type.Generator.ExtraMap == ExtraMap.None
                    ? "ProceduralMaterials/Surface Template" : "ProceduralMaterials/Surface Template Maps"));
            const float size = 4f;
            GameObject quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            made.Add(quad);
            quad.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(90, 0, 0));
            quad.transform.localScale = new Vector3(size, size, 1);
            var layer = new Material(material);
            made.Add(layer);
            Vector2 tile = type.Generator.Pattern.TileSize;
            layer.SetTextureScale("_BaseMap", new Vector2(size / tile.x, size / tile.y));
            quad.GetComponent<Renderer>().sharedMaterial = layer;
            var sun = new GameObject("Sun").AddComponent<Light>();
            made.Add(sun.gameObject);
            sun.type = LightType.Directional;
            sun.transform.rotation = Quaternion.Euler(40, 30, 0);
            const float pitch = 40f;
            Quaternion look = Quaternion.Euler(pitch, 0, 0);
            return Measure(look * new Vector3(0, 0, -distance), look, 60f, frames, new RectInt(320, 180, 640, 360), output)
                + " [" + material.shader.name.Replace("Universal Render Pipeline/", "") + "]";
        } finally {
            foreach (Object thing in made) Object.DestroyImmediate(thing);
            ProceduralTextureCache.TexelsPerFrame = texels;
            ProceduralTextureCache.Clear();
        }
    }

    static bool Dirty() {
        for (int i = 0; i < SceneManager.sceneCount; i++) {
            if (SceneManager.GetSceneAt(i).isDirty) return true;
        }
        return false;
    }

    static string Measure(Vector3 position, Quaternion rotation, float fov, int frames, RectInt region, string output) {
        int x0 = region.xMin, y0 = region.yMin, x1 = region.xMax, y1 = region.yMax;
        var host = new GameObject("Shimmer") { hideFlags = HideFlags.HideAndDontSave };
        var camera = host.AddComponent<Camera>();
        camera.transform.SetPositionAndRotation(position, rotation);
        camera.fieldOfView = fov;
        camera.nearClipPlane = 0.05f;
        camera.farClipPlane = 100f;
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        camera.targetTexture = target;
        var read = new Texture2D(Width, Height, TextureFormat.RGB24, false);
        int n = Width * Height;
        // The arrays run as ReadPixels gives them: the bottom row first.
        var sum = new double[n];
        var sum2 = new double[n];
        var first = new float[n];
        camera.ResetProjectionMatrix();
        Matrix4x4 projection = camera.projectionMatrix;
        camera.Render();
        for (int f = 0; f < frames; f++) {
            Matrix4x4 p = projection;
            // A shift of up to half a pixel each way, in the normalized device space that is two units across.
            p.m02 += 2f * (Halton(f + 1, 2) - 0.5f) / Width;
            p.m12 += 2f * (Halton(f + 1, 3) - 0.5f) / Height;
            camera.projectionMatrix = p;
            camera.Render();
            RenderTexture previous = RenderTexture.active;
            RenderTexture.active = target;
            read.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = previous;
            if (f == 0) File.WriteAllBytes(output + "_rgb.png", read.EncodeToPNG());
            var data = read.GetRawTextureData<byte>();
            for (int i = 0; i < n; i++) {
                float luma = 0.299f * data[3 * i] + 0.587f * data[3 * i + 1] + 0.114f * data[3 * i + 2];
                sum[i] += luma;
                sum2[i] += (double)luma * luma;
                if (f == 0) first[i] = luma;
            }
        }
        var mean = new float[n];
        var spread = new float[n];
        double shimmer = 0, shimmerDark = 0, shimmerMid = 0, shimmerBright = 0;
        int dark = 0, mid = 0, bright = 0, hot = 0;
        for (int i = 0; i < n; i++) {
            double m = sum[i] / frames;
            spread[i] = (float)System.Math.Sqrt(System.Math.Max(0.0, sum2[i] / frames - m * m));
            mean[i] = (float)m;
            int column = i % Width, rowFromTop = Height - 1 - i / Width;
            if (column < x0 || column >= x1 || rowFromTop < y0 || rowFromTop >= y1) continue;
            shimmer += spread[i];
            if (m < 70) {
                shimmerDark += spread[i];
                dark++;
            } else if (m < 140) {
                shimmerMid += spread[i];
                mid++;
            } else {
                shimmerBright += spread[i];
                bright++;
            }
            if (spread[i] > 6f) hot++;
        }
        double detail = 0;
        int steps = 0;
        for (int rowFromTop = y0; rowFromTop < y1 - 1; rowFromTop++) {
            // The row below this one in the picture is the row before it in the array.
            int row = Height - 2 - rowFromTop;
            for (int column = x0; column < x1 - 1; column++) {
                int i = row * Width + column;
                detail += System.Math.Abs(mean[i + 1] - mean[i]) + System.Math.Abs(mean[i + Width] - mean[i]);
                steps += 2;
            }
        }
        Save(output + "_std.png", spread, 8f);
        Save(output + "_mean.png", mean, 1f);
        Save(output + "_f0.png", first, 1f);
        camera.targetTexture = null;
        Object.DestroyImmediate(read);
        Object.DestroyImmediate(target);
        Object.DestroyImmediate(host);
        int inside = System.Math.Max(dark + mid + bright, 1);
        var text = new StringBuilder();
        text.Append($"shimmer {shimmer / inside:F3} (dark {shimmerDark / System.Math.Max(dark, 1):F3} of {100.0 * dark / inside:F0} %, ");
        text.Append($"mid {shimmerMid / System.Math.Max(mid, 1):F3} of {100.0 * mid / inside:F0} %, ");
        text.Append($"bright {shimmerBright / System.Math.Max(bright, 1):F3} of {100.0 * bright / inside:F0} %) ");
        text.Append($"hot {100.0 * hot / inside:F2} % detail {detail / System.Math.Max(steps, 1):F3}");
        return text.ToString();
    }
}
