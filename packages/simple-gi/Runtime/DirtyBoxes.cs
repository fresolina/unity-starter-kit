using System.Collections.Generic;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// Dirty tracking: which boxes' light still has to be updated, and how many more full passes over its texels each
    /// one needs. A change marks only the boxes near it, and each frame's work is handed out as ranges of texels from
    /// the dirty boxes, so an unchanged part of the scene costs nothing. CPU only, so tests drive it directly.
    /// </summary>
    sealed class DirtyBoxes {
        readonly int[] _firstTexel;
        readonly int[] _texelCount;
        readonly int[] _passesLeft;
        int _dirtyCount;
        // Where the next frame's work starts: a box, and how many of its texels this pass has done.
        int _cursorBox;
        int _cursorTexel;

        public DirtyBoxes(int[] firstTexel, int[] texelCount) {
            _firstTexel = firstTexel;
            _texelCount = texelCount;
            _passesLeft = new int[firstTexel.Length];
        }

        public int BoxCount => _passesLeft.Length;

        /// <summary>How many boxes still need updates. None means the light has settled.</summary>
        public int DirtyCount => _dirtyCount;

        public int PassesLeft(int box) => _passesLeft[box];

        /// <summary>Gives the box at least <paramref name="passes"/> more full passes.</summary>
        public void Mark(int box, int passes) {
            if (passes <= 0 || box < 0 || box >= _passesLeft.Length) {
                return;
            }
            if (_passesLeft[box] == 0) {
                _dirtyCount++;
            }
            _passesLeft[box] = Mathf.Max(_passesLeft[box], passes);
        }

        public void MarkAll(int passes) {
            for (int box = 0; box < _passesLeft.Length; box++) {
                Mark(box, passes);
            }
        }

        /// <summary>
        /// Marks every switched-on box whose surface lies within <paramref name="reach"/> of a point: the boxes whose
        /// view of a changed box at that point is large enough to matter.
        /// </summary>
        public void MarkNear(GpuBox[] boxes, Vector3 point, float reach, int passes) {
            for (int box = 0; box < boxes.Length && box < _passesLeft.Length; box++) {
                if (boxes[box].Enabled && Distance(boxes[box], point) <= reach) {
                    Mark(box, passes);
                }
            }
        }

        /// <summary>How far a point is from a box's surface; 0 inside it.</summary>
        public static float Distance(GpuBox box, Vector3 point) {
            Vector3 p = box.ToBox(point);
            Vector3 h = box.HalfSize;
            var outside = new Vector3(
                Mathf.Max(Mathf.Abs(p.x) - h.x, 0f),
                Mathf.Max(Mathf.Abs(p.y) - h.y, 0f),
                Mathf.Max(Mathf.Abs(p.z) - h.z, 0f));
            return outside.magnitude;
        }

        /// <summary>
        /// This frame's work: up to <paramref name="budget"/> texels from the dirty boxes, in box order and continuing
        /// where the last call stopped, as ranges (first texel, count). Each box gets at most one pass per call, and a
        /// box whose pass completes has one pass fewer left. Returns how many texels the ranges hold.
        /// </summary>
        public int Next(int budget, List<Vector2Int> ranges) {
            ranges.Clear();
            int used = 0;
            for (int visited = 0; visited < _passesLeft.Length && used < budget && _dirtyCount > 0; visited++) {
                int box = _cursorBox;
                if (_passesLeft[box] > 0) {
                    int take = Mathf.Min(_texelCount[box] - _cursorTexel, budget - used);
                    if (take > 0) {
                        ranges.Add(new Vector2Int(_firstTexel[box] + _cursorTexel, take));
                        used += take;
                        _cursorTexel += take;
                    }
                    if (_cursorTexel < _texelCount[box]) {
                        // The budget ran out part way through this box: the next call carries on here.
                        break;
                    }
                    _cursorTexel = 0;
                    if (--_passesLeft[box] == 0) {
                        _dirtyCount--;
                    }
                }
                _cursorBox = (_cursorBox + 1) % _passesLeft.Length;
            }
            return used;
        }
    }
}
