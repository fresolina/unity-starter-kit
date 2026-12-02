using System;

namespace Acurati.StarterKit {
    /// <summary>
    /// Marks a field whose value is part of a saved game. It works on any field, private or public,
    /// of a component on a <see cref="Saveable"/>'s object or its children, and on an auto-property
    /// through its backing field:
    /// <code>
    /// [SerializeField, Saved] bool _locked = true;
    /// [field: Saved] public bool IsOpen { get; private set; }
    /// </code>
    /// Saves what Unity serializes: numbers, bools, strings, enums (by name), Unity's structs such as
    /// Vector3, [Serializable] classes and structs, and arrays and lists of those; and references to
    /// GameObjects and components whose object has a Saveable. A renamed field keeps what existing
    /// saves hold for it with [FormerlySerializedAs("oldName")].
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public sealed class SavedAttribute : Attribute { }

    /// <summary>
    /// For a component under a <see cref="Saveable"/> that does more than keep its state in
    /// <see cref="SavedAttribute"/> fields. Both are called on components whose object is active.
    /// </summary>
    public interface ISaveCallbacks {
        /// <summary>Before the saved fields are read: copy state that lives elsewhere into them.</summary>
        void OnBeforeSave();

        /// <summary>
        /// After a load wrote the saved fields, when the Saveable starts: after every Awake and the
        /// other components' Start, or, for an object that loads switched off, once it is switched
        /// on. Act on the values here, such as turning a door to its saved angle. A component on a
        /// child that is switched off at that moment is not called; let it apply its fields in
        /// OnEnable.
        /// </summary>
        void OnAfterLoad();
    }
}
