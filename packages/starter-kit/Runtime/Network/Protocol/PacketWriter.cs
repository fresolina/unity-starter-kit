using System;

namespace Acurati.StarterKit {
    /// <summary>
    /// Writes little-endian values one after another into a buffer, which must be large enough.
    /// The protocol's length-prefixed bytes are <see cref="Bytes"/>.
    /// </summary>
    public ref struct PacketWriter {
        readonly Span<byte> _out;

        /// <summary>Bytes written so far. Setting it cuts the packet back.</summary>
        public int Length;

        public PacketWriter(Span<byte> buffer) {
            _out = buffer;
            Length = 0;
        }

        public void U8(byte value) => _out[Length++] = value;

        public void Flag(bool value) => U8(value ? (byte)1 : (byte)0);

        public void U16(ushort value) {
            _out[Length++] = (byte)value;
            _out[Length++] = (byte)(value >> 8);
        }

        public void U32(uint value) {
            _out[Length++] = (byte)value;
            _out[Length++] = (byte)(value >> 8);
            _out[Length++] = (byte)(value >> 16);
            _out[Length++] = (byte)(value >> 24);
        }

        /// <summary>Writes a u16 at an earlier position, without moving on.</summary>
        public void U16At(int at, ushort value) {
            _out[at] = (byte)value;
            _out[at + 1] = (byte)(value >> 8);
        }

        /// <summary>Writes a u32 at an earlier position, without moving on.</summary>
        public void U32At(int at, uint value) {
            _out[at] = (byte)value;
            _out[at + 1] = (byte)(value >> 8);
            _out[at + 2] = (byte)(value >> 16);
            _out[at + 3] = (byte)(value >> 24);
        }

        public void Raw(ReadOnlySpan<byte> bytes) {
            bytes.CopyTo(_out.Slice(Length));
            Length += bytes.Length;
        }

        /// <summary>
        /// A length byte and the bytes, at most <paramref name="most"/> of them and never more
        /// than 255 (Rust's <c>put_bytes</c>): longer input is cut.
        /// </summary>
        public void Bytes(ReadOnlySpan<byte> bytes, int most) {
            int length = Math.Min(Math.Min(bytes.Length, most), byte.MaxValue);
            U8((byte)length);
            Raw(bytes.Slice(0, length));
        }

        /// <summary>Zeros up to a total length of <paramref name="size"/>; nothing if already that long.</summary>
        public void PadTo(int size) {
            if (size <= Length) return;
            _out.Slice(Length, size - Length).Clear();
            Length = size;
        }

        /// <summary><paramref name="count"/> zero bytes.</summary>
        public void Zeros(int count) => PadTo(Length + count);
    }
}
