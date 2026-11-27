using System;
using System.IO;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi {
    /// <summary>
    /// Baked light (docs/design.md, Baked lights): the converged layers of a volume's static lights and of its sky and
    /// emission, as the runtime holds them, so a volume starts with them solved. Per layer, what it was baked for (the
    /// sky as the ambient probe held it, or a light's placement), and its light: per record the incoming light, per texel
    /// the direct light, per probe its SH. Tied to the built data it was baked on by a hash of it. Written by the Editor
    /// into a <c>.tracedgi.bytes</c> asset next to the built data, little-endian.
    /// </summary>
    sealed class TracedGiBake {
        const uint Magic = 0x4B424754; // "TGBK"
        const int Version = 1;

        public sealed class Layer {
            /// <summary>The sky and emission's layer (0); otherwise a light's, <see cref="LightIndex"/> into the volume's baked lights.</summary>
            public bool Sky;
            public int LightIndex;
            /// <summary>A light's placement when it was baked; a light placed otherwise since is not loaded.</summary>
            public TracedGiLights.Placement Placement;
            /// <summary>The ambient probe the sky's layer was baked with, 27 values (colour * 9 + coefficient).</summary>
            public float[] SkyProbe = Array.Empty<float>();
            /// <summary>Per record, its incoming light.</summary>
            public Vector3[] Incoming = Array.Empty<Vector3>();
            /// <summary>Per texel, its direct light at unit strength.</summary>
            public float[] Direct = Array.Empty<float>();
            /// <summary>Per probe, three: SH L1 (xyz) and L0 (w) per colour.</summary>
            public Vector4[] ProbeSH = Array.Empty<Vector4>();
        }

        public ulong DataHash;
        public int RecordCount;
        public int TexelCount;
        public int ProbeCount;
        public Layer[] Layers = Array.Empty<Layer>();

        /// <summary>FNV-1a over built data: a bake belongs to the data it was baked on.</summary>
        public static ulong Hash(byte[] bytes) {
            ulong hash = 14695981039346656037ul;
            foreach (byte b in bytes) {
                hash = (hash ^ b) * 1099511628211ul;
            }
            return hash;
        }

        public static float[] ProbeValues(SphericalHarmonicsL2 probe) {
            var values = new float[27];
            for (int c = 0; c < 3; c++) {
                for (int k = 0; k < 9; k++) {
                    values[c * 9 + k] = probe[c, k];
                }
            }
            return values;
        }

        /// <summary>Whether the ambient probe is still the one a sky layer was baked with, within a thousandth of its largest value.</summary>
        public static bool SameProbe(float[] baked, SphericalHarmonicsL2 probe) {
            float[] now = ProbeValues(probe);
            if (baked.Length != now.Length) {
                return false;
            }
            float largest = 1e-6f, difference = 0f;
            for (int i = 0; i < now.Length; i++) {
                largest = Mathf.Max(largest, Mathf.Abs(baked[i]), Mathf.Abs(now[i]));
                difference = Mathf.Max(difference, Mathf.Abs(baked[i] - now[i]));
            }
            return difference <= largest * 1e-3f;
        }

        public byte[] ToBytes() {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(DataHash);
                writer.Write(RecordCount);
                writer.Write(TexelCount);
                writer.Write(ProbeCount);
                writer.Write(Layers.Length);
                foreach (Layer layer in Layers) {
                    writer.Write(layer.Sky);
                    writer.Write(layer.LightIndex);
                    TracedGiLights.Placement p = layer.Placement;
                    writer.Write((int)p.Type);
                    Write(writer, p.Position);
                    Write(writer, p.Forward);
                    writer.Write(p.Range);
                    writer.Write(p.SpotAngle);
                    writer.Write(p.InnerSpotAngle);
                    writer.Write(layer.SkyProbe.Length);
                    foreach (float value in layer.SkyProbe) {
                        writer.Write(value);
                    }
                    foreach (Vector3 value in layer.Incoming) {
                        Write(writer, value);
                    }
                    foreach (float value in layer.Direct) {
                        writer.Write(value);
                    }
                    foreach (Vector4 value in layer.ProbeSH) {
                        Write(writer, value);
                    }
                }
            }
            return stream.ToArray();
        }

        /// <summary>Reads a bake written by <see cref="ToBytes"/>; throws <see cref="InvalidDataException"/> if it is not one.</summary>
        public static TracedGiBake FromBytes(byte[] bytes) {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            try {
                if (reader.ReadUInt32() != Magic) {
                    throw new InvalidDataException("This is not baked traced GI light.");
                }
                int version = reader.ReadInt32();
                if (version != Version) {
                    throw new InvalidDataException($"The baked traced GI light is version {version}, this package reads {Version}: bake it again.");
                }
                var bake = new TracedGiBake {
                    DataHash = reader.ReadUInt64(),
                    RecordCount = reader.ReadInt32(),
                    TexelCount = reader.ReadInt32(),
                    ProbeCount = reader.ReadInt32(),
                };
                bake.Layers = new Layer[reader.ReadInt32()];
                for (int i = 0; i < bake.Layers.Length; i++) {
                    var layer = new Layer {
                        Sky = reader.ReadBoolean(),
                        LightIndex = reader.ReadInt32(),
                        Placement = new TracedGiLights.Placement {
                            Type = (LightType)reader.ReadInt32(),
                            Position = ReadVector3(reader),
                            Forward = ReadVector3(reader),
                            Range = reader.ReadSingle(),
                            SpotAngle = reader.ReadSingle(),
                            InnerSpotAngle = reader.ReadSingle(),
                        },
                    };
                    layer.SkyProbe = new float[reader.ReadInt32()];
                    for (int k = 0; k < layer.SkyProbe.Length; k++) {
                        layer.SkyProbe[k] = reader.ReadSingle();
                    }
                    layer.Incoming = new Vector3[bake.RecordCount];
                    for (int r = 0; r < bake.RecordCount; r++) {
                        layer.Incoming[r] = ReadVector3(reader);
                    }
                    layer.Direct = new float[bake.TexelCount];
                    for (int t = 0; t < bake.TexelCount; t++) {
                        layer.Direct[t] = reader.ReadSingle();
                    }
                    layer.ProbeSH = new Vector4[bake.ProbeCount * 3];
                    for (int s = 0; s < layer.ProbeSH.Length; s++) {
                        layer.ProbeSH[s] = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                    bake.Layers[i] = layer;
                }
                return bake;
            } catch (EndOfStreamException) {
                throw new InvalidDataException("The baked traced GI light ends early: bake it again.");
            }
        }

        static void Write(BinaryWriter writer, Vector3 value) {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        static void Write(BinaryWriter writer, Vector4 value) {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
            writer.Write(value.w);
        }

        static Vector3 ReadVector3(BinaryReader reader) => new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
    }
}
