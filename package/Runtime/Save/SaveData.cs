using System;
using System.Collections.Generic;
using UnityEngine;

namespace Lotec.StarterKit {
    // The saved game as JsonUtility writes it. Field names are the file format: rename none.

    /// <summary>One save slot.</summary>
    [Serializable]
    class SaveFile {
        public int version;
        /// <summary>When it was saved, UTC, ISO 8601.</summary>
        public string savedAt;
        /// <summary>The scene that was active: the level the player was in.</summary>
        public string activeScene;
        public List<SceneState> scenes = new();
    }

    /// <summary>The Saveables of one scene, by scene name.</summary>
    [Serializable]
    class SceneState {
        public string name;
        public List<ObjectState> objects = new();
    }

    /// <summary>One Saveable's object.</summary>
    [Serializable]
    class ObjectState {
        public string id;
        public bool destroyed;
        public bool active = true;
        public bool hasPose;
        public Vector3 position;
        public Quaternion rotation = Quaternion.identity;
        /// <summary>Whether each child is switched on, by path below the object.</summary>
        public List<ChildState> children = new();
        public List<ComponentState> components = new();
    }

    [Serializable]
    class ChildState {
        public string path;
        public bool active;
    }

    /// <summary>The saved fields of one component: on the object at <see cref="path"/> ("" for the Saveable's own), the <see cref="index"/>th of its <see cref="type"/>.</summary>
    [Serializable]
    class ComponentState {
        public string path;
        public string type;
        public int index;
        public List<FieldState> fields = new();
    }

    /// <summary>A field's value as text: <see cref="value"/>, or <see cref="items"/> for an array or list.</summary>
    [Serializable]
    class FieldState {
        public string name;
        public string value;
        public List<string> items = new();
    }

    /// <summary>A saved reference to a GameObject or component: the scene and id of its Saveable.</summary>
    [Serializable]
    struct SavedReference {
        public string scene;
        public string id;
    }
}
