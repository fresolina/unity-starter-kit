using System;
using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Acurati.Demo
{
    /// <summary>
    /// Asks the headset for a display refresh rate (XR_FB_display_refresh_rate), which the OpenXR plug-in does not do by
    /// itself: without it a Quest runs at 72 Hz. Set the rate in Project Settings, OpenXR, on the Android tab.
    /// </summary>
#if UNITY_EDITOR
    [UnityEditor.XR.OpenXR.Features.OpenXRFeature(
        UiName = "Display Refresh Rate",
        Desc = "Asks the headset for a display refresh rate.",
        Company = "Acurati",
        Version = "1.0.0",
        OpenxrExtensionStrings = Extension,
        BuildTargetGroups = new[] { UnityEditor.BuildTargetGroup.Android },
        FeatureId = "com.acurati.demo.feature.displayrefreshrate")]
#endif
    public class DisplayRefreshRateFeature : OpenXRFeature
    {
        const string Extension = "XR_FB_display_refresh_rate";

        [SerializeField, Tooltip("In hertz. One the headset offers: a Quest 3 has 72, 80, 90 and 120.")]
        float _refreshRate = 90f;

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int GetInstanceProcAddr(ulong instance, [MarshalAs(UnmanagedType.LPStr)] string name, out IntPtr function);

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        delegate int RequestDisplayRefreshRate(ulong session, float refreshRate);

        RequestDisplayRefreshRate _request;

        protected override bool OnInstanceCreate(ulong instance) {
            _request = null;
            // A runtime without the extension keeps its own rate, which is no fault.
            if (!OpenXRRuntime.IsExtensionEnabled(Extension)) return true;
            var getAddress = Marshal.GetDelegateForFunctionPointer<GetInstanceProcAddr>(xrGetInstanceProcAddr);
            int result = getAddress(instance, "xrRequestDisplayRefreshRateFB", out IntPtr address);
            if (result < 0 || address == IntPtr.Zero) {
                Debug.LogError($"[DisplayRefreshRate] The runtime has {Extension} but no xrRequestDisplayRefreshRateFB ({result}).");
                return true;
            }
            _request = Marshal.GetDelegateForFunctionPointer<RequestDisplayRefreshRate>(address);
            return true;
        }

        protected override void OnSessionBegin(ulong session) {
            if (_request == null) return;
            int result = _request(session, _refreshRate);
            if (result < 0) Debug.LogWarning($"[DisplayRefreshRate] The headset refused {_refreshRate} Hz ({result}).");
        }
    }
}
