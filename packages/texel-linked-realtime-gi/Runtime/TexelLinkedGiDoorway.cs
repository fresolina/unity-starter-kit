using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// An opening in its wall, and how much of the light from beyond a door's reaches its leaf (Docs/texel-linked-realtime-gi/design.md,
    /// Rooms and openings). Arithmetic only, so that it is tested without rendering.
    /// </summary>
    readonly struct TexelLinkedGiDoorway {
        // How far outside the wall a point still counts as in the opening, in metres: a leaf shut flush with the wall is.
        const float Flush = 0.02f;
        // Where a side of a leaf is looked at, from its middle (0) to its edges (1) both ways, and how much each place counts: Gauss's points,
        // as what is seen changes fast near the hinge.
        static readonly float[] s_places = { -0.7745967f, 0f, 0.7745967f }, s_shares = { 5f / 18f, 8f / 18f, 5f / 18f };
        // How far a door is open when light comes round the edges of a leaf that hangs before its opening.
        const float Ajar = 0.25f;
        // How far a leaf reaches out of its wall, in metres, when it stands in the room there and no more in the opening.
        const float Out = 0.05f;

        /// <summary>The middle of the opening, and its directions; outward is from the room in front to the one behind.</summary>
        public readonly Vector3 Middle, Outward, Right, Up;
        /// <summary>Half its width and height, and half its wall's thickness, in metres; no size: there is none.</summary>
        public readonly Vector2 Half;
        public readonly float HalfDepth;

        public TexelLinkedGiDoorway(TexelLinkedGiOpening opening) {
            (_, Up, Right, Outward) = opening.Frame();
            Middle = opening.Centre;
            Half = opening.Size * 0.5f;
            HalfDepth = opening.Depth * 0.5f;
        }

        public bool Exists => Half.x > 0f && Half.y > 0f;

        /// <summary>Whether another opening is beside this one in the same wall.</summary>
        public bool IsBeside(in TexelLinkedGiDoorway other) =>
            Mathf.Abs(Vector3.Dot(Outward, other.Outward)) > 0.99f && Mathf.Abs(Vector3.Dot(other.Middle - Middle, Outward)) < HalfDepth + Flush;

        /// <summary>Whether a point is in the plane of the opening or on one side of it: of the room in front, or of the one behind.</summary>
        public bool IsOnSide(Vector3 point, bool inFront) => Vector3.Dot(point - Middle, Outward) * (inFront ? -1f : 1f) >= 0f;

        /// <summary>The point of the opening nearest to another.</summary>
        public Vector3 Nearest(Vector3 point) => Middle + Right * Mathf.Clamp(Vector3.Dot(point - Middle, Right), -Half.x, Half.x)
            + Up * Mathf.Clamp(Vector3.Dot(point - Middle, Up), -Half.y, Half.y);

        /// <summary>
        /// How far a leaf reaches out of the opening (x), 0 shut in its wall to 1 standing in a room, and how much of that is into the room behind (y).
        /// </summary>
        /// <param name="across">From its middle to its edge one way.</param>
        /// <param name="along">And the other way.</param>
        public Vector2 Reach(Vector3 middle, Vector3 across, Vector3 along) {
            float depth = Vector3.Dot(middle - Middle, Outward);
            float half = Mathf.Abs(Vector3.Dot(across, Outward)) + Mathf.Abs(Vector3.Dot(along, Outward)) - HalfDepth - Flush;
            float behind = Mathf.Max(half + depth, 0f), front = Mathf.Max(half - depth, 0f);
            return behind + front > 0f ? new Vector2(Mathf.Min(Mathf.Max(behind, front) / Out, 1f), behind / (behind + front)) : Vector2.zero;
        }

        /// <summary>
        /// How much of the light on a side of a leaf comes from the room behind the opening, 0 to 1, the rest from the room in front. A side that
        /// is turned away from the opening takes that of the room it stands in alone, as both sides of a shut leaf do. One that looks at the
        /// opening from a room takes the light from beyond it by what the opening fills of its view, by the cosine.
        /// </summary>
        /// <param name="middle">The middle of the side's surface.</param>
        /// <param name="across">From there to its edge one way.</param>
        /// <param name="along">And the other way.</param>
        /// <param name="normal">Where the side faces.</param>
        /// <param name="open">How far the door is open, 0 to 1.</param>
        /// <param name="beside">Openings beside it that are always open, as the other half of a wide doorway is.</param>
        public float FromBehind(Vector3 middle, Vector3 across, Vector3 along, Vector3 normal, float open, TexelLinkedGiDoorway[] beside) {
            float depth = Vector3.Dot(middle - Middle, Outward);
            bool within = Mathf.Abs(depth) <= HalfDepth + Flush;
            if (!within && Vector3.Dot(Middle - middle, normal) <= 0f) {
                return depth > 0f ? 1f : 0f;
            }
            float share = 0f;
            for (int y = 0; y < s_places.Length; y++) {
                for (int x = 0; x < s_places.Length; x++) {
                    Vector3 point = middle + across * s_places[x] + along * s_places[y];
                    // A leaf in its opening may reach into both rooms, as one hung in its middle does.
                    bool behind = within ? Vector3.Dot(point - Middle, Outward) > 0f : depth > 0f;
                    float beyond = Beyond(point, normal, behind, beside);
                    share += s_shares[x] * s_shares[y] * (behind ? 1f - beyond : beyond);
                }
            }
            if (within) {
                return share;
            }
            // A leaf shut before its opening, not in it, has a gap to it, but no light of its own room gets in there.
            float ajar = Mathf.Min(open / Ajar, 1f);
            return depth > 0f ? share * ajar : 1f - (1f - share) * ajar;
        }

        // Of a point's light on a side that looks at the opening, how much comes from the room beyond it, seen from the one the leaf stands in.
        float Beyond(Vector3 point, Vector3 normal, bool behind, TexelLinkedGiDoorway[] beside) {
            float depth = Vector3.Dot(point - Middle, Outward) * (behind ? 1f : -1f), edge = HalfDepth + Flush;
            float face = behind ? edge : -edge;
            if (depth <= edge) {
                // Between the wall's faces it sees both rooms.
                float there = Sees(point, normal, -face), here = Sees(point, normal, face);
                return there + here > 1e-3f ? there / (there + here) : 0f;
            }
            float seen = Sees(point, normal, face);
            foreach (TexelLinkedGiDoorway other in beside) {
                seen += other.Sees(point, normal, Vector3.Dot(Outward, other.Outward) > 0f ? face : -face);
            }
            return Mathf.Min(seen, 1f);
        }

        // What the opening, at a face of its wall, fills of the view of a point's surface, by the cosine: Lambert's formula for a polygon.
        float Sees(Vector3 point, Vector3 normal, float depth) {
            Vector3 middle = Middle + Outward * depth - point;
            // Its corners in order, and of its edges the parts over the surface's horizon.
            float sum = 0f;
            Vector3 first = default, last = default;
            bool any = false;
            Vector3 from = Corner(middle, 3);
            float fromHeight = Vector3.Dot(from, normal);
            for (int corner = 0; corner < 4; corner++) {
                Vector3 to = Corner(middle, corner);
                float toHeight = Vector3.Dot(to, normal);
                if (fromHeight > 0f != toHeight > 0f) {
                    Go(Vector3.Lerp(from, to, fromHeight / (fromHeight - toHeight)));
                }
                if (toHeight > 0f) {
                    Go(to);
                }
                from = to;
                fromHeight = toHeight;
            }
            if (!any) {
                return 0f;
            }
            Go(first);
            return Mathf.Clamp01(Mathf.Abs(sum) / (2f * Mathf.PI));

            void Go(Vector3 to) {
                if (any) {
                    Vector3 turn = Vector3.Cross(last, to);
                    float length = turn.magnitude;
                    if (length > 1e-9f) {
                        sum += Mathf.Atan2(length, Vector3.Dot(last, to)) * Vector3.Dot(turn, normal) / length;
                    }
                } else {
                    first = to;
                    any = true;
                }
                last = to;
            }
        }

        Vector3 Corner(Vector3 middle, int corner) =>
            middle + Right * (corner is 1 or 2 ? Half.x : -Half.x) + Up * (corner >= 2 ? Half.y : -Half.y);
    }
}
