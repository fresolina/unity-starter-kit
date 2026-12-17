using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// An opening between two rooms, or a room and the exterior: a doorway, a window, a passage or a hatch, through which
    /// light passes (Docs/texel-linked-realtime-gi/design.md, Rooms and openings). The bake traces with every door open and
    /// marks the links that cross an opening, so one bake serves every state of every door. A door is an opening with an
    /// openness, which the door's own script sets as it swings, and the renderers of its leaf.
    /// </summary>
    [ExecuteAlways]
    [AddComponentMenu("Rendering/Texel Linked GI Opening")]
    public sealed class TexelLinkedGiOpening : MonoBehaviour {
        public enum OpeningKind {
            /// <summary>Always open: a doorway without a door, a window, a passage.</summary>
            Opening,
            /// <summary>Shut by a door, as far as <see cref="Open"/> says.</summary>
            Door,
        }

        [Tooltip("An Opening is always open; a Door's openness is set by its script as it swings.")]
        [SerializeField] OpeningKind _kind;
        [Tooltip("The middle of the opening's bottom edge, local to this object.")]
        [SerializeField] Vector3 _point;
        [Tooltip("Across the opening, from the room in front to the room behind, local to this object.")]
        [SerializeField] Vector3 _outward = Vector3.forward;
        [Tooltip("The opening's width and height, in metres.")]
        [SerializeField] Vector2 _size = new Vector2(1f, 2f);
        [Tooltip("How deep the opening is along Outward, in metres: the wall's thickness.")]
        [SerializeField, Min(0.01f)] float _depth = 0.2f;
        [Tooltip("For a door: how far it is open, 0 shut, 1 open. Its script sets it as it swings.")]
        [SerializeField, Range(0f, 1f)] float _open = 1f;
        [Tooltip("For a door: the renderers of its leaf.")]
        [SerializeField] Renderer[] _leaf = Array.Empty<Renderer>();

        public OpeningKind Kind {
            get => _kind;
            set => _kind = value;
        }

        public bool IsDoor => _kind == OpeningKind.Door;

        /// <summary>How far open, 0 (shut) to 1 (open). Always 1 for an opening without a door.</summary>
        public float Open {
            get => IsDoor ? _open : 1f;
            set => _open = Mathf.Clamp01(value);
        }

        public Vector2 Size => _size;
        public float Depth => _depth;
        public IReadOnlyList<Renderer> Leaf => _leaf;

        /// <summary>Sets the opening, local to this object: for tools and converters.</summary>
        public void Set(Vector3 point, Vector3 outward, Vector2 size, float depth) {
            _point = point;
            _outward = outward;
            _size = size;
            _depth = depth;
        }

        public void SetLeaf(Renderer[] leaf) => _leaf = leaf ?? Array.Empty<Renderer>();

        /// <summary>
        /// The opening in the world: the middle of its bottom edge, and its up, right and outward directions. Up is the
        /// world's up projected into its plane, or, for a hatch in a floor, this object's forward.
        /// </summary>
        public (Vector3 bottom, Vector3 up, Vector3 right, Vector3 outward) Frame() {
            Vector3 outward = transform.TransformDirection(_outward);
            outward = outward.sqrMagnitude > 1e-12f ? outward.normalized : Vector3.forward;
            Vector3 up = Mathf.Abs(outward.y) < 0.9f ? Vector3.up : transform.TransformDirection(Vector3.forward);
            up = Vector3.ProjectOnPlane(up, outward).normalized;
            Vector3 right = Vector3.Cross(up, outward).normalized;
            return (transform.TransformPoint(_point), up, right, outward);
        }

        /// <summary>The middle of the opening in the world.</summary>
        public Vector3 Centre {
            get {
                (Vector3 bottom, Vector3 up, _, _) = Frame();
                return bottom + up * (_size.y * 0.5f);
            }
        }

        /// <summary>The opening's box in the world, its depth along outward: the axis aligned bounds.</summary>
        public Bounds Box() {
            (Vector3 bottom, Vector3 up, Vector3 right, Vector3 outward) = Frame();
            Vector3 centre = bottom + up * (_size.y * 0.5f);
            var box = new Bounds(centre, Vector3.zero);
            for (int i = 0; i < 8; i++) {
                box.Encapsulate(centre + right * (((i & 1) == 0 ? -0.5f : 0.5f) * _size.x) + up * (((i & 2) == 0 ? -0.5f : 0.5f) * _size.y)
                    + outward * (((i & 4) == 0 ? -0.5f : 0.5f) * _depth));
            }
            return box;
        }

        void OnDrawGizmosSelected() {
            (Vector3 bottom, Vector3 up, Vector3 right, Vector3 outward) = Frame();
            Vector3 centre = bottom + up * (_size.y * 0.5f);
            Gizmos.color = IsDoor ? new Color(1f, 0.6f, 0.2f, 0.9f) : new Color(0.3f, 1f, 0.5f, 0.9f);
            Vector3 a = centre - right * (_size.x * 0.5f) - up * (_size.y * 0.5f);
            Vector3 b = a + right * _size.x;
            Vector3 c = b + up * _size.y;
            Vector3 d = a + up * _size.y;
            Gizmos.DrawLine(a, b);
            Gizmos.DrawLine(b, c);
            Gizmos.DrawLine(c, d);
            Gizmos.DrawLine(d, a);
            Gizmos.DrawLine(centre, centre + outward * 0.5f);
        }
    }
}
