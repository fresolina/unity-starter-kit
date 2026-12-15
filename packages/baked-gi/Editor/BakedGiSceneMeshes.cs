using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Acurati.BakedGi.Editor {
    [InitializeOnLoad]
    sealed class BakedGiSceneMeshes : IProcessSceneWithReport {
        static BakedGiSceneMeshes() => BakedGiVolume.PreviewMeshes = Preview;

        // After scene mesh fitting (order 0). Edit and Play mode use temporary previews instead.
        public int callbackOrder => 100;

        public void OnProcessScene(Scene scene, BuildReport report) {
            if (report == null && !BuildPipeline.isBuildingPlayer) return;
            foreach (var root in scene.GetRootGameObjects()) {
                foreach (var volume in root.GetComponentsInChildren<BakedGiVolume>(true)) {
                    if (volume.Bake == null) continue;
                    try {
                        var bake = BakedGiBaker.Read(volume.Bake);
                        if (!bake.HasSceneMeshes) continue;
                        RequireGeometry(volume, bake);
                        Install(volume, bake, BakedGiBuilder.BuiltData(volume));
                    } catch (InvalidDataException e) {
                        throw new BuildFailedException($"{scene.path}, {volume.name}: {e.Message}");
                    }
                }
            }
        }

        static void RequireGeometry(BakedGiVolume volume, BakedGiBake bake) {
            if (volume.BuiltData == null || BakedGiBaker.DataHash(volume.BuiltData) != bake.BuildHash ||
                volume.Receivers.Count != bake.ReceiverUv.Length)
                throw new InvalidDataException("Cut meshes need the matching geometry. Build Geometry and Bake again.");
        }

        internal static void Install(BakedGiVolume volume, BakedGiBake bake, BakedGiData data) {
            var meshes = Create(volume, bake, data, false);
            for (int i = 0; i < meshes.Length; i++) {
                if (meshes[i] == null) continue;
                var receiver = volume.Receivers[i];
                receiver.additionalVertexStreams = null;
                receiver.GetComponent<MeshFilter>().sharedMesh = meshes[i];
            }
        }

        static Mesh[] Create(BakedGiVolume volume, BakedGiBake bake, BakedGiData data, bool preview) {
            var result = new Mesh[bake.ReceiverUv.Length];
            if (data.RenderMeshes.Length != bake.ReceiverUv.Count(uv => uv.Length == 0))
                throw new InvalidDataException("The cut mesh list changed. Bake again.");
            foreach (var cut in data.RenderMeshes) {
                var renderer = volume.Receivers[cut.Receiver];
                if (bake.ReceiverUv[cut.Receiver].Length != 0 || renderer == null ||
                    !renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null ||
                    filter.sharedMesh.vertexCount != cut.SourceCount || renderer.isPartOfStaticBatch)
                    throw new InvalidDataException($"Cut receiver {cut.Receiver} changed. Build Geometry and Bake again.");
            }
            try {
                foreach (var cut in data.RenderMeshes) {
                    int i = cut.Receiver;
                    var mesh = result[i] = cut.Create(data.ReceiverUv[i], preview ? HideFlags.HideAndDontSave : HideFlags.None);
                    mesh.name = $"{volume.Receivers[i].name} (room charts)";
                    if (preview) mesh.UploadMeshData(true);
                }
            } catch {
                foreach (var mesh in result)
                    if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                throw;
            }
            return result;
        }

        static Mesh[] Preview(BakedGiVolume volume, BakedGiBake bake) {
            RequireGeometry(volume, bake);
            return Create(volume, bake, BakedGiPreviewCache.Cuts(volume, bake), true);
        }
    }
}
