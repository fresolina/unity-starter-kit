using UnityEngine;

namespace Acurati.BakedGi {
    /// <summary>
    /// States that a box of empty space is a room (Docs/baked-gi/design.md, Rooms), for the build to take instead of what
    /// it would find: two rooms joined by a wide opening stay two. A room that is no box takes one component per box, with
    /// the same name. A tool that generates rooms, or a model's import, adds it; rooms without one are found as before.
    /// </summary>
    [AddComponentMenu("Rendering/Baked GI Room")]
    public sealed class BakedGiRoom : MonoBehaviour {
        [Tooltip("The room's name. Boxes with the same name are one room. Empty: the GameObject's name.")]
        [SerializeField] string _roomName;
        [Tooltip("The middle of the room's empty space, local to this object.")]
        [SerializeField] Vector3 _centre = new Vector3(0f, 1.3f, 0f);
        [Tooltip("The room's inside size, from wall to wall and floor to ceiling, in metres.")]
        [SerializeField] Vector3 _size = new Vector3(4f, 2.6f, 4f);

        public string RoomName => string.IsNullOrEmpty(_roomName) ? name : _roomName;

        /// <summary>The room's box in the world. A turned object gives the axis aligned bounds of the turned box.</summary>
        public Bounds Box {
            get {
                var box = new Bounds(transform.TransformPoint(_centre), Vector3.zero);
                for (int i = 0; i < 8; i++) {
                    var corner = new Vector3((i & 1) == 0 ? -0.5f : 0.5f, (i & 2) == 0 ? -0.5f : 0.5f, (i & 4) == 0 ? -0.5f : 0.5f);
                    box.Encapsulate(transform.TransformPoint(_centre + Vector3.Scale(corner, _size)));
                }
                return box;
            }
        }

        /// <summary>Sets the box, local to this object: for tools that make rooms.</summary>
        public void SetBox(Vector3 centre, Vector3 size) {
            _centre = centre;
            _size = size;
        }

        void OnDrawGizmosSelected() {
            Bounds box = Box;
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireCube(box.center, box.size);
        }
    }
}
