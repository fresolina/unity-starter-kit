using System.Collections.Generic;
using System.IO;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Acurati.Radiosity;

// Lights the radiosity cabin with a flashlight only and saves the bounce alone (with GI minus without).
public static class PatchTest {
    const int W = 640, H = 360, Sweep = 9;

    struct Shot { public string Name; public Vector3 From, At, Eye, Look; }

    static List<Shot> Shots() {
        var list = new List<Shot> {
            new Shot { Name = "corner", From = new Vector3(-1.6f, 1.4f, 0.9f), At = new Vector3(-2.7f, 0.5f, 2.5f), Eye = new Vector3(0.2f, 1.7f, -1.2f), Look = new Vector3(-2.3f, 0.7f, 2.2f) },
            new Shot { Name = "floor", From = new Vector3(0.6f, 1.4f, -1.2f), At = new Vector3(1.5f, 0f, -0.5f), Eye = new Vector3(-0.8f, 1.9f, -2.2f), Look = new Vector3(1.8f, 0.3f, 0f) },
            new Shot { Name = "eastwall", From = new Vector3(1.6f, 1.4f, -0.6f), At = new Vector3(3f, 1f, -0.3f), Eye = new Vector3(0.2f, 1.7f, 1.0f), Look = new Vector3(2.8f, 0.8f, -1.0f) },
        };
        for (int i = 0; i < Sweep; i++) {
            list.Add(new Shot { Name = "sweep" + i, From = new Vector3(-0.9f, 1.3f, 1.1f), At = new Vector3(-2.3f + i * 0.15f, 0.25f, 2.5f),
                Eye = new Vector3(0.2f, 1.7f, -1.2f), Look = new Vector3(-1.6f, 0.5f, 2.2f) });
        }
        return list;
    }

    public static string Budget(string dir, string tag, int near, int total) {
        var f = System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic;
        var t = typeof(Acurati.Radiosity.Editor.RadiosityBaker);
        var b = t.GetField("Mode", f); var l = t.GetField("LinksPerTexel", f);
        object b0 = b.GetValue(null), l0 = l.GetValue(null);
        b.SetValue(null, near); l.SetValue(null, total);
        try { return Run(dir, tag, true); } finally { b.SetValue(null, b0); l.SetValue(null, l0); }
    }

    public static string Score(string dir, string tags) {
        var shots = Shots();
        var text = new System.Text.StringBuilder();
        foreach (string tag in tags.Split(',')) {
            double diff = 0, sum = 0, stepErr = 0, step = 0, stepNow = 0; float[] px = null, py = null;
            foreach (var s in shots) {
                float[] x = Load($"{dir}/{tag}-{s.Name}.bin"), y = Load($"{dir}/fine-{s.Name}.bin");
                bool stepping = s.Name.StartsWith("sweep") && s.Name != "sweep0";
                for (int p = 0; p < W * H; p++) {
                    float lx = Lum(x, p * 6), ly = Lum(y, p * 6);
                    diff += Mathf.Abs(lx - ly); sum += ly;
                    if (stepping) {
                        float dx = lx - Lum(px, p * 6), dy = ly - Lum(py, p * 6);
                        stepErr += Mathf.Abs(dx - dy); step += Mathf.Abs(dy); stepNow += Mathf.Abs(dx);
                    }
                }
                px = x; py = y;
            }
            text.AppendLine($"{tag}: diff {diff / sum:P0}; sweep step size {stepNow / step:P0}, mismatch {stepErr / step:P0}");
        }
        return text.ToString();
    }

    public static string Run(string dir, string tag, bool bake) {
        var scene = EditorSceneManager.OpenScene("Assets/_Samples/precomputed-radiosity/Cabin/Cabin.unity");
        var volume = Object.FindAnyObjectByType<RadiosityVolume>();
        string summary = bake ? Acurati.Radiosity.Editor.RadiosityBaker.Bake(volume) : "no bake";
        bool full = tag.StartsWith("full");
        if (!full) foreach (var l in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)) l.enabled = false;
        if (!full) {
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = Color.black;
        RenderSettings.ambientProbe = new SphericalHarmonicsL2();
        RenderSettings.reflectionIntensity = 0f;
        }
        var torch = new GameObject("Torch").AddComponent<Light>();
        torch.type = LightType.Spot; torch.spotAngle = 35f; torch.innerSpotAngle = 20f; torch.range = 9f;
        torch.intensity = full ? 0f : 8f; torch.color = Color.white; torch.shadows = LightShadows.Soft;
        var camera = new GameObject("Eye").AddComponent<Camera>();
        camera.fieldOfView = 65f;
        camera.clearFlags = CameraClearFlags.SolidColor; camera.backgroundColor = Color.black;
        camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
        var target = new RenderTexture(W, H, 24, RenderTextureFormat.ARGBFloat);
        camera.targetTexture = target;
        var read = new Texture2D(W, H, TextureFormat.RGBAFloat, false, true);
        Directory.CreateDirectory(dir);
        foreach (Shot shot in Shots()) {
            torch.transform.position = shot.From; torch.transform.LookAt(shot.At);
            camera.transform.position = shot.Eye; camera.transform.LookAt(shot.Look);
            Shader.EnableKeyword(RadiosityVolume.Keyword);
            for (int i = 0; i < 40; i++) camera.Render();
            Color[] lit = Read(read, target);
            Shader.DisableKeyword(RadiosityVolume.Keyword);
            camera.Render();
            Color[] direct = Read(read, target);
            Shader.EnableKeyword(RadiosityVolume.Keyword);
            using var w = new BinaryWriter(File.Create($"{dir}/{tag}-{shot.Name}.bin"));
            for (int i = 0; i < lit.Length; i++) {
                for (int c = 0; c < 3; c++) w.Write(lit[i][c] - direct[i][c]);
                for (int c = 0; c < 3; c++) w.Write(lit[i][c]);
            }
        }
        camera.targetTexture = null;
        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene);
        return summary;
    }

    static Color[] Read(Texture2D read, RenderTexture target) {
        RenderTexture.active = target;
        read.ReadPixels(new Rect(0, 0, W, H), 0, 0);
        RenderTexture.active = null;
        return read.GetPixels();
    }

    // Contact sheet: a row per shot; bounce as is, bounce from single texels, their difference x4, the lit view.
    public static string Compare(string dir) {
        var shots = Shots();
        var names = new[] { "corner", "floor", "eastwall", "sweep0", "sweep4", "sweep8" };
        var sheet = new Texture2D(W * 4, H * names.Length, TextureFormat.RGB24, false);
        var text = new System.Text.StringBuilder();
        var a = new Dictionary<string, float[]>(); var b = new Dictionary<string, float[]>();
        foreach (var s in shots) { a[s.Name] = Load($"{dir}/now-{s.Name}.bin"); b[s.Name] = Load($"{dir}/fine-{s.Name}.bin"); }
        foreach (var s in shots) {
            float[] x = a[s.Name], y = b[s.Name];
            double diff = 0, sum = 0, sumX = 0, lit = 0; var rel = new List<float>();
            for (int p = 0; p < W * H; p++) {
                float lx = Lum(x, p * 6), ly = Lum(y, p * 6);
                diff += Mathf.Abs(lx - ly); sum += ly; sumX += lx; lit += Lum(y, p * 6 + 3);
                if (ly > 0.002f) rel.Add(Mathf.Abs(lx - ly) / ly);
            }
            rel.Sort();
            text.AppendLine($"{s.Name}: bounce mean now {sumX / (W * H):F4} fine {sum / (W * H):F4} (whole lit image {lit / (W * H):F4}); mean abs diff {diff / sum:P0} of the bounce; per pixel median {rel[rel.Count / 2]:P0}, 95th pct {rel[(int)(rel.Count * 0.95f)]:P0}");
        }
        // Along the sweep: how far each step's change in the bounce differs between the two.
        double err = 0, change = 0, changeNow = 0;
        for (int i = 1; i < Sweep; i++)
            for (int p = 0; p < W * H; p++) {
                float dx = Lum(a["sweep" + i], p * 6) - Lum(a["sweep" + (i - 1)], p * 6);
                float dy = Lum(b["sweep" + i], p * 6) - Lum(b["sweep" + (i - 1)], p * 6);
                err += Mathf.Abs(dx - dy); change += Mathf.Abs(dy); changeNow += Mathf.Abs(dx);
            }
        text.AppendLine($"sweep step change: now {changeNow / change:P0} of fine's size, mismatch {err / change:P0}");
        for (int row = 0; row < names.Length; row++) {
            float[] x = a[names[row]], y = b[names[row]];
            var bright = new List<float>();
            for (int p = 0; p < W * H; p++) bright.Add(Lum(y, p * 6));
            bright.Sort();
            float exposure = 0.7f / Mathf.Max(bright[(int)(bright.Count * 0.99f)], 1e-4f);
            for (int p = 0; p < W * H; p++) {
                int px = p % W, py = (names.Length - 1 - row) * H + p / W;
                sheet.SetPixel(px, py, Shade(x, p * 6, exposure));
                sheet.SetPixel(W + px, py, Shade(y, p * 6, exposure));
                float d = Mathf.Abs(Lum(x, p * 6) - Lum(y, p * 6)) * exposure * 4f;
                sheet.SetPixel(2 * W + px, py, new Color(d, d, d).gamma);
                sheet.SetPixel(3 * W + px, py, Shade(x, p * 6 + 3, exposure * 0.25f));
            }
        }
        File.WriteAllBytes($"{dir}/sheet.png", sheet.EncodeToPNG());
        return text.ToString();
    }

    static float[] Load(string path) {
        byte[] bytes = File.ReadAllBytes(path);
        var f = new float[bytes.Length / 4];
        System.Buffer.BlockCopy(bytes, 0, f, 0, bytes.Length);
        return f;
    }

    static float Lum(float[] f, int i) => 0.2126f * f[i] + 0.7152f * f[i + 1] + 0.0722f * f[i + 2];

    static Color Shade(float[] f, int i, float e) => new Color(Mathf.Clamp01(f[i] * e), Mathf.Clamp01(f[i + 1] * e), Mathf.Clamp01(f[i + 2] * e)).gamma;
}
