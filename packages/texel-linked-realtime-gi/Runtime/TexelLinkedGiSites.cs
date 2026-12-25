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
            /// <summary>How much of what comes through an opening is a part of the room's light all the same.</summary>
            public float Kept;
            /// <summary>How much of it is a part of the light beyond the openings to the left and to the right: the mean of the two, and half of how much more it is to the right.</summary>
            public float Beyond, Side;
            /// <summary>What an even light would make that lean by, for each unit of its mean: taken off, so that only a sky over dark ground and the like do.</summary>
            public Vector3 Lean;
        }

        /// <summary>A site that counts for a reader, and how much, those of a reader adding up to 1.</summary>
        public struct Near {
            public int Site;
            public float Weight;
        }

        /// <summary>What a reader takes of the light that comes through an opening of a room.</summary>
        public struct Through {
            /// <summary>How far it stands open. Of one that is shut, or does not lead out of the room, the room's light is left as the sites have it.</summary>
            public float Open;
            /// <summary>How much of all round the reader it fills as a part of the room's light, and not by where it is seen.</summary>
            public float Kept;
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

        readonly Vector4[] _positions;
        readonly uint[] _distances;
        // Per room, then the exterior, its first site, and the count of all.
        readonly int[] _first;
        // Per site the first of the openings it sees, and their count; and of each of these, the opening and how the site sees it.
        readonly uint[] _seesFirst;
        readonly int[] _openings;
        readonly Vector4[] _views;
        // Per site of the room looked at, its distance squared and how much it counts; and per opening, how much of all round it fills to those that count.
        readonly float[] _away;
        readonly float[] _weights;
        readonly float[] _seen;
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
            _seen = new float[last + 1];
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

        /// <summary>The openings that any of these sites sees, a bit each.</summary>
        public ulong Openings(List<Near> near) {
            ulong bits = 0UL;
            foreach (Near site in near) {
                for (uint entry = _seesFirst[site.Site]; entry < _seesFirst[site.Site + 1]; entry++) {
                    bits |= 1UL << _openings[entry];
                }
            }
            return bits;
        }

        /// <summary>
        /// Adds what a reader takes from the sites near it. The light that these see through the openings of their room is told apart from the room's: a part of it is a part of
        /// the room's light all the same, by as much as the opening is larger or smaller to the reader than to them, and the rest is what lies beyond, by where it is seen.
        /// </summary>
        /// <param name="openings">Per opening, what the reader takes of its light.</param>
        /// <param name="seen">How much of the light beyond the openings is as these sites see it, 0 to 1.</param>
        /// <param name="sees">
        /// How the sites see the openings, as far as they are open and all together: the directions they lie in (xyz), and their share of all round (w).
        /// </param>
        /// <param name="walls">And how much of that is wall in the light of the room, as what comes through there is no part of it.</param>
        /// <returns>Whether any site sees an opening that counts by where it is seen.</returns>
        public bool AddParts(List<Near> near, Through[] openings, float seen, List<Part> parts, out Vector4 sees, out Vector4 walls) {
            sees = walls = Vector4.zero;
            Array.Clear(_seen, 0, _seen.Length);
            float left = 0f, right = 0f;
            foreach (Near site in near) {
                for (uint entry = _seesFirst[site.Site]; entry < _seesFirst[site.Site + 1]; entry++) {
                    int opening = _openings[entry];
                    if (opening < openings.Length && openings[opening].Open > 0f) {
                        if (_seen[opening] == 0f) {
                            left += openings[opening].Left;
                            right += openings[opening].Right;
                        }
                        _seen[opening] += site.Weight * _views[entry].w;
                    }
                }
            }
            foreach (Near site in near) {
                parts.Add(new Part { Probe = (uint)site.Site, Share = site.Weight });
                for (uint entry = _seesFirst[site.Site]; entry < _seesFirst[site.Site + 1]; entry++) {
                    int opening = _openings[entry];
                    if (opening >= openings.Length || openings[opening].Open <= 0f) {
                        continue;
                    }
                    ref readonly Through through = ref openings[opening];
                    float kept = through.Kept / _seen[opening];
                    Vector4 view = site.Weight * through.Open * _views[entry];
                    sees += view;
                    walls += (1f - kept) * view;
                    // Behind the sites' own probes.
                    var part = new Part { Probe = (uint)_positions.Length + entry, Share = -site.Weight, Kept = kept * site.Weight };
                    if (through.Left + through.Right > 0f) {
                        // How bright it is beyond an opening is what comes through it by how much of all round it fills, as far as it is open. One that no site sees is as bright as
                        // the others on its side, and a side of which none is seen as the other side.
                        float bright = seen * site.Weight / (_seen[opening] * through.Open);
                        float ofLeft = left > 0f ? through.Left / left : through.Right / right, ofRight = right > 0f ? through.Right / right : ofLeft;
                        part.Beyond = 0.5f * bright * (ofLeft + ofRight);
                        part.Side = 0.5f * bright * (ofRight - ofLeft);
                        part.Lean = -2f * part.Beyond / _views[entry].w * (Vector3)_views[entry];
                    }
                    parts.Add(part);
                }
            }
            return left + right > 0f;
        }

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
