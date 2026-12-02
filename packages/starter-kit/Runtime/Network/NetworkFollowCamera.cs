using UnityEngine;
using UnityEngine.InputSystem;

namespace Acurati.StarterKit {
    /// <summary>
    /// Third-person camera for the local player of a <see cref="NetworkWorldView"/>: orbits with
    /// the mouse while the right button is held, or with the right stick. Until there is a player
    /// to follow it stays where it was placed.
    /// </summary>
    public class NetworkFollowCamera : MonoBehaviour {
        [SerializeField] NetworkWorldView _world;
        [SerializeField, Tooltip("Metres from the player.")]
        float _distance = 7f;
        [SerializeField, Tooltip("Metres above the player's centre the camera looks at.")]
        float _height = 1f;
        [SerializeField] float _pitch = 25f;
        [SerializeField, Tooltip("Degrees per pixel of mouse movement.")]
        float _mouseSpeed = 0.2f;
        [SerializeField, Tooltip("Degrees per second at full stick.")]
        float _stickSpeed = 120f;
        [SerializeField, Tooltip("How quickly the camera catches up with the player; higher is tighter.")]
        float _followSharpness = 12f;

        [SerializeField] InputActionProperty _look = new(InputActionFactory.Value("Look", "Vector2", "<Mouse>/delta"));
        [SerializeField] InputActionProperty _lookStick = new(InputActionFactory.Value("Look Stick", "Vector2", "<Gamepad>/rightStick"));
        [SerializeField] InputActionProperty _orbit = new(InputActionFactory.Button("Orbit", "<Mouse>/rightButton"));

        float _yaw;
        Vector3 _focus;
        bool _following;

        void OnEnable() {
            InputActionFactory.Enable(_look, _lookStick, _orbit);
            _yaw = transform.eulerAngles.y;
        }

        void OnDisable() => InputActionFactory.Disable(_look, _lookStick, _orbit);

        // After the world view has placed the bodies for this frame.
        void LateUpdate() {
            Transform player = _world != null ? _world.LocalPlayer : null;
            if (player == null) {
                _following = false;
                return;
            }

            Vector2 look = _lookStick.action.ReadValue<Vector2>() * (_stickSpeed * Time.unscaledDeltaTime);
            if (_orbit.action.IsPressed()) look += _look.action.ReadValue<Vector2>() * _mouseSpeed;
            _yaw += look.x;
            _pitch = Mathf.Clamp(_pitch - look.y, 5f, 80f);

            Vector3 target = player.position + Vector3.up * _height;
            // Frame-rate independent smoothing; snap when the player first appears.
            _focus = _following ? Vector3.Lerp(_focus, target, 1f - Mathf.Exp(-_followSharpness * Time.unscaledDeltaTime)) : target;
            _following = true;

            Quaternion rotation = Quaternion.Euler(_pitch, _yaw, 0f);
            transform.SetPositionAndRotation(_focus - rotation * Vector3.forward * _distance, rotation);
        }
    }
}
