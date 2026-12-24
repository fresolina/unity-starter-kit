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
            /// <summary>How much of it is a part of the room's light: less than nothing of what comes through an opening, which the site's own holds too.</summary>
            public float Share;
            /// <summary>How much of it is a part of the light beyond the openings to the left and to the right: the mean of the two, and half of how much more it is to the right.</summary>
            public float Beyond, Side;
            /// <summary>What an even light would make that lean by, for each unit of its mean: taken off, so that only a sky over dark ground and the like do.</summary>
            public Vector3 Lean;
        }

        /// <summary>What a reader sees through an opening, of those in one wall that it looks through together.</summary>
        public struct Through {
            /// <summary>How much of what they fill of all round it is this one's, adding up to 1; 0 for any other opening.</summary>
            public float Part;
            /// <summary>The same of those to the left alone, and of those to the right.</summary>
            public float Left, Right;
            /// <summary>How much of its light it takes as its own room's sites see it, 0 to 1, and not from the room beyond.</summary>
            public float Seen;
            /// <summary>How much of what comes through it is left out of the light of the room: all, but for a door that is just opening.</summary>
            public float Ajar;
        }

        // A site counts by as much as it has more than this share of the one that counts most, so that none comes or goes with a step, and few are left.
        const float Least = 0.001f;
        // The least that a site which does not see a reader counts for: some site must do.
        const float Hidden = 1e-4f;
        // A site counts for less by a power of two so many times its distance squared: halved every 40 cm or so, so that those a metre apart pass over smoothly. And how
        // many square metres farther than the nearest one a site counts for nothing, though that one is hidden and this is not.
        const float Falloff = 6f, Far = 4f;
        // An opening that has less than this part in what a reader sees through all is not left out of the room's light wholly, so that none comes with a step.
        const float Whole = 0.05f;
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
        // Per site of the room looked at, its distance squared and how much it counts; and per opening, how much of all round these see it fill.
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

        /// <summary>
        /// Adds what a reader takes from the sites of a room: of the nearest most, and hardly of those with a wall between them. The sites' shares add up to 1; a room
        /// without sites adds none.
        /// </summary>
        /// <param name="reach">How far the reader reaches from the point, its middle.</param>
        /// <param name="openings">Per opening, what the reader sees through it.</param>
        /// <param name="apart">How much of what comes through these is left out of the room's light.</param>
        /// <param name="sees">How the sites see these openings, all together: the directions they lie in (xyz), and their share of all round (w).</param>
        /// <returns>
        /// How far the light of these sites reaches the reader, 0 to 1: all of it within a metre of one that sees it, none two metres from any or hidden from all.
        /// </returns>
        public float AddParts(int room, Vector3 point, float reach, Through[] openings, float apart, List<Part> parts, out Vector4 sees) {
            sees = Vector4.zero;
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
                bool counts = weight > Least * most, near = _away[i] < SkyOnly * SkyOnly && (counts || outdoors);
                float visible = counts || near ? Sees(first + i, point, reach, _away[i]) : 0f;
                _weights[i] = counts ? weight * visible : 0f;
                if (_weights[i] > most) {
                    most = _weights[i];
                }
                if (near) {
                    reaches = Mathf.Max(reaches, (visible - Hidden) * (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(SitesOnly, SkyOnly, Mathf.Sqrt(_away[i])))));
                }
            }
            Array.Clear(_seen, 0, _seen.Length);
            int start = parts.Count;
            float total = 0f, left = 0f, right = 0f;
            for (int i = 0; i < count; i++) {
                float weight = _weights[i] - Least * most;
                if (weight <= 0f) {
                    continue;
                }
                total += weight;
                parts.Add(new Part { Probe = (uint)(first + i), Share = weight });
                for (uint entry = _seesFirst[first + i]; entry < _seesFirst[first + i + 1]; entry++) {
                    int opening = _openings[entry];
                    float ofIt = opening < openings.Length ? openings[opening].Part : 0f;
                    if (ofIt > 0f) {
                        if (_seen[opening] == 0f) {
                            left += openings[opening].Left;
                            right += openings[opening].Right;
                        }
                        _seen[opening] += weight * _views[entry].w;
                        float whole = weight * Mathf.Min(ofIt / Whole, 1f) * openings[opening].Ajar;
                        sees += whole * _views[entry];
                        // Behind the sites' own probes.
                        parts.Add(new Part { Probe = (uint)_positions.Length + entry, Share = -apart * whole, Beyond = weight });
                    }
                }
            }
            for (int i = start; i < parts.Count; i++) {
                Part part = parts[i];
                part.Share /= total;
                if (part.Beyond > 0f) {
                    // How bright it is beyond an opening is what comes through it by how much of all round it fills. One that no site sees is as bright as the others on its side,
                    // and a side of which none is seen as the other side.
                    long entry = part.Probe - _positions.Length;
                    int opening = _openings[entry];
                    ref readonly Through through = ref openings[opening];
                    float bright = part.Beyond * through.Seen / _seen[opening];
                    float ofLeft = left > 0f ? through.Left / left : through.Right / right, ofRight = right > 0f ? through.Right / right : ofLeft;
                    part.Beyond = 0.5f * bright * (ofLeft + ofRight);
                    part.Side = 0.5f * bright * (ofRight - ofLeft);
                    part.Lean = -2f * part.Beyond / _views[entry].w * (Vector3)_views[entry];
                }
                parts[i] = part;
            }
            sees /= total;
            return reaches;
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
