using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Look of the UI the kit builds at run time: the settings menu (uGUI) from the fields, the HUD
    /// (UI Toolkit) from its style sheet and the font. Create one with
    /// Assets > Create > Lotec Starter Kit > UI Theme and assign it to restyle; without one the
    /// built-in defaults are used.
    /// </summary>
    [CreateAssetMenu(menuName = "Lotec Starter Kit/UI Theme", fileName = "UiTheme")]
    public class UiTheme : ScriptableObject {
        [Tooltip("Empty uses Unity's built-in font.")]
        public Font Font;
        [Min(8)] public int FontSize = 28;
        [Min(8)] public int TitleFontSize = 40;
        public Color Text = new(0.93f, 0.93f, 0.93f);
        public Color DimText = new(0.65f, 0.65f, 0.68f);
        public Color Panel = new(0.08f, 0.09f, 0.11f, 0.92f);
        public Color Row = new(1f, 1f, 1f, 0.04f);
        public Color Control = new(0.22f, 0.24f, 0.28f);
        public Color ControlHighlight = new(0.32f, 0.35f, 0.41f);
        public Color ControlPressed = new(0.16f, 0.17f, 0.2f);
        public Color Accent = new(0.27f, 0.62f, 0.96f);
        [Tooltip("Added after the HUD's own UI Toolkit styles (Resources/Lotec.StarterKit/PlayerHud.uss): redefine its variables, such as --hud-accent, on .lsk-hud, or override its classes.")]
        public UnityEngine.UIElements.StyleSheet HudStyleSheet;

        static UiTheme s_default;

        /// <summary>The built-in theme, used when none is assigned.</summary>
        public static UiTheme Default {
            get {
                if (s_default == null) {
                    s_default = CreateInstance<UiTheme>();
                    s_default.name = "Default UI Theme";
                    s_default.hideFlags = HideFlags.DontSave;
                }
                return s_default;
            }
        }

        public Font ResolveFont() {
            if (Font != null) return Font;
            return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }

        static Material s_lineMaterial;

        /// <summary>
        /// A world-space line under <paramref name="parent"/> for rays and arcs (teleport arc, pointer
        /// ray), coloured through its vertex colours and casting no shadows. Lines share one unlit
        /// material: Sprites/Default, which every player build includes.
        /// </summary>
        public static LineRenderer CreateLine(string name, Transform parent, float width) {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var line = go.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.widthMultiplier = width;
            line.numCapVertices = 4;
            line.sharedMaterial = LineMaterial;
            line.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            line.receiveShadows = false;
            return line;
        }

        /// <summary>The shared unlit, vertex-coloured material for lines and rays, XRI's line visuals included.</summary>
        internal static Material LineMaterial {
            get {
                if (s_lineMaterial != null) return s_lineMaterial;
                Shader shader = Shader.Find("Sprites/Default");
                if (shader == null) {
                    Debug.LogWarning("[StarterKit] Sprites/Default shader not found; lines draw with the error shader. Assign a material instead.");
                    shader = Shader.Find("Hidden/InternalErrorShader");
                }
                s_lineMaterial = new Material(shader) { name = "Starter Kit Line", hideFlags = HideFlags.DontSave };
                return s_lineMaterial;
            }
        }
    }
}
