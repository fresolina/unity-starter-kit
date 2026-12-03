using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Locomotion.Teleportation;

namespace Acurati.StarterKit {
    /// <summary>
    /// Makes every walkable surface a teleport target, so scenes need no XRI teleportation areas
    /// set up by hand. Fills the <see cref="TeleportationArea"/> next to it with the colliders of the
    /// loaded scenes (on <see cref="_layers"/>, solid, static) and lets XRI refuse slopes steeper
    /// than <see cref="_maxSlope"/> by the hit normal. Props are left out: anything under a kit
    /// <see cref="Interactable"/>, with a <see cref="Rigidbody"/>, part of an XRI interactable, or
    /// part of the player. Scenes loaded later are added when they load; call <see cref="Refresh"/>
    /// after building geometry at run time.
    /// </summary>
    [AutoStaticsCleanup]
    [RequireComponent(typeof(TeleportationArea))]
    public partial class XrTeleportSurfaces : MonoBehaviour {
        [SerializeField, Tooltip("Layers whose colliders can be teleported onto. Ignore Raycast is always left out.")]
        LayerMask _layers = ~0;
        [SerializeField, Range(0f, 90f), Tooltip("Steepest surface, in degrees, that can be landed on.")]
        float _maxSlope = 30f;

        static readonly List<Collider> s_found = new();
        TeleportationArea _area;
        Transform _playerRoot;

        void Awake() {
            _area = GetComponent<TeleportationArea>();
            _playerRoot = PlayerPhysics.PlayerRoot(this);
            _area.interactionLayers = XrLocomotion.TeleportLayerMask;
            _area.filterSelectionByHitNormal = true;
            _area.upNormalToleranceDegrees = _maxSlope;
            _area.matchOrientation = MatchOrientation.WorldSpaceUp;
            var locomotion = GetComponentInParent<XrLocomotion>(true);
            if (_area.teleportationProvider == null && locomotion != null) {
                _area.teleportationProvider = locomotion.GetComponentInChildren<TeleportationProvider>(true);
            }
        }

        void OnEnable() {
            SceneManager.sceneLoaded += OnSceneChanged;
            SceneManager.sceneUnloaded += OnSceneUnloaded;
            Refresh();
        }

        void OnDisable() {
            SceneManager.sceneLoaded -= OnSceneChanged;
            SceneManager.sceneUnloaded -= OnSceneUnloaded;
        }

        void OnSceneChanged(Scene scene, LoadSceneMode mode) => Refresh();

        void OnSceneUnloaded(Scene scene) => Refresh();

        /// <summary>Collects the walkable colliders of every loaded scene again.</summary>
        public void Refresh() {
            int mask = _layers & Physics.DefaultRaycastLayers;
            s_found.Clear();
            foreach (Collider collider in FindObjectsByType<Collider>(FindObjectsInactive.Exclude)) {
                if (IsSurface(collider, mask)) s_found.Add(collider);
            }
            // The area registers its colliders with XRI when enabled, so re-enable it around the change.
            bool wasEnabled = _area.enabled;
            _area.enabled = false;
            _area.colliders.Clear();
            _area.colliders.AddRange(s_found);
            _area.enabled = wasEnabled;
            s_found.Clear();
        }

        bool IsSurface(Collider collider, int mask) {
            if (!collider.enabled || collider.isTrigger || collider is CharacterController) return false;
            if ((mask & (1 << collider.gameObject.layer)) == 0) return false;
            if (collider.attachedRigidbody != null) return false;
            Transform t = collider.transform;
            if (_playerRoot != null && t.IsChildOf(_playerRoot)) return false;
            if (collider.GetComponentInParent<Interactable>() != null) return false;
            return collider.GetComponentInParent<XRBaseInteractable>() == null;
        }
    }
}
