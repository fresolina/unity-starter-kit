using UnityEngine;

namespace Acurati.TracedGi.Samples {
    /// <summary>
    /// A door in one of the volume's Room Doorways, on its hinge: open or closed, by the Inspector, or in play by a button
    /// and its key. Closed, it also blocks the traced light, so the rooms on both sides are lit again.
    /// </summary>
    [ExecuteAlways]
    public sealed class RoomsDoor : MonoBehaviour {
        [SerializeField, Tooltip("The volume whose Room Doorways this door stands in one of.")]
        TracedGiVolume _volume;
        [SerializeField, Tooltip("The door itself, a child of this hinge. Closed, its forward points along the doorway's Outward.")]
        MeshRenderer _panel;
        [SerializeField, Min(0), Tooltip("Which of the volume's Room Doorways the door stands in.")]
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

        void OnDisable() {
            if (_volume != null && _panel != null) _volume.SetDoorwayOccluder(null, _panel, _doorway);
        }

        void LateUpdate() {
            float target = TargetAngle;
            _angle = Application.isPlaying
                ? Mathf.MoveTowards(_angle, target, Mathf.Abs(_openAngle) / _seconds * Time.deltaTime)
                : target;
            Quaternion rotation = Quaternion.Euler(0f, _angle, 0f);
            if (transform.localRotation != rotation) transform.localRotation = rotation;
            // While it swings, the light keeps the state it last stood in.
            if (_volume == null || _panel == null || _angle != target) return;
            _volume.SetDoorwayOccluder(_open ? (Bounds?)null : _panel.bounds, _panel, _doorway);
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
