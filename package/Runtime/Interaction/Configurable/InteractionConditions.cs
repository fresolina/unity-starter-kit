using System;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>Which object a condition looks at.</summary>
    public enum InteractionSubject {
        /// <summary>The interactable the entry belongs to.</summary>
        Target,
        /// <summary>What the actor holds.</summary>
        HeldItem,
        /// <summary>The actor: the player, an NPC, whatever entered a trigger.</summary>
        Actor,
        /// <summary>An object picked in the Inspector.</summary>
        Specific,
    }

    /// <summary>A bool property or field of a component, such as "Door.IsOpen" or "Flame.IsLit".</summary>
    [Serializable, InteractionPart("State/Component bool")]
    public class BoolMemberIs : IInteractionCondition {
        [SerializeField] InteractionSubject _subject = InteractionSubject.Target;
        [SerializeField, Tooltip("Used when the subject is Specific.")]
        GameObject _object;
        [SerializeField, BoolMemberPicker, Tooltip("Component.Member, for example Door.IsOpen.")]
        string _member;
        [SerializeField] bool _expected = true;

        public BoolMemberIs() { }

        public BoolMemberIs(InteractionSubject subject, string member, bool expected = true) {
            _subject = subject;
            _member = member;
            _expected = expected;
        }

        public bool IsMet(in InteractionContext context) {
            GameObject subject = _subject switch {
                InteractionSubject.Target => context.Target != null ? context.Target.gameObject : null,
                InteractionSubject.HeldItem => context.Held != null ? context.Held.gameObject : null,
                InteractionSubject.Actor => context.Actor,
                _ => _object,
            };
            // Nothing to read (nothing held, say) never meets the condition, whatever is expected.
            return BoolMemberReader.TryRead(subject, _member, out bool value) && value == _expected;
        }
    }

    /// <summary>The actor holds something, or a particular item.</summary>
    [Serializable, InteractionPart("Held item/Is holding")]
    public class IsHolding : IInteractionCondition {
        [SerializeField, Tooltip("Empty: anything.")]
        Interactable _item;
        [SerializeField, Tooltip("Off: met when NOT holding it.")]
        bool _expected = true;

        public bool IsMet(in InteractionContext context) {
            bool holding = _item == null ? context.Held != null : context.Held == _item;
            return holding == _expected;
        }
    }

    /// <summary>A registered bool setting, such as a game's "Hardcore mode".</summary>
    [Serializable, InteractionPart("Settings/Bool setting")]
    public class SettingIs : IInteractionCondition {
        [SerializeField, Tooltip("The setting's key, for example sample.hardcore.")]
        string _key;
        [SerializeField] bool _expected = true;

        public bool IsMet(in InteractionContext context) =>
            SettingsRegistry.Find(_key) is BoolSetting setting && setting.Value == _expected;
    }

    /// <summary>The actor has a tag, such as "Player". For triggers that only some things may use.</summary>
    [Serializable, InteractionPart("Actor/Has tag")]
    public class ActorHasTag : IInteractionCondition {
        [SerializeField] string _tag = "Player";

        public bool IsMet(in InteractionContext context) => context.Actor != null && context.Actor.CompareTag(_tag);
    }

    /// <summary>Marks a string field as "Component.Member" so the Inspector offers the bool members it can pick.</summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class BoolMemberPickerAttribute : PropertyAttribute { }
}
