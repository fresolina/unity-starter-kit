using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Acurati.ProceduralMaterials;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Acurati.Demo {
    /// <summary>
    /// What Procedural Materials cost on a device, headsets included: fills the view with a wall, per pixel and baked in turn,
    /// next to a wall of URP Lit without textures, some rounds of them, and logs when each begins and ends
    /// ("[SurfaceBench]"), for a script that reads the device's GPU time in between (scripts/quest-surface-bench.ps1).
    /// The view is held straight at the wall, however the headset is turned. Every case is first shown once and logged as
    /// "look", for a screenshot. It runs when the player is started with <c>-surfaceBench &lt;seconds a case&gt;</c> and
    /// shows the surface gallery, which has the types it measures.
    /// </summary>
    sealed class SurfaceBench : MonoBehaviour {
        const int Rounds = 3;
        // Long enough for a script to see the log's line and take its screenshot, which takes the headset some seconds.
        const float LookSeconds = 14f;
        static readonly string[] TypeNames = { "Red Brick", "Oak Floor", "White Wall Tiles" };
        static readonly float[] Distances = { 1.2f, 4f };
        // Far from the gallery, so that nothing of it is in the way.
        static readonly Vector3 Eye = new Vector3(0f, 100f, 0f);

        struct Case {
            public string Name;
            public float Distance;
            public GameObject Wall;
        }

        float _seconds;
        bool _holding;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin() {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, "-surfaceBench");
            if (i < 0 || i + 1 >= arguments.Length ||
                !float.TryParse(arguments[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds)) return;
            var bench = new GameObject("Surface Bench").AddComponent<SurfaceBench>();
            bench._seconds = seconds;
            DontDestroyOnLoad(bench.gameObject);
        }

        IEnumerator Start() {
            SurfaceType[] types = null;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (types == null) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError($"[SurfaceBench] No scene with the types {string.Join(", ", TypeNames)}: start with -demoScene Procedural_materials_gallery.");
                    yield break;
                }
                yield return null;
                SurfaceType[] shown = FindObjectsByType<ProceduralSurface>().Select(s => s.Type).ToArray();
                if (TypeNames.All(n => shown.Any(t => t != null && t.name == n))) {
                    types = TypeNames.Select(n => shown.First(t => t != null && t.name == n)).ToArray();
                }
            }
            // The player has landed and the shaders of the scene are compiled.
            yield return new WaitForSecondsRealtime(3f);
            foreach (Renderer renderer in FindObjectsByType<Renderer>()) renderer.enabled = false;
            // The gallery bakes the same types: what it made is dropped, so that making them is timed here.
            yield return new WaitWhile(() => ProceduralTextureCache.Generating);
            ProceduralTextureCache.Clear();

            Debug.Log($"[SurfaceBench] device {SystemInfo.graphicsDeviceType}, quality {QualitySettings.names[QualitySettings.GetQualityLevel()]}, "
                + $"texture quality {ProceduralTextureCache.Quality}");
            var cases = new List<Case>();
            foreach (float distance in Distances) {
                string at = distance.ToString(CultureInfo.InvariantCulture) + " m";
                cases.Add(new Case { Name = $"{at}, URP Lit without textures", Distance = distance, Wall = Wall(distance, null) });
                foreach (SurfaceType type in types) {
                    foreach (bool perPixel in new[] { true, false }) {
                        SurfaceType copy = Instantiate(type);
                        copy.name = type.name;
                        copy.PerPixel = perPixel;
                        string name = $"{at}, {type.name}, {(perPixel ? "per pixel" : "baked")}";
                        long bytes = ProceduralTextureCache.Bytes;
                        var watch = Stopwatch.StartNew();
                        GameObject wall = Wall(distance, copy);
                        ProceduralTextureCache.Finish();
                        WaitForGpu();
                        Debug.Log(string.Format(CultureInfo.InvariantCulture, "[SurfaceBench] made {0}: {1:F0} ms, {2:F1} MB of textures",
                            name, watch.Elapsed.TotalMilliseconds, (ProceduralTextureCache.Bytes - bytes) / 1048576.0));
                        cases.Add(new Case { Name = name, Distance = distance, Wall = wall });
                        yield return null;
                    }
                }
            }

            _holding = true;
            foreach (Case c in cases) {
                c.Wall.SetActive(true);
                Debug.Log($"[SurfaceBench] look {c.Name}");
                yield return new WaitForSecondsRealtime(LookSeconds);
                c.Wall.SetActive(false);
            }
            for (int round = 0; round < Rounds; round++) {
                foreach (Case c in cases) {
                    c.Wall.SetActive(true);
                    Debug.Log($"[SurfaceBench] begin {round} {c.Name}");
                    yield return new WaitForSecondsRealtime(_seconds);
                    Debug.Log($"[SurfaceBench] end {round} {c.Name}");
                    c.Wall.SetActive(false);
                }
            }
            Debug.Log("[SurfaceBench] Done");
        }

        // A wall that covers the view from its distance, fitted where it stands and then switched off until its turn.
        static GameObject Wall(float distance, SurfaceType type) {
            var root = new GameObject(type != null ? type.name : "Untextured");
            DontDestroyOnLoad(root);
            root.transform.position = Eye + Vector3.forward * (distance + 0.05f);
            GameObject model = GameObject.CreatePrimitive(PrimitiveType.Cube);
            model.name = "Model";
            Destroy(model.GetComponent<Collider>());
            model.transform.SetParent(root.transform, false);
            model.transform.localScale = new Vector3(6f * distance, 6f * distance, 0.1f);
            if (type != null) {
                root.AddComponent<ProceduralSurface>().Type = type;
            } else {
                // A primitive's own material is not URP's: in a player it draws magenta, at the cost of no lighting.
                model.GetComponent<MeshRenderer>().sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            }
            root.SetActive(false);
            return root;
        }

        // Done when the GPU has finished everything asked of it so far.
        static void WaitForGpu() {
            var target = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32);
            target.Create();
            AsyncGPUReadback.Request(target).WaitForCompletion();
            Object.Destroy(target);
        }

        void OnEnable() => Application.onBeforeRender += Hold;

        void OnDisable() => Application.onBeforeRender -= Hold;

        // Moves the camera's parent so that the camera stands at the same place and looks the same way however the head is
        // moved. After the head's pose has been applied, just before rendering.
        [UnityEngine.Scripting.Preserve]
        [BeforeRenderOrder(10000)]
        void Hold() {
            Camera view = Camera.main;
            if (!_holding || view == null) return;
            Transform eye = view.transform;
            if (eye.parent == null) {
                eye.SetPositionAndRotation(Eye, Quaternion.identity);
                return;
            }
            eye.parent.rotation = Quaternion.Inverse(eye.localRotation);
            eye.parent.position += Eye - eye.position;
        }
    }
}
