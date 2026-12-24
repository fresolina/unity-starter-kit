using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The renderers that take their light from the probes (Docs/texel-linked-realtime-gi/design.md, Moving objects): those with
    /// Texel Linked GI/Lit that have no texels, moving objects and static ones too small for any, while they stand in a room or
    /// in an opening to one. Each is worked out again only when it has moved, or a door of the opening it stands in has. The
    /// others, outdoors, keep URP's ambient light.
    /// </summary>
    sealed class TexelLinkedGiReaders {
        // How often the scene is searched for renderers again, in updates.
        const int SearchInterval = 30;
        // How far from an opening's faces, in metres, the light passes from one of its rooms to the other, so that what is carried
        // through changes smoothly; and how far beside the opening it still does.
        const float Passing = 0.5f;
        const float Beside = 0.25f;
        // A room's box ends at its walls' faces, and what hangs on a wall may have its middle in it.
        const float IntoWalls = 0.05f;
        // The sub-shader tag of the shaders that read the probes: this package's Lit copy, and any sibling of it.
        static readonly UnityEngine.Rendering.ShaderTagId s_tag = new UnityEngine.Rendering.ShaderTagId("TexelLinkedGi");
        static readonly UnityEngine.Rendering.ShaderTagId s_lit = new UnityEngine.Rendering.ShaderTagId("Lit");

        /// <summary>Where a reader takes its light: two rooms, the same or on two sides of an opening, and the second's share.</summary>
        public struct Place {
            public int Room, Other;
            public float Share;
            /// <summary>The opening it stands in or near, whose door changes its light; -1 for none.</summary>
            public int Opening;
        }

        sealed class Reader {
            public Renderer Renderer;
            public Bounds Bounds;
            public Vector3 At;
            public Place Place;
            public uint Value;
            public bool Found;
            public bool Placed;
        }

        struct Doorway {
            public Vector3 Centre, Outward, Right, Up;
            public Vector2 Half;
            public float Reach;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiView.RoomBox[] _boxes;
        readonly Vector2Int[] _rooms;
        readonly Doorway[] _doorways;
        readonly float[] _openness;
        readonly int _exterior;
        readonly Bounds _area;
        readonly uint _firstValue;
        // Receivers, which have texels, and doors' leaves, which take the light of the wall round their doorway (TexelLinkedGiDoors).
        readonly HashSet<Renderer> _others = new HashSet<Renderer>();
        readonly Dictionary<Renderer, Reader> _known = new Dictionary<Renderer, Reader>();
        readonly List<Reader> _readers = new List<Reader>();
        readonly List<Material> _materials = new List<Material>();
        readonly Dictionary<Shader, bool> _reads = new Dictionary<Shader, bool>();
        // Two a reader in a room: its middle and how far it reaches, and its rooms with the second's share.
        Vector4[] _places = new Vector4[128];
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
            _doorways = new Doorway[Mathf.Min(openings.Length, rooms.Length)];
            _openness = new float[_doorways.Length];
            for (int i = 0; i < _doorways.Length; i++) {
                // One deleted since the bake is nowhere.
                if (openings[i] == null) {
                    continue;
                }
                (_, Vector3 up, Vector3 right, Vector3 outward) = openings[i].Frame();
                _doorways[i] = new Doorway {
                    Centre = openings[i].Centre, Outward = outward, Right = right, Up = up, Half = openings[i].Size * 0.5f,
                    Reach = openings[i].Depth * 0.5f + Passing,
                };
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
        }

        /// <summary>The readers in a room, which have a probe of their own.</summary>
        public int Count { get; private set; }

        /// <summary>Finds readers now and then, and gives the runtime those that moved.</summary>
        public void Update() {
            bool changed = false;
            if (++_sinceSearch >= SearchInterval) {
                _sinceSearch = 0;
                changed = Search();
            }
            bool doors = false;
            for (int i = 0; i < _openness.Length; i++) {
                float open = i < TexelLinkedGiRuntime.MaxOpenings ? _runtime.Openness(i) : 1f;
                doors |= open != _openness[i];
                _openness[i] = open;
            }
            foreach (Reader reader in _readers) {
                Renderer renderer = reader.Renderer;
                if (renderer == null) {
                    // Destroyed: the next search drops it.
                    continue;
                }
                Bounds bounds = renderer.bounds;
                Transform anchor = renderer.probeAnchor;
                Vector3 at = anchor != null ? anchor.position : bounds.center;
                if (reader.Placed && at == reader.At && bounds == reader.Bounds && !(doors && reader.Place.Opening >= 0)) {
                    continue;
                }
                reader.At = at;
                reader.Bounds = bounds;
                reader.Place = PlaceOf(at);
                reader.Placed = true;
                changed = true;
            }
            if (changed) {
                Send();
            }
        }

        // Every reader in a room to the runtime, each with a user value that names its place in the list.
        void Send() {
            Count = 0;
            foreach (Reader reader in _readers) {
                if (reader.Renderer == null) {
                    continue;
                }
                uint value = 0u;
                Place place = reader.Place;
                if (place.Room != _exterior || (place.Other != _exterior && place.Share > 0f)) {
                    if (_places.Length < (Count + 1) * 2) {
                        Array.Resize(ref _places, _places.Length * 2);
                    }
                    Vector3 at = reader.At;
                    _places[Count * 2] = new Vector4(at.x, at.y, at.z, reader.Bounds.extents.magnitude);
                    _places[Count * 2 + 1] = new Vector4(place.Room, place.Other, place.Share, 0f);
                    value = _firstValue + (uint)Count++;
                }
                if (value != reader.Value) {
                    reader.Value = value;
                    SetValue(reader.Renderer, value);
                }
            }
            _runtime.SetReaders(_places, Count);
        }

        /// <summary>The rooms a point takes its light from: its own, or, in an opening, both as far as it stands open.</summary>
        public Place PlaceOf(Vector3 point) {
            for (int i = 0; i < _doorways.Length; i++) {
                Doorway doorway = _doorways[i];
                if (doorway.Reach <= 0f) {
                    continue;
                }
                Vector3 from = point - doorway.Centre;
                float along = Vector3.Dot(from, doorway.Outward);
                float beside = Mathf.Max(Mathf.Abs(Vector3.Dot(from, doorway.Right)) - doorway.Half.x, Mathf.Abs(Vector3.Dot(from, doorway.Up)) - doorway.Half.y);
                if (Mathf.Abs(along) >= doorway.Reach || beside >= Beside) {
                    continue;
                }
                // Half and half at the opening's plane, all its own room's where the passing ends; less through a door that is shutting.
                float passes = _openness[i] * Mathf.Clamp01(1f - beside / Beside);
                float behind = 0.5f + 0.5f * along / doorway.Reach;
                return new Place { Room = _rooms[i].x, Other = _rooms[i].y, Share = along <= 0f ? behind * passes : 1f - (1f - behind) * passes, Opening = i };
            }
            int room = RoomAt(point);
            return new Place { Room = room, Other = room, Opening = -1 };
        }

        int RoomAt(Vector3 point) {
            int nearest = _exterior;
            float least = IntoWalls * IntoWalls;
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
                    var reader = new Reader { Renderer = renderer, Found = true, Place = new Place { Room = _exterior, Other = _exterior, Opening = -1 } };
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
