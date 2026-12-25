using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The renderers that take their light from the probes (Docs/texel-linked-realtime-gi/design.md, Moving objects): those with
    /// Texel Linked GI/Lit that have no texels, moving objects and static ones too small for any, while they stand in a room or
    /// outdoors near an opening to one. Each is worked out again only when it has moved, and while a door does whose light it takes. The others, outdoors, keep URP's ambient light.
    /// </summary>
    sealed class TexelLinkedGiReaders {
        // How often the scene is searched for renderers again, in updates.
        const int SearchInterval = 30;
        // How far beside an opening, in metres, what stands within its wall's thickness is in it, as its frame is.
        const float Beside = 0.25f;
        // A room's box ends at its walls' faces, and what hangs on a wall may have its middle in it.
        const float IntoWalls = 0.05f;
        // How far a door stands open from where on one gets through: in the doorway itself all of the view is then of the room beyond.
        const float Passable = 0.5f;
        // How far an opening is from the middle of those that a reader sees, by the sine, to be wholly to the left or to the right.
        const float Aside = 0.1f;
        // How much of what a reader sees through all of them is one opening's from where on it counts as much as any other for where their middle is. Less so that none comes with a
        // step, and no more, as a door that has hardly opened would else be taken for a part of the window beside it.
        const float Told = 0.02f;
        // The sub-shader tag of the shaders that read the probes: this package's Lit copy, and any sibling of it.
        static readonly UnityEngine.Rendering.ShaderTagId s_tag = new UnityEngine.Rendering.ShaderTagId("TexelLinkedGi");
        static readonly UnityEngine.Rendering.ShaderTagId s_lit = new UnityEngine.Rendering.ShaderTagId("Lit");

        /// <summary>The room a point takes its light from, and what it sees beyond the openings of one of its walls: those that fill most of its view, as far as they are open.</summary>
        public struct Outlook {
            /// <summary>Its room, and the one beyond, the same where no opening counts.</summary>
            public int Room, Beyond;
            /// <summary>The wall, by its first opening.</summary>
            public int Wall;
            /// <summary>The point nearest to it of the opening that fills most, from where it looks into the room beyond.</summary>
            public Vector3 Within;
            /// <summary>
            /// What they fill of the view of a surface, by where that faces (<see cref="TexelLinkedGiOpeningView.ByFacing"/>), times <see cref="Apart"/>: those to the left of
            /// their middle, and those to the right. As one, a window on one side and a door on the other would hide each other from what faces along the wall, and either would be
            /// as bright as both.
            /// </summary>
            public Vector4 Left, Right;
            /// <summary>How much of what comes through them it takes by where they are seen, and not as a part of its room's light, 0 to 1.</summary>
            public float Apart;
            /// <summary>How far it stands in one of them: 1 in its plane, 0 where they fill half of the view of a surface that faces them, or less.</summary>
            public float Crossing;
        }

        // An opening that a point sees, and how.
        struct Seen {
            public int Opening;
            public TexelLinkedGiOpeningView View;
        }

        sealed class Reader {
            public Renderer Renderer;
            public Bounds Bounds;
            public Vector3 At;
            /// <summary>Its room, the openings that it sees, and the sites near it and how far their light reaches it: the same until it moves.</summary>
            public int Room;
            public readonly List<Seen> Openings = new List<Seen>();
            public readonly List<TexelLinkedGiSites.Near> Near = new List<TexelLinkedGiSites.Near>();
            public float Reaches;
            /// <summary>The openings whose doors change what it takes, a bit each: those that it sees, or sites that it takes light from.</summary>
            public ulong Follows;
            public TexelLinkedGiRuntime.ReaderPlace Place;
            /// <summary>What it takes from the sites of its own room, and from those of the room beyond.</summary>
            public readonly List<TexelLinkedGiSites.Part> Own = new List<TexelLinkedGiSites.Part>(), Beyond = new List<TexelLinkedGiSites.Part>();
            public uint Value;
            public bool Found;
            public bool Placed;

            /// <summary>Whether it has a light of its own: not under the open sky, far from any opening.</summary>
            public bool Lit => Place.OpenSky < 1f || Place.Left != Vector4.zero || Place.Right != Vector4.zero;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiView.RoomBox[] _boxes;
        // Per opening: itself, the rooms in front of it and behind it, how far it stands open, and its wall, named after the first opening there.
        readonly TexelLinkedGiDoorway[] _doorways;
        readonly Vector2Int[] _rooms;
        readonly float[] _openness;
        readonly int[] _walls;
        // Per wall, how much of the view of surfaces that face them its openings fill, as far as they are open.
        readonly float[] _open;
        // Per opening, what the reader that is placed takes of its light in its own room, and in the room beyond; and the openings and the sites that it sees from there.
        readonly TexelLinkedGiSites.Through[] _through;
        readonly TexelLinkedGiSites.Through[] _throughBeyond;
        readonly List<Seen> _seenBeyond = new List<Seen>();
        readonly List<TexelLinkedGiSites.Near> _nearBeyond = new List<TexelLinkedGiSites.Near>();
        // Those of the wall that count for it now.
        readonly List<Seen> _counting = new List<Seen>();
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
            _walls = new int[_doorways.Length];
            _open = new float[_doorways.Length];
            _through = new TexelLinkedGiSites.Through[_doorways.Length];
            _throughBeyond = new TexelLinkedGiSites.Through[_doorways.Length];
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
            LookAtDoors();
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
            ulong moved = LookAtDoors();
            foreach (Reader reader in _readers) {
                Renderer renderer = reader.Renderer;
                if (renderer == null) {
                    // Destroyed: the next search drops it.
                    continue;
                }
                Bounds bounds = renderer.bounds;
                Transform anchor = renderer.probeAnchor;
                Vector3 at = anchor != null ? anchor.position : bounds.center;
                bool still = reader.Placed && at == reader.At && bounds == reader.Bounds;
                if (still && (reader.Follows & moved) == 0UL) {
                    continue;
                }
                float reach = bounds.extents.magnitude;
                if (!still) {
                    reader.At = at;
                    reader.Bounds = bounds;
                    Look(reader, reach);
                    reader.Placed = true;
                }
                Place(reader, reach);
                changed = true;
            }
            if (changed) {
                Send();
            }
        }

        /// <summary>Gives the runtime readers at these points and no others, for tests and for measuring.</summary>
        internal void SetPoints(IReadOnlyList<Vector3> points, float reach) {
            LookAtDoors();
            _places = new TexelLinkedGiRuntime.ReaderPlace[points.Count];
            _parts.Clear();
            var reader = new Reader();
            for (int i = 0; i < points.Count; i++) {
                reader.At = points[i];
                Look(reader, reach);
                Place(reader, reach);
                _places[i] = Listed(reader);
            }
            _runtime.SetReaders(_places, points.Count, _parts);
        }

        // How far each door stands open now, and which have moved, a bit each.
        ulong LookAtDoors() {
            ulong moved = 0UL;
            for (int i = 0; i < _openness.Length; i++) {
                float open = i < TexelLinkedGiRuntime.MaxOpenings ? _runtime.Openness(i) : 1f;
                if (open != _openness[i]) {
                    moved |= 1UL << i;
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

        // What stays as it is until a reader moves: its room, which of its openings it sees, and the sites near it.
        void Look(Reader reader, float reach) {
            reader.Room = RoomAt(reader.At, out Vector3 from);
            reader.Reaches = _runtime.Sites.Weigh(reader.Room, reader.At, reach, reader.Near);
            reader.Follows = See(reader.Room, from, reader.Openings) | _runtime.Sites.Openings(reader.Near);
        }

        // What it takes from these sites with the doors as they stand and, on its way through an opening, from those of the room beyond.
        void Place(Reader reader, float reach) {
            reader.Own.Clear();
            reader.Beyond.Clear();
            Outlook outlook = OutlookOf(reader.Room, reader.At, reader.Openings, _through);
            var place = new TexelLinkedGiRuntime.ReaderPlace { Left = outlook.Left, Right = outlook.Right, OpenSky = reader.Room == _exterior ? 1f - reader.Reaches : 0f };
            if (outlook.Crossing > 0f) {
                place.Crossing = outlook.Crossing * AddBeyond(reader, outlook, reach, ref place);
            }
            bool seen = _runtime.Sites.AddParts(reader.Near, _through, 1f - place.Crossing, reader.Own, out place.OwnSees, out place.OwnWalls);
            if (!seen && outlook.Beyond != outlook.Room) {
                // What no site of its own room sees, the room beyond has to tell alone, or the open sky.
                AddBeyond(reader, outlook, reach, ref place);
                place.Crossing = 1f;
            }
            reader.Place = place;
        }

        // Adds what a reader in the opening itself would take there, but on the other side of it, and says how far the light of the sites there reaches. None in a closet, which has
        // no sites, and none before an opening to the outdoors whose own were dropped, where those of other openings are far away.
        float AddBeyond(Reader reader, in Outlook outlook, float reach, ref TexelLinkedGiRuntime.ReaderPlace place) {
            reader.Beyond.Clear();
            bool outdoors = outlook.Beyond == _exterior;
            float reaches = _runtime.Sites.Weigh(outlook.Beyond, outlook.Within, reach, _nearBeyond);
            if (_nearBeyond.Count == 0 || (outdoors && reaches <= 0f)) {
                return 0f;
            }
            reader.Follows |= See(outlook.Beyond, outlook.Within, _seenBeyond) | _runtime.Sites.Openings(_nearBeyond);
            Take(outlook.Beyond, _seenBeyond, _throughBeyond);
            for (int i = 0; i < _walls.Length; i++) {
                if (_walls[i] == outlook.Wall) {
                    _throughBeyond[i].Kept = 0f;
                }
            }
            _runtime.Sites.AddParts(_nearBeyond, _throughBeyond, 0f, reader.Beyond, out place.BeyondSees, out place.BeyondWalls);
            return outdoors ? reaches : 1f;
        }

        // The openings that a point in a room sees, a bit each too.
        ulong See(int room, Vector3 from, List<Seen> seen) {
            ulong bits = 0UL;
            seen.Clear();
            for (int i = 0; i < _doorways.Length; i++) {
                if (Sees(i, room, from)) {
                    var view = new TexelLinkedGiOpeningView(from, _doorways[i], _rooms[i].x == room);
                    // Counted from nothing on, so that none comes with a step.
                    float counts = Mathf.Clamp01(view.Fills / TexelLinkedGiOpeningView.Least - 1f);
                    if (counts > 0f) {
                        seen.Add(new Seen { Opening = i, View = counts * view });
                        bits |= 1UL << i;
                    }
                }
            }
            return bits;
        }

        // What comes through each opening of a room as a part of its light: by how large it is to a point there, and nothing through one that the point does not see.
        void Take(int room, List<Seen> seen, TexelLinkedGiSites.Through[] openings) {
            for (int i = 0; i < openings.Length; i++) {
                openings[i] = new TexelLinkedGiSites.Through { Open = LeadsOut(i, room) ? _openness[i] : 0f };
            }
            foreach (Seen one in seen) {
                openings[one.Opening].Kept = one.View.Share;
            }
        }

        /// <summary>
        /// What a point sees: its room, and beyond it through the openings of the wall that fill most of its view, as far as they are open, by where they are seen. For tests.
        /// </summary>
        /// <param name="openings">Is given what it takes of the light through each opening.</param>
        public Outlook OutlookOf(Vector3 point, TexelLinkedGiSites.Through[] openings) {
            int room = RoomAt(point, out Vector3 from);
            var seen = new List<Seen>();
            See(room, from, seen);
            return OutlookOf(room, point, seen, openings);
        }

        Outlook OutlookOf(int room, Vector3 point, List<Seen> seen, TexelLinkedGiSites.Through[] openings) {
            var outlook = new Outlook { Room = room, Beyond = room, Wall = -1 };
            Take(room, seen, openings);
            Array.Clear(_open, 0, _open.Length);
            foreach (Seen one in seen) {
                _open[_walls[one.Opening]] += _openness[one.Opening] * one.View.Fills;
            }
            // All openings of a wall are taken together, as the two halves of a wide doorway are seen as one: those through which most light may come.
            float open = 0f, rival = 0f;
            for (int i = 0; i < _open.Length; i++) {
                if (_open[i] > open) {
                    rival = open;
                    open = _open[i];
                    outlook.Wall = i;
                } else {
                    rival = Mathf.Max(rival, _open[i]);
                }
            }
            if (outlook.Wall < 0) {
                return outlook;
            }
            // Where another wall's take over: what comes through either is then a part of the room's light, so that it does not show.
            outlook.Apart = Mathf.Clamp01(2f * (open - rival) / open);
            _counting.Clear();
            float fills = 0f, most = 0f;
            int widest = outlook.Wall;
            foreach (Seen one in seen) {
                if (_walls[one.Opening] == outlook.Wall && _openness[one.Opening] > 0f) {
                    _counting.Add(one);
                    float passable = Passes(one.Opening) * one.View.Fills;
                    fills += passable;
                    if (passable > most) {
                        most = passable;
                        widest = one.Opening;
                    }
                }
            }
            float crossing = Mathf.Clamp01(2f * fills - 1f);
            outlook.Crossing = crossing * crossing;
            outlook.Beyond = _rooms[widest].x == room ? _rooms[widest].y : _rooms[widest].x;
            outlook.Within = _doorways[widest].Nearest(point);
            // A door lets through as much as it is open, and its leaf is a part of the wall. In the doorway itself one is past the leaf.
            TexelLinkedGiOpeningView all = default, left = default, right = default;
            for (int i = 0; i < _counting.Count; i++) {
                Seen one = _counting[i];
                one.View = Mathf.Lerp(_openness[one.Opening], Passes(one.Opening), outlook.Crossing) * one.View;
                _counting[i] = one;
                all += one.View;
            }
            float middle = 0f, count = 0f;
            foreach (Seen one in _counting) {
                float counts = Mathf.Min(one.View.Share / (Told * all.Share), 1f);
                middle += counts * Across(one.View, outlook.Wall);
                count += counts;
            }
            middle /= count;
            foreach (Seen one in _counting) {
                // In the opening itself the two halves of a wide doorway are one, as only that is exact there: each side of it then sees its own half, whichever room that is.
                float toRight = Mathf.Lerp(0.5f + 0.5f * Mathf.Clamp((Across(one.View, outlook.Wall) - middle) / Aside, -1f, 1f), 0.5f, outlook.Crossing);
                left += (1f - toRight) * one.View;
                right += toRight * one.View;
                ref TexelLinkedGiSites.Through through = ref openings[one.Opening];
                through.Kept *= 1f - outlook.Apart;
                through.Left = (1f - toRight) * one.View.Share;
                through.Right = toRight * one.View.Share;
            }
            foreach (Seen one in _counting) {
                openings[one.Opening].Left /= left.Share;
                openings[one.Opening].Right /= right.Share;
            }
            outlook.Left = outlook.Apart * left.ByFacing;
            outlook.Right = outlook.Apart * right.ByFacing;
            return outlook;
        }

        // How much of an opening one gets through.
        float Passes(int opening) => Mathf.Min(_openness[opening] / Passable, 1f);

        // How far to the right along a wall an opening is seen, by the sine.
        float Across(in TexelLinkedGiOpeningView view, int wall) => Vector3.Dot(view.Towards, _doorways[wall].Right) / view.Towards.magnitude;

        // Whether there is such an opening and it leads out of a room.
        bool LeadsOut(int opening, int room) => _doorways[opening].Exists && _rooms[opening].x == room != (_rooms[opening].y == room);

        // Whether an opening leads out of a room, and a point in the room is on its side of it and not too far away for it to count.
        bool Sees(int opening, int room, Vector3 point) {
            ref readonly TexelLinkedGiDoorway doorway = ref _doorways[opening];
            if (!LeadsOut(opening, room) || !doorway.IsOnSide(point, _rooms[opening].x == room)) {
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
