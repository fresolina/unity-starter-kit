using System;
using UnityEngine;

namespace Lotec.StarterKit.Samples {
    /// <summary>
    /// The same check as a "Component bool" condition on "Flame.IsLit", written in code. Worth doing
    /// for checks used often or needing logic, and where a typed reference beats a name that a
    /// rename or IL2CPP code stripping could break. It shows up in the Inspector's type menu like
    /// the kit's own conditions.
    /// </summary>
    [Serializable, InteractionPart("Sample/Flame is lit")]
    public class FlameIsLit : IInteractionCondition {
        [SerializeField] InteractionSubject _subject = InteractionSubject.HeldItem;
        [SerializeField] bool _expected = true;

        public bool IsMet(in InteractionContext context) {
            Component subject = _subject switch {
                InteractionSubject.Target => context.Target,
                InteractionSubject.HeldItem => context.Held,
                InteractionSubject.Actor => context.Actor != null ? context.Actor.transform : null,
                _ => null,
            };
            return subject != null && subject.TryGetComponent(out Flame flame) && flame.IsLit == _expected;
        }
    }
}
