using System;
using UnityEngine;

namespace Lotec.StarterKit.Samples {
    // Conditions and actions on a Destructible and an Explosive.

    /// <summary>
    /// The object can still be broken. Written in the positive on purpose: "is broken, expected off"
    /// would also hold for anything without a Destructible, such as a bare wall.
    /// </summary>
    [Serializable, TypePickerMenu("Destructible/Is intact")]
    public class DestructibleIsIntact : ComponentCondition<Destructible> {
        public DestructibleIsIntact() : base(InteractionTarget.Aimed) { }

        protected override bool Check(Destructible target, in InteractionContext context) => !target.IsBroken;
    }

    [Serializable, TypePickerMenu("Explosive/Is armed")]
    public class ExplosiveIsArmed : ComponentCondition<Explosive> {
        protected override bool Check(Explosive explosive, in InteractionContext context) => explosive.IsArmed;
    }

    /// <summary>
    /// Takes the held explosive out of the player's hand, sticks it on the target's destructible,
    /// and lights the fuse. On the aimed object it goes exactly where the player points; on any
    /// other target (this object, Specific) at the destructible's charge point, or else on its surface
    /// nearest the player.
    /// </summary>
    [Serializable, TypePickerMenu("Explosive/Place held")]
    public class PlaceHeldExplosive : ComponentAction<Destructible> {
        public PlaceHeldExplosive() : base(InteractionTarget.Aimed) { }

        protected override void Apply(Destructible target, in InteractionContext context) {
            Grabber grabber = context.Grabber;
            if (grabber == null || context.Held == null || !context.Held.TryGetComponent(out Explosive explosive)) return;

            Pose pose = ChargePose(target, context);
            grabber.Drop(context.Held);
            if (explosive.TryGetComponent(out Rigidbody body)) body.isKinematic = true;
            explosive.transform.SetParent(target.transform, true);
            explosive.transform.SetPositionAndRotation(pose.position, pose.rotation);
            explosive.Arm(target);
        }

        static Pose ChargePose(Destructible target, in InteractionContext context) {
            Interactor interactor = context.Interactor;
            Transform head = interactor != null && interactor.Rig != null ? interactor.Rig.Head : null;
            Vector3 from = head != null ? head.position
                : context.Actor != null ? context.Actor.transform.position
                : target.transform.position - target.transform.forward;

            bool aimedAtTarget = interactor != null && context.Aimed != null && context.Aimed.gameObject == target.gameObject;
            if (!aimedAtTarget) return target.ChargePose(from);

            // Out of the surface towards the player, facing into it.
            Vector3 point = interactor.AimPoint;
            Vector3 outward = (from - point).normalized;
            return new Pose(point + outward * 0.08f, Quaternion.LookRotation(-outward));
        }
    }
}
