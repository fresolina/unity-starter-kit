using System.Collections;
using UnityEngine;

namespace Acurati.StarterKit.Samples {
    /// <summary>
    /// A small cutscene through the <see cref="PlayerRig"/> API that works the same in every mode:
    /// take control away, lay the player's eyes on the pillow, wait, and stand them up beside the bed.
    /// </summary>
    public class Sleep : Interaction {
        [SerializeField, Tooltip("Eyes while lying down; forward is where they look.")]
        Transform _lyingPose;
        [SerializeField, Tooltip("Where the player stands up; forward is where they face.")]
        Transform _standPose;

        bool _sleeping;

        public override bool IsAvailable(Interactor interactor) => !_sleeping && _lyingPose != null && _standPose != null;

        public override void Execute(Interactor interactor) => StartCoroutine(SleepRoutine(interactor.Rig));

        IEnumerator SleepRoutine(PlayerRig rig) {
            _sleeping = true;
            rig.ControlEnabled = false;
            PlayerMessages.Show("Good night.", 2f, "Thinking");
            yield return rig.MoveHeadTo(_lyingPose, 1.5f);

            // Fall asleep, and wake up standing beside the bed. The fader is optional.
            ScreenFader fader = ScreenFader.Instance;
            if (fader != null) yield return fader.FadeOut(1f);
            yield return new WaitForSeconds(1f);
            rig.Teleport(_standPose.position, _standPose.eulerAngles.y);
            rig.ControlEnabled = true;
            PlayerMessages.Show("What a beautiful morning!", 3f, "Thinking");
            if (fader != null) yield return fader.FadeIn(1f);
            _sleeping = false;
        }
    }
}
