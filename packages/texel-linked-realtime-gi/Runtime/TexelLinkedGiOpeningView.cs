using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// What an opening fills of the view from a point (Docs/texel-linked-realtime-gi/design.md, Moving objects), and so how much of the light on a surface
    /// there comes from beyond it. Arithmetic only, so that it is tested without rendering.
    /// </summary>
    readonly struct TexelLinkedGiOpeningView {
        /// <summary>One that fills less than this of the view of a surface facing it does not count by where it is seen, and a site does not list it.</summary>
        public const float Least = 0.005f;

        /// <summary>How much of all round the point it fills: half of it for a point in the opening itself.</summary>
        public readonly float Share;
        /// <summary>The directions it lies in, added up over all round: as long as a quarter of <see cref="Fills"/>.</summary>
        public readonly Vector3 Towards;

        TexelLinkedGiOpeningView(float share, Vector3 towards) {
            Share = share;
            Towards = towards;
        }

        /// <param name="fromFront">Whether the point is on the side of the room in front of the opening, in its plane too.</param>
        public TexelLinkedGiOpeningView(Vector3 point, in TexelLinkedGiDoorway opening, bool fromFront) {
            Vector3 middle = opening.Middle - point, right = opening.Right * opening.Half.x, up = opening.Up * opening.Half.y;
            // From a hair's breadth before its plane at least: in the plane itself, an edge through the point would be seen from neither side.
            Vector3 beyond = fromFront ? opening.Outward : -opening.Outward;
            middle += beyond * Mathf.Max(0.001f - Vector3.Dot(middle, beyond), 0f);
            Vector3 a = (middle - right - up).normalized, b = (middle + right - up).normalized, c = (middle + right + up).normalized, d = (middle - right + up).normalized;
            Share = (Triangle(a, b, c) + Triangle(a, c, d)) / (4f * Mathf.PI);
            Vector3 towards = (Edge(a, b) + Edge(b, c) + Edge(c, d) + Edge(d, a)) / (8f * Mathf.PI);
            Towards = fromFront ? towards : -towards;
        }

        /// <summary>An opening as seen from so far away that it is as good as a point.</summary>
        public static TexelLinkedGiOpeningView FromAfar(Vector3 point, in TexelLinkedGiDoorway opening) {
            Vector3 towards = opening.Middle - point;
            float away = towards.magnitude;
            // Its solid angle: its area by the cosine to it and the distance squared.
            float share = opening.Half.x * opening.Half.y * Mathf.Abs(Vector3.Dot(towards, opening.Outward)) / (Mathf.PI * away * away * away);
            return new TexelLinkedGiOpeningView(share, share / away * towards);
        }

        /// <summary>How much of the view of a surface that faces it it fills, by the cosine, 0 to 1.</summary>
        public float Fills => Mathf.Min(4f * Towards.magnitude, 1f);

        /// <summary>
        /// How much of the view of a surface facing n it fills: dot(n, xyz) + w, and nothing below zero. Exact for a point in the opening
        /// and for one far from it; between them a rectangle is taken for a round opening that fills as much of all round.
        /// </summary>
        public Vector4 ByFacing {
            get {
                float length = Towards.magnitude;
                if (length < 1e-9f) {
                    return Vector4.zero;
                }
                // A cosine reaching past its horizon by as much as keeps the mean over all directions.
                float past = Mathf.Clamp01(Share / length - 1f);
                Vector3 direction = Towards / length;
                return new Vector4(direction.x, direction.y, direction.z, past) * (Fills / (1f + past));
            }
        }

        /// <summary>As if it filled only so much of what it does.</summary>
        public static TexelLinkedGiOpeningView operator *(float share, TexelLinkedGiOpeningView view) => new TexelLinkedGiOpeningView(share * view.Share, share * view.Towards);

        /// <summary>Openings of one wall together.</summary>
        public static TexelLinkedGiOpeningView operator +(TexelLinkedGiOpeningView one, TexelLinkedGiOpeningView other) =>
            new TexelLinkedGiOpeningView(one.Share + other.Share, one.Towards + other.Towards);

        // The solid angle of a triangle between unit vectors (Van Oosterom and Strackee, 1983).
        static float Triangle(Vector3 a, Vector3 b, Vector3 c) =>
            2f * Mathf.Atan2(Mathf.Abs(Vector3.Dot(a, Vector3.Cross(b, c))), 1f + Vector3.Dot(a, b) + Vector3.Dot(b, c) + Vector3.Dot(c, a));

        // An edge's part of Lambert's light vector: its angle, along the normal of the plane that it and the point lie in.
        static Vector3 Edge(Vector3 from, Vector3 to) {
            Vector3 turn = Vector3.Cross(from, to);
            float length = turn.magnitude;
            return length > 1e-9f ? turn * (Mathf.Atan2(length, Vector3.Dot(from, to)) / length) : Vector3.zero;
        }
    }
}
