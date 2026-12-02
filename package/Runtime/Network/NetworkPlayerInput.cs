using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit {
    /// <summary>
    /// Keyboard or gamepad control of the local player on a <see cref="NetworkClient"/>: move
    /// relative to where the camera looks, and jump. Each action comes with default bindings and
    /// can be pointed at an input actions asset instead.
    /// </summary>
    [DefaultExecutionOrder(-60)] // Before the client's Update, so this frame's input makes this frame's tick.
    public class NetworkPlayerInput : MonoBehaviour {
        [SerializeField] NetworkClient _client;
        [SerializeField, Tooltip("Forward on the stick is forward for this transform. Defaults to the main camera.")]
        Transform _viewpoint;

        [SerializeField] InputActionProperty _move = new(InputActionFactory.Move());
        [SerializeField] InputActionProperty _jump = new(InputActionFactory.Button("Jump", "<Keyboard>/space", "<Gamepad>/buttonSouth"));

        void Awake() {
            if (_client == null) _client = GetComponent<NetworkClient>();
        }

        void OnEnable() => InputActionFactory.Enable(_move, _jump);

        void OnDisable() {
            InputActionFactory.Disable(_move, _jump);
            if (_client != null) _client.SetInput(Vector2.zero, 0);
        }

        void Update() {
            if (_client == null) return;
            if (GameplayInput.IsBlocked) {
                _client.SetInput(Vector2.zero, 0);
                return;
            }
            if (_viewpoint == null && Camera.main != null) _viewpoint = Camera.main.transform;

            Vector2 stick = Vector2.ClampMagnitude(_move.action.ReadValue<Vector2>(), 1f);
            Vector3 forward = Vector3.forward, right = Vector3.right;
            if (_viewpoint != null) {
                forward = Vector3.ProjectOnPlane(_viewpoint.forward, Vector3.up);
                // Looking straight down has no forward on the ground; the camera's up points there.
                if (forward.sqrMagnitude < 1e-4f) forward = Vector3.ProjectOnPlane(_viewpoint.up, Vector3.up);
                forward.Normalize();
                right = Vector3.Cross(Vector3.up, forward);
            }
            Vector3 wish = right * stick.x + forward * stick.y;
            _client.SetInput(new Vector2(wish.x, wish.z), _jump.action.IsPressed() ? NetworkClient.JumpButton : 0);
        }
    }
}
