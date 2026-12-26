using System;
using Acurati.StarterKit;
using UnityEngine;

namespace Acurati.Demo {
    // Conditions and actions on a SlideAside, for ConfigurableInteractable entries and triggers.

    [Serializable, TypePickerMenu("Slide aside/Is aside")]
    public class IsAside : ComponentCondition<SlideAside> {
        protected override bool Check(SlideAside thing, in InteractionContext context) => thing.Aside;
    }

    [Serializable, TypePickerMenu("Slide aside/Is moving")]
    public class IsSliding : ComponentCondition<SlideAside> {
        protected override bool Check(SlideAside thing, in InteractionContext context) => thing.IsMoving;
    }

    [Serializable, TypePickerMenu("Slide aside/Set aside")]
    public class SetAside : ComponentAction<SlideAside> {
        [SerializeField] bool _aside = true;

        public bool Aside { get => _aside; set => _aside = value; }

        protected override void Apply(SlideAside thing, in InteractionContext context) => thing.SetAside(_aside);
    }
}
