using System;
using System.Collections.Generic;

namespace Acurati.StarterKit {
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

    /// <summary>One Saveable's object: whether it exists and is switched on, and what each of its parts saved.</summary>
    [Serializable]
    class ObjectState {
        public string id;
        public bool destroyed;
        public bool active = true;
        public List<PartState> parts = new();
    }

    /// <summary>What one save part saved: the <see cref="index"/>th part of its <see cref="type"/> on the Saveable.</summary>
    [Serializable]
    class PartState {
        public string type;
        public int index;
        public List<FieldState> fields = new();
    }

    /// <summary>A saved value as text, by key: <see cref="value"/>, or <see cref="items"/> for an array or list.</summary>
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
