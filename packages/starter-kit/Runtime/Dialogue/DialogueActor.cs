using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// What a character's mouth does while a line is spoken: start a talk animation, a gesture, and
    /// go back to idle. Put a component implementing it next to the <see cref="DialogueActor"/>.
    /// </summary>
    public interface ITalkAnimator {
        /// <param name="gesture">The line's gesture, such as "Yell"; empty for plain talking.</param>
        void BeginTalking(string gesture);
        void EndTalking();
    }

    /// <summary>
    /// A character who speaks: which <see cref="Speaker"/> it is, and the voice its lines play from,
    /// a 3D audio source at its head, so the voice comes from where it stands (from the mouth, in VR)
    /// at the same volume however far away it is.
    /// Any <see cref="ITalkAnimator"/> on the same object is told when it talks. Lines of its speaker
    /// are spoken by it while it is enabled; with none enabled, the speaker speaks with a flat voice.
    /// Put it on the character's root.
    /// </summary>
    public class DialogueActor : MonoBehaviour {
        [SerializeField] Speaker _speaker;
        [SerializeField, Tooltip("Where the voice plays from. Empty: a Voice child at Head Height, made at start.")]
        AudioSource _voice;
        [SerializeField, Tooltip("Height of the made voice over the root, in metres.")]
        float _headHeight = 1.6f;

        static readonly List<DialogueActor> s_enabled = new();
        ITalkAnimator[] _animators;

        public Speaker Speaker {
            get => _speaker;
            set => _speaker = value;
        }

        /// <summary>The audio source its lines play from.</summary>
        public AudioSource Voice {
            get {
                if (_voice == null) _voice = CreateVoice();
                return _voice;
            }
        }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_enabled.Clear();

        /// <summary>The actor of <paramref name="speaker"/> enabled last, or null.</summary>
        public static DialogueActor Find(Speaker speaker) {
            if (speaker == null) return null;
            for (int i = s_enabled.Count - 1; i >= 0; i--) {
                if (s_enabled[i] != null && s_enabled[i]._speaker == speaker) return s_enabled[i];
            }
            return null;
        }

        void OnEnable() => s_enabled.Add(this);

        void OnDisable() {
            s_enabled.Remove(this);
            // A line cut off by the character leaving must not keep talking from nowhere.
            if (_voice != null) _voice.Stop();
        }

        internal void BeginTalking(string gesture) {
            _animators ??= GetComponents<ITalkAnimator>();
            foreach (ITalkAnimator animator in _animators) animator.BeginTalking(gesture);
        }

        internal void EndTalking() {
            _animators ??= GetComponents<ITalkAnimator>();
            foreach (ITalkAnimator animator in _animators) {
                if (animator is Object o && o == null) continue;
                animator.EndTalking();
            }
        }

        AudioSource CreateVoice() {
            var go = new GameObject("Voice");
            go.transform.SetParent(transform, false);
            go.transform.localPosition = new Vector3(0f, _headHeight, 0f);
            var source = go.AddComponent<AudioSource>();
            source.playOnAwake = false;
            source.spatialBlend = 1f;
            // Panned to where the character stands, but as loud from across the room as up close:
            // a cutscene camera far from the speakers must not make every line quieter.
            source.rolloffMode = AudioRolloffMode.Custom;
            source.SetCustomCurve(AudioSourceCurveType.CustomRolloff, AnimationCurve.Constant(0f, 1f, 1f));
            source.maxDistance = 30f;
            return source;
        }
    }
}
