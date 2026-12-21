using System;
using System.Collections.Generic;

namespace Acurati.StarterKit {
    /// <summary>
    /// Datagrams waiting to be sent, in pooled buffers of <see cref="NetProtocol.MaxDatagram"/>
    /// bytes, so queueing and sending allocate nothing once the pool has grown to what a frame
    /// needs. Write one with <see cref="Begin"/> and <see cref="Commit"/>; take them out, oldest
    /// first, with <see cref="TryDequeue"/>.
    /// </summary>
    public sealed class PacketQueue {
        readonly Stack<byte[]> _free = new();
        byte[][] _buffers;
        int[] _lengths;
        int _head;
        byte[] _open;
        byte[] _lent;

        /// <summary>A queue with buffers for <paramref name="initialPackets"/> datagrams to start with.</summary>
        public PacketQueue(int initialPackets = 8) {
            _buffers = new byte[Math.Max(1, initialPackets)][];
            _lengths = new int[_buffers.Length];
            for (int i = 0; i < initialPackets; i++) _free.Push(new byte[NetProtocol.MaxDatagram]);
        }

        /// <summary>Datagrams queued.</summary>
        public int Count { get; private set; }

        /// <summary>A buffer to write the next datagram into; queued by <see cref="Commit"/>.</summary>
        public Span<byte> Begin() {
            _open ??= _free.Count > 0 ? _free.Pop() : new byte[NetProtocol.MaxDatagram];
            return _open;
        }

        /// <summary>Queues what was written into the buffer <see cref="Begin"/> returned.</summary>
        public void Commit(int length) {
            if (_open == null) throw new InvalidOperationException("Commit without Begin");
            if (Count == _buffers.Length) Grow();
            int at = (_head + Count) % _buffers.Length;
            _buffers[at] = _open;
            _lengths[at] = length;
            Count++;
            _open = null;
        }

        /// <summary>The oldest datagram. Its buffer stays valid until the next call of this method or <see cref="Clear"/>.</summary>
        public bool TryDequeue(out byte[] buffer, out int length) {
            Release();
            if (Count == 0) {
                buffer = null;
                length = 0;
                return false;
            }
            buffer = _buffers[_head];
            length = _lengths[_head];
            _buffers[_head] = null;
            _head = (_head + 1) % _buffers.Length;
            Count--;
            _lent = buffer;
            return true;
        }

        /// <summary>Drops everything queued.</summary>
        public void Clear() {
            Release();
            while (Count > 0) {
                _free.Push(_buffers[_head]);
                _buffers[_head] = null;
                _head = (_head + 1) % _buffers.Length;
                Count--;
            }
            _head = 0;
        }

        void Release() {
            if (_lent == null) return;
            _free.Push(_lent);
            _lent = null;
        }

        void Grow() {
            var buffers = new byte[_buffers.Length * 2][];
            var lengths = new int[buffers.Length];
            for (int i = 0; i < Count; i++) {
                int at = (_head + i) % _buffers.Length;
                buffers[i] = _buffers[at];
                lengths[i] = _lengths[at];
            }
            _buffers = buffers;
            _lengths = lengths;
            _head = 0;
        }
    }
}
