using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    public enum ActiveChange {
        Enable,
        Disable,
        Toggle,
    }

    /// <summary>
    /// Enables, disables or toggles GameObjects: a fire, a light, an open-door variant, a hidden key.
    /// The simplest way to give a prop a visible state without a script of its own.
    /// </summary>
    [Serializable, TypePickerMenu("GameObject/Set active")]
    public class SetActive : IInteractionAction {
        [SerializeField] List<GameObject> _objects = new();
        [SerializeField] ActiveChange _change = ActiveChange.Enable;

        public SetActive() { }

        public SetActive(ActiveChange change, params GameObject[] objects) {
            _change = change;
            _objects.AddRange(objects);
        }

        public List<GameObject> Objects => _objects;
        public ActiveChange Change { get => _change; set => _change = value; }

        public void Run(in InteractionContext context) {
            foreach (GameObject go in _objects) {
                if (go == null) continue;
                go.SetActive(_change switch {
                    ActiveChange.Enable => true,
                    ActiveChange.Disable => false,
                    _ => !go.activeSelf,
                });
            }
        }
    }

    /// <summary>
    /// A GameObject is active (its own flag, not its parents'), the condition that goes with
    /// <see cref="SetActive"/>: "Light" while the fire object is off, "Put out" while it is on.
    /// </summary>
    [Serializable, TypePickerMenu("GameObject/Is active")]
    public class IsActive : IInteractionCondition {
        [SerializeField] GameObject _object;
        [SerializeField, Tooltip("Off: met while it is inactive.")]
        bool _expected = true;

        public IsActive() { }

        public IsActive(GameObject go, bool expected = true) {
            _object = go;
            _expected = expected;
        }

        public GameObject Target { get => _object; set => _object = value; }
        public bool Expected { get => _expected; set => _expected = value; }

        // A missing object counts as inactive, matching ComponentCondition's missing component.
        public bool IsMet(in InteractionContext context) => (_object != null && _object.activeSelf) == _expected;
    }
}
