using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Runs actions when something enters this trigger: a pressure plate that opens a door, a
    /// doorway that lights a lamp. Uses the same condition and action classes as
    /// <see cref="InteractionEntry"/>, with whatever entered as the actor; actions on a particular
    /// object use the Specific target.
    /// </summary>
    [RequireComponent(typeof(Collider))]
    public class InteractOnTrigger : MonoBehaviour {
        [SerializeReference, TypePicker] List<IInteractionCondition> _conditions = new();
        [SerializeReference, TypePicker] List<IInteractionAction> _actions = new();

        public List<IInteractionCondition> Conditions => _conditions;
        public List<IInteractionAction> Actions => _actions;

        void OnTriggerEnter(Collider other) {
            GameObject actor = other.attachedRigidbody != null ? other.attachedRigidbody.gameObject : other.gameObject;
            var context = InteractionContext.ForActor(null, actor);
            if (InteractionParts.AllMet(_conditions, context)) InteractionParts.RunAll(_actions, context, this);
        }

#if UNITY_EDITOR
        void Reset() {
            GetComponent<Collider>().isTrigger = true;
        }

        void OnValidate() {
            if (InteractionParts.Unshare(_conditions, _actions)) UnityEditor.EditorUtility.SetDirty(this);
        }
#endif
    }
}
