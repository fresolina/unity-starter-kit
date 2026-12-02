using System;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit {
    /// <summary>
    /// A skin for the kit's UI Toolkit panels, the HUD and the settings menu: a style sheet added
    /// after the kit's own (<c>Resources/Acurati.StarterKit/Common.uss</c>, <c>PlayerHud.uss</c>,
    /// <c>SettingsMenu.uss</c>), and optionally a font. The sheet usually redefines the colour
    /// variables on <c>.lsk-ui</c> and restyles a few classes; see the Fantasy and Detective skins in
    /// <c>Resources/Acurati.StarterKit/Skins</c>.
    /// <para>
    /// Assign one to a <see cref="PlayerHud"/> or <see cref="SettingsMenu"/>, or set
    /// <see cref="Current"/> to restyle every panel that has none assigned, at any time.
    /// Create one with Assets > Create > Acurati Starter Kit > UI Theme.
    /// </para>
    /// </summary>
    [CreateAssetMenu(menuName = "Acurati Starter Kit/UI Theme", fileName = "UiTheme")]
    public class UiTheme : ScriptableObject {
        [Tooltip("Added after the kit's style sheets: redefine the --lsk-* variables on .lsk-ui, or override any lsk- class.")]
        public StyleSheet StyleSheet;
        [Tooltip("Font for all text. Empty keeps the default theme's font (or one the style sheet sets).")]
        public Font Font;

        static UiTheme s_current;

        /// <summary>The skin of every kit panel that has no theme of its own. Null: the kit's default look.</summary>
        public static UiTheme Current {
            get => s_current;
            set {
                if (s_current == value) return;
                s_current = value;
                CurrentChanged?.Invoke(value);
            }
        }

        /// <summary>Raised when <see cref="Current"/> changes, with the new theme or null.</summary>
        public static event Action<UiTheme> CurrentChanged;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() {
            s_current = null;
            CurrentChanged = null;
        }

        /// <summary>
        /// Styles <paramref name="root"/> with the kit's sheets (by resource name, from
        /// <c>Resources/Acurati.StarterKit</c>) and then <paramref name="theme"/>'s, replacing whatever
        /// theme was applied before. Used by the HUD and the menu on their panel roots.
        /// </summary>
        internal static void Apply(VisualElement root, UiTheme theme, params string[] kitSheets) {
            root.styleSheets.Clear();
            root.AddToClassList("lsk-ui");
            foreach (string sheet in kitSheets) {
                var styleSheet = Resources.Load<StyleSheet>("Acurati.StarterKit/" + sheet);
                if (styleSheet != null) root.styleSheets.Add(styleSheet);
                else Debug.LogError($"[StarterKit] Style sheet 'Acurati.StarterKit/{sheet}' is missing from Resources.");
            }
            if (theme != null && theme.StyleSheet != null) root.styleSheets.Add(theme.StyleSheet);
            root.style.unityFontDefinition = theme != null && theme.Font != null
                ? FontDefinition.FromFont(theme.Font)
                : new StyleFontDefinition(StyleKeyword.Null);
        }
    }
}
