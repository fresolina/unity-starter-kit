using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Someone who speaks: the name over their subtitles, its colour and an optional portrait. A
    /// character in the scene is a speaker through its <see cref="DialogueActor"/>; a speaker with no
    /// actor in the scene (a narrator, the player's own character in first person) speaks with a flat
    /// voice from everywhere.
    /// Create one with Assets > Create > Acurati Starter Kit > Dialogue > Speaker.
    /// </summary>
    [CreateAssetMenu(menuName = "Acurati Starter Kit/Dialogue/Speaker", fileName = "Speaker")]
    public class Speaker : ScriptableObject {
        [SerializeField, Tooltip("Shown over their subtitles.")]
        LocalizedText _displayName = new();
        [SerializeField] Color _nameColor = new(1f, 0.82f, 0.4f);
        [SerializeField, Tooltip("Optional. Shown beside their subtitles.")]
        Sprite _portrait;

        public LocalizedText DisplayName => _displayName;
        /// <summary>The name in the current language; the asset's name when it has none.</summary>
        public string Name => _displayName == null || _displayName.IsEmpty ? name : _displayName.Text;
        public Color NameColor {
            get => _nameColor;
            set => _nameColor = value;
        }
        public Sprite Portrait {
            get => _portrait;
            set => _portrait = value;
        }
    }
}
