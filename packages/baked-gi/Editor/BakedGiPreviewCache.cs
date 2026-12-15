using System;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Acurati.BakedGi.Editor {
    // The Inspector and loaded volume can share immutable CPU data. Never retain a renderer or a GPU object here.
    // Keep the last immutable bake and geometry hash through no-domain-reload Play transitions.
    // Last.Get still checks the imported asset revision on every use.
    [InitializeOnLoad, Unity.Scripting.LifecycleManagement.NoAutoStaticsCleanup]
    static class BakedGiPreviewCache {
        // Keep only the last entry of each kind. An open volume owns its live bake independently.
        sealed class Last<T> {
            TextAsset _asset;
            Hash128 _revision;
            T _value;

            public T Get(TextAsset asset, Func<byte[], T> decode) {
                var revision = BakedGiVolume.PreviewRevision(asset);
                if (asset != _asset || revision != _revision) {
                    _value = decode(asset.bytes);
                    _asset = asset;
                    _revision = revision;
                }
                return _value;
            }

            public void Clear() {
                _asset = null;
                _value = default;
            }
        }

        static readonly Last<BakedGiBake> s_bake = new();
        static readonly Last<BakedGiData> s_geometry = new();
        static readonly Last<ulong> s_hash = new();

        static BakedGiPreviewCache() {
            BakedGiVolume.ReadPreview = Read;
            BakedGiVolume.GeometryHash = DataHash;
            // Both EditorApplication play flags can already be false while Unity is restoring
            // the scene backup. Use the transition events to distinguish that from closing it.
            bool transitioning = false;
            EditorSceneManager.sceneClosed += scene => {
                if (!transitioning && !EditorSceneManager.IsPreviewScene(scene)) Clear();
            };
            // The tracing hierarchy is only needed for editing and baking.
            EditorApplication.playModeStateChanged += state => {
                transitioning = state == PlayModeStateChange.ExitingEditMode || state == PlayModeStateChange.ExitingPlayMode;
                if (state == PlayModeStateChange.ExitingEditMode) s_geometry.Clear();
            };
        }

        internal static BakedGiBake Read(TextAsset asset) => s_bake.Get(asset, BakedGiBake.FromBytes);
        internal static BakedGiData Geometry(TextAsset asset) => s_geometry.Get(asset, BakedGiData.FromBytes);
        internal static ulong DataHash(TextAsset asset) => s_hash.Get(asset, BakedGiBake.Hash);

        static void Clear() {
            s_bake.Clear();
            s_geometry.Clear();
            s_hash.Clear();
        }

        // One replaceable entry per geometry asset. Only the cut topology and its atlas UVs
        // need separate storage. Ordinary UVs are already available from the lighting bake.
        const uint Version = 1;
        internal static string PathFor(TextAsset geometry) =>
            $"Library/BakedGI/{AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(geometry))}.preview";

        internal static BakedGiData Cuts(BakedGiVolume volume, BakedGiBake bake) {
            string path = PathFor(volume.BuiltData);
            try {
                if (File.Exists(path)) {
                    var data = Decode(File.ReadAllBytes(path), bake);
                    if (data != null) return data;
                }
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is InvalidDataException) {
                Debug.LogWarning($"Rebuilding the Baked GI preview at {path}. {e.Message}", volume);
            }
            var built = Geometry(volume.BuiltData);
            try {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(path, Encode(built, bake));
            } catch (Exception e) when (e is IOException || e is UnauthorizedAccessException) {
                Debug.LogWarning($"Baked GI is using an in-memory preview. Cannot write {path}. {e.Message}", volume);
            }
            return built;
        }

        internal static byte[] Encode(BakedGiData data, BakedGiBake bake) {
            using var stream = new MemoryStream();
            using var writer = new BinaryWriter(stream);
            writer.Write(Version);
            writer.Write(bake.BuildHash);
            writer.Write(bake.ReceiverUv.Length);
            for (int i = 0; i < bake.ReceiverUv.Length; i++) {
                if (bake.ReceiverUv[i].Length != 0) continue;
                writer.Write(i);
                writer.Write(data.ReceiverUv[i].Length);
                BakedGiBake.WriteArray(writer, data.ReceiverUv[i]);
            }
            BakedGiRenderMesh.Write(writer, data.RenderMeshes);
            writer.Write(BakedGiBake.Hash(stream.GetBuffer().AsSpan(0, (int)stream.Length)));
            return stream.ToArray();
        }

        internal static BakedGiData Decode(byte[] bytes, BakedGiBake bake) {
            using var stream = new MemoryStream(bytes);
            using var reader = new BinaryReader(stream);
            if (reader.ReadUInt32() != Version || reader.ReadUInt64() != bake.BuildHash ||
                reader.ReadInt32() != bake.ReceiverUv.Length) return null;
            int length = bytes.Length - sizeof(ulong);
            if (BitConverter.ToUInt64(bytes, length) != BakedGiBake.Hash(bytes.AsSpan(0, length)))
                throw new InvalidDataException("Preview checksum failed.");
            var uv = new Vector2[bake.ReceiverUv.Length][];
            for (int i = 0; i < uv.Length; i++) {
                if (bake.ReceiverUv[i].Length != 0) continue;
                if (reader.ReadInt32() != i) return null;
                int n = reader.ReadInt32();
                if (n <= 0 || n * 8L > length - stream.Position) throw new InvalidDataException("Invalid cached UV count.");
                uv[i] = BakedGiBake.ReadArray<Vector2>(reader, n);
            }
            if (reader.ReadUInt32() != BakedGiRenderMesh.Tag) throw new InvalidDataException("Invalid cached topology.");
            var meshes = BakedGiRenderMesh.Read(reader, uv);
            if (stream.Position != length) throw new InvalidDataException("Invalid cached mesh length.");
            return new BakedGiData { ReceiverUv = uv, RenderMeshes = meshes };
        }
    }
}
