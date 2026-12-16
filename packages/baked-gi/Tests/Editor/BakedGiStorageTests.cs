using System;
using System.IO;
using NUnit.Framework;

namespace Acurati.BakedGi.Tests.Editor {
    public class BakedGiStorageTests {
        // A real bake of the Rooms sample as written before the container, or whatever it holds now.
        static byte[] Sample() {
            byte[] file = File.ReadAllBytes(Path.GetFullPath(
                "Packages/com.acurati.baked-gi/Samples~/Rooms/Rooms/Baked GI Volume Bake.bakedgi.bytes"));
            return BakedGiBake.FromBytes(file).ToBytes();
        }

        [Test]
        public void APackedBakeReadsBackByteForByte() {
            byte[] data = Sample();
            byte[] packed = BakedGiBake.Pack(data);
            Assert.That(packed.Length, Is.LessThan(data.Length / 2));
            CollectionAssert.AreEqual(data, BakedGiBake.FromBytes(packed).ToBytes());
            // The data without the container still reads.
            CollectionAssert.AreEqual(data, BakedGiBake.FromBytes(data).ToBytes());
        }

        [Test]
        public void ADamagedBakeIsRefused() {
            byte[] data = Sample();
            byte[] packed = BakedGiBake.Pack(data);
            void Refused(byte[] bytes, string what) =>
                Assert.Throws<InvalidDataException>(() => BakedGiBake.FromBytes(bytes), what);
            byte[] Copy(byte[] source, int length) {
                var copy = new byte[length];
                Array.Copy(source, copy, Math.Min(length, source.Length));
                return copy;
            }
            byte[] With(int at, int value) {
                byte[] copy = Copy(packed, packed.Length);
                BitConverter.TryWriteBytes(copy.AsSpan(at), value);
                return copy;
            }
            foreach (int length in new[] { 0, 3, 4, 19, 20, packed.Length / 2, packed.Length - 1 }) {
                Refused(Copy(packed, length), $"cut to {length}");
            }
            foreach (int length in new[] { data.Length / 2, data.Length - 1 }) {
                Refused(Copy(data, length), $"data cut to {length}");
            }
            Refused(Copy(packed, packed.Length + 1), "a byte too many");
            Refused(With(4, 2), "a later container");
            Refused(With(8, 9), "an unknown codec");
            Refused(With(12, int.MaxValue), "a length past what deflate can give");
            Refused(With(12, data.Length - 1), "a length too short");
            Refused(With(12, data.Length + 1), "a length too long");
        }
    }
}
