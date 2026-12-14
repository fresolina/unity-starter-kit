using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.BakedGi {
    /// <summary>
    /// States that a box of empty space is a room (Docs/baked-gi/design.md, Rooms), for the build to take instead of what
    /// it would find: two rooms joined by a wide opening stay two. A room that is no box takes one component per box, with
    /// the same name, touching or overlapping. A tool that generates rooms, or a model's import, adds it; rooms without one are found as before.
    /// </summary>
    [AddComponentMenu("Rendering/Baked GI Room")]
    public sealed class BakedGiRoom : MonoBehaviour {
        [Tooltip("The room's name. Boxes with the same name that touch are one room. Empty: the GameObject's name.")]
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

        // Boxes this far apart still touch: less than the thinnest wall between two rooms.
        const float Touching = 0.02f;

        /// <summary>
        /// The name each enabled room goes by, the same for the build and at runtime. Boxes of one name are one room where
        /// they touch, directly or through each other. Those apart are rooms of their own, the later ones numbered: rooms
        /// made by one tool, or copied with their building, share a name, and would otherwise share their light.
        /// </summary>
        internal static List<(BakedGiRoom room, string name)> Named(IEnumerable<BakedGiRoom> rooms) {
            List<BakedGiRoom> left = rooms.Where(r => r != null && r.isActiveAndEnabled)
                .OrderBy(r => r.RoomName, StringComparer.Ordinal)
                .ThenBy(r => r.Box.center.x).ThenBy(r => r.Box.center.z).ThenBy(r => r.Box.center.y).ToList();
            var taken = new HashSet<string>(left.Select(r => r.RoomName));
            var named = new List<(BakedGiRoom, string)>();
            // Rooms of different scenes are baked apart, so each scene counts its own.
            var seen = new HashSet<(Scene, string)>();
            while (left.Count > 0) {
                var group = new List<BakedGiRoom> { left[0] };
                left.RemoveAt(0);
                for (int i = 0; i < group.Count; i++) {
                    Bounds reach = group[i].Box;
                    reach.Expand(2f * Touching);
                    for (int j = left.Count - 1; j >= 0; j--) {
                        if (left[j].RoomName == group[i].RoomName && left[j].gameObject.scene == group[i].gameObject.scene
                            && reach.Intersects(left[j].Box)) {
                            group.Add(left[j]);
                            left.RemoveAt(j);
                        }
                    }
                }
                string name = group[0].RoomName;
                if (!seen.Add((group[0].gameObject.scene, name))) {
                    int number = 2;
                    while (taken.Contains($"{group[0].RoomName} ({number})")
                        || seen.Contains((group[0].gameObject.scene, $"{group[0].RoomName} ({number})"))) {
                        number++;
                    }
                    name = $"{group[0].RoomName} ({number})";
                    seen.Add((group[0].gameObject.scene, name));
                }
                named.AddRange(group.Select(r => (r, name)));
            }
            return named;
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
