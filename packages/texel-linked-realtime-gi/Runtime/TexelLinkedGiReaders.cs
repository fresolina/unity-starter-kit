using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The renderers that take their light from the probes (Docs/texel-linked-realtime-gi/design.md, Moving objects): those with
    /// Texel Linked GI/Lit that have no texels, moving objects and static ones too small for any, while they stand in a room or
    /// outdoors near an opening to one. Each is worked out again only when it has moved, when a door in its view opens or shuts, and while one moves that it stands in or that
    /// may take over from the openings of another wall: the rest of what a door does the probes tell it. The others, outdoors, keep URP's ambient light.
    /// </summary>
    sealed class TexelLinkedGiReaders {
        // How often the scene is searched for renderers again, in updates.
        const int SearchInterval = 30;
        // How far beside an opening, in metres, what stands within its wall's thickness is in it, as its frame is.
        const float Beside = 0.25f;
        // A room's box ends at its walls' faces, and what hangs on a wall may have its middle in it.
        const float IntoWalls = 0.05f;
        // How much of a reader's view the openings of a wall fill from where on they count, and from where on all of what comes through them does.
        const float Faint = 0.02f, Plain = 0.06f;
        // How far a door stands open from where on it counts as an opening. A shut one is a part of its wall, and its leaf's light of the room's.
        const float Ajar = 0.03f;
        // How far to one side an opening is, by the sine, to be wholly on that side.
        const float Ahead = 0.1f;
        // Where less than this part of what a reader sees through all lies to one side, that side's light goes over to the other's, so that the last opening there does not
        // leave with a step.
        const float OneSided = 0.05f;
        // The sub-shader tag of the shaders that read the probes: this package's Lit copy, and any sibling of it.
        static readonly UnityEngine.Rendering.ShaderTagId s_tag = new UnityEngine.Rendering.ShaderTagId("TexelLinkedGi");
        static readonly UnityEngine.Rendering.ShaderTagId s_lit = new UnityEngine.Rendering.ShaderTagId("Lit");

        /// <summary>The room a point takes its light from, and what it sees beyond the openings of one of its walls: those that fill most of its view, as far as they are open.</summary>
        public struct Outlook {
            /// <summary>Its room, and the one beyond, the same where no opening counts.</summary>
            public int Room, Beyond;
            /// <summary>The point nearest to it of the opening that fills most, from where it looks into the room beyond.</summary>
            public Vector3 Within;
            /// <summary>
            /// What they fill of the view of a surface, by where that faces (<see cref="TexelLinkedGiOpeningView.ByFacing"/>), times <see cref="Apart"/>: those to one side of
            /// the point along the wall, and those to the other. As one, a window to the left and a door to the right would hide each other from what faces along the wall.
            /// </summary>
            public Vector4 Left, Right;
            /// <summary>How much of what comes through them it takes by where they are seen, and not as a part of its room's light, 0 to 1.</summary>
            public float Apart;
            /// <summary>How far it stands in one of them: 1 in its plane, 0 where they fill half of the view of a surface that faces them, or less.</summary>
            public float Crossing;
            /// <summary>The openings in its view, a bit each, shut doors too; and those of them whose doors decide any of this with every move.</summary>
            public ulong InView, Deciding;
        }

        sealed class Reader {
            public Renderer Renderer;
            public Bounds Bounds;
            public Vector3 At;
            public TexelLinkedGiRuntime.ReaderPlace Place;
            /// <summary>What it takes from the sites of its own room, and from those of the room beyond.</summary>
            public readonly List<TexelLinkedGiSites.Part> Own = new List<TexelLinkedGiSites.Part>(), Beyond = new List<TexelLinkedGiSites.Part>();
            /// <summary>The openings whose doors decide its place while they open and shut, and those with every move, a bit each.</summary>
            public ulong InView, Deciding;
            public uint Value;
            public bool Found;
            public bool Placed;

            /// <summary>Whether it has a light of its own: not under the open sky, far from any opening.</summary>
            public bool Lit => Place.OpenSky < 1f || Place.Left != Vector4.zero || Place.Right != Vector4.zero;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiView.RoomBox[] _boxes;
        // Per opening: itself, the rooms in front of it and behind it, how far it stands open, and how the point looked at last sees it.
        readonly TexelLinkedGiDoorway[] _doorways;
        readonly Vector2Int[] _rooms;
        readonly float[] _openness;
        readonly TexelLinkedGiOpeningView[] _views;
        // And its wall, named after the first opening there; per wall, what its openings fill together of the view of surfaces that face them, and so much of it as is open.
        readonly int[] _walls;
        readonly float[] _fills;
        readonly float[] _open;
        // Per opening, what the reader that is placed sees through it.
        readonly TexelLinkedGiSites.Through[] _through;
        readonly int _exterior;
        readonly Bounds _area;
        readonly uint _firstValue;
        // Receivers, which have texels, and doors' leaves, which take the light of the wall round their doorway (TexelLinkedGiDoors).
        readonly HashSet<Renderer> _others = new HashSet<Renderer>();
        readonly Dictionary<Renderer, Reader> _known = new Dictionary<Renderer, Reader>();
        readonly List<Reader> _readers = new List<Reader>();
        readonly List<Material> _materials = new List<Material>();
        readonly Dictionary<Shader, bool> _reads = new Dictionary<Shader, bool>();
        TexelLinkedGiRuntime.ReaderPlace[] _places = new TexelLinkedGiRuntime.ReaderPlace[64];
        readonly List<TexelLinkedGiSites.Part> _parts = new List<TexelLinkedGiSites.Part>();
        int _sinceSearch = SearchInterval;

        /// <param name="firstValue">The user value of the first reader: those below it are the receivers'.</param>
        public TexelLinkedGiReaders(TexelLinkedGiRuntime runtime, TexelLinkedGiView.RoomBox[] boxes, TexelLinkedGiOpening[] openings, Vector2Int[] rooms,
            int roomCount, Bounds area, IEnumerable<Renderer> receivers, uint firstValue) {
            _runtime = runtime;
            _boxes = boxes;
            _rooms = rooms;
            _exterior = roomCount;
            _area = area;
            _firstValue = firstValue;
            _doorways = new TexelLinkedGiDoorway[Mathf.Min(openings.Length, rooms.Length)];
            _openness = new float[_doorways.Length];
            _views = new TexelLinkedGiOpeningView[_doorways.Length];
            _walls = new int[_doorways.Length];
            _fills = new float[_doorways.Length];
            _open = new float[_doorways.Length];
            _through = new TexelLinkedGiSites.Through[_doorways.Length];
            for (int i = 0; i < _doorways.Length; i++) {
                _walls[i] = i;
                // One deleted since the bake is nowhere.
                if (openings[i] == null) {
                    continue;
                }
                _doorways[i] = new TexelLinkedGiDoorway(openings[i]);
                for (int other = 0; other < i && _walls[i] == i; other++) {
                    if (_walls[other] == other && InOneWall(other, i)) {
                        _walls[i] = other;
                    }
                }
                foreach (Renderer leaf in openings[i].Leaf) {
                    if (leaf != null) {
                        _others.Add(leaf);
                    }
                }
            }
            foreach (Renderer receiver in receivers) {
                if (receiver != null) {
                    _others.Add(receiver);
                }
            }
            LookAtDoors(out _);
        }

        /// <summary>The readers in a room or near an opening to one, which have a light of their own.</summary>
        public int Count { get; private set; }

        /// <summary>Finds readers now and then, and gives the runtime those that moved.</summary>
        public void Update() {
            bool changed = false;
            if (++_sinceSearch >= SearchInterval) {
                _sinceSearch = 0;
                changed = Search();
            }
            ulong moved = LookAtDoors(out ulong opened);
            foreach (Reader reader in _readers) {
                Renderer renderer = reader.Renderer;
                if (renderer == null) {
                    // Destroyed: the next search drops it.
                    continue;
                }
                Bounds bounds = renderer.bounds;
                Transform anchor = renderer.probeAnchor;
                Vector3 at = anchor != null ? anchor.position : bounds.center;
                if (!reader.Placed || at != reader.At || bounds != reader.Bounds || (reader.InView & opened) != 0UL || (reader.Deciding & moved) != 0UL) {
                    reader.At = at;
                    reader.Bounds = bounds;
                    Place(reader, at, bounds.extents.magnitude);
                    reader.Placed = true;
                    changed = true;
                }
            }
            if (changed) {
                Send();
            }
        }

        /// <summary>Gives the runtime readers at these points and no others, for tests and for measuring.</summary>
        internal void SetPoints(IReadOnlyList<Vector3> points, float reach) {
            LookAtDoors(out _);
            _places = new TexelLinkedGiRuntime.ReaderPlace[points.Count];
            _parts.Clear();
            var reader = new Reader();
            for (int i = 0; i < points.Count; i++) {
                Place(reader, points[i], reach);
                _places[i] = Listed(reader);
            }
            _runtime.SetReaders(_places, points.Count, _parts);
        }

        // How far each door stands open now. Which have moved, a bit each, and which of these are opening or shutting: were or are no more than ajar.
        ulong LookAtDoors(out ulong opened) {
            ulong moved = opened = 0UL;
            for (int i = 0; i < _openness.Length; i++) {
                float open = i < TexelLinkedGiRuntime.MaxOpenings ? _runtime.Openness(i) : 1f;
                if (open != _openness[i]) {
                    moved |= 1UL << i;
                    opened |= Mathf.Min(open, _openness[i]) < Ajar ? 1UL << i : 0UL;
                    _openness[i] = open;
                }
            }
            return moved;
        }

        // Every reader with a light of its own to the runtime, each with a user value that names its place in the list.
        void Send() {
            Count = 0;
            _parts.Clear();
            foreach (Reader reader in _readers) {
                if (reader.Renderer == null) {
                    continue;
                }
                uint value = 0u;
                if (reader.Lit) {
                    if (_places.Length == Count) {
                        Array.Resize(ref _places, _places.Length * 2);
                    }
                    _places[Count] = Listed(reader);
                    value = _firstValue + (uint)Count++;
                }
                if (value != reader.Value) {
                    reader.Value = value;
                    SetValue(reader.Renderer, value);
                }
            }
            _runtime.SetReaders(_places, Count, _parts);
        }

        // A reader's place with its parts at the end of the list for the runtime.
        TexelLinkedGiRuntime.ReaderPlace Listed(Reader reader) {
            TexelLinkedGiRuntime.ReaderPlace place = reader.Place;
            place.First = (uint)_parts.Count;
            place.Own = (uint)reader.Own.Count;
            place.Beyond = (uint)reader.Beyond.Count;
            _parts.AddRange(reader.Own);
            _parts.AddRange(reader.Beyond);
            return place;
        }

        // What a reader at a point takes from the sites near it, of its own room and, on its way through an opening, of the room beyond.
        void Place(Reader reader, Vector3 point, float reach) {
            reader.Own.Clear();
            reader.Beyond.Clear();
            Outlook outlook = OutlookOf(point, _through);
            var place = new TexelLinkedGiRuntime.ReaderPlace { Left = outlook.Left, Right = outlook.Right };
            reader.InView = outlook.InView;
            reader.Deciding = outlook.Deciding;
            if (outlook.Crossing > 0f) {
                float reaches = AddBeyond(reader, outlook, reach, out place.BeyondSees);
                Cross(ref place, outlook.Crossing * reaches, outlook.Crossing);
            }
            float near = _runtime.Sites.AddParts(outlook.Room, point, reach, _through, outlook.Apart, reader.Own, out Vector4 sees);
            place.OwnSees = outlook.Apart * sees;
            place.OpenSky = outlook.Room == _exterior ? 1f - near : 0f;
            if (sees.w == 0f && outlook.Beyond != outlook.Room) {
                // What no site of its own room sees, the room beyond has to tell alone, or the open sky.
                AddBeyond(reader, outlook, reach, out place.BeyondSees);
                Cross(ref place, 1f, outlook.Crossing);
                reader.Deciding |= outlook.InView;
            }
            reader.Place = place;
        }

        // Adds the sites that look into the room beyond from the opening, and says how far their light reaches there. None in a closet, which has no sites, and none before an opening
        // to the outdoors whose own were dropped, where those of other openings are far away.
        float AddBeyond(Reader reader, in Outlook outlook, float reach, out Vector4 sees) {
            reader.Beyond.Clear();
            float reaches = _runtime.Sites.AddParts(outlook.Beyond, outlook.Within, reach, _through, 1f, reader.Beyond, out sees);
            if (outlook.Beyond != _exterior) {
                return reader.Beyond.Count > 0 ? 1f : 0f;
            }
            if (reaches <= 0f) {
                reader.Beyond.Clear();
            }
            return reaches;
        }

        // Takes so much of what a reader sees through the openings from the room beyond instead of its own room's sites.
        void Cross(ref TexelLinkedGiRuntime.ReaderPlace place, float share, float crossing) {
            float left = 0f, right = 0f;
            for (int i = 0; i < _through.Length; i++) {
                ref TexelLinkedGiSites.Through through = ref _through[i];
                if (through.Part > 0f) {
                    // Of what is left of an opening whose door stands half open.
                    float part = share * _openness[i] / Remains(i, crossing);
                    left += part * through.Seen * through.Left;
                    right += part * through.Seen * through.Right;
                    through.Seen *= 1f - part;
                }
            }
            place.Crossing += 0.5f * (left + right);
            place.CrossingSide += 0.5f * (right - left);
        }

        // How much of an opening remains one to a reader that stands so far in it. From well inside its room all of it, with the light of its door's leaf in what the sites
        // see; in the opening itself only so much as is open, as the leaf is then a wall beside it.
        float Remains(int opening, float crossing) => 1f - crossing * (1f - _openness[opening]);

        /// <summary>
        /// What a point sees: its room, and beyond it through the openings of the wall that fill most of its view, as far as they are open, by where they are seen.
        /// </summary>
        /// <param name="openings">Is given what it sees through each opening.</param>
        public Outlook OutlookOf(Vector3 point, TexelLinkedGiSites.Through[] openings) {
            int room = RoomAt(point, out Vector3 from);
            var outlook = new Outlook { Room = room, Beyond = room };
            Array.Clear(_fills, 0, _fills.Length);
            Array.Clear(_open, 0, _open.Length);
            for (int i = 0; i < _doorways.Length; i++) {
                openings[i] = default;
                _views[i] = default;
                if (!Sees(i, room, from)) {
                    continue;
                }
                outlook.InView |= 1UL << i;
                if (_openness[i] > 0f) {
                    // Counted from nothing on, so that none comes with a step.
                    var view = new TexelLinkedGiOpeningView(from, _doorways[i], _rooms[i].x == room);
                    view = Mathf.Clamp01(view.Fills / TexelLinkedGiOpeningView.Least - 1f) * view;
                    _views[i] = AjarAt(i) * view;
                    _fills[_walls[i]] += _views[i].Fills;
                    _open[_walls[i]] += _openness[i] * view.Fills;
                }
            }
            // All openings of a wall are taken together, as the two halves of a wide doorway are seen as one: those through which most light may come.
            int wall = -1;
            float open = 0f, rival = 0f;
            for (int i = 0; i < _open.Length; i++) {
                if (_open[i] > open) {
                    rival = open;
                    open = _open[i];
                    wall = i;
                } else {
                    rival = Mathf.Max(rival, _open[i]);
                }
            }
            outlook.Deciding = rival > 0f ? outlook.InView : 0UL;
            if (wall < 0 || _fills[wall] <= Faint) {
                return outlook;
            }
            // Where another wall's take over: what comes through either is then a part of the room's light, so that it does not show.
            outlook.Apart = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(Faint, Plain, _fills[wall])) * Mathf.Clamp01(2f * (open - rival) / open);
            TexelLinkedGiOpeningView all = default, left = default, right = default;
            int most = wall;
            for (int i = wall; i < openings.Length; i++) {
                if (_walls[i] == wall) {
                    all += _views[i];
                    most = _views[i].Fills > _views[most].Fills ? i : most;
                }
            }
            float crossing = Mathf.Clamp01(2f * all.Fills - 1f);
            outlook.Crossing = crossing * crossing;
            outlook.Beyond = _rooms[most].x == room ? _rooms[most].y : _rooms[most].x;
            outlook.Within = _doorways[most].Nearest(point);
            outlook.Deciding = crossing > 0f ? outlook.InView : outlook.Deciding;
            all = default;
            for (int i = wall; i < openings.Length; i++) {
                if (_walls[i] == wall) {
                    _views[i] = Remains(i, outlook.Crossing) * _views[i];
                    all += _views[i];
                }
            }
            for (int i = wall; i < openings.Length; i++) {
                if (_walls[i] == wall && _views[i].Share > 0f) {
                    // One straight ahead is half on either side.
                    float across = Vector3.Dot(_views[i].Towards, _doorways[wall].Right) / _views[i].Towards.magnitude, side = 0.5f + 0.5f * Mathf.Clamp(across / Ahead, -1f, 1f);
                    openings[i] = new TexelLinkedGiSites.Through { Part = _views[i].Share / all.Share, Left = (1f - side) * _views[i].Share, Right = side * _views[i].Share, Seen = 1f, Ajar = AjarAt(i) };
                    left += (1f - side) * _views[i];
                    right += side * _views[i];
                }
            }
            // Of each side as much as there is on it, or of the other where there is hardly anything.
            float toLeft = Mathf.Min(left.Share / (OneSided * all.Share), 1f), toRight = Mathf.Min(right.Share / (OneSided * all.Share), 1f);
            for (int i = wall; i < openings.Length; i++) {
                ref TexelLinkedGiSites.Through through = ref openings[i];
                if (through.Part > 0f) {
                    float ofLeft = left.Share > 0f ? through.Left / left.Share : 0f, ofRight = right.Share > 0f ? through.Right / right.Share : 0f;
                    through.Left = Mathf.Lerp(ofRight, ofLeft, toLeft);
                    through.Right = Mathf.Lerp(ofLeft, ofRight, toRight);
                }
            }
            // In the opening itself the two halves of a wide doorway are one, as only that is exact there: each side of it then sees its own half, whichever room that is.
            Vector4 one = 0.5f * all.ByFacing;
            outlook.Left = outlook.Apart * Vector4.Lerp(left.ByFacing, one, outlook.Crossing);
            outlook.Right = outlook.Apart * Vector4.Lerp(right.ByFacing, one, outlook.Crossing);
            return outlook;
        }

        // How far a door has become an opening.
        float AjarAt(int opening) => Mathf.Min(_openness[opening] / Ajar, 1f);

        // Whether an opening leads out of a room, and a point in the room is on its side of it and not too far away for it to count.
        bool Sees(int opening, int room, Vector3 point) {
            bool inFront = _rooms[opening].x == room;
            if ((!inFront && _rooms[opening].y != room) || _rooms[opening].x == _rooms[opening].y) {
                return false;
            }
            ref readonly TexelLinkedGiDoorway doorway = ref _doorways[opening];
            if (!doorway.Exists || !doorway.IsOnSide(point, inFront)) {
                return false;
            }
            // Of the view of a surface it fills at most its area over pi times its distance squared.
            float far = (point - doorway.Middle).magnitude - doorway.Half.magnitude;
            return far <= 0f || 4f * doorway.Half.x * doorway.Half.y > TexelLinkedGiOpeningView.Least * Mathf.PI * far * far;
        }

        bool InOneWall(int one, int other) => (_rooms[one] == _rooms[other] || (_rooms[one].x == _rooms[other].y && _rooms[one].y == _rooms[other].x))
            && _doorways[one].IsBeside(_doorways[other]);

        // The room a point is in: within a wall's thickness that on its side of the opening there. And from where it sees its openings: from beside that opening, as from its edge.
        int RoomAt(Vector3 point, out Vector3 from) {
            from = point;
            int nearest = _exterior;
            float least = Beside * Beside;
            for (int i = 0; i < _doorways.Length; i++) {
                ref readonly TexelLinkedGiDoorway doorway = ref _doorways[i];
                float along = Vector3.Dot(point - doorway.Middle, doorway.Outward), past = Mathf.Abs(along) - doorway.HalfDepth;
                if (!doorway.Exists || past > IntoWalls) {
                    continue;
                }
                Vector3 within = doorway.Nearest(point) + doorway.Outward * along;
                float beside = (within - point).sqrMagnitude;
                // Right before the opening too, where the box of the room behind a thin wall would still claim the point.
                if (beside < (past <= 0f ? least : Mathf.Min(least, 1e-6f))) {
                    least = beside;
                    from = within;
                    nearest = along <= 0f ? _rooms[i].x : _rooms[i].y;
                }
            }
            if (least < Beside * Beside) {
                return nearest;
            }
            least = IntoWalls * IntoWalls;
            foreach (TexelLinkedGiView.RoomBox box in _boxes) {
                float distance = box.Bounds.SqrDistance(point);
                if (distance < least) {
                    least = distance;
                    nearest = box.Room;
                }
            }
            return nearest;
        }

        // The renderers in the volume that read probes; true when they are not those found last.
        bool Search() {
            bool changed = false;
            foreach (Reader reader in _readers) {
                reader.Found = false;
            }
            changed |= Find(UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude));
            changed |= Find(UnityEngine.Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Exclude));
            for (int i = _readers.Count - 1; i >= 0; i--) {
                Reader reader = _readers[i];
                if (reader.Found && reader.Renderer != null) {
                    continue;
                }
                // Destroyed, switched off, or given another shader.
                if (reader.Renderer != null) {
                    SetValue(reader.Renderer, 0u);
                }
                _known.Remove(reader.Renderer);
                _readers.RemoveAt(i);
                changed = true;
            }
            return changed;
        }

        bool Find(Renderer[] renderers) {
            bool added = false;
            foreach (Renderer renderer in renderers) {
                if (_known.TryGetValue(renderer, out Reader known)) {
                    known.Found = Reads(renderer);
                } else if (!_others.Contains(renderer) && Reads(renderer) && _area.Intersects(renderer.bounds)) {
                    var reader = new Reader { Renderer = renderer, Found = true };
                    _known.Add(renderer, reader);
                    _readers.Add(reader);
                    added = true;
                }
            }
            return added;
        }

        bool Reads(Renderer renderer) {
            if (!renderer.enabled) {
                return false;
            }
            renderer.GetSharedMaterials(_materials);
            foreach (Material material in _materials) {
                Shader shader = material != null ? material.shader : null;
                if (shader == null) {
                    continue;
                }
                if (!_reads.TryGetValue(shader, out bool reads)) {
                    _reads.Add(shader, reads = shader.FindSubshaderTagValue(0, s_tag) == s_lit);
                }
                if (reads) {
                    return true;
                }
            }
            return false;
        }

        static void SetValue(Renderer renderer, uint value) {
            switch (renderer) {
                case MeshRenderer mesh:
                    mesh.SetShaderUserValue(value);
                    break;
                case SkinnedMeshRenderer skinned:
                    skinned.SetShaderUserValue(value);
                    break;
            }
        }

        /// <summary>Gives the readers back URP's ambient light.</summary>
        public void Release() {
            foreach (Reader reader in _readers) {
                if (reader.Renderer != null) {
                    SetValue(reader.Renderer, 0u);
                }
            }
            _readers.Clear();
            _known.Clear();
            Count = 0;
        }
    }
}
