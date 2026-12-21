using System;

namespace Acurati.StarterKit {
    /// <summary>
    /// Reads little-endian values one after another. A read past the end gives 0 (or an empty
    /// span) and sets <see cref="Failed"/>, which stays set: a decoder reads every field and checks
    /// <see cref="Failed"/> once, which is where the Rust decoder would have returned <c>None</c>.
    /// </summary>
    public ref struct PacketReader {
        readonly ReadOnlySpan<byte> _data;
        int _at;

        /// <summary>A read went past the end, or a value was out of its range.</summary>
        public bool Failed;

        public PacketReader(ReadOnlySpan<byte> data) {
            _data = data;
            _at = 0;
            Failed = false;
        }

        /// <summary>What has not been read yet.</summary>
        public ReadOnlySpan<byte> Remaining => _data.Slice(_at);

        /// <summary>The next <paramref name="count"/> bytes, pointing into the datagram.</summary>
        public ReadOnlySpan<byte> Take(int count) {
            if (Failed || count < 0 || _data.Length - _at < count) {
                Failed = true;
                return default;
            }
            ReadOnlySpan<byte> taken = _data.Slice(_at, count);
            _at += count;
            return taken;
        }

        public byte U8() {
            ReadOnlySpan<byte> b = Take(1);
            return Failed ? (byte)0 : b[0];
        }

        /// <summary>0 or 1; anything else fails.</summary>
        public bool Flag() {
            byte value = U8();
            if (value > 1) Failed = true;
            return value == 1;
        }

        public ushort U16() {
            ReadOnlySpan<byte> b = Take(2);
            return Failed ? (ushort)0 : (ushort)(b[0] | b[1] << 8);
        }

        public short I16() => (short)U16();

        public uint U32() {
            ReadOnlySpan<byte> b = Take(4);
            return Failed ? 0u : b[0] | (uint)b[1] << 8 | (uint)b[2] << 16 | (uint)b[3] << 24;
        }

        /// <summary>
        /// What <see cref="PacketWriter.Bytes"/> wrote (Rust's <c>read_bytes</c>). Fails when the
        /// datagram ends early or the length is over <paramref name="most"/>.
        /// </summary>
        public ReadOnlySpan<byte> Bytes(int most) {
            int length = U8();
            if (length > most) {
                Failed = true;
                return default;
            }
            return Take(length);
        }
    }
}
