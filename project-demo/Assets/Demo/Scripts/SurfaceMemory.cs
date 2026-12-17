using System;
using System.Collections;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using Acurati.ProceduralMaterials;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;

namespace Acurati.Demo {
    /// <summary>
    /// How many large baked texture sets a device holds: makes one more every few seconds, each a red brick of its own
    /// seed at double resolution (2048 x 2048 on a headset) on a small wall in view, so that all stay in use, and logs
    /// ("[SurfaceMemory]") how long each took. It stops at the system's low memory warning or the count asked for;
    /// scripts/quest-surface-memory.ps1 watches the device's memory and stops it before that if little is left. It runs
    /// when the player is started with <c>-surfaceMemory &lt;most sets&gt;</c> in a scene that has a Red Brick surface.
    /// </summary>
    sealed class SurfaceMemory : MonoBehaviour {
        const int Columns = 10;
        const float Size = 0.25f, Spacing = 0.28f;
        // Long enough for a script to read the device's memory.
        const float Pause = 3f;

        int _most;
        bool _low;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin() {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, "-surfaceMemory");
            if (i < 0 || i + 1 >= arguments.Length || !int.TryParse(arguments[i + 1], out int most)) return;
            var measure = new GameObject("Surface Memory").AddComponent<SurfaceMemory>();
            measure._most = most;
            DontDestroyOnLoad(measure.gameObject);
        }

        void OnEnable() => Application.lowMemory += OnLowMemory;

        void OnDisable() => Application.lowMemory -= OnLowMemory;

        void OnLowMemory() {
            _low = true;
            Debug.Log("[SurfaceMemory] low memory");
        }

        IEnumerator Start() {
            SurfaceType brick = null;
            float deadline = Time.realtimeSinceStartup + 60f;
            while (brick == null) {
                if (Time.realtimeSinceStartup > deadline) {
                    Debug.LogError("[SurfaceMemory] No scene with a Red Brick surface: start with -demoScene Procedural_materials_gallery.");
                    yield break;
                }
                yield return null;
                brick = FindObjectsByType<ProceduralSurface>().Select(s => s.Type).FirstOrDefault(t => t != null && t.name == "Red Brick");
            }
            yield return new WaitForSecondsRealtime(5f);
            Material template = Resources.Load<Material>("ProceduralMaterials/Surface Template");
            Transform view = Camera.main.transform;
            Vector3 forward = Vector3.ProjectOnPlane(view.forward, Vector3.up).normalized;
            Quaternion facing = Quaternion.LookRotation(forward);
            Vector3 centre = view.position + forward * 3f;
            Debug.Log($"[SurfaceMemory] start: {SystemInfo.systemMemorySize} MB of memory, texture quality {ProceduralTextureCache.Quality}");
            yield return new WaitForSecondsRealtime(Pause);

            for (int n = 1; n <= _most && !_low; n++) {
                SurfaceType type = Instantiate(brick);
                type.name = $"Brick {n}";
                type.Generator.Seed = 1000 + n;
                type.PerPixel = false;
                type.Resolution = SurfaceResolution.Double;

                var wall = new GameObject(type.name);
                DontDestroyOnLoad(wall);
                var offset = new Vector3(((n - 1) % Columns - (Columns - 1) * 0.5f) * Spacing, ((n - 1) / Columns - 3) * Spacing, 0f);
                wall.transform.SetPositionAndRotation(centre + facing * offset, facing);
                GameObject model = GameObject.CreatePrimitive(PrimitiveType.Cube);
                model.name = "Model";
                Destroy(model.GetComponent<Collider>());
                model.transform.SetParent(wall.transform, false);
                model.transform.localScale = new Vector3(Size, Size, 0.02f);

                var watch = Stopwatch.StartNew();
                ProceduralSurface surface = wall.AddComponent<ProceduralSurface>();
                surface.Template = template;
                surface.Type = type;
                WaitForGpu();
                double milliseconds = watch.Elapsed.TotalMilliseconds;
                Texture map = model.GetComponent<MeshRenderer>().sharedMaterial.mainTexture;
                Debug.Log(string.Format(CultureInfo.InvariantCulture, "[SurfaceMemory] set {0}: {1} x {2} {3}, {4:F0} ms, {5:F0} MB of textures",
                    n, map.width, map.height, map.graphicsFormat, milliseconds, ProceduralTextureCache.Bytes / 1048576.0));
                yield return new WaitForSecondsRealtime(Pause);
            }
            Debug.Log("[SurfaceMemory] Done");
        }

        // Done when the GPU has finished everything asked of it so far.
        static void WaitForGpu() {
            var target = new RenderTexture(4, 4, 0, RenderTextureFormat.ARGB32);
            target.Create();
            AsyncGPUReadback.Request(target).WaitForCompletion();
            Destroy(target);
        }
    }
}
