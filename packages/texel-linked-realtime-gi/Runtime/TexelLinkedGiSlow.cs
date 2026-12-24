using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // Light that changes slowly (Docs/texel-linked-realtime-gi/design.md, Slow changes): the sun and the moon on their way, their colours and
    // the sky. Bounced until it settles after each step, as a lamp's light is when it is switched, such light goes in jerks: a step, its
    // bounces, a rest. So its steps are small and each bounces once, the next one bringing what the last left over; and once no
    // more come, it bounces until it settles.
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>A change at once of more than this, as a share of the larger, is no slow one.</summary>
        const float Sudden = 0.25f;
        // How much more of the drawing ahead of a turning light there is in its light from one bounce to the next: a tenth of a degree's worth.
        const float MixStep = 0.05f;
        // How much its colour or the sky changes from one bounce to the next, as a share of it: less than can be seen, in a headset too.
        const float SlowStep = 0.005f;
        // While slow changes come, a sudden one bounces this often, by when all but a hundredth or so of it is there.
        const int SuddenAmongSlow = 16;
        // Updates without a slow change after which what is left of them bounces until it settles: twice as long as from one to the next so far, but
        // within these.
        const int LeastRest = 30, MostRest = 300;

        // Bounces still to come one an update, after a sudden change.
        int _suddenLeft;
        // Whether a slow change is large enough to bounce, and whether this update's bounce is for one.
        bool _slowDue, _slowBounce;
        int _sinceSlow = MostRest + 1, _betweenSlow;

        /// <summary>
        /// Sets where a directional light now shines. One that turns slowly is drawn ahead of its way, and its light mixed of the drawings before
        /// and after it (<see cref="TexelLinkedGiTurning"/>); one that turned far at once is drawn where it is, at the next update it is on.
        /// </summary>
        public void TurnLight(DrawnLight light, TexelLinkedGiLights.Source source) {
            light.Now = source;
            switch (light.Turning.Turn(source.Forward, out Vector3 ahead, out bool arrived)) {
                case TexelLinkedGiTurning.Drawing.Here:
                    MoveLight(light, source);
                    return;
                case TexelLinkedGiTurning.Drawing.Ahead:
                    if (light.DrawAhead) {
                        // The last one was never made, as the light gave none.
                        MoveLight(light, source);
                        return;
                    }
                    light.Ahead ??= new LightDrawing();
                    if (arrived) {
                        (light.Drawn, light.Ahead) = (light.Ahead, light.Drawn);
                    }
                    light.Ahead.Source = TexelLinkedGiLights.Source.Directional(ahead, Color.white);
                    light.DrawAhead = true;
                    _slowDue = true;
                    break;
            }
            _slowDue |= Mathf.Abs(light.Turning.Mix - light.Summed) >= MixStep;
        }

        // Takes over all that has changed slowly, so that one bounce brings it all.
        void TakeSlowChanges() {
            _slowDue = false;
            _slowBounce = true;
            foreach (DrawnLight light in _lights) {
                light.Colour = light.Wanted;
            }
            _newSky.CopyTo(_skyVectors, 0);
            _combine = true;
            _betweenSlow = _sinceSlow > MostRest ? 0 : _sinceSlow;
            _sinceSlow = 0;
            _suddenLeft = Mathf.Min(_suddenLeft, SuddenAmongSlow);
            Unsettle();
            WorkLeft = Mathf.Max(SettleBounces, 1);
        }

        // Whether this update bounces, while there is work.
        bool Bounces() {
            if (_suddenLeft > 0) {
                _suddenLeft--;
                return true;
            }
            return _slowBounce || _sinceSlow >= Mathf.Clamp(2 * _betweenSlow, LeastRest, MostRest);
        }
    }
}
