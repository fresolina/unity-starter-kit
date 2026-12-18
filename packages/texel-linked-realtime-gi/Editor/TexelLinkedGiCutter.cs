using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// Cut At Rooms: splits a surface that several rooms share into an object per room and one for the rest, along the walls' inner
    /// sides and the openings' planes, so that no texel and no chart of it lies in two rooms. Only where the user asks for it, with
    /// Undo; <see cref="Restore"/> takes it back later. The meshes are made by TexelLinkedGiCutter.Mesh.cs
    /// and TexelLinkedGiCutter.Faces.cs.
    /// </summary>
    public static partial class TexelLinkedGiCutter {
        const string ContainerName = "Cut At Rooms";
        const string OutsideName = "Outside";
        const string CutMenu = "GameObject/Texel Linked GI/Cut At Rooms";
        const string RestoreMenu = "GameObject/Texel Linked GI/Restore Uncut Surface";

        // What a renderer has when its scene is saved.
        struct Saved {
            public Mesh Mesh;
            public Material[] Materials;
        }

        /// <summary>
        /// Cuts the surfaces, as one Undo step, and returns what became of each, a line apiece. One already cut is cut anew, its pieces
        /// keeping their materials. The volume has to be baked again after it.
        /// </summary>
        public static string Cut(IEnumerable<MeshRenderer> surfaces) {
            if (EditorApplication.isPlayingOrWillChangePlaymode) {
                return "Surfaces cannot be cut in Play mode.";
            }
            MeshRenderer[] originals = surfaces.Where(r => r != null).Select(OriginalOf).Distinct().ToArray();
            var report = new List<string>();
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Cut At Rooms");
            foreach (IGrouping<Scene, MeshRenderer> scene in originals.GroupBy(r => r.gameObject.scene)) {
                if (!scene.Key.IsValid() || PrefabStageUtility.GetPrefabStage(scene.First().gameObject) != null) {
                    report.Add("A prefab's surfaces are cut where it stands in a scene.");
                    continue;
                }
                TexelLinkedGiVolume[] volumes = Object.FindObjectsByType<TexelLinkedGiVolume>(FindObjectsInactive.Exclude)
                    .Where(v => v.gameObject.scene == scene.Key).ToArray();
                Dictionary<MeshRenderer, Saved> saved = ReadSaved(scene.Key, scene.Concat(scene.SelectMany(PiecesOf)), out bool covered);
                bool cut = false;
                foreach (MeshRenderer original in scene) {
                    TexelLinkedGiVolume volume = volumes.FirstOrDefault(v => v.Bounds.Intersects(original.bounds));
                    string refusal = volume == null ? "it lies in no Texel Linked GI Volume" : Refusal(original, saved[original]);
                    if (refusal != null) {
                        report.Add($"{original.name} was not cut: {refusal}.");
                        continue;
                    }
                    string[] names = CutOne(original, volume, saved);
                    cut |= names != null;
                    report.Add(names == null ? $"{original.name} was not cut: all of it belongs to one room, or to none."
                        : $"{original.name} was cut into {names.Length}: {string.Join(", ", names)}.");
                }
                if (cut && covered) {
                    // Those who show other materials look at the whole scene again once it has been saved.
                    SaveCopy(scene.Key, null);
                }
            }
            Undo.CollapseUndoOperations(group);
            return string.Join("\n", report);
        }

        /// <summary>Takes a cut back: removes its pieces and switches the surface itself on again.</summary>
        public static void Restore(TexelLinkedGiCut cut) {
            Undo.IncrementCurrentGroup();
            int group = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Restore Uncut Surface");
            if (cut.Original != null) {
                SetEnabled(cut.Original, true);
            }
            Undo.DestroyObjectImmediate(cut.gameObject);
            Undo.CollapseUndoOperations(group);
        }

        /// <summary>The cut a surface or one of its pieces has; null for none.</summary>
        internal static TexelLinkedGiCut CutOf(MeshRenderer renderer) {
            if (renderer.transform.parent != null && renderer.transform.parent.TryGetComponent(out TexelLinkedGiCut own)) {
                return own;
            }
            foreach (Transform child in renderer.transform) {
                // A duplicate's original is its own copy, as Unity follows references inside what it copies.
                if (child.TryGetComponent(out TexelLinkedGiCut cut) && cut.Original == renderer) {
                    return cut;
                }
            }
            return null;
        }

        static MeshRenderer OriginalOf(MeshRenderer renderer) {
            TexelLinkedGiCut cut = CutOf(renderer);
            return cut != null && cut.Original != null ? cut.Original : renderer;
        }

        static IEnumerable<MeshRenderer> PiecesOf(MeshRenderer original) {
            TexelLinkedGiCut cut = CutOf(original);
            return cut != null ? cut.GetComponentsInChildren<MeshRenderer>(true) : Enumerable.Empty<MeshRenderer>();
        }

        // Why a surface cannot be cut; null if it can.
        static string Refusal(MeshRenderer original, Saved saved) {
            if (!GameObjectUtility.AnyStaticEditorFlagsSet(original.gameObject, StaticEditorFlags.ContributeGI)) {
                return "it does not contribute to global illumination";
            }
            if (saved.Mesh == null) {
                return "it has no mesh";
            }
            if (!IsSaved(saved.Mesh) || saved.Materials.Any(m => m != null && !IsSaved(m))) {
                return "its mesh or a material is made by a script and not saved with the scene";
            }
            if (Mathf.Abs(original.transform.localToWorldMatrix.determinant) < 1e-12f) {
                return "its scale is zero";
            }
            LODGroup lods = original.GetComponentInParent<LODGroup>();
            if (lods != null && lods.GetLODs().Any(l => l.renderers.Contains(original))) {
                return "an LOD Group switches it";
            }
            return null;
        }

        // Unity's own meshes and materials are flagged as unsaved, but are assets.
        static bool IsSaved(Object asset) => EditorUtility.IsPersistent(asset) || (asset.hideFlags & HideFlags.DontSaveInEditor) == 0;

        // The meshes and materials the renderers are saved with. Another package may cover them meanwhile with others, generated or
        // copied, which a piece must never take over. Those packages put the saved ones back while the scene is saved: so a copy
        // of the scene is saved, and they are read in the middle of it.
        static Dictionary<MeshRenderer, Saved> ReadSaved(Scene scene, IEnumerable<MeshRenderer> renderers, out bool covered) {
            MeshRenderer[] all = renderers.Distinct().ToArray();
            Dictionary<MeshRenderer, Saved> Read() => all.ToDictionary(r => r, r => new Saved {
                Mesh = r.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null, Materials = r.sharedMaterials,
            });
            Dictionary<MeshRenderer, Saved> saved = Read();
            covered = saved.Values.Any(s => (s.Mesh != null && !IsSaved(s.Mesh)) || s.Materials.Any(m => m != null && !IsSaved(m)));
            if (covered) {
                SaveCopy(scene, () => saved = Read());
            }
            return saved;
        }

        static void SaveCopy(Scene scene, Action whileSaving) {
            string path = $"Temp/TexelLinkedGiCut-{Guid.NewGuid():N}.unity";
            bool dirty = scene.isDirty;
            // Added last, so called after the others' have put the originals back.
            EditorSceneManager.SceneSavingCallback saving = (saved, _) => {
                if (saved == scene) {
                    whileSaving?.Invoke();
                }
            };
            EditorSceneManager.sceneSaving += saving;
            try {
                if (!EditorSceneManager.SaveScene(scene, path, true)) {
                    throw new InvalidOperationException($"A copy of the scene {scene.name} could not be saved to {path}.");
                }
            } finally {
                EditorSceneManager.sceneSaving -= saving;
                System.IO.File.Delete(path);
                if (dirty && !scene.isDirty) {
                    EditorSceneManager.MarkSceneDirty(scene);
                }
            }
        }

        // Recorded at once: what another package shows on the renderer later is no part of this step.
        static void SetEnabled(MeshRenderer renderer, bool enabled) {
            Undo.RecordObject(renderer, "Cut At Rooms");
            renderer.enabled = enabled;
            PrefabUtility.RecordPrefabInstancePropertyModifications(renderer);
            Undo.FlushUndoRecordObjects();
        }

        // Cuts one surface and puts its pieces below it. Returns their names, or null where there is nothing to cut.
        static string[] CutOne(MeshRenderer original, TexelLinkedGiVolume volume, Dictionary<MeshRenderer, Saved> saved) {
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(volume);
            // Relative to the volume, so that a room kilometres from the origin is cut as exactly.
            Vector3 origin = volume.transform.position;
            Matrix4x4 toVolume = Matrix4x4.Translate(-origin) * original.transform.localToWorldMatrix;
            Mesh mesh = saved[original].Mesh;
            Material[] materials = saved[original].Materials;
            List<Polygon> polygons = Split(mesh, toVolume, Regions(layout, origin), layout.Exterior, out Points points);
            int[] rooms = polygons.Select(p => p.Room).Distinct().OrderBy(r => r).ToArray();
            // The underside of something standing on a floor looks out of the room, but is no reason to cut it.
            if (rooms.Length < 2 || TexelLinkedGiBaker.InOneRoom(polygons.SelectMany(p => p.Corners).Select(c => c.Position), layout, origin)) {
                return null;
            }

            List<Face> faces = Join(polygons, points, mesh, toVolume);

            // By name, as rooms are renumbered when another is added.
            var kept = new Dictionary<string, Material[]>();
            TexelLinkedGiCut earlier = CutOf(original);
            if (earlier != null) {
                foreach (MeshRenderer piece in earlier.GetComponentsInChildren<MeshRenderer>(true)) {
                    kept[piece.name] = saved[piece].Materials;
                }
                Undo.DestroyObjectImmediate(earlier.gameObject);
            }

            GameObject container = Child(original.transform, ContainerName, original.gameObject);
            container.AddComponent<TexelLinkedGiCut>().Original = original;
            var names = new List<string>();
            foreach (int room in rooms) {
                string name = ObjectNames.GetUniqueName(names.ToArray(), room == layout.Exterior ? OutsideName : layout.RoomNames[room]);
                names.Add(name);
                float texelSize = TexelLinkedGiBaker.TexelSizeOf(volume, room == layout.Exterior, true, Area(polygons.Where(p => p.Room == room))) / Mathf.Max(original.scaleInLightmap, 0.01f);
                Mesh cut = Build(mesh, faces.Where(f => f.Room == room).ToList(), points, toVolume.inverse, texelSize, out int[] submeshes);
                cut.name = $"{original.name} {name}";
                // The mesh is the scene's own, so that Undo and Restore leave no file behind.
                Undo.RegisterCreatedObjectUndo(cut, "Cut At Rooms");
                GameObject piece = Child(container.transform, name, original.gameObject);
                piece.AddComponent<MeshFilter>().sharedMesh = cut;
                var renderer = piece.AddComponent<MeshRenderer>();
                EditorUtility.CopySerialized(original, renderer);
                Material[] its = submeshes.Select(s => materials.Length == 0 ? null : materials[Mathf.Min(s, materials.Length - 1)]).ToArray();
                renderer.sharedMaterials = kept.TryGetValue(name, out Material[] earlierOnes) && earlierOnes.Length == its.Length ? earlierOnes : its;
                renderer.enabled = true;
            }
            Undo.RegisterCreatedObjectUndo(container, "Cut At Rooms");
            SetEnabled(original, false);
            return names.ToArray();
        }

        static GameObject Child(Transform parent, string name, GameObject like) {
            var go = new GameObject(name) { layer = like.layer, tag = like.tag };
            go.transform.SetParent(parent, false);
            GameObjectUtility.SetStaticEditorFlags(go, GameObjectUtility.GetStaticEditorFlags(like));
            return go;
        }

        static MeshRenderer[] Selected() => Selection.gameObjects
            .Select(go => go.TryGetComponent(out TexelLinkedGiCut cut) ? cut.Original : go.GetComponent<MeshRenderer>())
            .Where(r => r != null).ToArray();

        [MenuItem(CutMenu, true)]
        static bool CanCut() => !EditorApplication.isPlaying && Selected().Length > 0;

        [MenuItem(CutMenu, false, 30)]
        static void CutSelected(MenuCommand command) {
            if (IsFirst(command)) {
                Debug.Log(Cut(Selected()));
            }
        }

        [MenuItem(RestoreMenu, true)]
        static bool CanRestore() => !EditorApplication.isPlaying && Selected().Any(r => CutOf(r) != null);

        [MenuItem(RestoreMenu, false, 31)]
        static void RestoreSelected(MenuCommand command) {
            if (IsFirst(command)) {
                foreach (TexelLinkedGiCut cut in Selected().Select(CutOf).Where(c => c != null).Distinct().ToArray()) {
                    Restore(cut);
                }
            }
        }

        // The Hierarchy's context menu calls an item once per selected object, each as the context.
        static bool IsFirst(MenuCommand command) =>
            command.context == null || Selection.gameObjects.Length < 2 || command.context == Selection.gameObjects[0];
    }

    /// <summary>The pieces' container: Cut Again after a wall has moved, and Restore.</summary>
    [CustomEditor(typeof(TexelLinkedGiCut))]
    sealed class TexelLinkedGiCutEditor : UnityEditor.Editor {
        public override void OnInspectorGUI() {
            var cut = (TexelLinkedGiCut)target;
            EditorGUILayout.HelpBox("The pieces of " + (cut.Original != null ? cut.Original.name : "a surface that is gone") +
                ", one per room. Its own renderer is off meanwhile. Bake again after cutting or restoring.", MessageType.None);
            using (new EditorGUI.DisabledScope(cut.Original == null || EditorApplication.isPlaying)) {
                if (GUILayout.Button(new GUIContent("Cut Again", "After a room, wall or opening has moved. The pieces keep their materials."))) {
                    Debug.Log(TexelLinkedGiCutter.Cut(new[] { cut.Original }));
                    GUIUtility.ExitGUI();
                }
                if (GUILayout.Button(new GUIContent("Restore Uncut Surface", "Removes the pieces and switches the surface itself on again."))) {
                    TexelLinkedGiCutter.Restore(cut);
                    GUIUtility.ExitGUI();
                }
            }
        }
    }
}
