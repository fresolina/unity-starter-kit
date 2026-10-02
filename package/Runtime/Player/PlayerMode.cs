using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace Lotec.StarterKit {
    /// <summary>How the player is controlling the game right now.</summary>
    public enum PlayerMode {
        /// <summary>Flat screen, mouse and keyboard or gamepad, first person.</summary>
        Desktop,
        /// <summary>Flat screen, tap or click to walk and to interact; drag to look. Web and mobile.</summary>
        PointAndClick,
        /// <summary>Head-mounted display with tracked controllers.</summary>
        VR,
    }

    /// <summary>The player's choice of mode; <see cref="Auto"/> picks from the hardware.</summary>
    public enum PlayerModePreference {
        Auto,
        Desktop,
        PointAndClick,
        VR,
    }

    public static class PlayerModeDetection {
        static readonly List<XRDisplaySubsystem> s_displays = new();

        /// <summary>
        /// Whether an XR display is running: a headset is connected and XR has started. Works with
        /// any XR plug-in (OpenXR, Meta, ...) because it asks the engine, not an SDK.
        /// </summary>
        public static bool IsXrDisplayRunning() {
            SubsystemManager.GetSubsystems(s_displays);
            for (int i = 0; i < s_displays.Count; i++) {
                if (s_displays[i].running) return true;
            }
            return false;
        }

        /// <summary>
        /// Whether touch is the main way of pointing: a phone or tablet, including a mobile browser,
        /// or any device with a touchscreen and no mouse.
        /// </summary>
        public static bool IsTouchPrimary() =>
            Application.isMobilePlatform || (Touchscreen.current != null && Mouse.current == null);

        public static PlayerMode Detect(PlayerModePreference preference) =>
            Resolve(preference, IsXrDisplayRunning(), IsTouchPrimary());

        /// <summary>
        /// The mode to use. A preference for VR without a running display falls back to the flat
        /// mode the hardware suggests, so a saved "VR" never leaves a desktop player with a dead camera.
        /// </summary>
        public static PlayerMode Resolve(PlayerModePreference preference, bool xrRunning, bool touchPrimary) {
            PlayerMode flat = touchPrimary ? PlayerMode.PointAndClick : PlayerMode.Desktop;
            return preference switch {
                PlayerModePreference.Desktop => PlayerMode.Desktop,
                PlayerModePreference.PointAndClick => PlayerMode.PointAndClick,
                PlayerModePreference.VR => xrRunning ? PlayerMode.VR : flat,
                _ => xrRunning ? PlayerMode.VR : flat,
            };
        }
    }
}
