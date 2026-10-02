using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>Shows the sign's text as a player message.</summary>
    public class ReadSign : Interaction {
        [SerializeField, TextArea] string _text = "Welcome!";
        [SerializeField] float _duration = 5f;

        public string Text {
            get => _text;
            set => _text = value;
        }

        public override void Execute(Interactor interactor) => PlayerMessages.Show(_text, _duration);
    }
}
