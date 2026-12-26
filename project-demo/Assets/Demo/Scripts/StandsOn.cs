using System;
using Acurati.StarterKit;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>The player stands on a collider, such as that of a hatch, which cannot be opened under one's own feet.</summary>
    [Serializable, TypePickerMenu("Actor/Stands on")]
    public class StandsOn : ComponentCondition<Collider> {
        // Around the collider's sides, as a foot reaches over an edge, and over and under its top.
        const float Reach = 0.1f, Height = 0.3f;

        protected override bool Check(Collider floor, in InteractionContext context) {
            if (context.Interactor == null || context.Interactor.Rig == null) return false;
            Vector3 feet = context.Interactor.Rig.FeetPosition;
            Bounds bounds = floor.bounds;
            return Mathf.Abs(feet.y - bounds.max.y) < Height
                && feet.x > bounds.min.x - Reach && feet.x < bounds.max.x + Reach
                && feet.z > bounds.min.z - Reach && feet.z < bounds.max.z + Reach;
        }
    }
}
