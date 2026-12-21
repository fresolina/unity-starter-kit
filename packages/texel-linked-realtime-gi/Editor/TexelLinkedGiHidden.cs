using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    // The charts nobody can see, such as the underside of the ground (Docs/texel-linked-realtime-gi/design.md, Texels): they get a texel
    // each, whatever they measure, instead of as many as the side that shows.
    public static partial class TexelLinkedGiBaker {
        /// <summary>A surface facing up at least this much, about 60 degrees from level, is one to stand on.</summary>
        const float StandNormalY = 0.5f;
        /// <summary>The lowest an eye may be above what it stands on, in metres: a gap narrower than this holds nobody.</summary>
        const float LowestEye = 0.3f;

        /// <summary>
        /// Marks the charts that face no room and cannot be seen from any place where someone could be: from no point of theirs does a ray
        /// reach the sky above the horizon, or pass through open space over something to stand on. A flat roof sees the sky and
        /// eaves see the space above the ground, so both keep their texels. Ground that is not in the bake, such as a Terrain, is not known here: eaves over
        /// one get a texel a chart too, which is coarse but still lit.
        /// </summary>
        /// <param name="texelSize">How far apart the points are at most, in metres.</param>
        static void MarkHidden(Receiver receiver, float texelSize, TriangleBvh bvh, List<Vector3> vertices, List<int> indices,
            TexelLinkedGiLayout layout, Vector3 origin) {
            // Per chart. Written by many threads, but only ever to true.
            var seen = new bool[receiver.Charts.Length];
            var rows = new List<(int triangle, int row, int count)>();
            for (int t = 0; t < receiver.Chart.Length; t++) {
                (Vector3 a, Vector3 b, Vector3 c) = Corners(t);
                float longest = Mathf.Max((b - a).magnitude, (c - b).magnitude, (a - c).magnitude);
                int count = Mathf.Max(1, Mathf.CeilToInt(longest / texelSize));
                for (int row = 0; row < count; row++) {
                    rows.Add((t, row, count));
                }
            }
            Parallel.ForEach(rows, part => {
                (int t, int row, int count) = part;
                (Vector3 a, Vector3 b, Vector3 c) = Corners(t);
                Vector3 normal = Vector3.Cross(b - a, c - a).normalized;
                if (normal == Vector3.zero) {
                    return;
                }
                // The middles of the triangle's parts, count x count triangles like it: a row has upright ones and, between them, ones upside down.
                for (int i = 0; i < 2 * (count - row) - 1 && !seen[receiver.Chart[t]]; i++) {
                    float third = i % 2 == 0 ? 1f / 3f : 2f / 3f;
                    Vector3 point = a + (b - a) * ((i / 2 + third) / count) + (c - a) * ((row + third) / count);
                    if (SeenFrom(point, normal, TexelLinkedGiRays.Hash((uint)i ^ TexelLinkedGiRays.Hash((uint)row ^ TexelLinkedGiRays.Hash((uint)t))), bvh, vertices, indices)) {
                        seen[receiver.Chart[t]] = true;
                    }
                }
            });
            for (int t = 0; t < receiver.Chart.Length; t++) {
                (Vector3 a, Vector3 b, Vector3 c) = Corners(t);
                if (!seen[receiver.Chart[t]] && FacesRoom(a, b, c, layout, origin)) {
                    seen[receiver.Chart[t]] = true;
                }
            }
            for (int chart = 0; chart < seen.Length; chart++) {
                receiver.Charts[chart].Hidden = !seen[chart];
            }

            (Vector3, Vector3, Vector3) Corners(int t) => (receiver.Positions[receiver.Triangles[t * 3]],
                receiver.Positions[receiver.Triangles[t * 3 + 1]], receiver.Positions[receiver.Triangles[t * 3 + 2]]);
        }

        // A texel partly in sight gathers its light there: at a wall's foot that reaches on down past a raised floor, the points under the floor would
        // else win as often as not, and the strip above it show their darkness. Where none of its sample points is in sight, but some of the
        // finer ones it was measured with are, it takes up to as many of those as a texel has. One wholly out of sight keeps its points.
        static void KeepWhatIsSeen(Texel texel, uint seed, TriangleBvh bvh, List<Vector3> vertices, List<int> indices) {
            bool Seen(Vector3 p, Vector3 n, int k) => SeenFrom(p, n, TexelLinkedGiRays.Hash(seed * 32u + (uint)k), bvh, vertices, indices);
            var positions = new List<Vector3>(MaxSamplePoints);
            var normals = new List<Vector3>(MaxSamplePoints);
            for (int s = 0; s < texel.SamplePositions.Count; s++) {
                if (Seen(texel.SamplePositions[s], texel.SampleNormals[s], s)) {
                    positions.Add(texel.SamplePositions[s]);
                    normals.Add(texel.SampleNormals[s]);
                }
            }
            if (positions.Count == 0) {
                foreach ((int sub, Vector3 p, Vector3 n) in texel.Subsamples) {
                    uint pattern = TexelLinkedGiRays.Hash((seed * 32u + (uint)sub) ^ 0x3C6EF372u);
                    if (positions.Count < MaxSamplePoints && !Buried(p, n, pattern, bvh) && Seen(p, n, MaxSamplePoints + sub)) {
                        positions.Add(p);
                        normals.Add(n);
                    }
                }
            }
            if (positions.Count > 0) {
                texel.SamplePositions = positions;
                texel.SampleNormals = normals;
            }
        }

        // Whether a point on a surface sees, and so is seen from, a place where someone could be.
        static bool SeenFrom(Vector3 position, Vector3 normal, uint pattern, TriangleBvh bvh, List<Vector3> vertices, List<int> indices) {
            Vector3 from = TexelLinkedGiRays.Offset(position, normal);
            for (int r = 0; r < ClassifyRays; r++) {
                Vector3 direction = TexelLinkedGiRays.CosineDirection(r, ClassifyRays, pattern, normal);
                if (!bvh.Trace(from, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit)) {
                    if (direction.y > 0f) {
                        return true;
                    }
                    continue;
                }
                if (hit.BackFace) {
                    continue;
                }
                // An eye just before what the ray hits, where that is something to stand on, or else halfway there.
                if ((Stands(hit) && -direction.y * hit.T > LowestEye)
                    || (bvh.Trace(from + direction * (hit.T * 0.5f), Vector3.down, 0f, MaxRayDistance, out TriangleBvh.Hit below)
                        && below.T > LowestEye && Stands(below))) {
                    return true;
                }
            }
            return false;

            bool Stands(TriangleBvh.Hit on) {
                Vector3 a = vertices[indices[on.Triangle * 3]], b = vertices[indices[on.Triangle * 3 + 1]], c = vertices[indices[on.Triangle * 3 + 2]];
                return !on.BackFace && Vector3.Cross(b - a, c - a).normalized.y > StandNormalY;
            }
        }

        // Whether someone in a room can see a part of a triangle's front in it, a centimetre off it: from some point of that part a ray passes
        // through the room where an eye could be, with no surface close below. What stands there need not be in the bake, as a Terrain is not.
        static bool SeenInRoom(Vector3 a, Vector3 b, Vector3 c, int seed, float texelSize, TexelLinkedGiLayout layout, Vector3 origin, TriangleBvh bvh) {
            // A ray that hits nothing near is looked along this far, in metres.
            const float far = 2f;
            // The rays start this far off the surface: cutting the triangle moves its corners by more than TexelLinkedGiRays.Offset makes up for.
            const float lift = 0.001f;
            Vector3 normal = Vector3.Cross(b - a, c - a).normalized, front = normal * 0.01f;
            foreach (TexelLinkedGiLayout.Box box in layout.Boxes) {
                // Relative to the origin, as far from the world's the corners would be too coarse.
                var bounds = new Bounds(box.Bounds.center - origin, box.Bounds.size);
                List<Vector3> part = PartIn(a + front, b + front, c + front, bounds);
                for (int corner = 1; corner + 1 < part.Count; corner++) {
                    Vector3 first = part[0] - front + normal * lift, along = part[corner] - part[0], across = part[corner + 1] - part[0];
                    int count = Mathf.Max(1, Mathf.CeilToInt(Mathf.Max(along.magnitude, across.magnitude, (across - along).magnitude) / texelSize));
                    for (int row = 0; row < count; row++) {
                        for (int i = 0; i < 2 * (count - row) - 1; i++) {
                            float third = i % 2 == 0 ? 1f / 3f : 2f / 3f;
                            Vector3 from = first + along * ((i / 2 + third) / count) + across * ((row + third) / count);
                            uint pattern = TexelLinkedGiRays.Hash((uint)i ^ TexelLinkedGiRays.Hash((uint)row ^ TexelLinkedGiRays.Hash((uint)(seed + corner))));
                            for (int r = 0; r < ClassifyRays; r++) {
                                Vector3 direction = TexelLinkedGiRays.CosineDirection(r, ClassifyRays, pattern, normal);
                                bool hits = bvh.Trace(from, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit);
                                if (hits && hit.BackFace) {
                                    continue;
                                }
                                Vector3 eye = from + direction * (Mathf.Min(hits ? hit.T : far, far) * 0.5f);
                                if (layout.Boxes.Any(other => other.Room == box.Room && other.Bounds.Contains(origin + eye))
                                    && (!bvh.Trace(eye, Vector3.down, 0f, MaxRayDistance, out TriangleBvh.Hit below) || (below.T > LowestEye && !below.BackFace))) {
                                    return true;
                                }
                            }
                        }
                    }
                }
            }
            return false;
        }

        /// <summary>Whether any part of the front of a triangle, a centimetre off it, lies in a room.</summary>
        static bool FacesRoom(Vector3 a, Vector3 b, Vector3 c, TexelLinkedGiLayout layout, Vector3 origin) {
            Vector3 front = origin + Vector3.Cross(b - a, c - a).normalized * 0.01f;
            return layout.Boxes.Any(box => ReachesInto(a + front, b + front, c + front, box.Bounds));
        }
    }
}
