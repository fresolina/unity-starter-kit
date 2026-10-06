using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Saves the player: where they stand, which way they face, and what they hold. It sits on the
    /// Player next to a <see cref="Saveable"/> that saves neither position nor children, as the rigs
    /// move rather than the Player, and the rig switcher decides which rig is on.
    /// <para>
    /// A load stands the active rig on the saved spot, once a rig is active (a headset may still be
    /// starting), and puts the held item back in the hand on flat screens if it has a Saveable. In
    /// VR the item is left where the hand held it, and falls. When a load starts, the player lets go
    /// of what they hold, so that an item held by a player in another scene goes back to its own.
    /// </para>
    /// </summary>
    [RequireComponent(typeof(Saveable))]
    public class PlayerSaveState : MonoBehaviour, ISaveCallbacks {
        [SerializeField, Tooltip("Supplies the active rig. Defaults to the one in the scene.")]
        PlayerRigSwitcher _rigs;
        [SerializeField, Tooltip("Holds the item that is saved. Defaults to the one on this object.")]
        Grabber _grabber;

        [Saved] Vector3 _feet;
        [Saved] float _yaw;
        [Saved] Interactable _held;

        void Awake() {
            if (_rigs == null) _rigs = PlayerRigSwitcher.For(this);
            if (_grabber == null) _grabber = GetComponent<Grabber>();
        }

        void OnEnable() => SaveGame.Loading += LetGo;

        void OnDisable() {
            SaveGame.Loading -= LetGo;
            if (_rigs != null) _rigs.RigChanged -= RestoreOnRig;
        }

        public void OnBeforeSave() {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            if (rig != null && rig.Head != null) {
                _feet = rig.FeetPosition;
                _yaw = PlayerRig.YawOf(rig.Head.rotation);
            } else {
                _feet = transform.position;
                _yaw = transform.eulerAngles.y;
            }
            _held = _grabber != null ? _grabber.Held : null;
        }

        public void OnAfterLoad() {
            PlayerRig rig = _rigs != null ? _rigs.ActiveRig : null;
            if (rig != null) {
                Restore(rig);
            } else if (_rigs != null) {
                // Still waiting for a headset to start.
                _rigs.RigChanged -= RestoreOnRig;
                _rigs.RigChanged += RestoreOnRig;
            }
        }

        void RestoreOnRig(PlayerRig rig) {
            _rigs.RigChanged -= RestoreOnRig;
            if (rig != null) Restore(rig);
        }

        void Restore(PlayerRig rig) {
            rig.Teleport(_feet, _yaw);
            // VR hands hold by grabbing; there the item stays where it was saved, and falls.
            if (_held == null || _grabber == null || _grabber.IsHolding || rig.Mode == PlayerMode.VR) return;
            _grabber.Grab(_held);
        }

        void LetGo(string slot) {
            if (_grabber != null && _grabber.IsHolding) _grabber.Drop();
        }
    }
}
