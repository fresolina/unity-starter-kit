using Unity.Scripting.LifecycleManagement;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace Acurati.TracedGi.Samples {
    /// <summary>
    /// A number for a room, drawn in the Scene view where the object stands (through walls), so that a room can be told from
    /// another when looking at the scene. It draws nothing in a build.
    /// </summary>
    public sealed class RoomLabel : MonoBehaviour, ITracedGiRoomName {
        [SerializeField, Tooltip("The room's number, as in the scene's object names.")]
        int _number = 1;
        [SerializeField, Tooltip("What the room is lit by, written under its number.")]
        string _note = "";

        public int Number => _number;
        public string Note => _note;
        public string RoomName => $"Room {_number}";

#if UNITY_EDITOR
        // Kept: the label style is the same in every session.
        [NoAutoStaticsCleanup]
        static GUIStyle s_style;

        void OnDrawGizmos() {
            if (s_style == null) {
                s_style = new GUIStyle(EditorStyles.boldLabel) { alignment = TextAnchor.MiddleCenter, fontSize = 28 };
                s_style.normal.textColor = new Color(1f, 0.9f, 0.1f);
            }
            string text = string.IsNullOrEmpty(_note) ? _number.ToString() : _number + "\n" + _note;
            Handles.Label(transform.position, text, s_style);
        }
#endif
    }
}
