using System;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.BakedGi.Editor {
    // Only receivers cut at a room boundary need topology in addition to the UV stream.
    sealed class BakedGiRenderMesh {
        internal const uint Tag = 0x31545543; // CUT1
        internal int Receiver, SourceCount;
        internal VertexAttributeDescriptor[] Attributes;
        internal float[] Vertices;
        internal int[][] Submeshes;

        internal Mesh Create(Vector2[] atlas, HideFlags flags = HideFlags.DontSave) {
            var mesh = new Mesh { name = "Baked GI room charts", hideFlags = flags,
                indexFormat = atlas.Length > 65535 ? IndexFormat.UInt32 : IndexFormat.UInt16 };
            mesh.SetVertexBufferParams(atlas.Length, Attributes);
            mesh.SetVertexBufferData(Vertices, 0, 0, Vertices.Length);
            mesh.uv2 = atlas;
            mesh.subMeshCount = Submeshes.Length;
            for (int i = 0; i < Submeshes.Length; i++) mesh.SetTriangles(Submeshes[i], i, false);
            mesh.RecalculateBounds();
            return mesh;
        }

        internal static void Write(BinaryWriter writer, BakedGiRenderMesh[] meshes) {
            writer.Write(Tag);
            writer.Write(meshes.Length);
            foreach (var mesh in meshes) {
                writer.Write(mesh.Receiver);
                writer.Write(mesh.SourceCount);
                writer.Write(mesh.Attributes.Length);
                foreach (var attribute in mesh.Attributes) {
                    writer.Write((int)attribute.attribute);
                    writer.Write(attribute.dimension);
                }
                BakedGiBake.WriteArray(writer, mesh.Vertices);
                writer.Write(mesh.Submeshes.Length);
                foreach (int[] indices in mesh.Submeshes) {
                    writer.Write(indices.Length);
                    BakedGiBake.WriteArray(writer, indices);
                }
            }
        }

        internal static BakedGiRenderMesh[] Read(BinaryReader reader, Vector2[][] uv) {
            int Count(int max) {
                int n = reader.ReadInt32();
                if (n < 0 || n > max) throw new InvalidDataException("Invalid Baked GI render mesh.");
                return n;
            }
            var meshes = new BakedGiRenderMesh[Count(uv.Length)];
            for (int i = 0; i < meshes.Length; i++) {
                var mesh = meshes[i] = new BakedGiRenderMesh { Receiver = Count(uv.Length - 1), SourceCount = Count(int.MaxValue) };
                mesh.Attributes = new VertexAttributeDescriptor[Count(12)];
                for (int a = 0; a < mesh.Attributes.Length; a++)
                    mesh.Attributes[a] = new VertexAttributeDescriptor((VertexAttribute)Count(11), VertexAttributeFormat.Float32, Count(4));
                int length = checked(uv[mesh.Receiver].Length * mesh.Attributes.Sum(a => a.dimension));
                mesh.Vertices = BakedGiBake.ReadArray<float>(reader, length);
                mesh.Submeshes = new int[Count(65535)][];
                for (int s = 0; s < mesh.Submeshes.Length; s++)
                    mesh.Submeshes[s] = BakedGiBake.ReadArray<int>(reader, Count((int)((reader.BaseStream.Length - reader.BaseStream.Position) / 4)));
            }
            return meshes;
        }
    }
}
