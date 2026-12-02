using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit {
    /// <summary>
    /// Plays lines and choices: shows them through the view on its object (the kit's
    /// <see cref="DialogueView"/> unless there is another <see cref="IDialogueView"/>), plays the
    /// voice from the speaker's <see cref="DialogueActor"/>, and waits for the clip, or for the time
    /// the text takes to read. The advance input skips the line. Code talks to it through
    /// <see cref="Dialogue"/>; one is made on first use, so put one in the scene only to tune it.
    /// </summary>
    [DisallowMultipleComponent]
    public class DialogueRunner : MonoBehaviour {
        [Header("Timing")]
        [SerializeField, Tooltip("Seconds a line without voice stays up, before the time per character is added.")]
        float _baseDuration = 1.4f;
        [SerializeField, Tooltip("Seconds added per character of a line without voice, in English; each language scales it by its reading time.")]
        float _secondsPerCharacter = 0.055f;
        [SerializeField, Tooltip("Seconds a voiced line stays up after its clip ends.")]
        float _voiceTail = 0.3f;

        [Header("Input")]
        [SerializeField, Tooltip("Skips the line on screen.")]
        InputActionProperty _advance = new(InputActionFactory.Button("Advance Dialogue",
            "<Pointer>/press", "<Keyboard>/space", "<Keyboard>/enter", "<Keyboard>/numpadEnter", "<Gamepad>/buttonSouth",
            InputActionFactory.RightHand + "/{TriggerButton}", InputActionFactory.LeftHand + "/{TriggerButton}"));
        [SerializeField, Tooltip("Free the mouse pointer while choosing on desktop. Off: choices are picked with the number keys or a gamepad, and the pointer stays hidden.")]
        bool _freeCursorForChoices;

        sealed class ActiveLine {
            public SpokenLine Line;
            public Speaker Speaker;
            public DialogueActor Actor;
            public AudioSource Source;
            public AudioClip Clip;
            public float Duration;
            public float Elapsed;
            public bool Waits;
            public int StartTick;
            public bool Done;
        }

        static DialogueRunner s_instance;
        IDialogueView _view;
        AudioSource _flatVoice;
        ActiveLine _line;
        IReadOnlyList<DialogueChoiceView> _choices;
        Func<IReadOnlyList<DialogueChoiceView>> _choiceLabels;
        Action<int> _pick;
        int _choiceTick;
        int _escapeIndex = -1;
        bool _cursorLostThisFrame;
        int _ticks;

        /// <summary>The runner in the scene, made when there is none.</summary>
        public static DialogueRunner Instance {
            get {
                if (s_instance == null) s_instance = FindAnyObjectByType<DialogueRunner>();
                if (s_instance == null) s_instance = new GameObject("Dialogue").AddComponent<DialogueRunner>();
                return s_instance;
            }
        }

        /// <summary>Whether a line is being spoken, waited for or not.</summary>
        public bool IsSpeaking => _line != null && !_line.Done;
        /// <summary>Whether the player is picking an option.</summary>
        public bool IsChoosing => _pick != null;
        /// <summary>Whether Escape picks an option of the choice on show, so the settings menu does not open.</summary>
        public static bool EscapePicksOffered => s_instance != null && s_instance.EscapeOffered;

        /// <summary>Raised when a line starts, with its text as shown: in the current language, without its speech tags.</summary>
        public event Action<SpokenLine, string> LineStarted;
        public event Action<SpokenLine> LineEnded;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() => s_instance = null;

        void Awake() {
            if (s_instance != null && s_instance != this) {
                Debug.LogWarning("[Dialogue] More than one DialogueRunner; the first one runs the dialogue.", this);
            } else {
                s_instance = this;
            }
            Initialize();
        }

        /// <summary>The view lines and choices are shown in; set before first use to draw them elsewhere.</summary>
        internal IDialogueView View {
            get {
                Initialize();
                return _view;
            }
            set => _view = value;
        }

        void Initialize() {
            if (_view == null) _view = GetComponent<IDialogueView>() ?? gameObject.AddComponent<DialogueView>();
            if (_flatVoice == null) {
                _flatVoice = gameObject.AddComponent<AudioSource>();
                _flatVoice.playOnAwake = false;
                _flatVoice.spatialBlend = 0f;
            }
        }

        void OnEnable() {
            InputActionFactory.Enable(_advance);
            Localization.Changed += OnLanguageChanged;
            DesktopInput.CursorLockLost += OnCursorLockLost;
        }

        void OnDisable() {
            InputActionFactory.Disable(_advance);
            Localization.Changed -= OnLanguageChanged;
            DesktopInput.CursorLockLost -= OnCursorLockLost;
            if (_line != null) Finish(_line);
            if (IsChoosing) EndChoice(-1);
        }

        void OnDestroy() {
            if (s_instance == this) s_instance = null;
        }

        void Update() => Tick(Time.deltaTime, _advance.action != null && _advance.action.WasPressedThisFrame());

        /// <summary>Moves the line on by <paramref name="deltaTime"/>; <paramref name="advance"/> is the player skipping.</summary>
        internal void Tick(float deltaTime, bool advance) {
            _ticks++;
            ActiveLine line = _line;
            if (line == null || line.Done) return;
            line.Elapsed += deltaTime;
            // The press that started the line, or picked the option before it, does not skip it.
            bool skipped = advance && line.Waits && _ticks > line.StartTick + 1 && _ticks > _choiceTick + 1;
            if (skipped || line.Elapsed >= line.Duration) Finish(line);
        }

        // Lines

        /// <summary>
        /// Speaks <paramref name="line"/> and waits until it has been heard or read, or skipped. A
        /// line without a speaker is said by <paramref name="actor"/>.
        /// </summary>
        public IEnumerator Say(SpokenLine line, DialogueActor actor = null) {
            ActiveLine active = Begin(line, actor, waits: true);
            while (active != null && !active.Done) yield return null;
        }

        /// <summary>Speaks <paramref name="line"/> without waiting. The next line cuts it off.</summary>
        public void Bark(SpokenLine line, DialogueActor actor = null) => Begin(line, actor, waits: false);

        /// <summary>Stops the line being spoken, if any.</summary>
        public void Stop() {
            if (_line != null) Finish(_line);
        }

        /// <summary>Seconds <paramref name="text"/> takes to read in the current language.</summary>
        public float ReadingTime(string text) {
            float perCharacter = _secondsPerCharacter * Localization.CurrentInfo.ReadingTime;
            return _baseDuration + perCharacter * CountCharacters(text);
        }

        /// <summary>Characters a reader reads, leaving out spaces and markup.</summary>
        static int CountCharacters(string text) {
            if (string.IsNullOrEmpty(text)) return 0;
            int count = 0;
            bool tag = false;
            foreach (char c in text) {
                if (c == '<') tag = true;
                else if (c == '>') tag = false;
                else if (!tag && !char.IsWhiteSpace(c) && !char.IsLowSurrogate(c)) count++;
            }
            return count;
        }

        ActiveLine Begin(SpokenLine line, DialogueActor actor, bool waits) {
            if (line == null || line.IsEmpty) return null;
            Initialize();
            if (_line != null) Finish(_line);

            Speaker speaker = line.Speaker != null ? line.Speaker : actor != null ? actor.Speaker : null;
            DialogueActor speaking = actor != null && (line.Speaker == null || actor.Speaker == line.Speaker) ? actor : DialogueActor.Find(speaker);
            if (speaking != null && !speaking.isActiveAndEnabled) speaking = null;
            string text = SpeechTags.Strip(line.Text.Text);
            AudioClip clip = Localization.GetVoice(line.Text.Key, Localization.VoiceLanguage);

            var active = new ActiveLine {
                Line = line,
                Speaker = speaker,
                Actor = speaking,
                Clip = clip,
                Waits = waits,
                StartTick = _ticks,
                Duration = clip != null ? clip.length + _voiceTail : ReadingTime(text),
            };
            _line = active;

            if (clip != null) {
                active.Source = speaking != null ? speaking.Voice : _flatVoice;
                active.Source.clip = clip;
                active.Source.volume = StarterKitSettings.VoiceVolume.Value;
                active.Source.Play();
            }
            if (speaking != null) speaking.BeginTalking(line.Gesture);
            _view.ShowLine(ViewOf(active, text));
            LineStarted?.Invoke(line, text);
            return active;
        }

        static DialogueLineView ViewOf(ActiveLine line, string text) {
            Speaker speaker = line.Speaker;
            bool subtitled = line.Clip == null || StarterKitSettings.Subtitles.Value;
            return new DialogueLineView(speaker, speaker != null ? speaker.Name : null,
                speaker != null ? speaker.NameColor : Color.white, text, line.Waits, subtitled);
        }

        void Finish(ActiveLine line) {
            if (line.Done) return;
            line.Done = true;
            if (line.Source != null && line.Source.clip == line.Clip && line.Source.isPlaying) line.Source.Stop();
            if (line.Actor != null) line.Actor.EndTalking();
            if (_line == line) {
                _line = null;
                _view.HideLine();
            }
            LineEnded?.Invoke(line.Line);
        }

        void OnLanguageChanged() {
            if (_line != null && !_line.Done) _view.ShowLine(ViewOf(_line, SpeechTags.Strip(_line.Line.Text.Text)));
            if (IsChoosing && _choiceLabels != null) {
                _choices = _choiceLabels();
                _view.ShowChoices(_choices, Pick);
            }
        }

        // Choices

        /// <summary>
        /// Shows options and waits until the player picks one; <paramref name="chosen"/> gets its
        /// index. Escape picks option <paramref name="escapeIndex"/>, when it is 0 or more, as the number
        /// keys pick one. On web builds the browser takes Escape and frees the cursor instead, which picks
        /// it too. Gameplay input is blocked meanwhile. <paramref name="labels"/> is asked again when
        /// the language changes.
        /// </summary>
        public IEnumerator Choose(Func<IReadOnlyList<DialogueChoiceView>> labels, Action<int> chosen, int escapeIndex = -1) {
            Initialize();
            if (IsChoosing) EndChoice(-1);
            int result = -1;
            bool done = false;
            _choiceLabels = labels;
            _choices = labels();
            _escapeIndex = escapeIndex;
            _pick = i => {
                result = i;
                done = true;
            };
            bool cursor = _freeCursorForChoices || StarterKitSettings.CurrentMode != PlayerMode.Desktop;
            GameplayInput.Block(this, needsCursor: cursor);
            _view.ShowChoices(_choices, Pick);
            while (!done) yield return null;
            chosen?.Invoke(result);
        }

        bool EscapeOffered => _pick != null && _escapeIndex >= 0 && _escapeIndex < _choices.Count;

        // Web builds: the browser takes the Escape key and frees the cursor, which DesktopInput reports here.
        void OnCursorLockLost() {
            if (Application.platform == RuntimePlatform.WebGLPlayer && EscapeOffered) _cursorLostThisFrame = true;
        }

        void LateUpdate() {
            if (!IsChoosing) {
                _cursorLostThisFrame = false;
                return;
            }
            Keyboard keyboard = Keyboard.current;
            bool escape = _cursorLostThisFrame || (keyboard != null && keyboard.escapeKey.wasPressedThisFrame);
            _cursorLostThisFrame = false;
            if (escape && EscapeOffered) {
                Pick(_escapeIndex);
                return;
            }
            if (keyboard == null) return;
            for (int i = 0; i < _choices.Count && i < 9; i++) {
                if (keyboard[Key.Digit1 + i].wasPressedThisFrame || keyboard[Key.Numpad1 + i].wasPressedThisFrame) {
                    Pick(i);
                    return;
                }
            }
        }

        void Pick(int index) {
            if (!IsChoosing || index < 0 || index >= _choices.Count) return;
            EndChoice(index);
        }

        void EndChoice(int index) {
            Action<int> pick = _pick;
            _pick = null;
            _choiceLabels = null;
            _escapeIndex = -1;
            _choiceTick = _ticks;
            _view.HideChoices();
            GameplayInput.Unblock(this);
            pick?.Invoke(index);
        }
    }
}
