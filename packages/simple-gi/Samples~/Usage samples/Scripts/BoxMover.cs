using UnityEngine;

namespace Acurati.SimpleGi.Samples {
    /// <summary>
    /// Moves the object back and forth in Play Mode, to show the light following a moving box.
    /// </summary>
    public sealed class BoxMover : MonoBehaviour {
        [Tooltip("How far the object travels each way from where it starts, in local space.")]
        [SerializeField] Vector3 _travel = new Vector3(3f, 0f, 0f);

        [Tooltip("Seconds for one trip there and back.")]
        [SerializeField, Min(0.01f)] float _period = 8f;

        Vector3 _start;

        void Start() {
            _start = transform.localPosition;
        }

        void Update() {
            transform.localPosition = _start + _travel * Mathf.Sin(Time.time * 2f * Mathf.PI / _period);
        }
    }
}
