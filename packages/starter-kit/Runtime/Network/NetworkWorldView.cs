using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Draws what a <see cref="NetworkClient"/> simulates: the arena, the props and the players.
    /// The objects are created in play mode from the simulation's own description of the world,
    /// so what is drawn cannot differ from what collides. Each body is an empty root that follows
    /// the simulation, with a <c>Model</c> child: a primitive, or the prefab assigned for it.
    /// Nothing here has a Unity collider; the physics is the simulation's.
    /// </summary>
    public class NetworkWorldView : MonoBehaviour {
        [SerializeField] NetworkClient _client;

        [Header("Materials")]
        [SerializeField] Material _arenaMaterial;
        [SerializeField] Material _boxMaterial;
        [SerializeField] Material _ballMaterial;
        [SerializeField] Material _playerMaterial;
        [SerializeField, Tooltip("For the player this client controls.")]
        Material _localPlayerMaterial;
        [SerializeField, Tooltip("Optional. Shown on props that are at rest, to see the simulation fall asleep and wake.")]
        Material _sleepingMaterial;

        [Header("Models (optional)")]
        [SerializeField, Tooltip("Replaces the capsule. Model it 2 m tall and 1 m wide around its centre, like Unity's capsule.")]
        GameObject _playerPrefab;
        [SerializeField, Tooltip("Replaces the cube. Model it as a 1 m cube around its centre.")]
        GameObject _boxPrefab;
        [SerializeField, Tooltip("Replaces the sphere. Model it 1 m across around its centre.")]
        GameObject _ballPrefab;

        struct View {
            public Transform Root;
            public Renderer[] Renderers;
            public Material Awake;
            public bool ShowsSleeping, IsLocal;
        }

        View[] _views = Array.Empty<View>();

        /// <summary>The object following the local player's body, or null while not connected.</summary>
        public Transform LocalPlayer { get; private set; }

        void Awake() {
            if (_client == null) _client = GetComponent<NetworkClient>();
        }

        void Start() {
            if (_client == null || !_client.enabled) return;
            var arena = new GameObject("Arena").transform;
            arena.SetParent(transform, false);
            foreach (NetworkBody piece in NetworkClient.ReadArena()) {
                Transform root = CreateBody(piece, $"Piece {piece.Id}", arena, null, _arenaMaterial, out _);
                root.SetPositionAndRotation(piece.Position, piece.Rotation);
            }
        }

        void LateUpdate() {
            if (_client == null) return;
            ReadOnlySpan<NetworkBody> bodies = _client.Bodies;
            if (_views.Length != bodies.Length) CreateViews(bodies);

            LocalPlayer = null;
            for (int i = 0; i < bodies.Length; i++) {
                ref readonly NetworkBody body = ref bodies[i];
                ref View view = ref _views[i];
                bool active = body.Has(NetworkBodyFlags.Active);
                if (view.Root.gameObject.activeSelf != active) view.Root.gameObject.SetActive(active);
                if (!active) continue;
                view.Root.SetPositionAndRotation(body.Position, body.Rotation);

                bool local = body.Has(NetworkBodyFlags.Local);
                if (local) LocalPlayer = view.Root;
                if (body.Has(NetworkBodyFlags.Player)) {
                    if (local != view.IsLocal) {
                        view.IsLocal = local;
                        SetMaterial(view.Renderers, local && _localPlayerMaterial != null ? _localPlayerMaterial : _playerMaterial);
                    }
                } else if (_sleepingMaterial != null) {
                    bool sleeping = body.Has(NetworkBodyFlags.Sleeping);
                    if (sleeping != view.ShowsSleeping) {
                        view.ShowsSleeping = sleeping;
                        SetMaterial(view.Renderers, sleeping ? _sleepingMaterial : view.Awake);
                    }
                }
            }
        }

        void CreateViews(ReadOnlySpan<NetworkBody> bodies) {
            foreach (View view in _views) Destroy(view.Root.gameObject);
            _views = new View[bodies.Length];
            for (int i = 0; i < bodies.Length; i++) {
                NetworkBody body = bodies[i];
                bool player = body.Has(NetworkBodyFlags.Player);
                GameObject prefab = player ? _playerPrefab : body.Shape == NetworkShape.Sphere ? _ballPrefab : _boxPrefab;
                Material material = player ? _playerMaterial : body.Shape == NetworkShape.Sphere ? _ballMaterial : _boxMaterial;
                string label = player ? $"Player {body.Id}" : $"{body.Shape} {body.Id}";
                Transform root = CreateBody(body, label, transform, prefab, material, out Renderer[] renderers);
                root.gameObject.SetActive(false);
                _views[i] = new View { Root = root, Renderers = renderers, Awake = material };
            }
        }

        /// <summary>An empty root with the visible shape on a Model child, sized to the body.</summary>
        static Transform CreateBody(in NetworkBody body, string label, Transform parent, GameObject prefab, Material material, out Renderer[] renderers) {
            var root = new GameObject(label).transform;
            root.SetParent(parent, false);

            GameObject model;
            if (prefab != null) {
                model = Instantiate(prefab, root);
            } else {
                model = GameObject.CreatePrimitive(body.Shape switch {
                    NetworkShape.Sphere => PrimitiveType.Sphere,
                    NetworkShape.Capsule => PrimitiveType.Capsule,
                    _ => PrimitiveType.Cube,
                });
                model.transform.SetParent(root, false);
                // The simulation does the colliding; a Unity collider here would only mislead.
                Destroy(model.GetComponent<Collider>());
            }
            model.name = "Model";
            Vector3 d = body.Dimensions;
            model.transform.localScale = body.Shape switch {
                NetworkShape.Sphere => Vector3.one * (d.x * 2f),
                // Unity's capsule is 2 high and 1 across at scale one.
                NetworkShape.Capsule => new Vector3(d.x * 2f, d.y + d.x, d.x * 2f),
                _ => d * 2f,
            };
            renderers = model.GetComponentsInChildren<Renderer>();
            if (prefab == null && material != null) SetMaterial(renderers, material);
            return root;
        }

        static void SetMaterial(Renderer[] renderers, Material material) {
            if (material == null) return;
            foreach (Renderer renderer in renderers) renderer.sharedMaterial = material;
        }
    }
}
