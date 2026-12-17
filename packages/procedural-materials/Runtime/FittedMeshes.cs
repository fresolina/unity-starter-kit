using System.Collections.Generic;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Copies of meshes with fitted UVs, one for all renderers whose fit came out the same: copies of an object, each
    /// with its own Procedural Surface, then use one mesh. Each <see cref="Take"/> is matched by a <see cref="Release"/>,
    /// and a mesh is destroyed when its last user lets go.
    /// </summary>
    class FittedMeshes {
        // How far two fits may lie apart and still be one: the rounding of the same fit made at two places in a scene.
        // UVs are in tiles of a metre or two, the places in a solid in metres.
        const float UvTolerance = 0.0002f;
        const float TangentTolerance = 0.001f;
        const float SolidTolerance = 0.0004f;

        class Entry {
            public (Mesh, Hash128) Key;
            public Mesh Copy;
            public Vector2[] Uvs;
            public Vector4[] Tangents;
            public Vector3[] Solid;
            public int Users;
        }

        readonly Dictionary<(Mesh, Hash128), List<Entry>> _bySource = new Dictionary<(Mesh, Hash128), List<Entry>>();
        readonly Dictionary<Mesh, Entry> _byCopy = new Dictionary<Mesh, Entry>();
        readonly HideFlags _hideFlags;

        /// <param name="hideFlags">The flags of the meshes made: none for those that are saved with a built scene.</param>
        public FittedMeshes(HideFlags hideFlags) => _hideFlags = hideFlags;

        /// <summary>How many meshes there are.</summary>
        public int Count => _byCopy.Count;

        /// <summary>The source mesh with the piece's UVs, tangents and places in the solid: one made before if equal.</summary>
        public Mesh Take(Mesh source, SurfaceFitter.Piece piece) {
            // By what is in the source too, and not only which it is: code may have changed it since a copy was made.
            var key = (source, Contents(source));
            if (!_bySource.TryGetValue(key, out List<Entry> entries)) {
                _bySource.Add(key, entries = new List<Entry>());
            }
            foreach (Entry made in entries) {
                if (made.Copy != null && Same(made, piece)) {
                    made.Users++;
                    return made.Copy;
                }
            }
            Mesh copy = Object.Instantiate(source);
            // The same name: other tools tell meshes apart by it.
            copy.name = source.name;
            copy.uv = piece.Uvs;
            copy.tangents = piece.Tangents;
            // Read by the per pixel shaders of solid materials. Not UV1, which lightmaps and GI use.
            if (piece.Solid != null) {
                copy.SetUVs(3, piece.Solid);
            }
            copy.hideFlags = _hideFlags;
            var entry = new Entry {
                Key = key, Copy = copy, Uvs = piece.Uvs, Tangents = piece.Tangents, Solid = piece.Solid, Users = 1,
            };
            entries.Add(entry);
            _byCopy.Add(copy, entry);
            return copy;
        }

        public void Release(Mesh copy) {
            // A copy destroyed by someone else is still found: Unity's objects keep their hash.
            if (!_byCopy.TryGetValue(copy, out Entry entry) || --entry.Users > 0) {
                return;
            }
            _byCopy.Remove(copy);
            List<Entry> entries = _bySource[entry.Key];
            entries.Remove(entry);
            if (entries.Count == 0) {
                _bySource.Remove(entry.Key);
            }
            if (Application.isPlaying) {
                Object.Destroy(copy);
            } else {
                Object.DestroyImmediate(copy);
            }
        }

        /// <summary>A mesh's name, bounds and data, as one number.</summary>
        internal static Hash128 Contents(Mesh mesh) {
            var hash = new Hash128();
            hash.Append(mesh.name);
            Bounds bounds = mesh.bounds;
            hash.Append(ref bounds);
            using (Mesh.MeshDataArray array = Mesh.AcquireReadOnlyMeshData(mesh)) {
                Mesh.MeshData data = array[0];
                for (int stream = 0; stream < data.vertexBufferCount; stream++) {
                    hash.Append(data.GetVertexData<byte>(stream));
                }
                hash.Append(data.GetIndexData<byte>());
                for (int s = 0; s < data.subMeshCount; s++) {
                    var part = data.GetSubMesh(s);
                    hash.Append(part.indexStart);
                    hash.Append(part.indexCount);
                    hash.Append(part.baseVertex);
                    hash.Append((int)part.topology);
                }
            }
            foreach (var attribute in mesh.GetVertexAttributes()) {
                hash.Append((int)attribute.attribute);
                hash.Append((int)attribute.format);
                hash.Append(attribute.dimension);
                hash.Append(attribute.stream);
            }
            return hash;
        }

        static bool Same(Entry made, SurfaceFitter.Piece piece) {
            if (made.Uvs.Length != piece.Uvs.Length || (made.Solid == null) != (piece.Solid == null)) {
                return false;
            }
            for (int i = 0; i < piece.Uvs.Length; i++) {
                if (!Near((Vector4)made.Uvs[i], (Vector4)piece.Uvs[i], UvTolerance)
                    || !Near(made.Tangents[i], piece.Tangents[i], TangentTolerance)
                    || (piece.Solid != null && !Near((Vector4)made.Solid[i], (Vector4)piece.Solid[i], SolidTolerance))) {
                    return false;
                }
            }
            return true;
        }

        static bool Near(Vector4 a, Vector4 b, float tolerance) => Mathf.Abs(a.x - b.x) <= tolerance
            && Mathf.Abs(a.y - b.y) <= tolerance && Mathf.Abs(a.z - b.z) <= tolerance && Mathf.Abs(a.w - b.w) <= tolerance;
    }
}
