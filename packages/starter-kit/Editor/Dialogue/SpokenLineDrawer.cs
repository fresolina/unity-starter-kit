using System;
using System.Reflection;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// A <see cref="SpokenLine"/> in two rows: who says it, the gesture and a button that plays its
    /// voice, then the text with its translations.
    /// </summary>
    [CustomPropertyDrawer(typeof(SpokenLine))]
    public class SpokenLineDrawer : PropertyDrawer {
        public override VisualElement CreatePropertyGUI(SerializedProperty property) {
            var root = new VisualElement();

            var row = new VisualElement();
            row.AddToClassList(BaseField<string>.ussClassName);
            row.AddToClassList(BaseField<string>.alignedFieldUssClassName);
            var label = new Label(preferredLabel);
            label.AddToClassList(BaseField<string>.labelUssClassName);
            row.Add(label);

            var speaker = new ObjectField { objectType = typeof(Speaker), bindingPath = property.FindPropertyRelative("_speaker").propertyPath, tooltip = "Who says it. Empty: whoever plays the line." };
            speaker.style.flexGrow = 1f;
            speaker.style.flexShrink = 1f;
            speaker.style.minWidth = 60f;
            row.Add(speaker);

            var gesture = new TextField { bindingPath = property.FindPropertyRelative("_gesture").propertyPath, tooltip = "Gesture for the talk animation: Yell, Wave, Pain. Empty: plain talking." };
            gesture.textEdition.placeholder = "gesture";
            gesture.style.width = 90f;
            gesture.style.flexShrink = 0f;
            row.Add(gesture);

            SerializedObject serializedObject = property.serializedObject;
            string textPath = property.FindPropertyRelative("_text").propertyPath;
            var play = new Button(() => PlayVoice(serializedObject, textPath)) { text = "▶", tooltip = "Play its voice in the Editor's preview language (or English)." };
            play.style.width = 22f;
            row.Add(play);
            root.Add(row);

            root.Add(new PropertyField(property.FindPropertyRelative("_text"), " "));
            return root;
        }

        static void PlayVoice(SerializedObject serializedObject, string textPath) {
            serializedObject.Update();
            SerializedProperty text = serializedObject.FindProperty(textPath);
            string id = text.FindPropertyRelative("_id").stringValue;
            string source = text.FindPropertyRelative("_text").stringValue;
            string key = string.IsNullOrEmpty(id) ? source : id;
            string language = Localization.VoiceLanguage;
            AudioClip clip = Localization.GetVoice(key, language) ?? Localization.GetVoice(key, Localization.SourceLanguage);
            if (clip == null) {
                Debug.Log($"[Dialogue] \"{source}\" has no voice in {language}.");
                return;
            }
            EditorAudio.Play(clip);
        }
    }

    /// <summary>Plays a clip in the Editor, through Unity's own preview player.</summary>
    [AutoStaticsCleanup]
    static partial class EditorAudio {
        static MethodInfo s_play;
        static MethodInfo s_stop;

        public static void Play(AudioClip clip) {
            Type audioUtil = typeof(AudioImporter).Assembly.GetType("UnityEditor.AudioUtil");
            s_stop ??= audioUtil?.GetMethod("StopAllPreviewClips", BindingFlags.Static | BindingFlags.Public);
            s_play ??= audioUtil?.GetMethod("PlayPreviewClip", BindingFlags.Static | BindingFlags.Public, null,
                new[] { typeof(AudioClip), typeof(int), typeof(bool) }, null);
            if (s_play == null) {
                Debug.LogWarning("[Dialogue] This Editor cannot preview audio from here; select the clip to play it.");
                EditorGUIUtility.PingObject(clip);
                return;
            }
            s_stop?.Invoke(null, null);
            s_play.Invoke(null, new object[] { clip, 0, false });
        }
    }
}
