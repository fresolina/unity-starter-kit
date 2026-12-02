using System.Collections;
using UnityEngine;

namespace Acurati.StarterKit.Samples {
    /// <summary>
    /// A charge with a fuse, used in two steps. <see cref="Stick"/> puts it on what it should break,
    /// where it stays, harmless, until it is pulled off again; <see cref="Arm"/> lights the fuse,
    /// and when it runs out the charge breaks what it is stuck to, pushes loose objects away, and
    /// is gone. An armed charge can no longer be picked up. The timing lives here, not in an
    /// interaction action, so a trap or an NPC can arm one the same way. A charge saved stuck stays
    /// stuck after a load, and one saved with its fuse burning is lit again.
    /// </summary>
    public class Explosive : MonoBehaviour, ISaveCallbacks {
        [SerializeField, Min(0f)] float _fuseSeconds = 3f;
        [SerializeField, Tooltip("Blinks while the fuse burns. Optional.")]
        GameObject _fuseLight;
        [SerializeField, Tooltip("Shown briefly at the blast: a flash, a light. Optional.")]
        GameObject _blast;
        [SerializeField] float _blastRadius = 3f;
        [SerializeField] float _blastForce = 6f;

        // What it is stuck to, saved as a reference to the target's Saveable.
        [Saved] Destructible _target;

        [field: Saved] public bool IsStuck { get; private set; }
        [field: Saved] public bool IsArmed { get; private set; }
        /// <summary>What it is stuck to, and breaks when it goes off; null when loose.</summary>
        public Destructible Target => _target;

        void Awake() {
            if (_fuseLight != null) _fuseLight.SetActive(false);
            if (_blast != null) _blast.SetActive(false);
            // Taking a stuck charge pulls it off.
            if (TryGetComponent(out Grab grab)) grab.Taking += _ => Unstick();
        }

        /// <summary>Sticks the charge on <paramref name="target"/> at <paramref name="pose"/>, without lighting it.</summary>
        public void Stick(Destructible target, Pose pose) {
            if (IsArmed || target == null) return;
            _target = target;
            IsStuck = true;
            if (TryGetComponent(out Rigidbody body)) body.isKinematic = true;
            transform.SetParent(target.transform, true);
            transform.SetPositionAndRotation(pose.position, pose.rotation);
        }

        /// <summary>Lights the fuse. Stuck, it breaks its target; loose, it only throws things about.</summary>
        public void Arm() {
            if (IsArmed) return;
            IsArmed = true;
            // A lit charge stays where it is: no more picking it up.
            if (TryGetComponent(out Grab grab)) grab.enabled = false;
            StartCoroutine(Fuse());
        }

        void Unstick() {
            if (!IsStuck || IsArmed) return;
            IsStuck = false;
            _target = null;
            transform.SetParent(null, true);
            if (TryGetComponent(out Rigidbody body)) body.isKinematic = false;
        }

        void ISaveCallbacks.OnBeforeSave() { }

        void ISaveCallbacks.OnAfterLoad() {
            // Saves from before charges were stuck and lit apart: armed meant stuck.
            if (IsArmed && _target != null) IsStuck = true;
            // The load put it back where it was; stick it on again, and light a new fuse if it burned.
            if (IsStuck && _target != null) {
                if (TryGetComponent(out Rigidbody body)) body.isKinematic = true;
                transform.SetParent(_target.transform, true);
            }
            if (!IsArmed) return;
            IsArmed = false;
            Arm();
        }

        IEnumerator Fuse() {
            PlayerMessages.Show("The fuse is burning…", 2f);
            for (float t = 0f; t < _fuseSeconds; t += 0.25f) {
                if (_fuseLight != null) _fuseLight.SetActive(!_fuseLight.activeSelf);
                yield return new WaitForSeconds(0.25f);
            }
            Detonate();
        }

        void Detonate() {
            if (IsStuck && _target != null) _target.Break();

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
