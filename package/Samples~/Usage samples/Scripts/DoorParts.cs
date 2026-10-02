using System;
using UnityEngine;

namespace Lotec.StarterKit.Samples {
    // Conditions and actions on a Door, for ConfigurableInteractable entries and triggers.

    [Serializable, InteractionPart("Door/Is open")]
    public class DoorIsOpen : ComponentCondition<Door> {
        protected override bool Check(Door door, in InteractionContext context) => door.IsOpen;
    }

    [Serializable, InteractionPart("Door/Is moving")]
    public class DoorIsMoving : ComponentCondition<Door> {
        protected override bool Check(Door door, in InteractionContext context) => door.IsMoving;
    }

    [Serializable, InteractionPart("Door/Set open")]
    public class SetDoorOpen : ComponentAction<Door> {
        [SerializeField] bool _open = true;

        public bool Open { get => _open; set => _open = value; }

        protected override void Apply(Door door, in InteractionContext context) => door.SetOpen(_open);
    }
}
