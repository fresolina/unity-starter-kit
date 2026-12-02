using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Makes an object part of a saved game (<see cref="SaveGame"/>). Put it on the object's root. It
    /// always saves whether the object still exists and whether it is switched on; its
    /// <see cref="Parts"/> say what else: by default which children are switched on (a lamp's light, a
    /// candle's flame), where it is, and the <see cref="SavedAttribute"/> fields of the components on
    /// it and its children. Add, remove or tune parts per object, or write new ones
    /// (<see cref="ISavePart"/>). A child with a Saveable of its own saves itself.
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
        [SerializeReference, TypePicker(FullNames = true), Tooltip("What is saved besides whether the object exists and is switched on, loaded in this order.")]
        List<ISavePart> _parts = DefaultParts();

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

        /// <summary>What is saved besides whether the object exists and is switched on, loaded in list order.</summary>
        public List<ISavePart> Parts => _parts;

        internal bool IsRegistered => _registered;

        /// <summary>
        /// What a new Saveable saves: which children are switched on (first, so their components have
        /// woken before fields are set), where it is, and its components' saved fields.
        /// </summary>
        public static List<ISavePart> DefaultParts() => new() { new SaveChildrenActive(), new SavePosition(), new SaveFields() };

        void Awake() => SaveGame.CheckRegistered(this);

        void Start() {
            _started = true;
            if (!_afterLoadPending) return;
            _afterLoadPending = false;
            NotifyLoaded();
        }

#if UNITY_EDITOR
        void OnValidate() {
            if (InteractionParts.Unshare(_parts)) UnityEditor.EditorUtility.SetDirty(this);
        }
#endif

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
            for (int i = 0; i < _parts.Count; i++) {
                ISavePart part = _parts[i];
                if (part == null) continue;
                var saved = new PartState { type = part.GetType().FullName, index = IndexAmongType(i) };
                try {
                    part.Save(this, new SaveRecord(saved.fields, null, this));
                } catch (Exception e) {
                    Debug.LogException(e, this);
                    continue;
                }
                state.parts.Add(saved);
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

            // Switched on first, so the components on it have woken before the parts set anything.
            if (gameObject.activeSelf != state.active) gameObject.SetActive(state.active);
            for (int i = 0; i < _parts.Count; i++) {
                ISavePart part = _parts[i];
                if (part == null) continue;
                PartState saved = FindPart(state, part.GetType().FullName, IndexAmongType(i));
                if (saved == null) continue;
                try {
                    part.Load(this, new SaveRecord(saved.fields, resolve, this));
                } catch (Exception e) {
                    Debug.LogException(e, this);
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

        /// <summary>This object and its children down to the next Saveable, each with its path from here ("" for this one).</summary>
        internal void GetScope(List<(Transform Transform, string Path)> scope) {
            scope.Clear();
            scope.Add((transform, ""));
            AddChildren(transform, "", scope);
        }

        /// <summary>The path from this object to <paramref name="target"/> below it ("Fire/Light"), or null when it is not below it.</summary>
        internal string PathTo(Transform target) {
            if (target == null || target == transform) return null;
            string path = NameAmongSiblings(target);
            for (Transform parent = target.parent; parent != null; parent = parent.parent) {
                if (parent == transform) return path;
                path = NameAmongSiblings(parent) + "/" + path;
            }
            return null;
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

        static PartState FindPart(ObjectState state, string type, int index) {
            foreach (PartState part in state.parts) {
                if (part != null && part.type == type && part.index == index) return part;
            }
            return null;
        }

        /// <summary>How many parts of the same type come before the one at <paramref name="index"/>.</summary>
        int IndexAmongType(int index) {
            Type type = _parts[index].GetType();
            int count = 0;
            for (int i = 0; i < index; i++) {
                if (_parts[i] != null && _parts[i].GetType() == type) count++;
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
