using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Shows where the project differs from what <see cref="ProjectSetup"/> recommends, and changes what is ticked. What
    /// is not ticked is remembered as kept, also the next time the kit is updated.
    /// </summary>
    sealed class ProjectSetupWindow : EditorWindow {
        List<ProjectSetup.Item> _items;
        Vector2 _scroll;

        [MenuItem("Tools/Acurati Starter Kit/Set Up Project")]
        static void Open() => GetWindow<ProjectSetupWindow>("Set Up Project").minSize = new Vector2(560f, 320f);

        // Not on focus: that would undo ticks made before looking something up elsewhere.
        void OnEnable() => _items = ProjectSetup.Check();

        void OnGUI() {
            List<ProjectSetup.Item> different = _items.Where(i => i.Differs).ToList();
            EditorGUILayout.HelpBox(different.Count == 0
                    ? "The project has everything the kit recommends."
                    : "What is ticked gets the recommended value. What is not stays as it is, and is remembered in " + ProjectSetup.KeptFile + ".",
                MessageType.Info);

            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (IGrouping<string, ProjectSetup.Item> group in different.GroupBy(i => i.Group)) {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField(group.Key, EditorStyles.boldLabel);
                foreach (ProjectSetup.Item item in group) {
                    using (new EditorGUI.DisabledScope(!item.CanChange)) {
                        var label = new GUIContent($"{item.Label}:  {item.Current}  →  {item.Recommended}", item.Why);
                        item.Kept = !EditorGUILayout.ToggleLeft(label, item.CanChange && !item.Kept);
                    }
                }
            }
            EditorGUILayout.EndScrollView();

            using (new EditorGUILayout.HorizontalScope()) {
                if (GUILayout.Button("Check Again")) _items = ProjectSetup.Check();
                using (new EditorGUI.DisabledScope(different.Count == 0)) {
                    if (GUILayout.Button("Apply")) {
                        // Only a choice made here is remembered: something the kit cannot change is none.
                        ProjectSetup.SaveKept(different.Where(i => i.CanChange));
                        ProjectSetup.Apply(different.Where(i => !i.Kept));
                        _items = ProjectSetup.Check();
                    }
                }
            }
        }
    }
}
