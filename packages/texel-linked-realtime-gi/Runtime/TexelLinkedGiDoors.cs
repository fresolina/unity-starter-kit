using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A volume's openings as they stand (Docs/texel-linked-realtime-gi/design.md, Doors): each frame, how far each door is
    /// open, to the runtime, and its leaf's meshes, as blockers of the lights' direct light, drawn again where they moved. A
    /// leaf has no texels: each of its sides takes the bounce light of the wall round its doorway, and where it looks at the open
    /// doorway, that from beyond it (<see cref="TexelLinkedGiDoorway"/>), as a light probe of its own, which the Lit shader reads by
    /// the side of the leaf a point is on.
    /// </summary>
    sealed class TexelLinkedGiDoors {
        sealed class Leaf {
            public Renderer Renderer;
            /// <summary>The leaf's panel, which tells its sides: this renderer, or the one it is mounted on, as a lock plate is.</summary>
            public Leaf Panel;
            public int Opening;
            public TexelLinkedGiRuntime.Blocker Blocker;
            public LightProbeUsage Usage;
            /// <summary>
            /// Of a panel, as it stood when it was last looked at: the plane its sides part at, and how much of the light on the side facing
            /// against the plane's normal (x), and along it (y), comes from the room behind the opening.
            /// </summary>
            public Vector4 Plane;
            public Vector2 FromBehind;
            /// <summary>Which room it stands in: 1 the one behind the opening, -1 the one in front, 0 in the opening.</summary>
            public int Side;
            public Matrix4x4 Stood;
            public float WasOpen;
            public int LookedAt;
        }

        static readonly int s_leafPlane = Shader.PropertyToID("_TexelLinkedGiLeaf");
        // How far outside a panel something mounted on it may stand, in metres.
        const float Mounted = 0.15f;

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiOpening[] _openings;
        readonly TexelLinkedGiDoorway[] _doorways;
        // Per opening, those beside it between the same rooms that have no door.
        readonly TexelLinkedGiDoorway[][] _beside;
        readonly List<Leaf> _leaves = new List<Leaf>();
        readonly SphericalHarmonicsL2[] _probe = new SphericalHarmonicsL2[1];
        readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        int _lightVersion = -1;
        int _updates;

        /// <param name="openings">The volume's openings in the bake's order, which the links' paths name.</param>
        /// <param name="rooms">Per opening, the room in front of it and the room behind it (exterior: the room count).</param>
        public TexelLinkedGiDoors(TexelLinkedGiRuntime runtime, TexelLinkedGiOpening[] openings, Vector2Int[] rooms) {
            _runtime = runtime;
            _openings = openings;
            _doorways = Array.ConvertAll(openings, opening => opening != null ? new TexelLinkedGiDoorway(opening) : default);
            _beside = new TexelLinkedGiDoorway[openings.Length][];
            for (int i = 0; i < openings.Length; i++) {
                _beside[i] = Beside(i, rooms);
                if (openings[i] == null) {
                    continue;
                }
                int first = _leaves.Count;
                foreach (Renderer renderer in openings[i].Leaf) {
                    if (renderer != null) {
                        // A probe given by a script in edit mode would be saved with the scene, and found here next time.
                        LightProbeUsage usage = renderer.lightProbeUsage == LightProbeUsage.CustomProvided ? LightProbeUsage.BlendProbes : renderer.lightProbeUsage;
                        _leaves.Add(new Leaf { Renderer = renderer, Opening = i, Blocker = runtime.AddBlocker(null, Matrix4x4.identity), Usage = usage });
                    }
                }
                for (int l = first; l < _leaves.Count; l++) {
                    Renderer panel = PanelOf(_leaves[l].Renderer, openings[i].Leaf);
                    _leaves[l].Panel = _leaves.Find(leaf => leaf.Renderer == panel);
                }
            }
            Update();
        }

        TexelLinkedGiDoorway[] Beside(int opening, Vector2Int[] rooms) {
            var beside = new List<TexelLinkedGiDoorway>();
            for (int i = 0; i < _openings.Length && opening < rooms.Length && i < rooms.Length; i++) {
                Vector2Int turned = new Vector2Int(rooms[i].y, rooms[i].x);
                if (i != opening && _openings[i] != null && _openings[opening] != null && !_openings[i].IsDoor
                    && (rooms[i] == rooms[opening] || turned == rooms[opening]) && _doorways[opening].IsBeside(_doorways[i])) {
                    beside.Add(_doorways[i]);
                }
            }
            return beside.ToArray();
        }

        /// <summary>Each door's openness, each leaf where it now stands, and its light when the rooms' light was read again.</summary>
        public void Update() {
            for (int i = 0; i < _openings.Length && i < TexelLinkedGiRuntime.MaxOpenings; i++) {
                TexelLinkedGiOpening opening = _openings[i];
                // An opening deleted since the bake, or switched off, leaves its doorway open.
                _runtime.SetOpenness(i, opening != null && opening.isActiveAndEnabled ? opening.Open : 1f);
            }
            _updates++;
            bool relight = _runtime.RoomLightVersion != _lightVersion;
            _lightVersion = _runtime.RoomLightVersion;
            foreach (Leaf leaf in _leaves) {
                Renderer renderer = leaf.Renderer;
                bool on = renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy;
                Mesh mesh = on ? Mesh(renderer) : null;
                Matrix4x4 matrix = on ? renderer.localToWorldMatrix : Matrix4x4.identity;
                TexelLinkedGiRuntime.Blocker blocker = leaf.Blocker;
                bool moved = blocker.On != (mesh != null) || blocker.Mesh != mesh || (mesh != null && blocker.Matrix != matrix);
                if (moved) {
                    _runtime.SetBlocker(blocker, mesh, matrix, mesh != null);
                }
                if ((relight || moved) && renderer != null) {
                    Light(leaf);
                }
            }
        }

        /// <summary>Gives the leaves back their own light probes, until the next <see cref="Update"/>.</summary>
        public void Release() {
            _lightVersion = -1;
            foreach (Leaf leaf in _leaves) {
                if (leaf.Renderer != null) {
                    leaf.Renderer.SetPropertyBlock(null);
                    leaf.Renderer.lightProbeUsage = leaf.Usage;
                }
            }
        }

        /// <summary>
        /// The panel of a leaf that one of its renderers belongs to: the largest, itself included, that holds its middle or has it right
        /// beside it. Two shutters of one opening are so told apart.
        /// </summary>
        internal static Renderer PanelOf(Renderer renderer, IReadOnlyList<Renderer> leaf) {
            Renderer panel = renderer;
            float largest = FaceArea(renderer);
            Vector3 middle = renderer.transform.TransformPoint(renderer.localBounds.center);
            foreach (Renderer other in leaf) {
                if (other == null || FaceArea(other) <= largest * 1.001f) {
                    continue;
                }
                Vector3 from = Vector3.Scale(other.transform.InverseTransformPoint(middle) - other.localBounds.center, Scale(other));
                Vector3 half = Vector3.Scale(other.localBounds.extents, Scale(other));
                if (Mathf.Abs(from.x) <= half.x + Mounted && Mathf.Abs(from.y) <= half.y + Mounted && Mathf.Abs(from.z) <= half.z + Mounted) {
                    panel = other;
                    largest = FaceArea(other);
                }
            }
            return panel;
        }

        /// <summary>The plane through a panel's middle, across its thinnest side: its normal and distance, in the world.</summary>
        internal static Vector4 MiddlePlane(Renderer panel) => MiddlePlane(panel, out _, out _, out _, out _);

        // And the panel's middle, half its thickness, and the ways from the middle of a side to its edges.
        static Vector4 MiddlePlane(Renderer panel, out Vector3 middle, out float half, out Vector3 across, out Vector3 along) {
            Vector3 size = Vector3.Scale(panel.localBounds.size, Scale(panel)) * 0.5f;
            int thinnest = size.x <= size.y && size.x <= size.z ? 0 : size.y <= size.z ? 1 : 2;
            Transform transform = panel.transform;
            Vector3 normal = thinnest == 0 ? transform.right : thinnest == 1 ? transform.up : transform.forward;
            across = thinnest == 0 ? transform.up * size.y : transform.right * size.x;
            along = thinnest == 2 ? transform.up * size.y : transform.forward * size.z;
            half = size[thinnest];
            middle = transform.TransformPoint(panel.localBounds.center);
            return new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, middle));
        }

        static Vector3 Scale(Renderer renderer) {
            Vector3 scale = renderer.transform.lossyScale;
            return new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
        }

        // The area of a renderer's largest side.
        static float FaceArea(Renderer renderer) {
            Vector3 size = Vector3.Scale(renderer.localBounds.size, Scale(renderer));
            return Mathf.Max(size.x * size.y, Mathf.Max(size.y * size.z, size.z * size.x));
        }

        // A leaf's light, as the light probe of its renderer: on each side of it, the light of the wall round its doorway on the side of the wall
        // it looks to, mixed by how much of it comes through the doorway; and where its sides part.
        void Light(Leaf leaf) {
            Vector3 front = _runtime.DoorLight(leaf.Opening, 0), back = _runtime.DoorLight(leaf.Opening, 1);
            Leaf panel = leaf.Panel;
            Vector4 plane = Vector4.zero;
            if (panel.Renderer != null) {
                LookAt(panel);
                plane = panel.Plane;
                // Its edges see the room it stands in, and none of the doorway; shut, they face the wall in the gap, dark from the dark side.
                Vector3 edges = panel.Side > 0 || (panel.Side == 0 && back.y < front.y) ? back : front;
                _probe[0] = Probe(Vector3.Lerp(front, back, panel.FromBehind.x), Vector3.Lerp(front, back, panel.FromBehind.y), edges, plane);
            } else {
                // Without its panel, one destroyed since, it is lit by the way it faces.
                _probe[0] = Probe(front, back, (front + back) * 0.5f, _doorways[leaf.Opening].Outward);
            }
            leaf.Renderer.lightProbeUsage = LightProbeUsage.CustomProvided;
            leaf.Renderer.GetPropertyBlock(_block);
            _block.CopySHCoefficientArraysFrom(_probe);
            _block.SetVector(s_leafPlane, plane);
            leaf.Renderer.SetPropertyBlock(_block);
        }

        // Works out how a panel stands in its doorway, once an update however much is mounted on it.
        void LookAt(Leaf panel) {
            if (panel.LookedAt == _updates) {
                return;
            }
            panel.LookedAt = _updates;
            Matrix4x4 stands = panel.Renderer.localToWorldMatrix;
            float open = _runtime.Openness(panel.Opening);
            if (stands == panel.Stood && open == panel.WasOpen) {
                return;
            }
            panel.Stood = stands;
            panel.WasOpen = open;
            panel.Plane = MiddlePlane(panel.Renderer, out Vector3 middle, out float half, out Vector3 across, out Vector3 along);
            Vector3 normal = panel.Plane;
            TexelLinkedGiDoorway doorway = _doorways[panel.Opening];
            panel.Side = doorway.SideOf(middle);
            TexelLinkedGiDoorway[] beside = _beside[panel.Opening];
            panel.FromBehind = new Vector2(doorway.FromBehind(middle - normal * half, across, along, -normal, open, beside),
                doorway.FromBehind(middle + normal * half, across, along, normal, open, beside));
        }

        /// <summary>
        /// A probe whose light on a surface facing against <paramref name="outward"/>, a unit long, is <paramref name="front"/>, facing along it
        /// <paramref name="back"/>, and across it <paramref name="edges"/>: Unity's coefficients as its shaders read them.
        /// </summary>
        public static SphericalHarmonicsL2 Probe(Vector3 front, Vector3 back, Vector3 edges, Vector3 outward) {
            var probe = new SphericalHarmonicsL2();
            Vector3 n = outward;
            for (int c = 0; c < 3; c++) {
                // In the cosine x to outward: edges + (back - front) / 2 x + ((back + front) / 2 - edges) x^2. The square is the second band's
                // n n^T, less the third of it that is the same all round.
                float change = (back[c] - front[c]) * 0.5f, square = (back[c] + front[c]) * 0.5f - edges[c];
                probe[c, 0] = edges[c] + square / 3f;
                probe[c, 1] = change * n.y;
                probe[c, 2] = change * n.z;
                probe[c, 3] = change * n.x;
                probe[c, 4] = square * 2f * n.x * n.y;
                probe[c, 5] = square * 2f * n.y * n.z;
                probe[c, 6] = square * (3f * n.z * n.z - 1f) / 6f;
                probe[c, 7] = square * 2f * n.z * n.x;
                probe[c, 8] = square * (n.x * n.x - n.y * n.y) * 0.5f;
            }
            return probe;
        }

        // The mesh a leaf's renderer draws: a mesh renderer's shared mesh, a skinned one's as bound.
        static Mesh Mesh(Renderer renderer) => renderer switch {
            MeshRenderer => renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null,
            SkinnedMeshRenderer skinned => skinned.sharedMesh,
            _ => null,
        };
    }
}
