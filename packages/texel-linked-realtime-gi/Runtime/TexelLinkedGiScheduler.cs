using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    // Which rooms a bounce gathers, and when the light has settled (Docs/texel-linked-realtime-gi/design.md, The update): the
    // rooms in view and the rooms their light comes from every update, the others every fourth until those have settled; and
    // a bounce that stops once no room's light changes any longer, as read back from the GPU.
    sealed partial class TexelLinkedGiRuntime {
        /// <summary>A room neither in view nor lighting one that is gathers once in this many updates.</summary>
        public const int HiddenInterval = 4;
        /// <summary>The largest change of a texel's light in a gather, as a share of its room's mean light, that has settled.</summary>
        public const float SettledChange = 0.005f;
        /// <summary>Gathers in a row, as read back, a room's change must stay under that for the room to have settled.</summary>
        public const int SettledReads = 2;
        /// <summary>Rooms the gather can skip (TexelLinkedGiUpdate's _RoomsGathered); any past them gather every update.</summary>
        const int MaxScheduledRooms = 256;
        // A light that fades to nothing changes by the same share of what is left for ever. A room is therefore measured against
        // at least this share of the brightest it has been since the light last settled.
        const float FadedShare = 0.01f;

        readonly Vector4[] _roomsGathered = new Vector4[MaxScheduledRooms / 4];
        GraphicsBuffer _texelRooms;
        uint[] _roomReach;
        int _reachWords;
        // Per room: whether it gathers every update, and which update in HiddenInterval is its turn when it does not.
        bool[] _everyUpdate;
        int[] _turn;
        bool _allRooms = true;
        // Whether the rooms that gather every update have settled since the latest change, so that the others, four times slower,
        // now gather every update too: the bounce would else go on for their sake, and gather the settled rooms all the while.
        bool _viewSettled;
        // Gathers are numbered from 1. Per room, the last one that took it: so far, in the light being read back, and in the
        // last read back judged.
        int[] _gathered;
        int[] _asked;
        int[] _judged;
        int[] _quietReads;
        float[] _brightest;
        // The last gather before the latest change: a room's light tells nothing about the change until it gathers again.
        int _changedAfter;

        /// <summary>The last gather, counted from 1, that took a room: for tests.</summary>
        public int LastGather(int room) => _gathered[room];

        void CreateScheduler(TexelLinkedGiData data) {
            _texelRooms = Buffer(data.TexelRooms, 4);
            _reachWords = TexelLinkedGiData.ReachWords(data.RoomCount);
            _roomReach = data.RoomReach.Length == _rooms * _reachWords ? data.RoomReach : null;
            _everyUpdate = new bool[_rooms];
            _turn = Turns(data.RoomRanges());
            _gathered = new int[_rooms];
            _asked = new int[_rooms];
            _judged = new int[_rooms];
            _quietReads = new int[_rooms];
            _brightest = new float[_rooms];
        }

        // Each room's turn: the largest room first, each to the turn with the fewest texels, so that updates cost alike.
        static int[] Turns(int[] first) {
            int rooms = first.Length - 1;
            var turns = new int[rooms];
            var order = new int[rooms];
            for (int r = 0; r < rooms; r++) {
                order[r] = r;
            }
            Array.Sort(order, (a, b) => {
                int size = (first[b + 1] - first[b]).CompareTo(first[a + 1] - first[a]);
                return size != 0 ? size : a.CompareTo(b);
            });
            var texels = new int[HiddenInterval];
            foreach (int room in order) {
                int least = 0;
                for (int turn = 1; turn < HiddenInterval; turn++) {
                    if (texels[turn] < texels[least]) {
                        least = turn;
                    }
                }
                turns[room] = least;
                texels[least] += first[room + 1] - first[room];
            }
            return turns;
        }

        /// <summary>
        /// Says which rooms the cameras see, the exterior last, or null when that is unknown. While the light is bounced, those
        /// rooms and the rooms their texels link to gather every update, the others every <see cref="HiddenInterval"/>th until
        /// those have settled, keeping their last light between. Null gathers every room every update.
        /// </summary>
        public void SetRoomsInView(bool[] inView) {
            _allRooms = inView == null || _roomReach == null;
            if (_allRooms) {
                return;
            }
            Array.Clear(_everyUpdate, 0, _rooms);
            for (int room = 0; room < _rooms; room++) {
                if (!inView[room]) {
                    continue;
                }
                _everyUpdate[room] = true;
                for (int other = 0; other < _rooms; other++) {
                    _everyUpdate[other] |= (_roomReach[room * _reachWords + other / 32] & (1u << (other % 32))) != 0u;
                }
            }
        }

        // Picks the rooms the next gather takes, and tells the gather and the filter.
        void RecordRooms(CommandBuffer commands) {
            int gather = Gathers + 1;
            for (int room = 0; room < _rooms; room++) {
                // A bounce for a slow change is one of few: left out, a room would take four steps in one.
                bool take = _allRooms || _viewSettled || _slowBounce || _everyUpdate[room] || room >= MaxScheduledRooms || gather % HiddenInterval == _turn[room];
                if (take) {
                    _gathered[room] = gather;
                }
                if (room < MaxScheduledRooms) {
                    _roomsGathered[room / 4][room % 4] = take ? 1f : 0f;
                }
            }
            commands.SetComputeVectorArrayParam(_compute, Ids.RoomsGathered, _roomsGathered);
        }

        // The light changes from here on: no room has settled until it has gathered again.
        void Unsettle() {
            _changedAfter = Gathers;
            _viewSettled = false;
            Array.Clear(_quietReads, 0, _rooms);
        }

        // Judges the rooms' light as read back (its mean, and in w the largest change of a texel in its room's last gather), and
        // stops the bounce once every room has settled.
        void Settle(Vector4[] roomLight) {
            bool settled = true, viewSettled = true;
            for (int room = 0; room < _rooms; room++) {
                float mean = MaxAbs((Vector3)roomLight[room]);
                _brightest[room] = Mathf.Max(_brightest[room], mean);
                // Each gather counts once, and only one that saw the latest change.
                if (_asked[room] > Mathf.Max(_changedAfter, _judged[room])) {
                    bool quiet = roomLight[room].w <= SettledChange * Mathf.Max(mean, FadedShare * _brightest[room]);
                    _quietReads[room] = quiet ? _quietReads[room] + 1 : 0;
                }
                _judged[room] = _asked[room];
                if (_quietReads[room] < SettledReads) {
                    settled = false;
                    viewSettled &= !_allRooms && !_everyUpdate[room];
                }
            }
            _viewSettled |= viewSettled;
            if (!settled) {
                return;
            }
            WorkLeft = _suddenLeft = 0;
            for (int room = 0; room < _rooms; room++) {
                _brightest[room] = MaxAbs((Vector3)roomLight[room]);
            }
        }
    }
}
