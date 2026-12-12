using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.XR.OpenXR.Features.Extensions.PerformanceSettings;
#endif

namespace Acurati.Demo
{
    /// <summary>
    /// What the project settings alone do not turn on in a headset: the foveation level, which Unity starts at 0, and a hint
    /// for sustained high GPU performance. The higher GPU levels of a Quest 3 also come from project settings: the level trading
    /// that <c>QuestGpuTrading</c> puts in the manifest, and OpenXR's dynamic resolution pinned at 1, as scaling it breaks
    /// the Mobile renderer's on-tile post-processing.
    /// Starts by itself in every scene.
    /// </summary>
    public class HeadsetRendering : MonoBehaviour
    {
        // The headset's highest. With Dynamic Foveation on (OpenXR, Foveated Rendering) it is a maximum: the headset
        // applies less while the GPU has time to spare.
        const float FoveationLevel = 1f;

        readonly List<XRDisplaySubsystem> _displays = new();
        XRDisplaySubsystem _display;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Launch() {
            DontDestroyOnLoad(new GameObject("Headset Rendering", typeof(HeadsetRendering)));
        }

        // XR can start after the first scene, and start again. Set once per start, so that code can change it afterwards.
        void Update() {
            if (_display != null && _display.running) return;
            SubsystemManager.GetSubsystems(_displays);
            _display = null;
            foreach (XRDisplaySubsystem display in _displays) {
                if (display.running) _display = display;
            }
            if (_display == null) return;
            _display.foveatedRenderingLevel = FoveationLevel;
            _display.foveatedRenderingFlags = XRDisplaySubsystem.FoveatedRenderingFlags.GazeAllowed;
#if UNITY_ANDROID && !UNITY_EDITOR
            XrPerformanceSettingsFeature.SetPerformanceLevelHint(PerformanceDomain.Gpu, PerformanceLevelHint.SustainedHigh);
#endif
        }
    }
}
