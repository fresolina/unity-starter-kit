using System.Collections.Generic;
#if UNITY_WEBGL && !UNITY_EDITOR
using System.Runtime.InteropServices;
#endif
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;

namespace Acurati.StarterKit {
    /// <summary>How the player is controlling the game right now.</summary>
    public enum PlayerMode {
        /// <summary>Flat screen, mouse and keyboard or gamepad, first person.</summary>
        Desktop,
        /// <summary>Flat screen, tap or click to walk and to interact; drag to look. Web and mobile.</summary>
        PointAndClick,
        /// <summary>Head-mounted display with tracked controllers.</summary>
        VR,
        /// <summary>Touchscreen, first or third person: a virtual joystick walks, dragging looks, actions are tapped.</summary>
        VirtualJoystick,
    }

    /// <summary>The player's choice of mode; <see cref="Auto"/> picks from the hardware.</summary>
    public enum PlayerModePreference {
        Auto,
        Desktop,
        PointAndClick,
        VirtualJoystick,
        VR,
    }

    /// <summary>What modes have in common, for code that cares about that rather than the mode.</summary>
    public static class PlayerModeTraits {
        /// <summary>Whether actions are tapped on screen, with a menu button, rather than run by keys or controller buttons.</summary>
        public static bool TapsActions(this PlayerMode mode) => mode is PlayerMode.PointAndClick or PlayerMode.VirtualJoystick;

        /// <summary>Whether the player, in first person, acts on what is at the screen centre.</summary>
        public static bool AimsWithScreenCentre(this PlayerMode mode) => mode is PlayerMode.Desktop or PlayerMode.VirtualJoystick;
    }

    [AutoStaticsCleanup]
    public static partial class PlayerModeDetection {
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
        /// Whether an XR display exists but is not running: at start-up, the headset is still
        /// starting (seconds, over Link). Later it also means XR has stopped, so only ask at start-up.
        /// </summary>
        public static bool IsXrDisplayStarting() {
            SubsystemManager.GetSubsystems(s_displays);
            return s_displays.Count > 0 && !IsXrDisplayRunning();
        }

        /// <summary>Whether the game runs in the browser of a phone or a tablet. An iPad's counts, although it calls itself a Mac's.</summary>
        public static bool IsPhoneBrowser() =>
#if UNITY_WEBGL && !UNITY_EDITOR
            Application.isMobilePlatform || StarterKitPage_IsTouchMac() != 0;

        [DllImport("__Internal")] static extern int StarterKitPage_IsTouchMac();
#else
            false;
#endif

        /// <summary>
        /// Whether touch is the main way of pointing: a phone or tablet, including a mobile browser,
        /// or any device with a touchscreen and no mouse.
        /// </summary>
        public static bool IsTouchPrimary() =>
            Application.isMobilePlatform || (Touchscreen.current != null && Mouse.current == null);

        /// <summary>
        /// Whether <paramref name="preference"/> can be played on this device right now: VR while a
        /// headset runs, mouse and keyboard on a device that is not touch-first and has a keyboard or
        /// gamepad, the virtual joystick with a touchscreen, point and click with a mouse or
        /// touchscreen. The settings menu offers only these,
        /// so a player cannot switch to a mode they cannot use (and then not switch back).
        /// </summary>
        public static bool CanUse(PlayerModePreference preference) => preference switch {
            PlayerModePreference.VR => IsXrDisplayRunning(),
            PlayerModePreference.Desktop => !IsTouchPrimary() && (Keyboard.current != null || Gamepad.current != null),
            PlayerModePreference.PointAndClick => Mouse.current != null || Touchscreen.current != null,
            PlayerModePreference.VirtualJoystick => Touchscreen.current != null,
            _ => true,
        };

        public static PlayerMode Detect(PlayerModePreference preference) =>
            Resolve(preference, IsXrDisplayRunning(), IsTouchPrimary());

        /// <summary>
        /// The mode to use. A preference for VR without a running display falls back to the flat
        /// mode the hardware suggests, so a saved "VR" never leaves a desktop player with a dead camera.
        /// </summary>
        public static PlayerMode Resolve(PlayerModePreference preference, bool xrRunning, bool touchPrimary) {
            PlayerMode flat = touchPrimary ? PlayerMode.VirtualJoystick : PlayerMode.Desktop;
            return preference switch {
                PlayerModePreference.Desktop => PlayerMode.Desktop,
                PlayerModePreference.PointAndClick => PlayerMode.PointAndClick,
                PlayerModePreference.VirtualJoystick => PlayerMode.VirtualJoystick,
                _ => xrRunning ? PlayerMode.VR : flat, // Auto and VR
            };
        }
    }
}
