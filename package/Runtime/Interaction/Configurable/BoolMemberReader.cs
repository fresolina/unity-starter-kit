using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// Reads a bool property or field named "Component.Member" (for example "Door.IsOpen") from a
    /// GameObject, so a condition can check a component's state without code.
    /// Found by name at run time, like a <see cref="UnityEngine.Events.UnityEvent"/> target, but
    /// unlike one Unity's code stripping does not see it: mark such members <c>[Preserve]</c> in
    /// IL2CPP builds with stripping above Minimal.
    /// </summary>
    public static class BoolMemberReader {
        static readonly Dictionary<(Type, string), Func<object, bool>> s_readers = new();

        /// <summary>Splits "Door.IsOpen" into its component type name and member name.</summary>
        public static bool TryParse(string path, out string typeName, out string member) {
            typeName = member = null;
            if (string.IsNullOrEmpty(path)) return false;
            int dot = path.LastIndexOf('.');
            if (dot <= 0 || dot == path.Length - 1) return false;
            typeName = path.Substring(0, dot);
            member = path.Substring(dot + 1);
            return true;
        }

        /// <summary>Reads <paramref name="path"/> on <paramref name="target"/>. False if the component or member is missing.</summary>
        public static bool TryRead(GameObject target, string path, out bool value) {
            value = false;
            if (target == null || !TryParse(path, out string typeName, out string member)) return false;
            Component component = FindComponent(target, typeName);
            if (component == null) return false;
            Func<object, bool> reader = GetReader(component.GetType(), member);
            if (reader == null) return false;
            value = reader(component);
            return true;
        }

        /// <summary>The bool members a component offers, for pickers in the Inspector.</summary>
        public static IEnumerable<string> ListMembers(Type componentType) {
            const BindingFlags flags = BindingFlags.Public | BindingFlags.Instance;
            foreach (PropertyInfo property in componentType.GetProperties(flags)) {
                if (property.PropertyType == typeof(bool) && property.CanRead && property.GetIndexParameters().Length == 0
                    && property.GetCustomAttribute<ObsoleteAttribute>() == null && IsWorthListing(property)) {
                    yield return property.Name;
                }
            }
            foreach (FieldInfo field in componentType.GetFields(flags)) {
                if (field.FieldType == typeof(bool) && field.GetCustomAttribute<ObsoleteAttribute>() == null && IsWorthListing(field)) {
                    yield return field.Name;
                }
            }
        }

        // MonoBehaviour's own flags (didStart, useGUILayout, ...) are noise; Behaviour.enabled is not.
        static bool IsWorthListing(MemberInfo member) =>
            member.DeclaringType != typeof(MonoBehaviour) && member.DeclaringType != typeof(Component)
            && member.DeclaringType != typeof(UnityEngine.Object);

        static Component FindComponent(GameObject target, string typeName) {
            foreach (Component component in target.GetComponents<Component>()) {
                if (component == null) continue;
                Type type = component.GetType();
                if (type.Name == typeName || type.FullName == typeName) return component;
            }
            return null;
        }

        static Func<object, bool> GetReader(Type type, string member) {
            if (s_readers.TryGetValue((type, member), out Func<object, bool> cached)) return cached;
            const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
            Func<object, bool> reader = null;
            PropertyInfo property = type.GetProperty(member, flags);
            if (property != null && property.PropertyType == typeof(bool) && property.CanRead) {
                reader = target => (bool)property.GetValue(target);
            } else {
                FieldInfo field = type.GetField(member, flags);
                if (field != null && field.FieldType == typeof(bool)) reader = target => (bool)field.GetValue(target);
            }
            if (reader == null) Debug.LogWarning($"[Interaction] {type.Name} has no bool property or field '{member}'.");
            s_readers[(type, member)] = reader;
            return reader;
        }
    }
}
