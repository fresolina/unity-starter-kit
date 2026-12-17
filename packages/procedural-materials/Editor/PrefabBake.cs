using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Acurati.ProceduralMaterials.Editor {
    /// <summary>
    /// Stores fitted meshes with the prefabs whose Procedural Surfaces have <b>Fit In Prefab</b> on: as such a prefab is
    /// imported, and again before Play mode and builds, since its models and surface types may have changed. The meshes
    /// are in an asset beside the prefab; the prefabs are found again by a label.
    /// </summary>
    [InitializeOnLoad]
    static class PrefabBake {
        internal const string Label = "ProceduralSurfaceFit";

        static PrefabBake() => EditorApplication.playModeStateChanged += state => {
            if (state == PlayModeStateChange.ExitingEditMode) {
                UpdateAll();
            }
        };

        class BeforeBuild : IPreprocessBuildWithReport {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report) => UpdateAll();
        }

        static void UpdateAll() {
            foreach (string guid in AssetDatabase.FindAssets("l:" + Label + " t:Prefab")) {
                Update(AssetDatabase.GUIDToAssetPath(guid));
            }
        }

        /// <summary>Brings a prefab's stored fit up to date. True if the prefab or its meshes had to be written.</summary>
        internal static bool Update(string path) {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(path);
            if (prefab == null) {
                return false;
            }
            ProceduralSurface[] surfaces = prefab.GetComponentsInChildren<ProceduralSurface>(true);
            bool wanted = surfaces.Any(s => s.FitInPrefab);
            SetLabel(prefab, wanted);
            if (!wanted && surfaces.All(s => s.StoredFit.Pieces.Count == 0)) {
                return false;
            }
            GameObject root = PrefabUtility.LoadPrefabContents(path);
            try {
                surfaces = root.GetComponentsInChildren<ProceduralSurface>(true);
                var meshes = new FittedMeshes(HideFlags.None);
                var fits = new List<ProceduralSurface.PrefabFit>();
                foreach (ProceduralSurface surface in surfaces) {
                    // The contents were fitted as they were loaded, which is not to be saved.
                    surface.Suspend();
                }
                foreach (ProceduralSurface surface in surfaces) {
                    fits.Add(surface.FitInPrefab && surface.isActiveAndEnabled
                        ? surface.MakePrefabFit(meshes) : new ProceduralSurface.PrefabFit());
                }
                bool written = StoreMeshes(path, surfaces, fits);
                bool changed = false;
                for (int i = 0; i < surfaces.Length; i++) {
                    changed |= surfaces[i].Store(fits[i]);
                }
                if (changed) {
                    PrefabUtility.SaveAsPrefabAsset(root, path);
                }
                return changed || written;
            } finally {
                PrefabUtility.UnloadPrefabContents(root);
            }
        }

        // Puts the fits' meshes into the prefab's asset, and makes the fits refer to those. Meshes already there are
        // written over rather than replaced, so that what refers to them still does.
        static bool StoreMeshes(string path, ProceduralSurface[] surfaces, List<ProceduralSurface.PrefabFit> fits) {
            string guid = AssetDatabase.AssetPathToGUID(path);
            SurfaceFitAsset asset = surfaces.SelectMany(s => s.StoredFit.Pieces)
                .Where(p => p.Fitted != null)
                .Select(p => AssetDatabase.LoadAssetAtPath<SurfaceFitAsset>(AssetDatabase.GetAssetPath(p.Fitted)))
                .FirstOrDefault(a => a != null && a.Prefab == guid);
            List<Mesh> made = fits.SelectMany(f => f.Pieces).Select(p => p.Fitted).Distinct().ToList();
            if (made.Count == 0) {
                return asset != null && AssetDatabase.DeleteAsset(AssetDatabase.GetAssetPath(asset));
            }
            bool written = false;
            if (asset == null) {
                asset = ScriptableObject.CreateInstance<SurfaceFitAsset>();
                asset.Prefab = guid;
                string beside = Path.Combine(Path.GetDirectoryName(path), Path.GetFileNameWithoutExtension(path) + " Fit.asset");
                AssetDatabase.CreateAsset(asset, AssetDatabase.GenerateUniqueAssetPath(beside.Replace('\\', '/')));
                written = true;
            }
            var stored = new Dictionary<Mesh, Mesh>();
            for (int i = 0; i < made.Count; i++) {
                Mesh mesh = made[i];
                if (i < asset.Meshes.Count && asset.Meshes[i] != null) {
                    Mesh old = asset.Meshes[i];
                    if (FittedMeshes.Contents(old) != FittedMeshes.Contents(mesh)) {
                        EditorUtility.CopySerialized(mesh, old);
                        written = true;
                    }
                    stored.Add(mesh, old);
                    Object.DestroyImmediate(mesh);
                } else {
                    AssetDatabase.AddObjectToAsset(mesh, asset);
                    if (i < asset.Meshes.Count) {
                        asset.Meshes[i] = mesh;
                    } else {
                        asset.Meshes.Add(mesh);
                    }
                    stored.Add(mesh, mesh);
                    written = true;
                }
            }
            while (asset.Meshes.Count > made.Count) {
                Mesh extra = asset.Meshes[asset.Meshes.Count - 1];
                asset.Meshes.RemoveAt(asset.Meshes.Count - 1);
                if (extra != null) {
                    Object.DestroyImmediate(extra, true);
                }
                written = true;
            }
            foreach (ProceduralSurface.PrefabPiece piece in fits.SelectMany(f => f.Pieces)) {
                // By reference: the meshes made have been destroyed, where one stored before took their place.
                piece.Fitted = stored[piece.Fitted];
            }
            if (written) {
                EditorUtility.SetDirty(asset);
                AssetDatabase.SaveAssetIfDirty(asset);
            }
            return written;
        }

        static void SetLabel(GameObject prefab, bool wanted) {
            string[] labels = AssetDatabase.GetLabels(prefab);
            if (labels.Contains(Label) != wanted) {
                AssetDatabase.SetLabels(prefab,
                    wanted ? labels.Append(Label).ToArray() : labels.Where(l => l != Label).ToArray());
            }
        }
    }
}
