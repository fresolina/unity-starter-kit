using System;
using System.IO;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Decompresses deflate data (RFC 1951) as it is read, in C# alone. Web players use it: there
    /// <c>DeflateStream</c>, which calls native zlib, stops a release build with a WebAssembly trap. Baked GI's
    /// BakedGiInflate, copied: change them together.
    /// </summary>
    sealed class TexelLinkedGiInflate : Stream {
        const int WindowSize = 1 << 15;
        const int MaxCodeBits = 15;
        const int EndOfBlock = 256;

        enum Block { None, Stored, Coded }

        static readonly int[] s_lengthBase = {
            3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258,
        };
        static readonly int[] s_lengthExtra = {
            0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0,
        };
        static readonly int[] s_distanceBase = {
            1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097,
            6145, 8193, 12289, 16385, 24577,
        };
        static readonly int[] s_distanceExtra = {
            0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13,
        };
        // The order in which a block lists the code lengths of its code lengths.
        static readonly int[] s_codeOrder = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

        /// <summary>A Huffman code as a table indexed by the next <see cref="Bits"/> bits: the symbol above 4 bits of length.</summary>
        sealed class Code {
            public readonly ushort[] Table = new ushort[1 << MaxCodeBits];
            public int Bits;

            public void Build(byte[] lengths, int first, int count) {
                Span<int> used = stackalloc int[MaxCodeBits + 1];
                Span<int> next = stackalloc int[MaxCodeBits + 1];
                used.Clear();
                for (int i = 0; i < count; i++) used[lengths[first + i]]++;
                used[0] = 0;
                Bits = 1;
                for (int bits = 1, code = 0, left = 1; bits <= MaxCodeBits; bits++) {
                    left = left * 2 - used[bits];
                    if (left < 0) throw Damaged();
                    code = (code + used[bits - 1]) << 1;
                    next[bits] = code;
                    if (used[bits] > 0) Bits = bits;
                }
                Array.Clear(Table, 0, 1 << Bits);
                for (int symbol = 0; symbol < count; symbol++) {
                    int length = lengths[first + symbol];
                    if (length == 0) continue;
                    // Codes are packed from their first bit, so the table is indexed by them reversed.
                    int code = next[length]++, reversed = 0;
                    for (int b = 0; b < length; b++) reversed |= ((code >> b) & 1) << (length - 1 - b);
                    for (int i = reversed; i < 1 << Bits; i += 1 << length) Table[i] = (ushort)(symbol << 4 | length);
                }
            }
        }

        readonly byte[] _input;
        readonly int _end;
        int _next;
        uint _bits;
        int _bitCount;

        readonly byte[] _window = new byte[WindowSize];
        long _produced;
        Block _block;
        bool _last, _done;
        int _stored, _length, _distance;
        readonly Code _literals = new Code(), _distances = new Code(), _codeLengths = new Code();
        readonly byte[] _lengths = new byte[288 + 32];

        public TexelLinkedGiInflate(byte[] input, int offset, int count) {
            _input = input;
            _next = offset;
            _end = offset + count;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer) {
            int written = 0;
            while (written < buffer.Length) {
                byte value;
                if (_length > 0) {
                    value = _window[(int)(_produced - _distance) & (WindowSize - 1)];
                    _length--;
                } else if (_done) {
                    break;
                } else if (_block == Block.None) {
                    StartBlock();
                    continue;
                } else if (_block == Block.Stored) {
                    if (_stored == 0) {
                        EndBlock();
                        continue;
                    }
                    value = (byte)Take(8);
                    _stored--;
                } else {
                    int symbol = Decode(_literals);
                    if (symbol == EndOfBlock) {
                        EndBlock();
                        continue;
                    }
                    if (symbol > EndOfBlock) {
                        StartCopy(symbol - EndOfBlock - 1);
                        continue;
                    }
                    value = (byte)symbol;
                }
                buffer[written++] = value;
                _window[(int)_produced++ & (WindowSize - 1)] = value;
            }
            return written;
        }

        void StartCopy(int code) {
            if (code >= s_lengthBase.Length) throw Damaged();
            _length = s_lengthBase[code] + Take(s_lengthExtra[code]);
            int distance = Decode(_distances);
            if (distance >= s_distanceBase.Length) throw Damaged();
            _distance = s_distanceBase[distance] + Take(s_distanceExtra[distance]);
            if (_distance > _produced) throw Damaged();
        }

        void EndBlock() {
            _block = Block.None;
            _done = _last;
        }

        void StartBlock() {
            _last = Take(1) == 1;
            switch (Take(2)) {
                case 0:
                    // A stored block starts on a byte.
                    Take(_bitCount & 7);
                    _stored = Take(16);
                    if ((_stored ^ 0xFFFF) != Take(16)) throw Damaged();
                    _block = Block.Stored;
                    break;
                case 1:
                    FixedCodes();
                    _block = Block.Coded;
                    break;
                case 2:
                    ReadCodes();
                    _block = Block.Coded;
                    break;
                default:
                    throw Damaged();
            }
        }

        void FixedCodes() {
            for (int i = 0; i < 288; i++) _lengths[i] = (byte)(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8);
            for (int i = 288; i < _lengths.Length; i++) _lengths[i] = 5;
            _literals.Build(_lengths, 0, 288);
            _distances.Build(_lengths, 288, 32);
        }

        void ReadCodes() {
            int literals = Take(5) + 257, distances = Take(5) + 1, codes = Take(4) + 4;
            Array.Clear(_lengths, 0, _lengths.Length);
            for (int i = 0; i < codes; i++) _lengths[s_codeOrder[i]] = (byte)Take(3);
            _codeLengths.Build(_lengths, 0, s_codeOrder.Length);
            Array.Clear(_lengths, 0, _lengths.Length);
            for (int i = 0; i < literals + distances;) {
                int symbol = Decode(_codeLengths);
                if (symbol < 16) {
                    _lengths[i++] = (byte)symbol;
                    continue;
                }
                if (symbol == 16 && i == 0) throw Damaged();
                byte length = symbol == 16 ? _lengths[i - 1] : (byte)0;
                int repeat = symbol == 16 ? 3 + Take(2) : symbol == 17 ? 3 + Take(3) : 11 + Take(7);
                if (i + repeat > literals + distances) throw Damaged();
                while (repeat-- > 0) _lengths[i++] = length;
            }
            _literals.Build(_lengths, 0, literals);
            _distances.Build(_lengths, literals, distances);
        }

        void Fill(int count) {
            while (_bitCount < count && _next < _end) {
                _bits |= (uint)_input[_next++] << _bitCount;
                _bitCount += 8;
            }
        }

        int Take(int count) {
            Fill(count);
            if (_bitCount < count) throw new EndOfStreamException();
            int value = (int)(_bits & ((1u << count) - 1));
            _bits >>= count;
            _bitCount -= count;
            return value;
        }

        int Decode(Code code) {
            Fill(code.Bits);
            int entry = code.Table[_bits & ((1u << code.Bits) - 1)];
            int length = entry & 15;
            if (length == 0) throw Damaged();
            if (length > _bitCount) throw new EndOfStreamException();
            _bits >>= length;
            _bitCount -= length;
            return entry >> 4;
        }

        static InvalidDataException Damaged() => new InvalidDataException("Baked Texel Linked GI data is cut short or damaged. Bake again.");

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
