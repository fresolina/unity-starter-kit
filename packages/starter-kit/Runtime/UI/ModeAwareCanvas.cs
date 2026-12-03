using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.UI;
using UnityEngine.UI;

namespace Acurati.StarterKit {
    /// <summary>
    /// Shows a canvas the right way for the current <see cref="PlayerMode"/>: as a screen overlay
    /// on flat screens, and as a panel in the world in front of the player in VR, where overlays
    /// are not drawn at all. In VR the panel either follows the head lazily (a HUD) or stays where
    /// it was put (a menu, placed again by <see cref="Recenter"/>).
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(Canvas))]
    public partial class ModeAwareCanvas : MonoBehaviour {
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
        [SerializeField, Tooltip("Accept pointing from VR controllers (XRI's ray interactors).")]
        bool _vrInteractive = true;
        [SerializeField, Tooltip("Draw over walls and furniture the panel would otherwise be cut by.")]
        bool _vrDrawOnTop = true;

        static readonly System.Collections.Generic.List<Graphic> s_graphics = new();
        // Kept: a reset would drop the material without destroying it.
        [NoAutoStaticsCleanup]
        static Material s_onTopMaterial;

        Canvas _canvas;
        CanvasScaler _scaler;
        PlayerRigSwitcher _rigs;
        bool _following;

        public Canvas Canvas => _canvas;
        public bool IsWorldSpace => _canvas != null && _canvas.renderMode == RenderMode.WorldSpace;
        public Vector2 ReferenceResolution => _referenceResolution;

        void Awake() {
            _canvas = GetComponent<Canvas>();
            if (!TryGetComponent(out _scaler)) _scaler = gameObject.AddComponent<CanvasScaler>();
            if (!TryGetComponent(out GraphicRaycaster _)) gameObject.AddComponent<GraphicRaycaster>();
        }

        void OnEnable() {
            PlayerRigSwitcher.InstanceChanged += Bind;
            Bind(PlayerRigSwitcher.Instance);
        }

        void OnDisable() {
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
            // XRI's rays press world-space canvases through this raycaster and the XRUIInputModule.
            if (tracked && !TryGetComponent(out TrackedDeviceGraphicRaycaster _)) gameObject.AddComponent<TrackedDeviceGraphicRaycaster>();
            if (TryGetComponent(out TrackedDeviceGraphicRaycaster raycaster)) raycaster.enabled = tracked;
            ApplyMaterials();
        }

        /// <summary>
        /// into, so its graphics draw on top of everything. Applied whenever the mode changes; call it
        /// again after adding graphics to the canvas.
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
                if (s_onTopMaterial == null) s_onTopMaterial = CreateOnTopMaterial("UI On Top");
                return s_onTopMaterial;
            }
        }

        /// <summary>A UI material that draws over the whole world, for panels placed in it in VR.</summary>
        internal static Material CreateOnTopMaterial(string name) {
            // UI/Default reads its depth test from this property; Always ignores the depth buffer.
            var material = new Material(Shader.Find("UI/Default")) {
                name = name,
                hideFlags = HideFlags.DontSave,
                renderQueue = (int)UnityEngine.Rendering.RenderQueue.Overlay,
            };
            material.SetInt("unity_GUIZTestMode", (int)UnityEngine.Rendering.CompareFunction.Always);
            return material;
        }

        /// <summary>In VR, moves the panel in front of the player's eyes. Does nothing on flat screens.</summary>
        public void Recenter() {
            if (!IsWorldSpace || !TryGetHead(out Transform head)) return;
            Pose pose = HeadFollow.Target(head, _vrDistance, _vrHeight);
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            _following = false;
        }

        void LateUpdate() {
            if (!IsWorldSpace) {
                // Keep portrait or landscape fitting right when the device rotates.
                if (_scaler != null) _scaler.matchWidthOrHeight = MatchForOrientation();
                return;
            }
            if (_vrPlacement != VrPlacement.FollowHead || !TryGetHead(out Transform head)) return;
            HeadFollow.Step(transform, head, _vrDistance, _vrHeight, _vrFollowAngle, _vrFollowSpeed, ref _following);
        }

        bool TryGetHead(out Transform head) {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            head = rig != null ? rig.Head : null;
            return head != null;
        }

        // Portrait phones fit by width, landscape screens by height.
        internal static float MatchForOrientation() => Screen.height > Screen.width ? 0f : 1f;
    }
}
