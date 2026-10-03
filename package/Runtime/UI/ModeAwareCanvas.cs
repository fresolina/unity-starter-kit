using UnityEngine;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

namespace Lotec.StarterKit {
    /// <summary>
    /// Shows a canvas the right way for the current <see cref="PlayerMode"/>: as a screen overlay
    /// on flat screens, and as a panel in the world in front of the player in VR, where overlays
    /// are not drawn at all. In VR the panel either follows the head lazily (a HUD) or stays where
    /// it was put (a menu, placed again by <see cref="Recenter"/>).
    /// </summary>
    [RequireComponent(typeof(Canvas))]
    public class ModeAwareCanvas : MonoBehaviour {
        public enum VrPlacement {
            /// <summary>Stays put; call <see cref="Recenter"/> to bring it in front of the player.</summary>
            Fixed,
            /// <summary>Follows the head once it has turned away more than the follow angle.</summary>
            FollowHead,
        }

        [SerializeField, Tooltip("Canvas size in pixels; the overlay scales it to fit the screen.")]
        Vector2 _referenceResolution = new(1920f, 1080f);
        [SerializeField] int _sortingOrder;

        [Header("VR")]
        [SerializeField] VrPlacement _vrPlacement = VrPlacement.Fixed;
        [SerializeField, Tooltip("Width of the panel in metres.")]
        float _vrWidth = 1.2f;
        [SerializeField, Tooltip("Distance from the eyes in metres.")]
        float _vrDistance = 1.5f;
        [SerializeField, Tooltip("Metres above (positive) or below eye level.")]
        float _vrHeight = -0.1f;
        [SerializeField, Tooltip("FollowHead: degrees the head can turn before the panel follows.")]
        float _vrFollowAngle = 25f;
        [SerializeField, Tooltip("FollowHead: how quickly the panel catches up.")]
        float _vrFollowSpeed = 4f;
        [SerializeField, Tooltip("Accept pointing from VR controllers.")]
        bool _vrInteractive = true;
        [SerializeField, Tooltip("Draw over walls and furniture the panel would otherwise be cut by.")]
        bool _vrDrawOnTop = true;

        static readonly System.Collections.Generic.List<Graphic> s_graphics = new();
        static Material s_onTopMaterial;

        Canvas _canvas;
        CanvasScaler _scaler;
        PlayerRigSwitcher _rigs;
        bool _following;

        public Canvas Canvas => _canvas;
        public bool IsWorldSpace => _canvas != null && _canvas.renderMode == RenderMode.WorldSpace;
        public Vector2 ReferenceResolution => _referenceResolution;

        static readonly System.Collections.Generic.List<ModeAwareCanvas> s_active = new();

        /// <summary>
        /// Distance along <paramref name="ray"/> to the nearest visible world-space canvas that
        /// accepts VR pointing. For drawing pointer rays; the UI module does the actual clicking.
        /// </summary>
        public static bool RaycastInteractive(Ray ray, float maxDistance, out float distance) {
            distance = float.MaxValue;
            foreach (ModeAwareCanvas canvas in s_active) {
                if (!canvas._vrInteractive || !canvas.IsWorldSpace || !canvas.HasVisibleGraphics()) continue;
                var rect = (RectTransform)canvas.transform;
                var plane = new Plane(-rect.forward, rect.position);
                if (!plane.Raycast(ray, out float enter) || enter > maxDistance || enter >= distance) continue;
                Vector3 local = rect.InverseTransformPoint(ray.GetPoint(enter));
                if (rect.rect.Contains(new Vector2(local.x, local.y))) distance = enter;
            }
            return distance <= maxDistance;
        }

        bool HasVisibleGraphics() {
            // A closed menu keeps its canvas but hides its panel.
            for (int i = 0; i < transform.childCount; i++) {
                if (transform.GetChild(i).gameObject.activeSelf) return true;
            }
            return false;
        }

        void Awake() {
            _canvas = GetComponent<Canvas>();
            if (!TryGetComponent(out _scaler)) _scaler = gameObject.AddComponent<CanvasScaler>();
            if (!TryGetComponent(out GraphicRaycaster _)) gameObject.AddComponent<GraphicRaycaster>();
        }

        void OnEnable() {
            s_active.Add(this);
            PlayerRigSwitcher.InstanceChanged += Bind;
            Bind(PlayerRigSwitcher.Instance);
        }

        void OnDisable() {
            s_active.Remove(this);
            PlayerRigSwitcher.InstanceChanged -= Bind;
            if (_rigs != null) _rigs.RigChanged -= OnRigChanged;
            _rigs = null;
        }

        /// <summary>Follows <paramref name="rigs"/>, the player, including one loaded after this canvas.</summary>
        void Bind(PlayerRigSwitcher rigs) {
            if (_rigs != null) _rigs.RigChanged -= OnRigChanged;
            _rigs = rigs;
            if (_rigs != null) _rigs.RigChanged += OnRigChanged;
            OnRigChanged(_rigs != null ? _rigs.ActiveRig : null);
        }

        void OnRigChanged(PlayerRig rig) {
            Apply(rig);
            Recenter();
        }

        /// <summary>Configures the canvas for <paramref name="rig"/>'s mode.</summary>
        public void Apply(PlayerRig rig) {
            bool vr = rig != null && rig.Mode == PlayerMode.VR;
            var rect = (RectTransform)transform;

            if (vr) {
                _canvas.renderMode = RenderMode.WorldSpace;
                _canvas.worldCamera = rig.Camera;
                _scaler.uiScaleMode = CanvasScaler.ScaleMode.ConstantPixelSize;
                _scaler.dynamicPixelsPerUnit = 2f;
                rect.sizeDelta = _referenceResolution;
                rect.localScale = Vector3.one * (_vrWidth / _referenceResolution.x);
            } else {
                _canvas.renderMode = RenderMode.ScreenSpaceOverlay;
                _canvas.sortingOrder = _sortingOrder;
                rect.localScale = Vector3.one;
                _scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
                _scaler.referenceResolution = _referenceResolution;
                _scaler.screenMatchMode = CanvasScaler.ScreenMatchMode.MatchWidthOrHeight;
                _scaler.matchWidthOrHeight = MatchForOrientation();
            }

            bool tracked = vr && _vrInteractive;
            if (tracked && !TryGetComponent(out TrackedDeviceRaycaster _)) gameObject.AddComponent<TrackedDeviceRaycaster>();
            if (TryGetComponent(out TrackedDeviceRaycaster raycaster)) raycaster.enabled = tracked;
            ApplyMaterials();
        }

        /// <summary>
        /// In VR the panel is part of the world and would be cut by any wall or table it reaches
        /// into, so its graphics draw on top of everything. UI built with <see cref="UiBuilder"/> gets
        /// the material when it is created; call this after adding graphics any other way.
        /// </summary>
        public void ApplyMaterials() {
            Material material = IsWorldSpace && _vrDrawOnTop ? OnTopMaterial : null;
            GetComponentsInChildren(true, s_graphics);
            foreach (Graphic graphic in s_graphics) {
                if (graphic.material != material && (material != null || graphic.material == OnTopMaterial)) graphic.material = material;
            }
            s_graphics.Clear();
        }

        /// <summary>The material a graphic created under <paramref name="parent"/> should use: null outside a world-space canvas that draws on top.</summary>
        public static Material MaterialFor(Transform parent) {
            ModeAwareCanvas canvas = parent != null ? parent.GetComponentInParent<ModeAwareCanvas>(true) : null;
            return canvas != null && canvas.IsWorldSpace && canvas._vrDrawOnTop ? OnTopMaterial : null;
        }

        static Material OnTopMaterial {
            get {
                if (s_onTopMaterial == null) {
                    // UI/Default reads its depth test from this property; Always ignores the depth buffer.
                    s_onTopMaterial = new Material(Shader.Find("UI/Default")) {
                        name = "UI On Top",
                        hideFlags = HideFlags.DontSave,
                        renderQueue = (int)UnityEngine.Rendering.RenderQueue.Overlay,
                    };
                    s_onTopMaterial.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
                }
                return s_onTopMaterial;
            }
        }

        /// <summary>In VR, moves the panel in front of the player's eyes. Does nothing on flat screens.</summary>
        public void Recenter() {
            if (!IsWorldSpace || !TryGetHead(out Transform head)) return;
            transform.SetPositionAndRotation(TargetPosition(head), TargetRotation(head));
            _following = false;
        }

        void LateUpdate() {
            if (!IsWorldSpace) {
                // Keep portrait or landscape fitting right when the device rotates.
                if (_scaler != null) _scaler.matchWidthOrHeight = MatchForOrientation();
                return;
            }
            if (_vrPlacement != VrPlacement.FollowHead || !TryGetHead(out Transform head)) return;

            Vector3 toPanel = transform.position - head.position;
            Vector3 forward = Flat(head.forward);
            float angle = Vector3.Angle(Flat(toPanel), forward);
            if (angle > _vrFollowAngle) _following = true;
            if (!_following) return;

            float t = 1f - Mathf.Exp(-_vrFollowSpeed * Time.unscaledDeltaTime);
            transform.SetPositionAndRotation(
                Vector3.Lerp(transform.position, TargetPosition(head), t),
                Quaternion.Slerp(transform.rotation, TargetRotation(head), t));
            if (angle < 2f) _following = false;
        }

        Vector3 TargetPosition(Transform head) =>
            head.position + Flat(head.forward) * _vrDistance + Vector3.up * _vrHeight;

        Quaternion TargetRotation(Transform head) => Quaternion.LookRotation(Flat(head.forward), Vector3.up);

        bool TryGetHead(out Transform head) {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            head = rig != null ? rig.Head : null;
            return head != null;
        }

        // Portrait phones fit by width, landscape screens by height.
        static float MatchForOrientation() => Screen.height > Screen.width ? 0f : 1f;

        static Vector3 Flat(Vector3 v) {
            v.y = 0f;
            return v.sqrMagnitude < 1e-6f ? Vector3.forward : v.normalized;
        }
    }
}
