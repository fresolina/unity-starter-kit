using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // Which of the geometry a light's view draws (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn from each light). The
    // GI mesh is cut into blocks of triangles that lie together, in a tree, and a view draws those that reach into it, out to the
    // light's range. What is left out could not show, so the light is the same as when all is drawn. Not by rooms: in Playground
    // the cabin alone holds three fifths of the triangles, and a candle in it with a range of 2.5 m reaches a sixth.
    sealed partial class TexelLinkedGiRuntime {
        // A block's triangles: about a sixty-fourth of the mesh, so that a view is a few draws, and no less than a draw is worth: at 64 the
        // Rooms sample, 1,448 triangles in all, took 4 to 10 % longer than undivided.
        const int MostBlocks = 64;
        const int FewestTriangles = 256;
        // How far outside a view, in metres, a block still counts as in it, for the rounding of the planes.
        const float BlockMargin = 0.01f;

        struct Block {
            public Bounds Bounds;
            /// <summary>Its triangles in the mesh, those of the blocks under it one after the other.</summary>
            public int First;
            public int Count;
            /// <summary>The second of the two blocks under it, the first being the next block; 0 for none.</summary>
            public int Second;
        }

        readonly List<Block> _blocks = new List<Block>();
        readonly List<int> _drawnBlocks = new List<int>();
        readonly Plane[] _viewPlanes = new Plane[6];
        Vector3 _viewFrom;
        float _viewRange;

        /// <summary>Draws all of the geometry in every view: for tests and measurements, to compare with.</summary>
        internal bool WholeMesh;
        /// <summary>Triangles drawn from lights so far, in or out of their views: for tests.</summary>
        internal long TrianglesDrawn { get; private set; }

        // Sorts the triangles into blocks: the new order, as indices of the triangles in the bake's.
        int[] CreateBlocks(Vector4[] giVertices, int vertices, int fewest) {
            int triangles = vertices / 3;
            var order = new int[triangles];
            var bounds = new Bounds[triangles];
            for (int t = 0; t < triangles; t++) {
                order[t] = t;
                bounds[t] = new Bounds(giVertices[t * 9], Vector3.zero);
                bounds[t].Encapsulate(giVertices[t * 9 + 3]);
                bounds[t].Encapsulate(giVertices[t * 9 + 6]);
            }
            _blocks.Clear();
            if (triangles > 0) {
                Split(order, bounds, new float[triangles], 0, triangles, Mathf.Max(fewest, triangles / MostBlocks));
            }
            return order;
        }

        // A block of the triangles from first on, split in two halves along its longest side until it holds few enough.
        void Split(int[] order, Bounds[] bounds, float[] keys, int first, int count, int most) {
            var box = bounds[order[first]];
            var middles = new Bounds(box.center, Vector3.zero);
            for (int i = first + 1; i < first + count; i++) {
                box.Encapsulate(bounds[order[i]]);
                middles.Encapsulate(bounds[order[i]].center);
            }
            int index = _blocks.Count;
            _blocks.Add(new Block { Bounds = box, First = first, Count = count });
            Vector3 size = middles.size;
            int axis = size.x >= size.y && size.x >= size.z ? 0 : size.y >= size.z ? 1 : 2;
            if (count <= most || size[axis] <= 0f) {
                return;
            }
            for (int i = first; i < first + count; i++) {
                keys[i] = bounds[order[i]].center[axis];
            }
            Array.Sort(keys, order, first, count);
            int half = count / 2;
            Split(order, bounds, keys, first, half, most);
            Block block = _blocks[index];
            block.Second = _blocks.Count;
            _blocks[index] = block;
            Split(order, bounds, keys, first + half, count - half, most);
        }

        // The blocks as submeshes, the block's number the submesh's: the first holds all.
        void SetBlocks(Mesh mesh) {
            if (_blocks.Count == 0) {
                return;
            }
            const MeshUpdateFlags Flags = MeshUpdateFlags.DontRecalculateBounds | MeshUpdateFlags.DontValidateIndices;
            mesh.SetSubMeshes(_blocks.ConvertAll(block => new SubMeshDescriptor(block.First * 3, block.Count * 3) {
                bounds = block.Bounds, firstVertex = block.First * 3, vertexCount = block.Count * 3,
            }), Flags);
        }

        // The geometry and the doors' leaves that reach into a view, or into a part of it in pixels, where one is given.
        void DrawInView(CommandBuffer commands, TexelLinkedGiLights.Source source, Matrix4x4 view, Matrix4x4 projection, int size, bool inPart, Vector4 part) {
            if (inPart) {
                // The part spread over the whole of the view: its planes are then the part's.
                float left = 2f * part.x / size - 1f, right = 2f * part.z / size - 1f, bottom = 2f * part.y / size - 1f, top = 2f * part.w / size - 1f;
                Matrix4x4 crop = Matrix4x4.identity;
                crop.m00 = 2f / (right - left);
                crop.m03 = -(right + left) / (right - left);
                crop.m11 = 2f / (top - bottom);
                crop.m13 = -(top + bottom) / (top - bottom);
                projection = crop * projection;
            }
            GeometryUtility.CalculateFrustumPlanes(projection * view, _viewPlanes);
            _viewFrom = source.Position;
            _viewRange = source.Kind == TexelLinkedGiLights.Kind.Directional ? float.PositiveInfinity : Mathf.Max(source.Range, 0.01f);
            _drawnBlocks.Clear();
            if (WholeMesh) {
                _drawnBlocks.Add(0);
            } else {
                FindBlocks(0);
            }
            foreach (int block in _drawnBlocks) {
                commands.DrawMesh(_giMesh, Matrix4x4.identity, _idMaterial, block, 0);
                TrianglesDrawn += _blocks[block].Count;
            }
            DrawBlockers(commands);
        }

        // Adds the blocks in the view, two that are both wholly added as the one above them, in the mesh's order: of two surfaces at
        // one depth the last drawn shows. Whether the block was added as one.
        bool FindBlocks(int index) {
            Block block = _blocks[index];
            if (!InView(block.Bounds)) {
                return false;
            }
            if (block.Second == 0) {
                _drawnBlocks.Add(index);
                return true;
            }
            int before = _drawnBlocks.Count;
            bool first = FindBlocks(index + 1), second = FindBlocks(block.Second);
            if (first && second) {
                _drawnBlocks.RemoveRange(before, _drawnBlocks.Count - before);
                _drawnBlocks.Add(index);
                return true;
            }
            return false;
        }

        bool InView(Bounds bounds) {
            bounds.Expand(2f * BlockMargin);
            // Beyond the light's range it takes no light, and hides only what takes none either.
            return bounds.SqrDistance(_viewFrom) <= _viewRange * _viewRange && GeometryUtility.TestPlanesAABB(_viewPlanes, bounds);
        }
    }
}
