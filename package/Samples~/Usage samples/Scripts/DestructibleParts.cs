using System;
using UnityEngine;

namespace Acurati.StarterKit.Samples {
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

    [Serializable, TypePickerMenu("Explosive/Is stuck")]
    public class ExplosiveIsStuck : ComponentCondition<Explosive> {
        protected override bool Check(Explosive explosive, in InteractionContext context) => explosive.IsStuck;
    }

    /// <summary>Lights the fuse of the target's charge, wherever it is.</summary>
    [Serializable, TypePickerMenu("Explosive/Light fuse")]
    public class LightExplosiveFuse : ComponentAction<Explosive> {
        protected override void Apply(Explosive explosive, in InteractionContext context) => explosive.Arm();
    }

    /// <summary>
    /// Takes the held explosive out of the player's hand and sticks it on the target's
    /// destructible, without lighting it. Aimed at with a ray, it goes exactly where the player
    /// points; held against it (by touch, in VR or third person), where it touches; on any other
    /// target (this object, Specific) at the destructible's charge point, or else on its surface
    /// nearest the player.
    /// </summary>
    [Serializable, TypePickerMenu("Explosive/Place held")]
    public class PlaceHeldExplosive : ComponentAction<Destructible> {
        public PlaceHeldExplosive() : base(InteractionTarget.Aimed) { }

        protected override void Apply(Destructible target, in InteractionContext context) {
            Grabber grabber = context.Grabber;
            if (grabber == null || context.Held == null || !context.Held.TryGetComponent(out Explosive explosive)) return;

            Pose pose = ChargePose(target, explosive, context);
            grabber.Drop(context.Held);
            explosive.Stick(target, pose);
        }

        static Pose ChargePose(Destructible target, Explosive explosive, in InteractionContext context) {
            Interactor interactor = context.Interactor;
            PlayerRig rig = interactor != null ? interactor.Rig : null;
            Transform head = rig != null ? rig.Head : null;
            Vector3 from = head != null ? head.position
                : context.Actor != null ? context.Actor.transform.position
                : target.transform.position - target.transform.forward;

            bool aimedAtTarget = interactor != null && context.Aimed != null && context.Aimed.gameObject == target.gameObject;
            if (!aimedAtTarget) return target.ChargePose(from);
            // Held against it, or pointed at: the aim may stop on a touch area in front of the surface.
            Vector3 at = rig != null && rig.InteractsByReach ? explosive.transform.position : interactor.AimPoint;
            return target.SurfacePose(at, from);
        }
    }
}
