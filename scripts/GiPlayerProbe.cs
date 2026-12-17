// In a disposable demo copy, put this file in Assets and build a development player with
// Rooms and Playground2 as scenes 0 and 1. Check for four GI_PROBE visits, completion and
// any errors in the player log. The probe exits the player after checking texture recovery.
#if DEVELOPMENT_BUILD && !UNITY_EDITOR
using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using Acurati.BakedGi;

namespace Acurati.Demo {
    public sealed class GiPlayerProbe : MonoBehaviour {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Boot() {
            var go = new GameObject("GI probe");
            DontDestroyOnLoad(go);
            go.AddComponent<GiPlayerProbe>();
        }

        IEnumerator Start() {
            Application.runInBackground = true;
            Debug.Log("GI_PROBE start " + SystemInfo.graphicsDeviceType);
            for (int visit = 0; visit < 4; visit++) {
                if (visit > 0) yield return SceneManager.LoadSceneAsync(visit % 2);
                yield return null;
                var volume = FindAnyObjectByType<BakedGiVolume>();
                if (!volume || !volume.IsLoaded) throw new System.Exception("GI initial load failed");
                volume.enabled = false;
                volume.ShadowMasks = false;
                volume.enabled = true;
                yield return null;
                if (!volume.IsLoaded || volume.MaskTileCount != 0) throw new System.Exception("GI disabled masks failed");
                var timer = System.Diagnostics.Stopwatch.StartNew();
                volume.ShadowMasks = true;
                double ms = timer.Elapsed.TotalMilliseconds;
                if (volume.MaskTileCount == 0) throw new System.Exception("GI first enable failed");
                for (int step = 0; step <= 2; step++) {
                    foreach (var door in volume.Switches) if (door) door.Open = step * 0.5f;
                    yield return null;
                    if (!volume.LightTexture.IsCreated()) throw new System.Exception("GI missing texture");
                }
                int count = volume.MaskTileCount;
                volume.LightTexture.Release();
                yield return null;
                yield return null;
                if (!volume.LightTexture.IsCreated() || volume.MaskTileCount != count)
                    throw new System.Exception("GI texture recovery failed");
                Debug.Log($"GI_PROBE visit={visit} scene={SceneManager.GetActiveScene().name} tiles={count} enableMs={ms:F2}");
            }
            Debug.Log("GI_PROBE completed");
            Application.Quit();
        }
    }
}
#endif
