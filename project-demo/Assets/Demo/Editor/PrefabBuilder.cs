using System.Collections.Generic;
using System.Linq;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// What the builders of Playground's buildings share: parts made of <see cref="Shape"/>s, materials with a surface type each,
    /// and saving it all as a prefab with its meshes beside it, in <see cref="Dir"/>.
    /// </summary>
    abstract class PrefabBuilder {
        protected const string Types = "Packages/com.acurati.procedural-materials/Runtime/Types/";

        /// <summary>The prefab's name, which its meshes' and materials' files begin with.</summary>
        protected abstract string Name { get; }
        protected string Dir => $"Assets/Playground/{Name}";

        protected readonly Dictionary<string, Material> _materials = new Dictionary<string, Material>();
        protected readonly List<(string type, string material)> _surfaced = new List<(string, string)>();
        protected readonly List<Mesh> _meshes = new List<Mesh>();

        protected static GameObject Group(Transform parent, string name) {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            return go;
        }

        /// <summary>A mesh on an object of its own. gi: 0 not static, 1 blocks light only, 2 has texels of its own.</summary>
        protected virtual GameObject Part(Transform parent, string name, string material, Shape b, int gi = 2) {
            Mesh mesh = b.ToMesh(name, gi == 2);
            mesh.name = $"{parent.name} {name}";
            _meshes.Add(mesh);
            var go = Group(parent, name);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            go.AddComponent<MeshRenderer>().sharedMaterial = _materials[material];
            if (gi > 0) {
                GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
            }
            return go;
        }

        protected static BoxCollider Collider(Transform parent, Vector3 centre, Vector3 size, string name = "Collider") {
            var go = Group(parent, name);
            go.transform.localPosition = centre;
            var box = go.AddComponent<BoxCollider>();
            box.size = size;
            return box;
        }

        /// <summary>A material of the building's own; <paramref name="type"/> is a ready surface type's name, or the path of the demo's own.</summary>
        protected void AddMaterial(string name, Color colour, string type = null, float smoothness = 0.15f, float metallic = 0f) {
            string path = $"{Dir}/Materials/{Name} {name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!material) {
                material = new Material(Shader.Find("Baked GI/Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetColor("_BaseColor", colour);
            material.SetFloat("_Smoothness", smoothness);
            material.SetFloat("_Metallic", metallic);
            EditorUtility.SetDirty(material);
            _materials[name] = material;
            if (type != null) _surfaced.Add((type, name));
        }

        /// <summary>A Procedural Surface that gives these materials their types.</summary>
        protected static ProceduralSurface Surface(GameObject on, params (Material material, string type)[] types) {
            var surface = on.TryGetComponent(out ProceduralSurface had) ? had : on.AddComponent<ProceduralSurface>();
            var data = new SerializedObject(surface);
            data.FindProperty("_bakedGi").boolValue = true;
            SerializedProperty list = data.FindProperty("_exceptions");
            list.arraySize = types.Length;
            for (int i = 0; i < types.Length; i++) {
                string path = types[i].type.EndsWith(".asset") ? types[i].type : Types + types[i].type + ".asset";
                var type = AssetDatabase.LoadAssetAtPath<SurfaceType>(path);
                if (type == null) throw new System.InvalidOperationException($"No surface type at {path}.");
                SerializedProperty entry = list.GetArrayElementAtIndex(i);
                entry.FindPropertyRelative("Material").objectReferenceValue = types[i].material;
                entry.FindPropertyRelative("Type").objectReferenceValue = type;
            }
            data.ApplyModifiedPropertiesWithoutUndo();
            return surface;
        }

        protected static void Folder(string path) {
            if (AssetDatabase.IsValidFolder(path)) return;
            int slash = path.LastIndexOf('/');
            Folder(path.Substring(0, slash));
            AssetDatabase.CreateFolder(path.Substring(0, slash), path.Substring(slash + 1));
        }

        /// <summary>Runs a build with the open scenes put back after it, for a menu.</summary>
        protected static void Run(System.Func<string> build) {
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) {
                return;
            }
            SceneSetup[] open = EditorSceneManager.GetSceneManagerSetup();
            try {
                Debug.Log(build());
            } finally {
                if (open.Length > 0) {
                    EditorSceneManager.RestoreSceneManagerSetup(open);
                }
            }
        }

        /// <summary>A new, empty scene to build in, and the folders for what is saved.</summary>
        protected Scene Begin() {
            Folder(Dir + "/Materials");
            _materials.Clear();
            _surfaced.Clear();
            return EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        /// <summary>Saves the meshes and the prefab, over the old one.</summary>
        protected string Save(GameObject building) {
            SaveMeshes(building);
            Surface(building, _surfaced.Select(s => (_materials[s.material], s.type)).ToArray());
            AssetDatabase.SaveAssets();
            PrefabUtility.SaveAsPrefabAsset(building, $"{Dir}/{Name}.prefab", out bool saved);
            int triangles = _meshes.Sum(m => m.triangles.Length / 3);
            return $"{Name}: saved {saved}, {_meshes.Count} meshes, {triangles} triangles";
        }

        // Keeps the asset and each mesh in it that is still made, found by its name, so that a rebuild changes only what changed.
        void SaveMeshes(GameObject building) {
            string path = $"{Dir}/{Name} Meshes.asset";
            var holder = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (!holder) {
                holder = new Mesh { name = $"{Name} Meshes" };
                AssetDatabase.CreateAsset(holder, path);
            }
            var old = AssetDatabase.LoadAllAssetsAtPath(path).OfType<Mesh>().Where(m => m != holder).ToDictionary(m => m.name);
            // Mesh colliders use them too.
            MeshFilter[] filters = building.GetComponentsInChildren<MeshFilter>(true);
            MeshCollider[] colliders = building.GetComponentsInChildren<MeshCollider>(true);
            for (int i = 0; i < _meshes.Count; i++) {
                Mesh made = _meshes[i];
                if (!old.Remove(made.name, out Mesh kept)) {
                    AssetDatabase.AddObjectToAsset(made, holder);
                    continue;
                }
                EditorUtility.CopySerialized(made, kept);
                foreach (MeshFilter filter in filters.Where(f => f.sharedMesh == made)) {
                    filter.sharedMesh = kept;
                }
                foreach (MeshCollider collider in colliders.Where(c => c.sharedMesh == made)) {
                    collider.sharedMesh = kept;
                }
                Object.DestroyImmediate(made);
                _meshes[i] = kept;
            }
            foreach (Mesh left in old.Values) {
                Object.DestroyImmediate(left, true);
            }
        }
    }
}
