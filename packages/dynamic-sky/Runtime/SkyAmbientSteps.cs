using UnityEngine;

namespace Acurati.DynamicSky {
    /// <summary>
    /// When the sky's ambient light is drawn anew, and how far it has gone from one drawing to the next (Docs/dynamic-sky/design.md, Ambient
    /// light). A drawing is due with each step of the sky. As the sun sets that is a third to a half of a stop of its light: every seven
    /// thousandths of the sine of its height in a twilight, where the light halves with each degree or so, and ever less often the higher it is.
    /// The light then goes on from the last drawing to the newest as the sky takes its next step, and is there when that is drawn, so that it
    /// changes at an even rate at any speed of the clock. Arithmetic only, so that it is tested without rendering.
    /// </summary>
    struct SkyAmbientSteps {
        /// <summary>What the ambient light depends on.</summary>
        public struct Sky {
            /// <summary>Where the sun is, a unit long: up is y.</summary>
            public Vector3 Sun;
            /// <summary>The sine of the moon's height, and how much of it is lit, 0 to 1.</summary>
            public float MoonSin, MoonLit;
            public float Haze;
            /// <summary>Its cloud layers and quality: another number, another sky.</summary>
            public int Kind;
        }

        // The sine of the sun's height a step takes: at and below the horizon, how much more for each unit above it, and the most.
        const float TwilightStep = 0.0075f, MoreAbove = 0.25f, HighestStep = 0.1f;
        // The sine of the sun's height from which it is not followed (30 degrees), and below which it does not light the sky.
        const float HighSun = 0.5f, NoSun = -0.34f;
        // The moon's light on the sky counts from here down to where it is all there is besides the stars'; and what a step of it takes, of the
        // sine of its height times its lit share.
        const float MoonFrom = -0.1f, MoonTo = -0.2f, MoonStep = 0.1f;
        const float HazeStep = 0.1f;
        // The sky has jumped, not moved on, when it is this many steps further from one look to the next, or its sun this many degrees, be it as
        // high as before: its bright side is another then.
        const float Jump = 1.5f, Turned = 5f;
        // How long it takes to show a drawing after a jump at the most, in seconds. The same for what is left where the sky has come to
        // rest, for as long as Rest.
        const float Longest = 1f, Rest = 0.5f;

        Sky _drawn, _last;
        bool _any;
        float _span, _from, _share, _duration;
        float _moved, _restsSince, _time;

        /// <summary>Forgets the drawings: the next one is due, and shown at once.</summary>
        public void Reset() => this = default;

        /// <summary>Whether any was asked for since the last <see cref="Reset"/>.</summary>
        public bool Any => _any;

        /// <summary>Whether the newest drawing is the first, or of a sky that had jumped: the light before it was another.</summary>
        public bool AfterJump { get; private set; }

        /// <summary>Whether the sky has jumped since the newest drawing was asked for.</summary>
        public bool Jumped { get; private set; }

        /// <summary>Whether the light is to be drawn anew. Call it at every change of the sky.</summary>
        public bool Due(in Sky now) {
            if (!_any) {
                return true;
            }
            Jumped |= Between(_last, now) > Jump || Vector3.Angle(_last.Sun, now.Sun) > Turned;
            _last = now;
            return Jumped || Between(_drawn, now) >= 1f;
        }

        /// <summary>The light is being drawn for this sky.</summary>
        public void Draw(in Sky now) {
            // As many steps to the next drawing as there were since the last: a fast clock takes more than one until it may be drawn again.
            _span = _any ? Mathf.Max(Between(_drawn, now), 1f) : 1f;
            _drawn = _last = now;
            AfterJump = !_any || Jumped;
            Jumped = false;
            _any = true;
        }

        /// <summary>What was drawn has been read back, and is to be shown from now on.</summary>
        /// <param name="since">Seconds since the one before arrived: how long it takes to show this one after a jump, but for</param>
        /// <param name="shortest">the shortest time that may be, in seconds.</param>
        /// <param name="time">The time now, in seconds.</param>
        public void Arrive(in Sky now, float since, float shortest, float time) {
            _share = 0f;
            _from = Between(_drawn, now);
            _duration = AfterJump ? Mathf.Clamp(since, shortest, Longest) : 0f;
            _restsSince = _time = time;
        }

        /// <summary>How much of the newest drawing the light has now, 0 to 1; the rest is of what it was when that arrived. Call it once a frame.</summary>
        public float Share(in Sky now, float time) {
            float passed = time - _time;
            _time = time;
            if (_duration > 0f) {
                _share += passed / _duration;
            } else {
                float moved = Between(_drawn, now);
                if (moved != _moved) {
                    _moved = moved;
                    _restsSince = time;
                }
                _share = Mathf.Max(_share, (moved - _from) / _span);
                if (time - _restsSince > Rest) {
                    _share += passed / Longest;
                }
            }
            return _share = Mathf.Min(_share, 1f);
        }

        /// <summary>How many steps lie between two skies.</summary>
        public static float Between(in Sky a, in Sky b) {
            if (a.Kind != b.Kind) {
                return float.PositiveInfinity;
            }
            float moon = Mathf.Abs(Mathf.Max(a.MoonSin, 0f) * a.MoonLit - Mathf.Max(b.MoonSin, 0f) * b.MoonLit) / MoonStep
                * Mathf.InverseLerp(MoonFrom, MoonTo, Mathf.Max(a.Sun.y, b.Sun.y));
            // Two at a time: more would make an array of them, in every frame.
            return Mathf.Max(Mathf.Max(Mathf.Abs(SunSteps(a.Sun.y) - SunSteps(b.Sun.y)), moon), Mathf.Abs(a.Haze - b.Haze) / HazeStep);
        }

        // The sun's height in steps from the horizon: the sum of one over what a step takes there.
        static float SunSteps(float sine) {
            if (sine <= 0f) {
                return Mathf.Max(sine, NoSun) / TwilightStep;
            }
            const float even = (HighestStep - TwilightStep) / MoreAbove;
            float below = Mathf.Min(sine, even), above = Mathf.Clamp(sine, even, HighSun) - even;
            return Mathf.Log(1f + below * (MoreAbove / TwilightStep)) / MoreAbove + above / HighestStep;
        }
    }
}
