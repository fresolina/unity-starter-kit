using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    public static partial class TexelLinkedGiBaker {
        // The GI mesh the runtime draws from each light (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn from each
        // light; TexelLinkedGiData.GiVertices): every static triangle in the volume, in the world, a receiver's with its place
        // in the light texture, a blocker's with none.
        static void GiMesh(List<Vector3> vertices, List<int> indices, List<TriangleOwner> owners, List<Receiver> receivers, Vector3 origin,
            TexelLinkedGiData data) {
            int triangles = indices.Count / 3;
            var mesh = new Vector4[triangles * 9];
            for (int t = 0; t < triangles; t++) {
                Vector3 a = vertices[indices[t * 3]], b = vertices[indices[t * 3 + 1]], c = vertices[indices[t * 3 + 2]];
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                TriangleOwner owner = owners[t];
                Receiver receiver = owner.Receiver >= 0 ? receivers[owner.Receiver] : null;
                for (int k = 0; k < 3; k++) {
                    Vector3 p = origin + vertices[indices[t * 3 + k]];
                    Vector2 place = Vector2.zero;
                    if (receiver != null) {
                        int vertex = k == 0 ? owner.A : k == 1 ? owner.B : owner.C;
                        place = new Vector2(receiver.AtlasX + Border, receiver.AtlasY + Border) + receiver.Uv1[vertex] * receiver.Size;
                    }
                    int at = (t * 3 + k) * 3;
                    mesh[at] = new Vector4(p.x, p.y, p.z, receiver != null ? 1f : 0f);
                    mesh[at + 1] = place;
                    mesh[at + 2] = normal;
                }
            }
            data.GiVertexCount = triangles * 3;
            data.GiVertices = mesh;
        }
    }
}
