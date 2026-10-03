using System;
using UnityEngine;

namespace Lotec.StarterKit.Samples {
    // Conditions and actions on a Destructible and an Explosive.

    /// <summary>
    /// The object can still be broken. Written in the positive on purpose: "is broken, expected off"
    /// would also hold for anything without a Destructible, such as a bare wall.
    /// </summary>
    [Serializable, InteractionPart("Destructible/Is intact")]
    public class DestructibleIsIntact : ComponentCondition<Destructible> {
        public DestructibleIsIntact() : base(InteractionSubject.Aimed) { }

        protected override bool Check(Destructible target, in InteractionContext context) => !target.IsBroken;
    }

    [Serializable, InteractionPart("Explosive/Is armed")]
    public class ExplosiveIsArmed : ComponentCondition<Explosive> {
        protected override bool Check(Explosive explosive, in InteractionContext context) => explosive.IsArmed;
    }

    /// <summary>
    /// Takes the held explosive out of the player's hand, sticks it where they point on the aimed
    /// destructible, and lights the fuse.
    /// </summary>
    [Serializable, InteractionPart("Explosive/Place held on aimed")]
    public class PlaceHeldExplosive : ComponentAction<Destructible> {
        public PlaceHeldExplosive() : base(InteractionSubject.Aimed) { }

        protected override void Apply(Destructible target, in InteractionContext context) {
            Grabber grabber = context.Grabber;
            if (grabber == null || !grabber.TryGetHeld(out Explosive explosive)) return;

            Interactor interactor = context.Interactor;
            Vector3 point = interactor.TargetPoint;
            Transform eyes = interactor.Rig != null ? interactor.Rig.Head : null;
            Vector3 towardsPlayer = eyes != null ? (eyes.position - point).normalized : -target.transform.forward;

            grabber.Drop();
            if (explosive.TryGetComponent(out Rigidbody body)) body.isKinematic = true;
            explosive.transform.SetParent(target.transform, true);
            explosive.transform.SetPositionAndRotation(point + towardsPlayer * 0.08f, Quaternion.LookRotation(-towardsPlayer));
            explosive.Arm(target);
        }
    }
}
