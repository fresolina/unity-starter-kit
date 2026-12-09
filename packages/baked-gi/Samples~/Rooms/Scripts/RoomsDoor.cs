using UnityEngine;

namespace Acurati.BakedGi.Samples {
    /// <summary>
    /// A door on its hinge: open or closed, by the Inspector, or in play by a button and its key. It drives a Baked GI
    /// Switch with how far it stands open, so the rooms on both sides blend between the light baked with it closed and open.
    /// </summary>
    [ExecuteAlways]
    public sealed class RoomsDoor : MonoBehaviour {
        [SerializeField, Tooltip("The switch standing in this door's doorway.")]
        BakedGiSwitch _switch;
        [SerializeField, Min(0), Tooltip("The row of this door's button on screen in play.")]
        int _doorway;
        [SerializeField, Tooltip("The key that opens and closes it in play.")]
        KeyCode _key = KeyCode.E;
        [SerializeField, Tooltip("Whether the door stands open.")]
        bool _open = true;
        [SerializeField, Tooltip("The hinge's turn around Y when open, in degrees. Closed is 0.")]
        float _openAngle = -90f;
        [SerializeField, Min(0.01f), Tooltip("How long the door takes to swing, in play.")]
        float _seconds = 0.8f;

        float _angle;

        public bool IsOpen {
            get => _open;
            set => _open = value;
        }

        float TargetAngle => _open ? _openAngle : 0f;

        void OnEnable() => _angle = TargetAngle;

        void LateUpdate() {
            float target = TargetAngle;
            _angle = Application.isPlaying
                ? Mathf.MoveTowards(_angle, target, Mathf.Abs(_openAngle) / _seconds * Time.deltaTime)
                : target;
            Quaternion rotation = Quaternion.Euler(0f, _angle, 0f);
            if (transform.localRotation != rotation) transform.localRotation = rotation;
            if (_switch != null) _switch.Open = Mathf.Abs(_angle / _openAngle);
        }

        void OnGUI() {
            if (!Application.isPlaying) return;
            Event current = Event.current;
            bool pressed = current.type == EventType.KeyDown && current.keyCode == _key;
            string label = $"{(_open ? "Close" : "Open")} {name} ({_key})";
            if (GUI.Button(new Rect(10f, 10f + _doorway * 40f, 240f, 32f), label) || pressed) {
                _open = !_open;
            }
        }
    }
}
