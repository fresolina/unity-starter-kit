using System;
using System.Collections;
using System.Text;
using Acurati.BakedGi;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// Logs once a second how often Baked GI composed its light, and what changed. Start a development build with
    /// <c>-bakedGiProfile</c>; <c>scripts/quest-gpu-profile.ps1</c> collects the lines.
    /// </summary>
    sealed class BakedGiProfileLog : MonoBehaviour {
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Begin() {
            if (!Debug.isDebugBuild || Array.IndexOf(Environment.GetCommandLineArgs(), "-bakedGiProfile") < 0) return;
            DontDestroyOnLoad(new GameObject("Baked GI Profile").AddComponent<BakedGiProfileLog>().gameObject);
        }

        IEnumerator Start() {
            var line = new StringBuilder();
            BakedGiVolume volume = null;
            BakedGiVolume.ComposeCounts last = default;
            int[] lastLights = Array.Empty<int>();
            int lastFrame = 0;
            var second = new WaitForSecondsRealtime(0.1f);
            var low = new float[0];
            var high = new float[0];
            int ticks = 0;
            while (true) {
                yield return second;
                // A sun's strength over the second: how far clouds swing it.
                if (volume != null && volume.IsLoaded) {
                    if (low.Length != volume.BakedLights.Count) {
                        low = new float[volume.BakedLights.Count];
                        high = new float[volume.BakedLights.Count];
                        Array.Fill(low, float.MaxValue);
                    }
                    for (int i = 0; i < low.Length; i++) {
                        Light l = volume.BakedLights[i];
                        float strength = l != null && l.isActiveAndEnabled ? BakedGiPlacement.Multiplier(l).x : 0f;
                        low[i] = Mathf.Min(low[i], strength);
                        high[i] = Mathf.Max(high[i], strength);
                    }
                }
                if (++ticks % 10 != 0) continue;
                if (volume == null || !volume.IsLoaded) {
                    volume = FindAnyObjectByType<BakedGiVolume>();
                    if (volume == null || !volume.IsLoaded) continue;
                    last = volume.Counts;
                    lastLights = new int[volume.LightChanges.Count];
                    for (int i = 0; i < lastLights.Length; i++) lastLights[i] = volume.LightChanges[i];
                    lastFrame = Time.frameCount;
                    continue;
                }
                BakedGiVolume.ComposeCounts now = volume.Counts;
                int composes = now.Composes - last.Composes;
                line.Clear();
                line.Append("[BakedGiProfile] frames=").Append(Time.frameCount - lastFrame)
                    .Append(" composes=").Append(composes)
                    .Append(" blocksPerCompose=").Append(composes > 0 ? (now.Blocks - last.Blocks) / composes : 0)
                    .Append(" of=").Append(volume.LightTexture.width / 8 * (volume.LightTexture.height / 8))
                    .Append(" sky=").Append(now.Sky - last.Sky)
                    .Append(" emission=").Append(now.Emission - last.Emission)
                    .Append(" switches=").Append(now.Switches - last.Switches);
                for (int i = 0; i < lastLights.Length; i++) {
                    int changes = volume.LightChanges[i] - lastLights[i];
                    lastLights[i] = volume.LightChanges[i];
                    if (changes == 0) continue;
                    Light light = volume.BakedLights[i];
                    line.Append(" light:").Append(light != null ? light.name.Replace(' ', '_') : "?").Append('=').Append(changes);
                }
                for (int i = 0; i < low.Length; i++) {
                    Light light = volume.BakedLights[i];
                    if (light != null && light.type == LightType.Directional) {
                        line.Append(" range:").Append(light.name.Replace(' ', '_')).Append('=').Append(low[i].ToString("F3")).Append("..").Append(high[i].ToString("F3"));
                    }
                    low[i] = float.MaxValue;
                    high[i] = 0f;
                }
                Debug.Log(line.ToString());
                last = now;
                lastFrame = Time.frameCount;
            }
        }
    }
}
