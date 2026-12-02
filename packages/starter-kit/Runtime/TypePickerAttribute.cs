using System;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// On a <c>[SerializeReference]</c> field or list, shows a menu in the Inspector to pick which
    /// implementation of the field's type to create. Types are listed by their
    /// <see cref="TypePickerMenuAttribute"/>.
    /// </summary>
    [AttributeUsage(AttributeTargets.Field)]
    public class TypePickerAttribute : PropertyAttribute {
        /// <summary>
        /// Label a list's elements with their whole menu path, "Interactable/Description", rather than
        /// its last part, "Description". For a list whose elements each act on a different component.
        /// </summary>
        public bool FullNames { get; set; }
    }

    /// <summary>
    /// Where a type is listed in a <see cref="TypePickerAttribute"/> menu, such as an interaction
    /// condition or action, or a save part. Without it, the type is listed by its class name.
    /// <code>
    /// [Serializable, TypePickerMenu("Door/Is open")]
    /// public class DoorIsOpen : ComponentCondition&lt;Door&gt; { ... }
    /// </code>
    /// </summary>
    [AttributeUsage(AttributeTargets.Class)]
    public class TypePickerMenuAttribute : Attribute {
        public TypePickerMenuAttribute(string menuName) => MenuName = menuName;

        /// <summary>Path in the menu, component first; use "/" for submenus.</summary>
        public string MenuName { get; }
    }
}
