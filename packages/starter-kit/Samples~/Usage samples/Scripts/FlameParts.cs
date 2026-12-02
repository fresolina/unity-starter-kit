using System;
using UnityEngine;

namespace Acurati.StarterKit.Samples {
    // Conditions and actions on a Flame, for ConfigurableInteractable entries.

    [Serializable, TypePickerMenu("Flame/Is lit")]
    public class FlameIsLit : ComponentCondition<Flame> {
        protected override bool Check(Flame flame, in InteractionContext context) => flame.IsLit;
    }

    [Serializable, TypePickerMenu("Flame/Set lit")]
    public class SetFlameLit : ComponentAction<Flame> {
        [SerializeField] bool _lit = true;

        public bool Lit { get => _lit; set => _lit = value; }

        protected override void Apply(Flame flame, in InteractionContext context) => flame.SetLit(_lit);
    }
}
