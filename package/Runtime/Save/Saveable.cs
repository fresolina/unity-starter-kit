using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Makes an object part of a saved game (<see cref="SaveGame"/>). Put it on the object's root. On
    /// its own it saves whether the object still exists, whether it and each of its children are
    /// switched on (a lamp's light, a stove's fire, a candle's flame), where it is, and the
    /// <see cref="SavedAttribute"/> fields of the components on it and its children. A child with a
    /// Saveable of its own saves itself.
    /// <para>
    /// The object is saved under its path in the scene, such as Level/Room/Lamp, so renaming or moving
    /// it loses what earlier saves hold for it; a typed <see cref="Id"/> does not. Only objects that
    /// are in a scene when it loads are saved, and a disabled Saveable is left out.
    /// </para>
    /// </summary>
    [DisallowMultipleComponent]
    // Starts after the components it calls OnAfterLoad on, so their Start cannot undo it.
    [DefaultExecutionOrder(1000)]
    public class Saveable : MonoBehaviour {
        [SerializeField, Tooltip("Optional, unique in the scene. Empty: the object's path in the scene, such as Level/Room/Lamp. A typed id keeps saves working after the object is renamed or moved.")]
        string _id;
        [SerializeField, Tooltip("Save where the object is and which way it faces.")]
        bool _savePosition = true;
        [SerializeField, Tooltip("Save which of its child objects are switched on: a lamp's light, a stove's fire. Untick when a component switches them itself, as on the Player.")]
        bool _saveChildrenActive = true;

        // NonSerialized: entering play mode restores private fields.
        [NonSerialized] string _resolvedId;
        [NonSerialized] string _sceneName;
        [NonSerialized] bool _registered;
        [NonSerialized] bool _started;
        [NonSerialized] bool _afterLoadPending;

        /// <summary>What the object is saved under: the typed id, or its path in the scene when the scene loaded.</summary>
        public string Id => _resolvedId ??= string.IsNullOrEmpty(_id) ? PathInScene(transform) : _id;

        /// <summary>The scene the object was in when it loaded.</summary>
        public string SceneName => _sceneName ?? gameObject.scene.name;

        /// <summary>Whether where the object is and which way it faces are saved.</summary>
        public bool SavePosition {
            get => _savePosition;
            set => _savePosition = value;
        }

        /// <summary>Whether which of its children are switched on is saved.</summary>
        public bool SaveChildrenActive {
            get => _saveChildrenActive;
            set => _saveChildrenActive = value;
        }

        internal bool IsRegistered => _registered;

        void Awake() => SaveGame.CheckRegistered(this);

        void Start() {
            _started = true;
            if (!_afterLoadPending) return;
            _afterLoadPending = false;
            NotifyLoaded();
        }

        /// <summary>Its scene's Saveables were listed: the id is fixed now, before anything moves.</summary>
        internal void Register(string id, string sceneName) {
            _resolvedId = id;
            _sceneName = sceneName;
            _registered = true;
        }

        internal ObjectState Capture() {
            var scope = new List<(Transform Transform, string Path)>();
            GetScope(scope);
            foreach ((Component component, ISaveCallbacks callbacks) in Callbacks(scope)) {
                try {
                    callbacks.OnBeforeSave();
                } catch (Exception e) {
                    Debug.LogException(e, component);
                }
            }

            var state = new ObjectState { id = Id, active = gameObject.activeSelf };
            if (_savePosition) {
                state.hasPose = true;
                state.position = transform.position;
                state.rotation = transform.rotation;
            }
            var components = new List<Component>();
            for (int i = 0; i < scope.Count; i++) {
                (Transform target, string path) = scope[i];
                if (i > 0 && _saveChildrenActive) {
                    state.children.Add(new ChildState { path = path, active = target.gameObject.activeSelf });
                }
                target.GetComponents(components);
                for (int c = 0; c < components.Count; c++) {
                    Component component = components[c];
                    // Null for a missing script.
                    if (component == null) continue;
                    SavedFields fields = SavedFields.Of(component.GetType());
                    if (fields.Count == 0) continue;
                    var saved = new ComponentState { path = path, type = component.GetType().FullName, index = IndexAmongType(components, c) };
                    for (int f = 0; f < fields.Count; f++) {
                        var field = new FieldState { name = fields.NameOf(f) };
                        if (SavedValues.TryWrite(fields[f].GetValue(component), fields[f].FieldType, field, component)) saved.fields.Add(field);
                    }
                    state.components.Add(saved);
                }
            }
            return state;
        }

        /// <summary>
        /// Puts the object back as <paramref name="state"/> saved it. <paramref name="resolve"/> finds
        /// a Saveable by scene and id, for saved references.
        /// </summary>
        internal void Restore(ObjectState state, Func<string, string, Saveable> resolve) {
            if (state.destroyed) {
                // Off at once, so it neither starts nor shows; gone at the end of the frame.
                gameObject.SetActive(false);
                if (Application.isPlaying) Destroy(gameObject);
                else DestroyImmediate(gameObject);
                return;
            }

            // Switch objects on first, so the components on them have woken before their fields are set.
            if (gameObject.activeSelf != state.active) gameObject.SetActive(state.active);
            var scope = new List<(Transform Transform, string Path)>();
            GetScope(scope);
            var byPath = new Dictionary<string, Transform>(scope.Count);
            foreach ((Transform target, string path) in scope) byPath[path] = target;
            if (_saveChildrenActive) {
                foreach (ChildState child in state.children) {
                    if (child == null || string.IsNullOrEmpty(child.path) || !byPath.TryGetValue(child.path, out Transform target)) continue;
                    if (target.gameObject.activeSelf != child.active) target.gameObject.SetActive(child.active);
                }
            }

            if (_savePosition && state.hasPose) Place(state.position, state.rotation);

            foreach (ComponentState saved in state.components) {
                if (saved == null || saved.path == null || !byPath.TryGetValue(saved.path, out Transform target)) continue;
                Component component = FindComponent(target, saved.type, saved.index);
                if (component == null) continue;
                SavedFields fields = SavedFields.Of(component.GetType());
                foreach (FieldState field in saved.fields) {
                    FieldInfo info = fields.Find(field.name);
                    if (info != null && SavedValues.TryRead(field, info.FieldType, resolve, out object value)) info.SetValue(component, value);
                }
            }

            // Outside play mode (tests) nothing starts, so call now.
            if (_started || !Application.isPlaying) NotifyLoaded();
            else _afterLoadPending = true;
        }

        void NotifyLoaded() {
            var scope = new List<(Transform Transform, string Path)>();
            GetScope(scope);
            foreach ((Component component, ISaveCallbacks callbacks) in Callbacks(scope)) {
                try {
                    callbacks.OnAfterLoad();
                } catch (Exception e) {
                    Debug.LogException(e, component);
                }
            }
        }

        void Place(Vector3 position, Quaternion rotation) {
            // A CharacterController keeps its own position until it is enabled again.
            bool controller = TryGetComponent(out CharacterController character) && character.enabled;
            if (controller) character.enabled = false;
            transform.SetPositionAndRotation(position, rotation);
            if (controller) character.enabled = true;

            if (!gameObject.activeInHierarchy || !TryGetComponent(out Rigidbody body)) return;
            body.position = position;
            body.rotation = rotation;
            if (!body.isKinematic) {
                body.linearVelocity = Vector3.zero;
                body.angularVelocity = Vector3.zero;
            }
        }

        /// <summary>This object and its children down to the next Saveable, each with its path from here ("" for this one).</summary>
        void GetScope(List<(Transform Transform, string Path)> scope) {
            scope.Clear();
            scope.Add((transform, ""));
            AddChildren(transform, "", scope);
        }

        static void AddChildren(Transform parent, string parentPath, List<(Transform Transform, string Path)> scope) {
            for (int i = 0; i < parent.childCount; i++) {
                Transform child = parent.GetChild(i);
                if (child.TryGetComponent(out Saveable _)) continue;
                string name = NameAmongSiblings(child);
                string path = parentPath.Length == 0 ? name : parentPath + "/" + name;
                scope.Add((child, path));
                AddChildren(child, path, scope);
            }
        }

        /// <summary>The callbacks on the active objects in <paramref name="scope"/>.</summary>
        static List<(Component Component, ISaveCallbacks Callbacks)> Callbacks(List<(Transform Transform, string Path)> scope) {
            var found = new List<(Component, ISaveCallbacks)>();
            var components = new List<Component>();
            foreach ((Transform Transform, string Path) entry in scope) {
                if (!entry.Transform.gameObject.activeInHierarchy) continue;
                entry.Transform.GetComponents(components);
                foreach (Component component in components) {
                    if (component is ISaveCallbacks callbacks) found.Add((component, callbacks));
                }
            }
            return found;
        }

        static Component FindComponent(Transform target, string typeName, int index) {
            var components = new List<Component>();
            target.GetComponents(components);
            int seen = 0;
            foreach (Component component in components) {
                if (component == null || component.GetType().FullName != typeName) continue;
                if (seen++ == index) return component;
            }
            return null;
        }

        /// <summary>How many components of the same type come before the one at <paramref name="index"/>.</summary>
        static int IndexAmongType(List<Component> components, int index) {
            Type type = components[index].GetType();
            int count = 0;
            for (int i = 0; i < index; i++) {
                if (components[i] != null && components[i].GetType() == type) count++;
            }
            return count;
        }

        /// <summary>"Level/Room/Lamp": the names from the scene root down.</summary>
        static string PathInScene(Transform target) {
            string path = NameAmongSiblings(target);
            for (Transform parent = target.parent; parent != null; parent = parent.parent) {
                path = NameAmongSiblings(parent) + "/" + path;
            }
            return path;
        }

        /// <summary>The object's name, numbered when siblings before it have the same one: the second "Crate" is "Crate#2".</summary>
        static string NameAmongSiblings(Transform target) {
            string name = target.name;
            int index = target.GetSiblingIndex();
            int before = 0;
            if (target.parent != null) {
                for (int i = 0; i < index; i++) {
                    if (target.parent.GetChild(i).name == name) before++;
                }
            } else if (target.gameObject.scene.isLoaded) {
                foreach (GameObject root in target.gameObject.scene.GetRootGameObjects()) {
                    if (root.name == name && root.transform.GetSiblingIndex() < index) before++;
                }
            }
            return before == 0 ? name : name + "#" + (before + 1);
        }
    }
}
