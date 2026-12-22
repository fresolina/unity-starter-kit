using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// The files that something is made from in the Editor, such as a level for the server, made from a scene. What makes it says here all that it
    /// reads, and writes a record of that beside it (<see cref="SourceRecord.Make"/>), which shows when it has to be made again.
    /// </summary>
    public sealed class SourceFiles {
        readonly SortedSet<string> _paths = new(StringComparer.Ordinal);
        readonly HashSet<(Object thing, string what)> _lost = new();

        /// <summary>
        /// The files, sorted, as paths from the project's folder. With each asset comes its <c>.meta</c>: it has the import settings, and the GUID by
        /// which a scene finds the asset.
        /// </summary>
        public IReadOnlyCollection<string> Paths => _paths;

        /// <summary>
        /// Whatever lacks something because a file is gone or broken: the thing, and what it lacks (a field, "its prefab" or "a script"). Unity goes on as
        /// if that had never been there, so what is made is wrong while there is anything here.
        /// </summary>
        public IReadOnlyCollection<(Object thing, string what)> Lost => _lost;

        /// <summary>Adds a file by its path from the project's folder: the scene, project settings, the code that does the work.</summary>
        public void AddFile(string path) {
            _paths.Add(path);
            if (path.StartsWith("Assets/", StringComparison.Ordinal)) _paths.Add(path + ".meta");
        }

        /// <summary>Adds what an asset comes from.</summary>
        public void AddAsset(Object asset) => Add(asset, true);

        /// <summary>Adds what a component comes from, and all that it hangs on, which decides where it is.</summary>
        public void AddPart(Component part) {
            Add(part, true);
            for (Transform at = part.transform; at != null; at = at.parent) Add(at, true);
        }

        /// <summary>
        /// Adds every prefab with a part in <paramref name="root"/>, whatever it is: put a collider into it, and there is one more to read. Of a model only
        /// the import settings, as it gets its colliders from them and not from what is in it.
        /// </summary>
        public void AddParts(GameObject root) {
            foreach (Transform part in root.GetComponentsInChildren<Transform>(true)) {
                Add(part, false);
                // At the end of the chain of prefabs nothing is an instance of another any more, unless that is gone. (IsPrefabAssetMissing
                // overlooks a prefab that is gone from inside another one.)
                Transform original = PrefabUtility.GetCorrespondingObjectFromOriginalSource(part);
                if (PrefabUtility.IsPartOfPrefabInstance(original != null ? original : part)) _lost.Add((part, "its prefab"));
                if (GameObjectUtility.GetMonoBehavioursWithMissingScriptCount(part.gameObject) > 0) _lost.Add((part, "a script"));
            }
        }

        /// <summary>
        /// What a field refers to; adds what that comes from. Null when the field is empty, and when the file is gone, which is then in <see cref="Lost"/>.
        /// The field itself does not tell the two apart. Nor does it notice when the file is back: it stays null until scripts are loaded again.
        /// </summary>
        public T Follow<T>(SerializedProperty field) where T : Object {
            Object found = field.objectReferenceValue;
            if (found == null && field.objectReferenceEntityIdValue != EntityId.None) {
                _lost.Add((field.serializedObject.targetObject, ObjectNames.NicifyVariableName(field.propertyPath.Replace(".Array.data", ""))));
            }
            Add(found, true);
            return found as T;
        }

        /// <summary>The files whose changes in the Editor are not saved. What is made has them, or lacks them, while the record is of what is on disk.</summary>
        public IEnumerable<string> FindUnsaved() => _paths.Where(IsUnsaved);

        static bool IsUnsaved(string path) {
            // Unity loads no scene as an asset.
            if (path.EndsWith(".unity", StringComparison.Ordinal)) return SceneManager.GetSceneByPath(path).isDirty;
            PrefabStage open = PrefabStageUtility.GetCurrentPrefabStage();
            return (open != null && open.assetPath == path && open.scene.isDirty) || AssetDatabase.LoadAllAssetsAtPath(path).Any(EditorUtility.IsDirty);
        }

        /// <summary>Adds the file of <paramref name="source"/> and those of the prefabs that it is an instance of, as each has a say in it.</summary>
        void Add(Object source, bool contents) {
            for (; source != null; source = PrefabUtility.GetCorrespondingObjectFromSource(source)) {
                string path = AssetDatabase.GetAssetPath(source);
                // What is in a package changes with its version.
                if (path.StartsWith("Packages/", StringComparison.Ordinal)) AddFile("Packages/packages-lock.json");
                // Things in a scene have no path, and Unity's own shapes none in the project.
                if (!path.StartsWith("Assets/", StringComparison.Ordinal)) continue;
                if (contents || AssetImporter.GetAtPath(path) is not ModelImporter) AddFile(path);
                else _paths.Add(path + ".meta");
            }
        }
    }
}
