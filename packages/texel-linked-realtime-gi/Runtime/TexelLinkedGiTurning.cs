using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// When a directional light that turns is drawn, and which way (Docs/texel-linked-realtime-gi/design.md, Slow changes). A sun goes the same
    /// way for hours, so its light is drawn ahead of it, once every <see cref="Step"/> degrees, and what it gives is mixed of the drawing it
    /// comes from and the one it goes to, by how far it has come. Its light then glides with it at any speed, and stands still when it does. A
    /// light that turns far at once is drawn where it is. Arithmetic only, so that it is tested without rendering.
    /// </summary>
    struct TexelLinkedGiTurning {
        public enum Drawing {
            /// <summary>Nothing is to be drawn.</summary>
            None,
            /// <summary>The light where it is now, in place of all that was drawn of it.</summary>
            Here,
            /// <summary>The light where it will be, in place of the drawing it has left behind.</summary>
            Ahead,
        }

        /// <summary>How far ahead of itself the light is drawn, in degrees: from one drawing to the next.</summary>
        public const float Step = 2f;
        // Turned by this much from its only drawing, in degrees, it is on its way, and which way can be told.
        const float Begun = 0.25f;
        // This far beside the way it was drawn for, in degrees, it goes another.
        const float Beside = 0.5f;
        // Turned by more than this at once, in degrees, it did not go there: the time was set.
        const float Far = 5f;

        Vector3 _from, _to;

        /// <summary>Whether its light is mixed of two drawings, and not that of one where it stood.</summary>
        public bool OnItsWay { get; private set; }
        /// <summary>How much of the drawing ahead there is in its light, 0 to 1; the rest is of the one it comes from.</summary>
        public float Mix { get; private set; }

        /// <summary>The light is drawn where it is, and that is its light until it turns.</summary>
        public void Hold(Vector3 forward) {
            _from = forward;
            OnItsWay = false;
            Mix = 0f;
        }

        /// <summary>The light shines along <paramref name="now"/>, a unit long. Says what of it is to be drawn.</summary>
        /// <param name="ahead">Where the light will be when it needs the next drawing.</param>
        /// <param name="arrived">Whether the drawing it went to is the one it now comes from; if not, that stays, and it has turned back.</param>
        public Drawing Turn(Vector3 now, out Vector3 ahead, out bool arrived) {
            ahead = default;
            arrived = false;
            // From where it was last, not from a drawing, which may be a step away from that.
            if (Degrees(now - (OnItsWay ? Vector3.Lerp(_from, _to, Mix) : _from)) > Far) {
                Hold(now);
                return Drawing.Here;
            }
            Vector3 behind = _from;
            float turned = Degrees(now - _from);
            if (OnItsWay) {
                Vector3 way = _to - _from;
                float gone = Vector3.Dot(now - _from, way) / way.sqrMagnitude;
                if (gone >= 0f && gone <= 1f && Degrees(now - _from - way * gone) <= Beside) {
                    Mix = gone;
                    return Drawing.None;
                }
                arrived = gone > 0.5f;
                if (arrived) {
                    turned = Degrees(now - _to);
                    _from = _to;
                } else {
                    behind = _to;
                }
            } else if (turned < Begun) {
                return Drawing.None;
            }
            // On from where it is, the way it came: from the drawing it now comes from, or where it has only just passed that, from the one before.
            _to = ahead = Quaternion.AngleAxis(Step, Vector3.Cross(turned < Begun ? behind : _from, now)) * now;
            OnItsWay = true;
            Mix = Mathf.Clamp01(Vector3.Dot(now - _from, _to - _from) / (_to - _from).sqrMagnitude);
            return Drawing.Ahead;
        }

        // The angle between two directions, by the line between them: an arc cosine cannot tell a few hundredths of a degree.
        static float Degrees(Vector3 apart) => 2f * Mathf.Asin(Mathf.Min(0.5f * apart.magnitude, 1f)) * Mathf.Rad2Deg;
    }
}
