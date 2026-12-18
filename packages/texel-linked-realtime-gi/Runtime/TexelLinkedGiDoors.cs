using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// A volume's openings as they stand (Docs/texel-linked-realtime-gi/design.md, Doors): each frame, how far each door is
    /// open, to the runtime, and its leaf's meshes, as blockers of the lights' direct light, drawn again where they moved.
    /// </summary>
    sealed class TexelLinkedGiDoors {
        sealed class Leaf {
            public Renderer Renderer;
            public TexelLinkedGiRuntime.Blocker Blocker;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiOpening[] _openings;
        readonly List<Leaf> _leaves = new List<Leaf>();

        /// <param name="openings">The volume's openings in the bake's order, which the links' paths name.</param>
        public TexelLinkedGiDoors(TexelLinkedGiRuntime runtime, TexelLinkedGiOpening[] openings) {
            _runtime = runtime;
            _openings = openings;
            foreach (TexelLinkedGiOpening opening in openings) {
                if (opening == null) {
                    continue;
                }
                foreach (Renderer renderer in opening.Leaf) {
                    if (renderer != null) {
                        _leaves.Add(new Leaf { Renderer = renderer, Blocker = runtime.AddBlocker(null, Matrix4x4.identity) });
                    }
                }
            }
            Update();
        }

        /// <summary>Each door's openness, and each leaf where it now stands.</summary>
        public void Update() {
            for (int i = 0; i < _openings.Length && i < TexelLinkedGiRuntime.MaxOpenings; i++) {
                TexelLinkedGiOpening opening = _openings[i];
                // An opening deleted since the bake, or switched off, leaves its doorway open.
                _runtime.SetOpenness(i, opening != null && opening.isActiveAndEnabled ? opening.Open : 1f);
            }
            foreach (Leaf leaf in _leaves) {
                Renderer renderer = leaf.Renderer;
                bool on = renderer != null && renderer.enabled && renderer.gameObject.activeInHierarchy;
                Mesh mesh = on ? Mesh(renderer) : null;
                Matrix4x4 matrix = on ? renderer.localToWorldMatrix : Matrix4x4.identity;
                TexelLinkedGiRuntime.Blocker blocker = leaf.Blocker;
                if (blocker.On != (mesh != null) || blocker.Mesh != mesh || (mesh != null && blocker.Matrix != matrix)) {
                    _runtime.SetBlocker(blocker, mesh, matrix, mesh != null);
                }
            }
        }

        // The mesh a leaf's renderer draws: a mesh renderer's shared mesh, a skinned one's as bound.
        static Mesh Mesh(Renderer renderer) => renderer switch {
            MeshRenderer => renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null,
            SkinnedMeshRenderer skinned => skinned.sharedMesh,
            _ => null,
        };
    }
}
