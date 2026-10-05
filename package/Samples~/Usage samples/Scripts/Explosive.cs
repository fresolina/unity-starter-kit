using System.Collections;
using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// A charge with a fuse. <see cref="Arm"/> starts the countdown; when it runs out the charge
    /// breaks what it was armed against, pushes loose objects away, and is gone. The timing lives
    /// here, not in an interaction action, so a trap or an NPC can arm one the same way.
    /// </summary>
    public class Explosive : MonoBehaviour {
        [SerializeField, Min(0f)] float _fuseSeconds = 3f;
        [SerializeField, Tooltip("Blinks while the fuse burns. Optional.")]
        GameObject _fuseLight;
        [SerializeField, Tooltip("Shown briefly at the blast: a flash, a light. Optional.")]
        GameObject _blast;
        [SerializeField] float _blastRadius = 3f;
        [SerializeField] float _blastForce = 6f;

        public bool IsArmed { get; private set; }

        void Awake() {
            if (_fuseLight != null) _fuseLight.SetActive(false);
            if (_blast != null) _blast.SetActive(false);
        }

        public void Arm(Destructible target) {
            if (IsArmed) return;
            IsArmed = true;
            // An armed charge is stuck where it was placed: no more picking it up.
            if (TryGetComponent(out Grab grab)) grab.enabled = false;
            StartCoroutine(Fuse(target));
        }

        IEnumerator Fuse(Destructible target) {
            PlayerMessages.Show("The fuse is burning…", 2f);
            for (float t = 0f; t < _fuseSeconds; t += 0.25f) {
                if (_fuseLight != null) _fuseLight.SetActive(!_fuseLight.activeSelf);
                yield return new WaitForSeconds(0.25f);
            }
            Detonate(target);
        }

        void Detonate(Destructible target) {
            if (target != null) target.Break();

            Vector3 centre = transform.position;
            foreach (Collider collider in Physics.OverlapSphere(centre, _blastRadius, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore)) {
                Rigidbody body = collider.attachedRigidbody;
                if (body != null && !body.isKinematic) body.AddExplosionForce(_blastForce, centre, _blastRadius, 0.5f, ForceMode.Impulse);
            }

            if (_blast != null) {
                // The blast outlives the charge for a moment.
                _blast.transform.SetParent(null, true);
                _blast.SetActive(true);
                Destroy(_blast, 0.4f);
            }
            Destroy(gameObject);
        }
    }
}
