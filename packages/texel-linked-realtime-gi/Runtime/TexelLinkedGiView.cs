using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The rooms the cameras see (Docs/texel-linked-realtime-gi/design.md, The update, Which rooms): each camera's own, and
    /// those beyond openings in its frustum that are not shut, from room to room. Walls are not tested, so it may name a room
    /// too many, never one too few.
    /// </summary>
    sealed class TexelLinkedGiView {
        /// <summary>A box of a room's empty space in the world, and the room's number in the bake.</summary>
        [Serializable]
        public struct RoomBox {
            public Bounds Bounds;
            public int Room;
        }

        // A camera this near an opening, in metres, sees through it wherever it looks: its near plane, and the eyes of a headset
        // beside the camera's own position, can pass the opening's plane before the camera does.
        const float Near = 0.2f;

        readonly RoomBox[] _boxes;
        readonly TexelLinkedGiOpening[] _openings;
        readonly Vector2Int[] _rooms;
        readonly int _exterior;
        readonly Plane[] _planes = new Plane[6];
        readonly Plane[] _rightPlanes = new Plane[6];
        readonly bool[] _passes;
        readonly bool[] _reached;
        readonly Stack<int> _next = new Stack<int>();

        /// <param name="boxes">The rooms' boxes as baked.</param>
        /// <param name="openings">The volume's openings in the bake's order; one deleted since counts as in view.</param>
        /// <param name="rooms">Per opening, the room in front of it and the room behind it (exterior: the room count).</param>
        public TexelLinkedGiView(RoomBox[] boxes, TexelLinkedGiOpening[] openings, Vector2Int[] rooms, int roomCount) {
            _boxes = boxes;
            _openings = openings;
            _rooms = rooms;
            _exterior = roomCount;
            _passes = new bool[rooms.Length];
            _reached = new bool[roomCount + 1];
            InView = new bool[roomCount + 1];
        }

        /// <summary>Per room, then the exterior: whether a camera added since <see cref="Clear"/> sees it.</summary>
        public bool[] InView { get; }

        public void Clear() => Array.Clear(InView, 0, InView.Length);

        /// <summary>Adds the rooms a camera sees, with both eyes in a headset.</summary>
        public void Add(Camera camera, TexelLinkedGiRuntime runtime) {
            if (camera.stereoEnabled) {
                Planes(camera, Camera.StereoscopicEye.Left, _planes);
                Planes(camera, Camera.StereoscopicEye.Right, _rightPlanes);
                Add(camera.transform.position, runtime, true);
            } else {
                GeometryUtility.CalculateFrustumPlanes(camera, _planes);
                Add(camera.transform.position, runtime, false);
            }
        }

        static void Planes(Camera camera, Camera.StereoscopicEye eye, Plane[] planes) =>
            GeometryUtility.CalculateFrustumPlanes(camera.GetStereoProjectionMatrix(eye) * camera.GetStereoViewMatrix(eye), planes);

        void Add(Vector3 position, TexelLinkedGiRuntime runtime, bool stereo) {
            Array.Clear(_reached, 0, _reached.Length);
            _next.Clear();
            for (int i = 0; i < _passes.Length; i++) {
                bool shut = i < TexelLinkedGiRuntime.MaxOpenings && runtime.Openness(i) <= 0f;
                TexelLinkedGiOpening opening = i < _openings.Length ? _openings[i] : null;
                if (opening == null) {
                    _passes[i] = !shut;
                    continue;
                }
                Bounds box = opening.Box();
                if (box.SqrDistance(position) <= Near * Near) {
                    // In the opening, or just before it: in both its rooms, shut or not, as no room's box holds the doorway.
                    Reach(_rooms[i].x);
                    Reach(_rooms[i].y);
                }
                _passes[i] = !shut && (GeometryUtility.TestPlanesAABB(_planes, box) || (stereo && GeometryUtility.TestPlanesAABB(_rightPlanes, box)));
            }
            int room = RoomAt(_boxes, position, _exterior);
            if (room != _exterior || _next.Count == 0) {
                Reach(room);
            }
            while (_next.Count > 0) {
                room = _next.Pop();
                for (int i = 0; i < _passes.Length; i++) {
                    if (!_passes[i]) {
                        continue;
                    }
                    if (_rooms[i].x == room) {
                        Reach(_rooms[i].y);
                    } else if (_rooms[i].y == room) {
                        Reach(_rooms[i].x);
                    }
                }
            }
        }

        void Reach(int room) {
            if (!_reached[room]) {
                _reached[room] = true;
                InView[room] = true;
                _next.Push(room);
            }
        }

        /// <summary>The room whose box holds a point, else the exterior.</summary>
        public static int RoomAt(RoomBox[] boxes, Vector3 point, int exterior) {
            foreach (RoomBox box in boxes) {
                if (box.Bounds.Contains(point)) {
                    return box.Room;
                }
            }
            return exterior;
        }
    }
}
