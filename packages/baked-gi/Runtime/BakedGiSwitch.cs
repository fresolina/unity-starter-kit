using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// Something that changes how the light travels while the game runs, in the two states it is baked in: a door, closed and
    /// open (Docs/baked-gi/design.md, Switches). It is a doorway: the opening in a wall between two rooms that its door
    /// fills when closed. The volume bakes every layer once with the opening shut by a slab and once with it open, and shows
    /// the two blended by <see cref="Open"/>: 0 closed, 1 open, anything between while the door swings. A layer the
    /// switch does not change is baked once.
    /// </summary>
    /// <remarks>
    /// The doorway is axis aligned: its closed slab is the box of the opening's width and height and the door's
    /// <see cref="Thickness"/>, which a light cannot pass. Put the component on the hinge or on the door's root, set the
    /// opening in its Inspector, and have the game's door script set <see cref="Open"/> as the door swings.
    /// </remarks>
    [ExecuteAlways]
    [AddComponentMenu("Rendering/Baked GI Switch")]
    public sealed class BakedGiSwitch : MonoBehaviour {
        [Tooltip("The middle of the opening's bottom edge, local to this object.")]
        [SerializeField] Vector3 _point;
        [Tooltip("Across the doorway, from the room at Inside to the room or the outdoors beyond, local to this object.")]
        [SerializeField] Vector3 _outward = Vector3.forward;
        [Tooltip("A point in the room behind the doorway, local to this object.")]
        [SerializeField] Vector3 _inside = Vector3.back;
        [Tooltip("The opening's width and height, in metres.")]
        [SerializeField] Vector2 _size = new Vector2(1f, 2f);
        [Tooltip("How thick the closed door is along Outward, in metres: the slab that blocks the light in the closed bake.")]
        [SerializeField, Min(0.01f)] float _thickness = 0.1f;
        [Tooltip("How far the door is open: 0 closed, 1 open. Set it from the door's own script as it swings; the light between " +
            "the two baked states is blended by it.")]
        [SerializeField, Range(0f, 1f)] float _open = 1f;

        /// <summary>How open the door is, 0 (closed, the light blocked) to 1 (open). The light follows it at once.</summary>
        public float Open {
            get => _open;
            set => _open = Mathf.Clamp01(value);
        }

        public float Thickness => _thickness;
        public Vector2 Size => _size;

        /// <summary>The opening in the world: the middle of its bottom edge, its up and sideways directions, its size.</summary>
        public (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) Opening() {
            Vector3 up = Vector3.up;
            Vector3 right = Vector3.Cross(up, transform.TransformDirection(_outward)).normalized;
            return (transform.TransformPoint(_point), up, right, _size);
        }

        /// <summary>The doorway's plane, facing outward, and a point identifying the room behind it, in the world.</summary>
        public bool TryGetDoorway(out Plane plane, out Vector3 inside) {
            plane = default;
            inside = transform.TransformPoint(_inside);
            Vector3 outward = transform.TransformDirection(_outward);
            if (outward.sqrMagnitude < 1e-6f) {
                return false;
            }
            plane = new Plane(outward.normalized, transform.TransformPoint(_point));
            return true;
        }

        /// <summary>The slab the closed door puts in the light's way, in the world: the bounds of the opening's box.</summary>
        public Bounds ClosedSlab() {
            (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) = Opening();
            Vector3 outward = Vector3.Cross(right, up).normalized;
            Vector3 centre = bottom + up * (size.y * 0.5f);
            var bounds = new Bounds(centre, Vector3.zero);
            for (int i = 0; i < 8; i++) {
                float x = (i & 1) == 0 ? -0.5f : 0.5f, y = (i & 2) == 0 ? -0.5f : 0.5f, z = (i & 4) == 0 ? -0.5f : 0.5f;
                bounds.Encapsulate(centre + right * (x * size.x) + up * (y * size.y) + outward * (z * _thickness));
            }
            return bounds;
        }

        void OnDrawGizmosSelected() {
            Bounds slab = ClosedSlab();
            Gizmos.color = new Color(1f, 0.6f, 0.1f, 0.8f);
            Gizmos.DrawWireCube(slab.center, slab.size);
            if (TryGetDoorway(out Plane plane, out Vector3 inside)) {
                Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
                Gizmos.DrawSphere(inside, 0.08f);
                Gizmos.DrawRay(transform.TransformPoint(_point), plane.normal * 0.5f);
            }
        }
    }
}
