using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A room: boxes of empty space whose surfaces keep their light to themselves except through openings
    /// (Docs/texel-linked-realtime-gi/design.md, Rooms and openings). What no room's box holds is the exterior. Boxes of
    /// one name that touch are one room, so an L-shaped room can be two components or one with an extension.
    /// </summary>
    [AddComponentMenu("Rendering/Texel Linked GI Room")]
    public sealed class TexelLinkedGiRoom : MonoBehaviour {
        [Tooltip("The room's name; the GameObject's name when empty. Touching boxes of one name are one room.")]
        [SerializeField] string _roomName;
        [Tooltip("The middle of the room's empty space, local to this object.")]
        [SerializeField] Vector3 _centre = new Vector3(0f, 1.3f, 0f);
        [Tooltip("The room's inside size, from wall to wall and floor to ceiling, in metres.")]
        [SerializeField] Vector3 _size = new Vector3(4f, 2.6f, 4f);
        [Tooltip("More boxes of this room, local to this object, such as the second leg of an L.")]
        [SerializeField] Bounds[] _extensions = Array.Empty<Bounds>();

        public string RoomName => string.IsNullOrEmpty(_roomName) ? name : _roomName;

        /// <summary>The room's boxes in the world. A turned object gives each turned box's axis aligned bounds.</summary>
        public IEnumerable<Bounds> Boxes() {
            yield return WorldBox(_centre, _size);
            foreach (Bounds local in _extensions) {
                yield return WorldBox(local.center, local.size);
            }
        }

        /// <summary>Sets the main box, local to this object: for tools that make rooms.</summary>
        public void SetBox(Vector3 centre, Vector3 size) {
            _centre = centre;
            _size = size;
        }

        /// <summary>Sets the extra boxes, local to this object: for tools that make rooms.</summary>
        public void SetExtensions(Bounds[] extensions) => _extensions = extensions ?? Array.Empty<Bounds>();

        public void SetName(string roomName) => _roomName = roomName;

        Bounds WorldBox(Vector3 centre, Vector3 size) {
            var box = new Bounds(transform.TransformPoint(centre), Vector3.zero);
            for (int i = 0; i < 8; i++) {
                var corner = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
                box.Encapsulate(transform.TransformPoint(centre + Vector3.Scale(corner, size)));
            }
            return box;
        }

        void OnDrawGizmosSelected() {
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
            foreach (Bounds box in Boxes()) {
                Gizmos.DrawWireCube(box.center, box.size);
            }
        }
    }
}
