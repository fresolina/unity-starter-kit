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
            foreach (var cut in data.RenderMeshes) {
                int i = cut.Receiver;
                var mesh = cut.Create(data.ReceiverUv[i], preview ? HideFlags.DontSave : HideFlags.None);
                mesh.name = $"{volume.Receivers[i].name} (room charts)";
                if (preview) mesh.UploadMeshData(true);
                result[i] = mesh;
            }
            return result;
        }

        static Mesh[] Preview(BakedGiVolume volume, BakedGiBake bake) {
            try {
                RequireGeometry(volume, bake);
                return Create(volume, bake, PreviewData(volume, bake), true);
            } catch (InvalidDataException e) {
                Debug.LogWarning($"{volume.name}: {e.Message}", volume);
                return new Mesh[bake.ReceiverUv.Length];
            }
        }

        // A disposable subset of the geometry file. Reloading a scene need not decode the tracing hierarchy.
        // Player builds always use the tracked geometry directly, including on clean build machines.
        static BakedGiData PreviewData(BakedGiVolume volume, BakedGiBake bake) {
            const string dir = "Library/BakedGI";
            string path = $"{dir}/{bake.BuildHash:x16}.cut1";
            try {
                if (File.Exists(path)) {
                    using var reader = new BinaryReader(File.OpenRead(path));
                    var uv = new Vector2[bake.ReceiverUv.Length][];
                    for (int i = 0; i < uv.Length; i++) {
                        if (bake.ReceiverUv[i].Length != 0) continue;
                        int n = reader.ReadInt32();
                        if (n <= 0 || n * 8L > reader.BaseStream.Length - reader.BaseStream.Position)
                            throw new InvalidDataException("Invalid cached UV count.");
                        uv[i] = BakedGiBake.ReadArray<Vector2>(reader, n);
                    }
                    if (reader.ReadUInt32() != BakedGiRenderMesh.Tag) throw new InvalidDataException("Invalid cached topology.");
                    return new BakedGiData { ReceiverUv = uv, RenderMeshes = BakedGiRenderMesh.Read(reader, uv) };
                }
            } catch (Exception e) when (e is IOException || e is InvalidDataException) {
                Debug.LogWarning($"Rebuilding the Baked GI preview cache at {path}. {e.Message}", volume);
            }
            var data = BakedGiBuilder.BuiltData(volume);
            Directory.CreateDirectory(dir);
            using var writer = new BinaryWriter(File.Create(path));
            for (int i = 0; i < bake.ReceiverUv.Length; i++) {
                if (bake.ReceiverUv[i].Length != 0) continue;
                writer.Write(data.ReceiverUv[i].Length);
                BakedGiBake.WriteArray(writer, data.ReceiverUv[i]);
            }
            BakedGiRenderMesh.Write(writer, data.RenderMeshes);
            return data;
        }
    }
}
