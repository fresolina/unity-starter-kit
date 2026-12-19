using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A volume's openings as they stand (Docs/texel-linked-realtime-gi/design.md, Doors): each frame, how far each door is
    /// open, to the runtime, and its leaf's meshes, as blockers of the lights' direct light, drawn again where they moved. A
    /// leaf has no texels: it takes its bounce light from the rooms on its two sides, as a light probe of its own, which the Lit
    /// shader reads by the side of the leaf a point is on.
    /// </summary>
    sealed class TexelLinkedGiDoors {
        sealed class Leaf {
            public Renderer Renderer;
            /// <summary>The leaf's panel, which tells its sides: this renderer, or the one it is mounted on, as a lock plate is.</summary>
            public Renderer Panel;
            public int Opening;
            public TexelLinkedGiRuntime.Blocker Blocker;
            public LightProbeUsage Usage;
        }

        static readonly int s_leafPlane = Shader.PropertyToID("_TexelLinkedGiLeaf");
        // How far outside a panel something mounted on it may stand, in metres.
        const float Mounted = 0.15f;

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiOpening[] _openings;
        readonly Vector2Int[] _rooms;
        readonly List<Leaf> _leaves = new List<Leaf>();
        readonly SphericalHarmonicsL2[] _probe = new SphericalHarmonicsL2[1];
        readonly MaterialPropertyBlock _block = new MaterialPropertyBlock();
        int _lightVersion = -1;

        /// <param name="openings">The volume's openings in the bake's order, which the links' paths name.</param>
        /// <param name="rooms">Per opening, the room in front of it and the room behind it (exterior: the room count).</param>
        public TexelLinkedGiDoors(TexelLinkedGiRuntime runtime, TexelLinkedGiOpening[] openings, Vector2Int[] rooms) {
            _runtime = runtime;
            _openings = openings;
            _rooms = rooms;
            for (int i = 0; i < openings.Length; i++) {
                if (openings[i] == null) {
                    continue;
                }
                foreach (Renderer renderer in openings[i].Leaf) {
                    if (renderer != null) {
                        // A probe given by a script in edit mode would be saved with the scene, and found here next time.
                        LightProbeUsage usage = renderer.lightProbeUsage == LightProbeUsage.CustomProvided ? LightProbeUsage.BlendProbes : renderer.lightProbeUsage;
                        _leaves.Add(new Leaf {
                            Renderer = renderer, Panel = PanelOf(renderer, openings[i].Leaf), Opening = i,
                            Blocker = runtime.AddBlocker(null, Matrix4x4.identity), Usage = usage,
                        });
                    }
                }
            }
            Update();
        }

        /// <summary>Each door's openness, each leaf where it now stands, and its light when the rooms' light was read again.</summary>
        public void Update() {
            for (int i = 0; i < _openings.Length && i < TexelLinkedGiRuntime.MaxOpenings; i++) {
                TexelLinkedGiOpening opening = _openings[i];
                // An opening deleted since the bake, or switched off, leaves its doorway open.
                _runtime.SetOpenness(i, opening != null && opening.isActiveAndEnabled ? opening.Open : 1f);
            }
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
        internal static Vector4 MiddlePlane(Renderer panel) {
            Vector3 size = Vector3.Scale(panel.localBounds.size, Scale(panel));
            int thinnest = size.x <= size.y && size.x <= size.z ? 0 : size.y <= size.z ? 1 : 2;
            Transform transform = panel.transform;
            Vector3 normal = thinnest == 0 ? transform.right : thinnest == 1 ? transform.up : transform.forward;
            return new Vector4(normal.x, normal.y, normal.z, -Vector3.Dot(normal, transform.TransformPoint(panel.localBounds.center)));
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

        // A leaf's light, as the light probe of its renderer: the mean bounce light of the room each side of it looks into, linear in
        // between as it swings; and where its sides part.
        void Light(Leaf leaf) {
            Vector2Int rooms = leaf.Opening < _rooms.Length ? _rooms[leaf.Opening] : new Vector2Int(-1, -1);
            Vector3[] light = _runtime.RoomLight;
            Vector3 front = rooms.x >= 0 && rooms.x < light.Length ? light[rooms.x] : Vector3.zero;
            Vector3 back = rooms.y >= 0 && rooms.y < light.Length ? light[rooms.y] : Vector3.zero;
            TexelLinkedGiOpening opening = _openings[leaf.Opening];
            Vector3 outward = opening != null ? opening.Frame().outward : Vector3.forward;
            _probe[0] = Probe(front, back, outward);
            leaf.Renderer.lightProbeUsage = LightProbeUsage.CustomProvided;
            leaf.Renderer.GetPropertyBlock(_block);
            _block.CopySHCoefficientArraysFrom(_probe);
            // Without its panel, one destroyed since, it is lit by the way it faces.
            _block.SetVector(s_leafPlane, leaf.Panel != null ? MiddlePlane(leaf.Panel) : Vector4.zero);
            leaf.Renderer.SetPropertyBlock(_block);
        }

        /// <summary>
        /// A probe whose light on a surface facing against <paramref name="outward"/> is <paramref name="front"/>, facing along
        /// it <paramref name="back"/>, and linear in the cosine between: Unity's L0 and L1 coefficients as its shaders read them.
        /// </summary>
        public static SphericalHarmonicsL2 Probe(Vector3 front, Vector3 back, Vector3 outward) {
            var probe = new SphericalHarmonicsL2();
            Vector3 mean = (front + back) * 0.5f, change = (back - front) * 0.5f;
            for (int c = 0; c < 3; c++) {
                probe[c, 0] = mean[c];
                probe[c, 1] = change[c] * outward.y;
                probe[c, 2] = change[c] * outward.z;
                probe[c, 3] = change[c] * outward.x;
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
