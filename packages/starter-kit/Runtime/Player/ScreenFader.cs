using System.Collections;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Fades the player's view to a colour and back: for cutscenes, scene changes, falling asleep,
    /// and as a comfort blink around VR teleports. Draws a quad just in front of the active rig's
    /// camera, so it works the same on flat screens and in both eyes of a headset, with no
    /// renderer feature to set up.
    /// </summary>
    [AutoStaticsCleanup]
    public partial class ScreenFader : MonoBehaviour {
        [SerializeField] Color _color = Color.black;
        [SerializeField, Tooltip("Supplies the camera. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;

        Transform _quad;
        Material _material;
        float _alpha;
        Coroutine _fade;

        /// <summary>The fader in the scene, if any; the kit's own components use it when present.</summary>
        public static ScreenFader Instance { get; private set; }

        /// <summary>0 is clear, 1 is fully covered.</summary>
        public float Alpha {
            get => _alpha;
            set {
                _alpha = Mathf.Clamp01(value);
                UpdateQuad();
            }
        }

        void Awake() {
            if (Instance == null) Instance = this;
            if (_rigs == null) _rigs = PlayerRigSwitcher.For(this);
        }

        void OnDestroy() {
            if (Instance == this) Instance = null;
            if (_quad != null) Destroy(_quad.gameObject);
            if (_material != null) Destroy(_material);
        }

        void LateUpdate() {
            // Follow the active camera; the rig can change at any time.
            if (_alpha > 0f) UpdateQuad();
        }

        /// <summary>Fades to <paramref name="alpha"/> over <paramref name="duration"/> seconds of unscaled time.</summary>
        public IEnumerator FadeTo(float alpha, float duration) {
            float start = _alpha;
            for (float t = 0f; t < duration; t += Time.unscaledDeltaTime) {
                Alpha = Mathf.Lerp(start, alpha, t / duration);
                yield return null;
            }
            Alpha = alpha;
        }

        public IEnumerator FadeOut(float duration = 0.5f) => FadeTo(1f, duration);
        public IEnumerator FadeIn(float duration = 0.5f) => FadeTo(0f, duration);

        /// <summary>Starts a fade, replacing one already running.</summary>
        public void StartFade(float alpha, float duration) {
            if (_fade != null) StopCoroutine(_fade);
            _fade = StartCoroutine(FadeTo(alpha, duration));
        }

        void UpdateQuad() {
            Camera camera = _rigs != null && _rigs.ActiveRig != null ? _rigs.ActiveRig.Camera : Camera.main;
            if (camera == null) return;
            EnsureQuad();

            bool visible = _alpha > 0.001f;
            if (_quad.gameObject.activeSelf != visible) _quad.gameObject.SetActive(visible);
            if (!visible) return;

            if (_quad.parent != camera.transform) _quad.SetParent(camera.transform, false);
            // Just beyond the near plane, and wide enough to cover any field of view a headset uses.
            float distance = camera.nearClipPlane * 1.5f;
            _quad.SetLocalPositionAndRotation(new Vector3(0f, 0f, distance), Quaternion.identity);
            float size = distance * 20f;
            _quad.localScale = new Vector3(size, size, 1f);
            // The view's light falls with the square of what the fade leaves of it: with alpha itself, a window far brighter than the room was still light
            // grey on the last frame before black. A higher power gains nothing, as the shader rounds alpha to 255ths.
            float alpha = _alpha * (2f - _alpha);
            _material.color = new Color(_color.r, _color.g, _color.b, _color.a * alpha);
        }

        void EnsureQuad() {
            if (_quad != null) return;
            GameObject go = GameObject.CreatePrimitive(PrimitiveType.Quad);
            go.name = "Screen Fade";
            // A layer that auto exposure can leave out: it took a covered view for a dark one, and showed what came after it far too bright.
            go.layer = LayerMask.NameToLayer("UI");
            Destroy(go.GetComponent<Collider>());
            _material = new Material(Shader.Find("UI/Default")) {
                name = "Screen Fade",
                hideFlags = HideFlags.DontSave,
                renderQueue = 5000,
            };
            _material.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
            var renderer = go.GetComponent<MeshRenderer>();
            renderer.sharedMaterial = _material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            _quad = go.transform;
        }
    }
}
