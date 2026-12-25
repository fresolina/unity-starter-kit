using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The probe sites as the CPU knows them (Docs/texel-linked-realtime-gi/design.md, Moving objects): which of a room's sites a reader takes its light from, and
    /// how much of each. Worked out once, when the reader moves, so that the GPU adds up these few and not a whole room's each time the light changes.
    /// </summary>
    sealed class TexelLinkedGiSites {
        /// <summary>What a reader takes from a probe, a site's or that of what a site sees through an opening, laid out as TexelLinkedGiUpdate.compute's ReaderPart.</summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct Part {
            public uint Probe;
            /// <summary>How much of it is a part of the room's light without its openings: less than nothing of what comes through one, which the site's own holds too.</summary>
            public float Share;
            /// <summary>How much of it is a part of the light beyond the openings to the left and to the right: the mean of the two, and half of how much more it is to the right.</summary>
            public float Beyond, Side;
            /// <summary>The probe that it adds to the room's light all the same, for each unit of its mean: as large as the opening is to the reader, and where that sees it.</summary>
            public Vector4 Kept;
            /// <summary>What an even light would make what lies beyond lean by, for each unit of its mean: taken off, so that only a sky over dark ground and the like do.</summary>
            public Vector3 Lean;
            /// <summary>Nothing: to a multiple of 16 bytes, as Vulkan and the web round a structure up to.</summary>
            public float Rest;
        }

        /// <summary>A site that counts for a reader, and how much, those of a reader adding up to 1.</summary>
        public struct Near {
            public int Site;
            public float Weight;
        }

        /// <summary>An opening of its room that a reader stands before.</summary>
        public struct Seen {
            public int Opening;
            public TexelLinkedGiOpeningView View;
            /// <summary>How much it counts by where it is seen, 0 to 1: one of a wall whose openings fill hardly anything of the view does not.</summary>
            public float Counts;
            /// <summary>
            /// How much of its light the sites near the reader tell of, and how much they have in their own probes, where that has to stay: together 1, if any site of the room lists it.
            /// </summary>
            public float Told, Held;
        }

        /// <summary>What a site sees through an opening, as a reader takes it.</summary>
        public struct Sight {
            public uint Entry;
            public int Opening;
            /// <summary>How much of it is taken out of the room's light: as much as its site counts for.</summary>
            public float Removed;
            /// <summary>How much of how bright it is beyond the opening it tells, by how much of all round the site that fills.</summary>
            public float Tells;
        }

        /// <summary>What a reader takes of the light that comes through an opening of a room.</summary>
        public struct Through {
            /// <summary>How far it stands open.</summary>
            public float Open;
            /// <summary>The probe that light as bright as 1 beyond it adds to the room's.</summary>
            public Vector4 Kept;
            /// <summary><see cref="Seen.Told"/>.</summary>
            public float Told;
            /// <summary>
            /// How much of what the openings that count by where they are seen fill to the left is this one's, adding up to 1, and how much of what those to the right fill.
            /// </summary>
            public float Left, Right;
        }

        // A site counts by as much as it has more than this share of the one that counts most, so that none comes or goes with a step, and few are left.
        const float Least = 0.001f;
        // The least that a site which does not see a reader counts for: some site must do.
        const float Hidden = 1e-4f;
        // A site counts for less by a power of two so many times its distance squared: halved every 40 cm or so, so that those a metre apart pass over smoothly. And how
        // many square metres farther than the nearest one a site counts for nothing, though that one is hidden and this is not.
        const float Falloff = 6f, Far = 4f;
        // Outdoors: how far from a site, in metres, its light is all there is to a reader that it sees, and from where on it reaches it no more.
        const float SitesOnly = 1f, SkyOnly = 2f;
        // Steps of the table of that power, per square metre.
        const int Steps = 64;
        // Of all round a site, what it has of an opening that none of its rays came through: four times the most it can see of one without listing it. So something may hide that opening
        // from whatever sees it no larger, and hardly from an object right before it.
        const float Unseen = TexelLinkedGiOpeningView.Least;

        readonly Vector4[] _positions;
        readonly uint[] _distances;
        // Per room, then the exterior, its first site, and the count of all.
        readonly int[] _first;
        // Per site the first of the openings it sees, and their count; and of each of these, the opening and how the site sees it.
        readonly uint[] _seesFirst;
        readonly int[] _openings;
        readonly Vector4[] _views;
        // Per room, then the exterior, and opening, the one of these through which most is seen of it, or -1.
        readonly int[] _best;
        readonly int _openingCount;
        // By site and opening, how much of all round the site its rays found through that, one or more.
        readonly Dictionary<(int site, int opening), float> _found = new Dictionary<(int site, int opening), float>();
        // Per site of the room looked at, its distance squared and how much it counts; and per opening, how much of its light is told of, how much is not yet, and how much is in the
        // sites' own probes.
        readonly float[] _away;
        readonly float[] _weights;
        readonly float[] _told = new float[TexelLinkedGiRuntime.MaxOpenings];
        readonly float[] _missing = new float[TexelLinkedGiRuntime.MaxOpenings];
        readonly float[] _held = new float[TexelLinkedGiRuntime.MaxOpenings];
        // What a byte of a site's map of how far it sees stands for, and how much a site counts by how much farther than the nearest it is.
        readonly float[] _metres = new float[256];
        readonly float[] _powers = new float[(int)Far * Steps + 2];

        public TexelLinkedGiSites(TexelLinkedGiData data) {
            _positions = data.ProbePositions;
            _distances = data.ProbeDistances;
            _seesFirst = data.ProbeOpeningFirst;
            _first = new int[data.RoomCount + 2];
            foreach (Vector4 site in _positions) {
                _first[(int)site.w + 1]++;
            }
            int most = 0;
            for (int room = 1; room < _first.Length; room++) {
                most = Mathf.Max(most, _first[room]);
                _first[room] += _first[room - 1];
            }
            _away = new float[most];
            _weights = new float[most];
            _openings = new int[data.ProbeOpenings.Length / TexelLinkedGiData.ProbeOpeningWords];
            _views = new Vector4[_openings.Length];
            int last = -1;
            for (int i = 0; i < _openings.Length; i++) {
                _openings[i] = (int)(data.ProbeOpenings[i * TexelLinkedGiData.ProbeOpeningWords] & 0xFFu);
                last = Mathf.Max(last, _openings[i]);
                uint low = data.ProbeOpenings[i * TexelLinkedGiData.ProbeOpeningWords + 2], high = data.ProbeOpenings[i * TexelLinkedGiData.ProbeOpeningWords + 3];
                _views[i] = new Vector4(Half(low), Half(low >> 16), Half(high), Half(high >> 16));
            }
            _openingCount = last + 1;
            _best = new int[(_first.Length - 1) * _openingCount];
            Array.Fill(_best, -1);
            for (int site = 0; site < _positions.Length; site++) {
                for (int entry = (int)_seesFirst[site]; entry < _seesFirst[site + 1]; entry++) {
                    ref int best = ref _best[(int)_positions[site].w * _openingCount + _openings[entry]];
                    best = best < 0 || _views[entry].w > _views[best].w ? entry : best;
                }
            }
            for (int site = 0; site < _positions.Length; site++) {
                uint first = data.ProbeLinkRanges[site * 2], end = first + data.ProbeLinkRanges[site * 2 + 1];
                for (uint link = first; link < end; link++) {
                    uint word = data.ProbeLinks[link * 3 + 1];
                    int opening = (int)(word >> 16 & 0xFFu);
                    if (opening >= TexelLinkedGiRuntime.MaxOpenings) {
                        // Those that crossed none come last.
                        break;
                    }
                    _found.TryGetValue((site, opening), out float found);
                    _found[(site, opening)] = found + (word & 0xFFFFu) / 65535f;
                }
            }
            for (int value = 0; value < _metres.Length; value++) {
                _metres[value] = TexelLinkedGiData.DecodeDistance((byte)value);
            }
            for (int step = 0; step < _powers.Length; step++) {
                _powers[step] = Mathf.Pow(2f, -Falloff * step / Steps);
            }
        }

        /// <summary>Finds the sites of a room that count for a reader: the nearest most, and hardly those with a wall between them. None in a room without sites.</summary>
        /// <param name="reach">How far the reader reaches from the point, its middle.</param>
        /// <returns>
        /// How far the light of these sites reaches the reader, 0 to 1: all of it within a metre of one that sees it, none two metres from any or hidden from all.
        /// </returns>
        public float Weigh(int room, Vector3 point, float reach, List<Near> near) {
            near.Clear();
            // A room may have a hundred sites and more, and many objects may move: so in plain numbers, and what costs only for the few near ones.
            int first = _first[room], count = _first[room + 1] - first, nearest = 0;
            if (count == 0) {
                return 0f;
            }
            for (int i = 0; i < count; i++) {
                ref readonly Vector4 site = ref _positions[first + i];
                float x = point.x - site.x, y = point.y - site.y, z = point.z - site.z;
                _away[i] = x * x + y * y + z * z;
                if (_away[i] < _away[nearest]) {
                    nearest = i;
                }
            }
            // The nearest first: if it sees the reader, most of the others are too far to count beside it.
            float most = Sees(first + nearest, point, reach, _away[nearest]), reaches = 0f;
            bool outdoors = room == _first.Length - 2;
            for (int i = 0; i < count; i++) {
                float farther = _away[i] - _away[nearest], weight = farther < Far ? Power(farther) : 0f;
                bool counts = weight > Least * most, close = _away[i] < SkyOnly * SkyOnly && (counts || outdoors);
                float visible = counts || close ? Sees(first + i, point, reach, _away[i]) : 0f;
                _weights[i] = counts ? weight * visible : 0f;
                if (_weights[i] > most) {
                    most = _weights[i];
                }
                if (close) {
                    reaches = Mathf.Max(reaches, (visible - Hidden) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SitesOnly, SkyOnly, Mathf.Sqrt(_away[i])))));
                }
            }
            float total = 0f;
            for (int i = 0; i < count; i++) {
                float weight = _weights[i] - Least * most;
                if (weight > 0f) {
                    total += weight;
                    near.Add(new Near { Site = first + i, Weight = weight });
                }
            }
            for (int i = 0; i < near.Count; i++) {
                near[i] = new Near { Site = near[i].Site, Weight = near[i].Weight / total };
            }
            return reaches;
        }

        /// <summary>
        /// Per site and opening that it stands before and does not list, as it fills too little of its view, how much of all round the site its rays found through that: it has that light
        /// in its own probe, where nobody can tell it apart. <see cref="Unseen"/> where they found none, as something may hide the opening, but for one so small that no site of the room
        /// lists it: whatever is right before that sees it all the same. 0 for the others.
        /// </summary>
        public float[] Unlisted(TexelLinkedGiDoorway[] doorways, Vector2Int[] rooms) {
            var unlisted = new float[_positions.Length * doorways.Length];
            for (int site = 0; site < _positions.Length; site++) {
                int room = (int)_positions[site].w;
                for (int opening = 0; opening < doorways.Length; opening++) {
                    if ((rooms[opening].x == room || rooms[opening].y == room) && doorways[opening].Exists && doorways[opening].IsOnSide(_positions[site], rooms[opening].x == room)) {
                        unlisted[site * doorways.Length + opening] = _found.TryGetValue((site, opening), out float found) ? found : Best(room, opening) >= 0 ? Unseen : 0f;
                    }
                }
                for (uint entry = _seesFirst[site]; entry < _seesFirst[site + 1]; entry++) {
                    if (_openings[entry] < doorways.Length) {
                        unlisted[site * doorways.Length + _openings[entry]] = 0f;
                    }
                }
            }
            return unlisted;
        }

        /// <summary>
        /// Finds what the sites near a reader see through the openings of their room. All of it is taken out of the room's light. And it tells how bright it is beyond the openings
        /// that the reader sees. Where one of these sites stands behind an opening's wall, that which sees most of it of all the room's tells in its place; and where one sees too
        /// little of an opening to list it, of as much more as the reader sees.
        /// </summary>
        /// <param name="leads">The openings that lead out of the room, a bit each. The light of any other is left in the sites'.</param>
        /// <param name="unlisted"><see cref="Unlisted"/>, of so many openings (<paramref name="openings"/>) a site.</param>
        /// <param name="openSky">How much of the light of these sites' own probes the reader has the open sky's instead.</param>
        /// <param name="seen">The openings that the reader sees. Is given how much of each one's light there is, told of or held.</param>
        /// <returns>The openings that these sites see, a bit each.</returns>
        public ulong AddSights(int room, List<Near> near, ulong leads, float[] unlisted, int openings, float openSky, List<Seen> seen, List<Sight> sights) {
            ulong wanted = 0UL, listed = 0UL;
            foreach (Seen one in seen) {
                wanted |= 1UL << one.Opening;
                _told[one.Opening] = _missing[one.Opening] = _held[one.Opening] = 0f;
            }
            sights.Clear();
            foreach (Near site in near) {
                ulong its = 0UL;
                for (uint entry = _seesFirst[site.Site]; entry < _seesFirst[site.Site + 1]; entry++) {
                    int opening = _openings[entry];
                    ulong bit = 1UL << opening;
                    if ((leads & bit) != 0UL) {
                        its |= bit;
                        bool tells = (wanted & bit) != 0UL;
                        sights.Add(new Sight { Entry = entry, Opening = opening, Removed = site.Weight, Tells = tells ? site.Weight / _views[entry].w : 0f });
                        _told[opening] += tells ? site.Weight : 0f;
                    }
                }
                listed |= its;
                foreach (Seen one in seen) {
                    if ((its & 1UL << one.Opening) == 0UL) {
                        float held = (1f - openSky) * Mathf.Min(unlisted[site.Site * openings + one.Opening] / one.View.Share, 1f);
                        _held[one.Opening] += site.Weight * held;
                        _missing[one.Opening] += site.Weight * (1f - held);
                    }
                }
            }
            for (int i = 0; i < seen.Count; i++) {
                Seen one = seen[i];
                int best = Best(room, one.Opening);
                float missing = _missing[one.Opening];
                if (best >= 0 && missing > 0f) {
                    sights.Add(new Sight { Entry = (uint)best, Opening = one.Opening, Tells = missing / _views[best].w });
                    _told[one.Opening] += missing;
                }
                one.Told = _told[one.Opening];
                one.Held = _held[one.Opening];
                seen[i] = one;
            }
            return listed;
        }

        /// <summary>Adds what a reader takes from the sites near it, and from what is seen through the openings of their room.</summary>
        /// <param name="openings">Per opening, what the reader takes of its light.</param>
        /// <param name="share">How much of the light beyond the openings is as told by the sites of this room, 0 to 1.</param>
        /// <param name="sees">
        /// How the sites near it see the openings, as far as they are open and all together: the directions they lie in (xyz), and their share of all round (w).
        /// </param>
        /// <param name="walls">And how much of that is wall in the light of the room, as what comes through there is no part of it.</param>
        /// <returns>Whether any site tells of an opening that counts by where it is seen.</returns>
        public bool AddParts(List<Near> near, List<Sight> sights, Through[] openings, float share, List<Part> parts, out Vector4 sees, out Vector4 walls) {
            sees = walls = Vector4.zero;
            float left = 0f, right = 0f;
            foreach (Through through in openings) {
                if (through.Told > 0f) {
                    left += through.Left;
                    right += through.Right;
                    walls -= through.Open * through.Told * Vector4.Scale(through.Kept, new Vector4(0.5f, 0.5f, 0.5f, 1f));
                }
            }
            foreach (Near site in near) {
                parts.Add(new Part { Probe = (uint)site.Site, Share = site.Weight });
            }
            foreach (Sight sight in sights) {
                ref readonly Through through = ref openings[sight.Opening];
                ref readonly Vector4 view = ref _views[sight.Entry];
                sees += sight.Removed * through.Open * view;
                // Behind the sites' own probes.
                var part = new Part { Probe = (uint)_positions.Length + sight.Entry, Share = -sight.Removed, Kept = sight.Tells * through.Kept };
                if (sight.Tells > 0f && through.Left + through.Right > 0f) {
                    // One that no site tells of is as bright as the others on its side, and a side of which none is told of as the other side.
                    float bright = share * sight.Tells / (through.Told * through.Open);
                    float ofLeft = left > 0f ? through.Left / left : through.Right / right, ofRight = right > 0f ? through.Right / right : ofLeft;
                    part.Beyond = 0.5f * bright * (ofLeft + ofRight);
                    part.Side = 0.5f * bright * (ofRight - ofLeft);
                    part.Lean = -2f * part.Beyond / view.w * (Vector3)view;
                }
                parts.Add(part);
            }
            walls += sees;
            return left + right > 0f;
        }

        int Best(int room, int opening) => opening < _openingCount ? _best[room * _openingCount + opening] : -1;

        float Power(float farther) {
            float at = farther * Steps;
            int step = (int)at;
            return _powers[step] + (_powers[step + 1] - _powers[step]) * (at - step);
        }

        // How much a site sees of a reader, between the four cells of its map round that: what it sees there may be the reader itself, as far out as that reaches.
        float Sees(int site, Vector3 point, float reach, float away) {
            if (away < 1e-6f) {
                // At the site itself: in no direction.
                return 1f;
            }
            const int cells = TexelLinkedGiData.ProbeCells;
            Vector2 at = TexelLinkedGiData.Octahedral(point - (Vector3)_positions[site]) * cells - new Vector2(0.5f, 0.5f);
            int x = Mathf.FloorToInt(at.x), y = Mathf.FloorToInt(at.y), words = site * TexelLinkedGiData.ProbeDistanceWords;
            float right = at.x - x, up = at.y - y, free = reach + 0.25f - Mathf.Sqrt(away), sees = 0f;
            for (int corner = 0; corner < 4; corner++) {
                int column = x + (corner & 1), row = y + (corner >> 1);
                // Past an edge of the map it goes on at the mirrored place of the same edge.
                if (column < 0 || column >= cells) {
                    (column, row) = (Mathf.Clamp(column, 0, cells - 1), cells - 1 - row);
                }
                if (row < 0 || row >= cells) {
                    (column, row) = (cells - 1 - column, Mathf.Clamp(row, 0, cells - 1));
                }
                int cell = row * cells + column;
                float metres = _metres[(_distances[words + cell / 4] >> (8 * (cell % 4))) & 0xFFu];
                sees += ((corner & 1) == 0 ? 1f - right : right) * (corner < 2 ? 1f - up : up) * Mathf.Clamp01((metres + free) * 4f);
            }
            return Mathf.Max(sees, Hidden);
        }

        static float Half(uint word) => Mathf.HalfToFloat((ushort)(word & 0xFFFFu));
    }
}
