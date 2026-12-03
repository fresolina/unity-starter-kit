using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace Acurati.StarterKit {
    /// <summary>
    /// Shows a UI Toolkit panel in VR, where screen overlays are not drawn. The panel renders into a
    /// texture, which is shown as an XR composition layer over the scene when the headset's
    /// compositor can draw one (sharp, and at the display's refresh rate), and otherwise on a quad
    /// in the scene that draws over walls. Surfaces with a higher draw order cover lower ones in both
    /// ways: the settings menu covers the HUD.
    /// <para>
    /// An interactive surface (the menu) has a collider where it is shown. XRI's rays hit
    /// it, and the surface turns each hit into pointer events on the panel, as a mouse would: the
    /// trigger presses, moving the ray hovers and drags. Each ray gets a cursor dot drawn inside the
    /// panel, since a composition layer covers anything drawn in the scene.
    /// </para>
    /// </summary>
    [AutoStaticsCleanup]
    [AddComponentMenu("")]
    public partial class VrPanelSurface : MonoBehaviour {
        const string CursorClass = "lsk-cursor";
        // Composition layer orders start here; each surface adds its draw order.
        const int LayerOrderBase = 10;

        RenderTexture _texture;
        Material _material;
        Mesh _mesh;
        MeshRenderer _quad;
        BoxCollider _collider;
#if STARTERKIT_COMPOSITION_LAYERS
        PanelCompositionLayer _layer;
#endif
        PanelSettings _panel;
        float _width;
        float _height;
        // What was last logged: 0 nothing since shown, 1 layer, 2 quad.
        int _loggedPresentation;

        // Input (interactive surfaces only).
        readonly VisualElement[] _cursors = new VisualElement[2];
        int _pressingHand = -1;
        bool _hovering;
        Vector2 _lastPosition;
        System.Func<IPanel> _panelLookup;
        XRRayInteractor _focusedLeft;
        XRRayInteractor _focusedRight;
        LayerMask _leftMask;
        LayerMask _rightMask;

        /// <summary>The texture the panel renders into.</summary>
        public RenderTexture Texture => _texture;
        public float Width => _width;
        public float Height => _height;
        /// <summary>Whether XRI's rays press this surface.</summary>
        public bool Interactive => _collider != null;

        /// <summary>
        /// A surface <paramref name="width"/> metres wide (the height follows the texture's aspect)
        /// for <paramref name="owner"/>, rendering at <paramref name="resolution"/>. It starts
        /// inactive; place it and activate it like any object. A surface that is not interactive is a
        /// child of the owner. An interactive one is not below any <see cref="UIDocument"/>: it goes
        /// under the nearest ancestor of the owner that is clear of them, so the owner hides it when
        /// disabled and destroys it when destroyed.
        /// </summary>
        public static VrPanelSurface Create(string name, Transform owner, Vector2Int resolution, float width,
            int drawOrder, bool interactive) {
            // An interactive surface is on the built-in UI layer, which the rays are limited to while it
            // is shown; world geometry is not on it.
            int layer = interactive ? LayerMask.NameToLayer("UI") : owner != null ? owner.gameObject.layer : 0;
            var go = new GameObject(name) { layer = layer };
            go.SetActive(false);
            // XRI's UI Toolkit support takes a ray that hits a collider below a UIDocument for a press on a
            // world-space panel, and presses that panel where the ray crosses the document's plane, with
            // metres read as pixels. The second pointer broke picking from the menu's dropdown lists.
            Transform parent = interactive ? OutsideDocuments(owner) : owner;
            if (parent == null && owner != null) SceneManager.MoveGameObjectToScene(go, owner.gameObject.scene);
            go.transform.SetParent(parent, false);
            var surface = go.AddComponent<VrPanelSurface>();
            surface.Build(resolution, width, drawOrder, interactive);
            return surface;
        }

        static Transform OutsideDocuments(Transform from) {
            while (from != null && from.GetComponentInParent<UIDocument>(true) != null) from = from.parent;
            return from;
        }

        void Build(Vector2Int resolution, float width, int drawOrder, bool interactive) {
            _width = width;
            _height = width * resolution.y / resolution.x;
#if STARTERKIT_COMPOSITION_LAYERS
            _layer = PanelCompositionLayer.Take(transform, resolution, _width, _height, LayerOrderBase + drawOrder);
            _texture = _layer.Texture;
#else
            _texture = CreateTexture(name, resolution);
#endif

            _material = ModeAwareCanvas.CreateOnTopMaterial(name);
            _material.mainTexture = _texture;
            // Over other surfaces with a lower draw order.
            _material.renderQueue += drawOrder;
            _mesh = CreateQuad(_width, _height);
            gameObject.AddComponent<MeshFilter>().sharedMesh = _mesh;
            _quad = gameObject.AddComponent<MeshRenderer>();
            _quad.sharedMaterial = _material;
            _quad.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _quad.receiveShadows = false;
            _quad.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            _quad.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;

            if (interactive) {
                // Solid: XRI's rays ignore triggers. An interactive panel (the menu) is only active
                // while it holds the player, and it is part of the player, whose own raycasts skip it.
                _collider = gameObject.AddComponent<BoxCollider>();
                _collider.size = new Vector3(_width, _height, 0.01f);
            }
        }

        internal static RenderTexture CreateTexture(string name, Vector2Int resolution) =>
            new(resolution.x, resolution.y, 0, RenderTextureFormat.ARGB32) { name = name, hideFlags = HideFlags.DontSave };

        /// <summary>
        /// Moves the surface to <paramref name="pose"/>. An interactive surface also moves its
        /// collider at once: the menu pauses the game, and while time stands still no physics step
        /// copies moved transforms to the physics world, so the rays would not find it.
        /// </summary>
        public void Place(Pose pose) {
            transform.SetPositionAndRotation(pose.position, pose.rotation);
            if (Interactive) Physics.SyncTransforms();
        }

        /// <summary>Makes <paramref name="panel"/> render into this surface instead of the screen.</summary>
        public void Attach(PanelSettings panel) {
            _panel = panel;
            panel.targetTexture = _texture;
            panel.clearColor = true;
            panel.colorClearValue = Color.clear;
        }

        /// <summary>Sends <paramref name="panel"/> back to the screen.</summary>
        public void Detach(PanelSettings panel) {
            if (_panel == panel) ReleasePointer();
            if (panel.targetTexture == _texture) panel.targetTexture = null;
            panel.clearColor = false;
            if (_panel == panel) _panel = null;
        }

        void OnEnable() {
            _loggedPresentation = 0;
            if (Interactive) FocusRays(true);
        }

        void OnDisable() {
            ReleasePointer();
            if (Interactive) FocusRays(false);
#if STARTERKIT_COMPOSITION_LAYERS
            // Gone already when play ends.
            if (_layer != null) _layer.Show(false);
#endif
        }

        /// <summary>
        /// While an interactive surface is shown (the menu, which holds the player), the controllers'
        /// rays see only its layer: it draws over everything, so a door or wall between the player
        /// and the menu must not catch the ray. Their own layer masks come back when it hides.
        /// </summary>
        void FocusRays(bool focus) {
            var rig = PlayerRigSwitcher.Instance != null ? PlayerRigSwitcher.Instance.ActiveRig as XrPlayerRig : null;
            if (focus) {
                if (rig == null) return;
                _focusedLeft = Focus(rig.LeftPointer, ref _leftMask);
                _focusedRight = Focus(rig.RightPointer, ref _rightMask);
                // The rays are only as long as grabbing reaches; the panel may float further away.
                rig.SetRaysOnPanel(true);
            } else {
                if (_focusedLeft != null) _focusedLeft.raycastMask = _leftMask;
                if (_focusedRight != null) _focusedRight.raycastMask = _rightMask;
                _focusedLeft = _focusedRight = null;
                if (rig != null) rig.SetRaysOnPanel(false);
            }

            XRRayInteractor Focus(XRRayInteractor ray, ref LayerMask saved) {
                if (ray == null) return null;
                saved = ray.raycastMask;
                ray.raycastMask = 1 << gameObject.layer;
                return ray;
            }
        }

        void OnDestroy() {
            if (_panel != null && _panel.targetTexture == _texture) _panel.targetTexture = null;
#if STARTERKIT_COMPOSITION_LAYERS
            // The texture is the layer's, and the next panel's after this one.
            if (_layer != null) {
                _layer.Return();
                _texture = null;
            }
#endif
            if (_texture != null) {
                _texture.Release();
                Destroy(_texture);
            }
            if (_material != null) Destroy(_material);
            if (_mesh != null) Destroy(_mesh);
        }

        void Update() {
            if (Interactive) UpdatePointers();
        }

        void LateUpdate() => UpdatePresentation();

        /// <summary>
        /// Shows the texture as a compositor overlay layer when one can be drawn in the right place,
        /// and on the in-scene quad otherwise.
        /// </summary>
        void UpdatePresentation() {
            bool layer = false;
            string reason;
            PlayerRig rig = PlayerRigSwitcher.Instance != null ? PlayerRigSwitcher.Instance.ActiveRig : null;
            Camera rigCamera = rig != null ? rig.Camera : null;
            Camera layerCamera = null;
#if STARTERKIT_COMPOSITION_LAYERS
            layerCamera = PanelCompositionLayer.PlacementCamera;
            if (_layer == null || !PanelCompositionLayer.IsAvailable) {
                reason = "no compositor draws layers (OpenXR's Composition Layers Support off, or no headset running)";
            } else {
                layer = PanelCompositionLayer.PlacesRelativeTo(rigCamera);
                reason = layer ? null : "XR Composition Layers places layers relative to another camera than the VR rig's and would misplace the layer; start play with the headset running";
            }
            if (_layer != null) _layer.Show(layer);
#else
            reason = "the XR Composition Layers package is not installed";
#endif
            if (_quad.enabled == layer) _quad.enabled = !layer;
            LogPresentation(layer, reason, rigCamera, layerCamera);
        }

        /// <summary>
        /// Says how the panel is drawn and relative to which cameras, when either changes and each
        /// time it is shown again.
        /// </summary>
        void LogPresentation(bool layer, string reason, Camera rigCamera, Camera layerCamera) {
            // XR shuts down before the last frames of play run, so the fall back to the quad then is
            // expected and not worth a line.
            if (IsQuitting) return;
            int presentation = System.HashCode.Combine(layer, rigCamera, layerCamera, reason);
            if (presentation == _loggedPresentation) return;
            _loggedPresentation = presentation;
            string cameras = $"rig camera {PathOf(rigCamera)} (frame {Time.frameCount}, {Time.realtimeSinceStartup:0.0} s); "
                + $"layers placed relative to {PathOf(layerCamera)}";
            if (layer) Debug.Log($"[StarterKit] {name}: drawn as a composition layer. {cameras}.", this);
            else Debug.Log($"[StarterKit] {name}: drawn as a quad in the scene, not a composition layer: {reason}. {cameras}.", this);
        }

        static bool s_quitting;

        // With domain reload disabled, statics outlive a play session.
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void HookQuitting() {
            Application.quitting -= OnQuitting;
            Application.quitting += OnQuitting;
        }

        static void OnQuitting() => s_quitting = true;

        /// <summary>
        /// Whether the game is ending: quitting, or in the Editor leaving play mode, where XR
        /// Management shuts XR down on <c>ExitingPlayMode</c> and a frame still follows.
        /// </summary>
        static bool IsQuitting {
            get {
#if UNITY_EDITOR
                if (!UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode) return true;
#endif
                return s_quitting;
            }
        }

        static string PathOf(Component component) {
            if (component == null) return "none";
            string path = component.name;
            for (Transform t = component.transform.parent; t != null; t = t.parent) path = t.name + "/" + path;
            string state = component.gameObject.activeInHierarchy ? "" : ", inactive";
            return $"'{path}' (#{component.GetEntityId()}{state})";
        }

        // Input

        /// <summary>
        /// Turns XRI ray hits on the collider into pointer events on the panel. One ray drives the
        /// pointer at a time: the one pressing, else the pointing hand's, else the other; every ray
        /// on the surface gets a cursor dot.
        /// </summary>
        void UpdatePointers() {
            IPanel panel = PanelOf();
            var rig = PlayerRigSwitcher.Instance != null ? PlayerRigSwitcher.Instance.ActiveRig as XrPlayerRig : null;
            if (panel == null || rig == null) {
                ReleasePointer();
                return;
            }

            XRRayInteractor pointing = rig.Pointer;
            XRRayInteractor left = rig.LeftPointer;
            XRRayInteractor right = rig.RightPointer;
            bool leftHit = TryGetPanelPosition(left, panel, out Vector2 leftPosition);
            bool rightHit = TryGetPanelPosition(right, panel, out Vector2 rightPosition);
            ShowCursor(0, panel, leftHit, leftPosition);
            ShowCursor(1, panel, rightHit, rightPosition);

            int hand = _pressingHand;
            if (hand < 0) {
                int preferred = pointing == left ? 0 : 1;
                bool preferredHit = preferred == 0 ? leftHit : rightHit;
                hand = preferredHit ? preferred : leftHit ? 0 : rightHit ? 1 : -1;
            }
            if (hand < 0) {
                ReleasePointer();
                return;
            }

            XRRayInteractor ray = hand == 0 ? left : right;
            bool hit = hand == 0 ? leftHit : rightHit;
            // A drag that leaves the surface keeps the last position, as a mouse at the window edge.
            Vector2 position = hit ? (hand == 0 ? leftPosition : rightPosition) : _lastPosition;
            _lastPosition = position;
            bool pressed = ray.uiPressInput.ReadIsPerformed();

            if (_pressingHand < 0 && pressed && ray.uiPressInput.ReadWasPerformedThisFrame() && hit) {
                _pressingHand = hand;
                Send(panel, EventType.MouseMove, position);
                Send(panel, EventType.MouseDown, position);
            } else if (_pressingHand == hand && !pressed) {
                Send(panel, EventType.MouseUp, position);
                _pressingHand = -1;
            } else {
                Send(panel, _pressingHand == hand ? EventType.MouseDrag : EventType.MouseMove, position);
            }
            _hovering = true;
        }


        /// <summary>Where <paramref name="ray"/> meets this surface, in the panel's coordinates.</summary>
        bool TryGetPanelPosition(XRRayInteractor ray, IPanel panel, out Vector2 position) {
            position = default;
            if (ray == null || !ray.isActiveAndEnabled) return false;
            if (!ray.TryGetCurrent3DRaycastHit(out RaycastHit hit) || hit.collider != _collider) return false;
            Vector3 local = transform.InverseTransformPoint(hit.point);
            float u = local.x / _width + 0.5f;
            float v = local.y / _height + 0.5f;
            Vector2 size = panel.visualTree.layout.size;
            // Panel coordinates run down from the top; the texture's v runs up.
            position = new Vector2(u * size.x, (1f - v) * size.y);
            return true;
        }

        void ShowCursor(int hand, IPanel panel, bool show, Vector2 position) {
            VisualElement cursor = _cursors[hand];
            if (cursor == null || cursor.panel != panel) {
                if (!show) return;
                cursor = new VisualElement { pickingMode = PickingMode.Ignore };
                cursor.AddToClassList(CursorClass);
                _cursors[hand] = cursor;
            }
            if (cursor.parent != panel.visualTree) panel.visualTree.Add(cursor);
            // Over everything, dropdown lists included.
            cursor.BringToFront();
            cursor.style.display = show ? DisplayStyle.Flex : DisplayStyle.None;
            if (show) cursor.style.translate = new Translate(position.x, position.y);
        }

        /// <summary>Ends a press and leaves the panel, so nothing stays pressed or hovered.</summary>
        void ReleasePointer() {
            IPanel panel = PanelOf();
            if (panel != null) {
                if (_pressingHand >= 0) Send(panel, EventType.MouseUp, _lastPosition);
                if (_hovering) Send(panel, EventType.MouseMove, new Vector2(-10000f, -10000f));
            }
            _pressingHand = -1;
            _hovering = false;
            foreach (VisualElement cursor in _cursors) {
                if (cursor != null) cursor.style.display = DisplayStyle.None;
            }
        }

        /// <summary>The panel the surface shows while one is attached; it is where pointer events go.</summary>
        IPanel PanelOf() => _panel != null && _panelLookup != null ? _panelLookup() : null;

        /// <summary>
        /// For an interactive surface: how to find the panel it shows. A UIDocument's panel is only
        /// known through its elements, so the owner supplies it.
        /// </summary>
        public void SetPanelLookup(System.Func<IPanel> lookup) => _panelLookup = lookup;

        /// <summary>
        /// A pointer event as the Input System would send for a mouse: UI Toolkit builds pointer
        /// events from an IMGUI event, in panel coordinates.
        /// </summary>
        static void Send(IPanel panel, EventType type, Vector2 position) {
            var imgui = new Event { type = type, mousePosition = position, button = 0, clickCount = type == EventType.MouseDown ? 1 : 0 };
            EventBase pointerEvent = type switch {
                EventType.MouseDown => PointerDownEvent.GetPooled(imgui),
                EventType.MouseUp => PointerUpEvent.GetPooled(imgui),
                _ => PointerMoveEvent.GetPooled(imgui),
            };
            using (pointerEvent) panel.visualTree.SendEvent(pointerEvent);
        }

        /// <summary>A quad facing along +Z, with white vertex colours for UI/Default to multiply by.</summary>
        static Mesh CreateQuad(float width, float height) {
            float x = width * 0.5f, y = height * 0.5f;
            var mesh = new Mesh { name = "VR Panel Quad", hideFlags = HideFlags.DontSave };
            mesh.SetVertices(new[] { new Vector3(-x, -y), new Vector3(x, -y), new Vector3(-x, y), new Vector3(x, y) });
            mesh.SetUVs(0, new[] { new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f) });
            mesh.SetColors(new[] { Color.white, Color.white, Color.white, Color.white });
            mesh.SetTriangles(new[] { 0, 2, 1, 2, 3, 1 }, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
