using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Acurati.ProceduralMaterials;
using Acurati.TexelLinkedGi;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Sky = Acurati.DynamicSky.DynamicSky;

namespace Acurati.Demo {
    /// <summary>
    /// Checks in a player that URP Lit and a Shader Graph Lit material read Texel Linked GI's light through Unity's lightmap slot as
    /// Texel Linked GI/Lit reads it (Docs/texel-linked-realtime-gi/design.md, Unity's lightmap slot). In Playground, once the light has
    /// settled at 13:00: every renderer that reads the volume's lightmap is made flat grey in each of those shaders, and in URP Lit with no
    /// lightmap, which must differ; contact occlusion and Reflections Follow Light are off, which the stock shaders do not have. Four views,
    /// rendered in HDR by a camera of its own, each logged against Texel Linked GI/Lit rendered in the same frame, as the auto exposure,
    /// the clouds and the candles change from one frame to the next. Then the scene as it is, with the lightmap and without: only per pixel
    /// procedural surfaces (GiSelector.PerPixelSurfaces) read it there. Started with <c>-texelLinkedGiLightmapCheck</c> on the
    /// command line or <c>lightmapCheck</c> in the page's address, with Playground as the first scene; its lines start with its tag.
    /// </summary>
    sealed class TexelLinkedGiLightmapCheck : MonoBehaviour {
        const string Tag = "[TexelLinkedGiLightmapCheck]";
        const string LightmapName = "Texel Linked GI Lightmap";
        const int Width = 480, Height = 270;
        static readonly int s_occlusionOn = Shader.PropertyToID("_TexelLinkedGiAoOn");
        static readonly int s_reflectionsFollow = Shader.PropertyToID("_TexelLinkedGiReflectionsFollowLight");

        [NoAutoStaticsCleanup] // Fixed views shared across play sessions.
        static readonly (string name, Vector3 from, Vector3 to)[] s_views = {
            ("start", new Vector3(-0.29f, 1.65f, -9.08f), new Vector3(-0.29f, 1.3f, 0f)),
            ("north room", new Vector3(-4f, 1.7f, 0.6f), new Vector3(4f, 0.8f, 4f)),
            ("cabin", new Vector3(-10.6f, 1.8f, -4.4f), new Vector3(-8.8f, 0.8f, -1.6f)),
            ("shed", new Vector3(1.9f, 1.8f, -11f), new Vector3(-1.2f, 0.8f, -14f)),
            ("cellar", new Vector3(-10.3f, -0.8f, -3.2f), new Vector3(-9.9f, -1.35f, 1.4f)),
        };

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin() {
            string url = Application.absoluteURL ?? "";
            if (Array.IndexOf(Environment.GetCommandLineArgs(), "-texelLinkedGiLightmapCheck") < 0 && !url.Contains("lightmapCheck")) return;
            var check = new GameObject("Texel Linked GI Lightmap Check").AddComponent<TexelLinkedGiLightmapCheck>();
            DontDestroyOnLoad(check.gameObject);
        }

        IEnumerator Start() {
            float deadline = Time.realtimeSinceStartup + 60f;
            TexelLinkedGiVolume volume = null;
            while (volume == null || !volume.IsRunning) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError($"{Tag} Failed: no running Texel Linked GI Volume.");
                    yield break;
                }
                yield return null;
                volume = FindAnyObjectByType<TexelLinkedGiVolume>();
            }
            Sky sky = FindAnyObjectByType<Sky>();
            if (sky != null) {
                sky.ClockSpeed = 0f;
                sky.TimeOfDay = 13f;
            }
            // Playground leaves its shed and cellar without any light, which would leave nothing to compare there.
            foreach (string name in new[] { "Level/Shed/Lanterns/Lantern 1", "Level/Cellar/Cellar Lantern" }) {
                GameObject lantern = GameObject.Find(name);
                if (lantern != null) lantern.transform.Find("Light").gameObject.SetActive(true);
            }
            while (ProceduralTextureCache.Unfinished > 0 && Time.realtimeSinceStartup < deadline + 60f) yield return null;
            yield return new WaitForSecondsRealtime(5f);

            LightmapData[] lightmaps = LightmapSettings.lightmaps;
            int index = Array.FindIndex(lightmaps, l => l.lightmapColor != null && l.lightmapColor.name == LightmapName);
            MeshRenderer[] readers = FindObjectsByType<MeshRenderer>().Where(r => index >= 0 && r.lightmapIndex == index).ToArray();
            Debug.Log($"{Tag} setup {SystemInfo.graphicsDeviceType}, {Application.platform}, {lightmaps.Length} lightmaps, ours at {index}, "
                + $"{readers.Length} renderers read it, mode {LightmapSettings.lightmapsMode}; lightmaps ["
                + string.Join(", ", lightmaps.Select((l, i) => $"{i} {(l == null ? "none" : l.lightmapColor == null ? "no colour" : l.lightmapColor.name)}"))
                + "], renderers by lightmap ["
                + string.Join(", ", FindObjectsByType<MeshRenderer>().GroupBy(r => r.lightmapIndex).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}"))
                + "]");
            Material urp = Resources.Load<Material>("TexelLinkedGiLightmapCheck/URP Lit"), graph = Resources.Load<Material>("TexelLinkedGiLightmapCheck/Shader Graph Lit");
            if (index < 0 || readers.Length == 0 || urp == null || graph == null) {
                Debug.LogError($"{Tag} Failed: no lightmap of the volume's, no renderer reading it, or a material missing.");
                yield break;
            }
            var own = new Material(Shader.Find("Texel Linked GI/Lit"));
            own.SetColor("_BaseColor", urp.GetColor("_BaseColor"));
            own.SetFloat("_Smoothness", 0f);
            own.SetFloat("_Metallic", 0f);
            var kept = readers.ToDictionary(r => r, r => r.sharedMaterials);
            int perPixel = readers.Count(r => r.sharedMaterials.Any(m => m != null && m.shader.name.StartsWith("Procedural Materials/")));
            Debug.Log($"{Tag} {perPixel} of them have per pixel surfaces");
            int occlusion = Shader.GetGlobalInteger(s_occlusionOn), reflections = Shader.GetGlobalInteger(s_reflectionsFollow);
            var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf) { antiAliasing = 1 };
            var ownTarget = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf) { antiAliasing = 1 };
            var go = new GameObject("Lightmap Check Camera");
            var camera = go.AddComponent<Camera>();
            camera.stereoTargetEye = StereoTargetEyeMask.None;
            camera.fieldOfView = 70f;
            camera.nearClipPlane = 0.05f;
            camera.allowHDR = true;
            camera.targetTexture = target;
            camera.enabled = false;
            UniversalAdditionalCameraData data = go.AddComponent<UniversalAdditionalCameraData>();
            data.renderPostProcessing = false;
            data.antialiasing = AntialiasingMode.None;
            var variants = new (string name, Material material, bool lightmap)[] {
                ("URP Lit", urp, true), ("Shader Graph Lit", graph, true), ("URP Lit without the lightmap", urp, false),
                // The reference against itself: what the comparison cannot tell.
                ("Texel Linked GI/Lit itself", own, true),
            };
            int failed = 0;
            foreach ((string name, Vector3 from, Vector3 to) in s_views) {
                go.transform.SetPositionAndRotation(from, Quaternion.LookRotation(to - from));
                string line = $"{Tag} view {name}:";
                foreach ((string variant, Material material, bool lightmap) in variants) {
                    Shader.SetGlobalInteger(s_occlusionOn, 0);
                    Shader.SetGlobalInteger(s_reflectionsFollow, 0);
                    Dress(readers, own, index);
                    camera.targetTexture = ownTarget;
                    camera.Render();
                    Dress(readers, material, lightmap ? index : -1);
                    camera.targetTexture = target;
                    camera.Render();
                    float[] reference = null, luminance = null;
                    yield return Read(ownTarget, result => reference = result);
                    yield return Read(target, result => luminance = result);
                    if (reference == null || luminance == null) {
                        Debug.LogError($"{Tag} Failed: the readback of {variant} in {name} failed.");
                        yield break;
                    }
                    float mean = reference.Average();
                    Save($"{name} - {variant}", luminance, mean);
                    if (material == own) Save($"{name} - reference", reference, mean);
                    (double whole, float most) = Difference(reference, luminance);
                    bool expected = lightmap ? whole <= 0.01 : most >= 0.5f;
                    failed += expected ? 0 : 1;
                    line += string.Format(CultureInfo.InvariantCulture, " {0} (mean {1:G3}) off by {2:P2} on the whole, 99 % of pixels within {3:P1}{4};", variant, mean,
                        whole, most, expected ? "" : " (NOT AS EXPECTED)");
                }
                Shader.SetGlobalInteger(s_occlusionOn, occlusion);
                Shader.SetGlobalInteger(s_reflectionsFollow, reflections);
                Undress(kept, -1);
                camera.targetTexture = ownTarget;
                camera.Render();
                Undress(kept, index);
                camera.targetTexture = target;
                camera.Render();
                float[] without = null, asPlayed = null;
                yield return Read(ownTarget, result => without = result);
                yield return Read(target, result => asPlayed = result);
                if (without == null || asPlayed == null) {
                    Debug.LogError($"{Tag} Failed: the readback of the scene as it is in {name} failed.");
                    yield break;
                }
                Save($"{name} - as played", asPlayed, asPlayed.Average());
                double read = Difference(without, asPlayed).whole;
                bool right = perPixel > 0 ? read >= 0.01 : read <= 0.01;
                failed += right ? 0 : 1;
                line += string.Format(CultureInfo.InvariantCulture, " as played (mean {0:G3}) off by {1:P2} from the same without the lightmap{2}", asPlayed.Average(), read,
                    right ? "" : " (NOT AS EXPECTED)");
                Debug.Log(line);
            }
            Undress(kept, index);
            Shader.SetGlobalInteger(s_occlusionOn, occlusion);
            Shader.SetGlobalInteger(s_reflectionsFollow, reflections);
            Destroy(go);
            target.Release();
            ownTarget.Release();
            Debug.Log(failed == 0 ? $"{Tag} Done: as expected" : $"{Tag} Done: {failed} not as expected");
        }

        static void Dress(MeshRenderer[] readers, Material material, int lightmap) {
            foreach (MeshRenderer reader in readers) {
                reader.sharedMaterials = Enumerable.Repeat(material, reader.sharedMaterials.Length).ToArray();
                reader.lightmapIndex = lightmap;
            }
        }

        static void Undress(Dictionary<MeshRenderer, Material[]> kept, int lightmap) {
            foreach (KeyValuePair<MeshRenderer, Material[]> entry in kept) {
                entry.Key.sharedMaterials = entry.Value;
                entry.Key.lightmapIndex = lightmap;
            }
        }

        // Reads a picture's luminance back, without waiting for the GPU on the main thread, which a web player cannot.
        static IEnumerator Read(RenderTexture target, Action<float[]> done) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(target, 0, TextureFormat.RGBAHalf);
            while (!request.done) yield return null;
            if (request.hasError) {
                done(null);
                yield break;
            }
            ushort[] halves = request.GetData<ushort>().ToArray();
            var luminance = new float[Width * Height];
            for (int i = 0; i < luminance.Length; i++) {
                luminance[i] = 0.2126f * Mathf.HalfToFloat(halves[i * 4]) + 0.7152f * Mathf.HalfToFloat(halves[i * 4 + 1])
                    + 0.0722f * Mathf.HalfToFloat(halves[i * 4 + 2]);
            }
            done(luminance);
        }

        // A picture to look at, in the app's files, exposed for the view's mean: a number alone does not say whether the camera saw the rooms.
        static void Save(string name, float[] luminance, float mean) {
            if (Application.platform == RuntimePlatform.WebGLPlayer) return;
            var grey = new byte[luminance.Length];
            for (int i = 0; i < grey.Length; i++) grey[i] = (byte)(255f * Mathf.LinearToGammaSpace(Mathf.Clamp01(0.18f * luminance[i] / Mathf.Max(mean, 1e-6f))));
            string folder = System.IO.Path.Combine(Application.persistentDataPath, "LightmapCheck");
            System.IO.Directory.CreateDirectory(folder);
            byte[] png = ImageConversion.EncodeArrayToPNG(grey, UnityEngine.Experimental.Rendering.GraphicsFormat.R8_UNorm, Width, Height);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(folder, name.Replace('/', '-') + ".png"), png);
        }

        // The whole view's difference against its light, and the relative difference that 99 % of the lit pixels stay within.
        static (double whole, float most) Difference(float[] reference, float[] other) {
            double off = 0, sum = 0;
            var relative = new List<float>(reference.Length);
            for (int i = 0; i < reference.Length; i++) {
                off += Math.Abs(other[i] - reference[i]);
                sum += reference[i];
                if (reference[i] > 1e-4f) relative.Add(Math.Abs(other[i] / reference[i] - 1f));
            }
            relative.Sort();
            return (sum > 0 ? off / sum : 0, relative.Count > 0 ? relative[(int)(relative.Count * 0.99f)] : 0f);
        }
    }
}
