using System;
using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace Acurati.BakedGi {
    // The bounce of the lights that were not baked: one colour per room, which Baked GI/Lit adds to the baked light of that
    // room's surfaces and objects. Reads the room of a light texture pixel from the bake.
    sealed class BakedGiFill : IDisposable {
        // Seconds in which a room's fill gets two thirds of the way to its new value: no step as a light is carried through a
        // doorway, short enough to follow a flame.
        const float Settle = 0.1f;
        // The most that a room's surfaces are taken to reflect: the fill grows without bound as it nears 1.
        const float MostAlbedo = 0.9f;
        // The mixed blocks in one row of their texture.
        const int MixedPerRow = 16;

        readonly BakedGiBake _data;
        readonly Vector3[] _target;
        readonly Vector3[] _fill;
        readonly Vector4[] _texels;
        readonly Texture2D _rooms;
        readonly Texture2D _blockRooms;
        readonly Texture2D _mixedRooms;
        readonly List<(BakedGiBounceLight bounce, Light light, int room)> _lights = new List<(BakedGiBounceLight, Light, int)>();
        bool _lit;

        public BakedGiFill(BakedGiBake data) {
            _data = data;
            int rooms = Mathf.Max(1, data.RoomCount);
            _target = new Vector3[rooms];
            _fill = new Vector3[rooms];
            _texels = new Vector4[rooms];
            _rooms = Make("Baked GI room fill", 1, rooms, GraphicsFormat.R32G32B32A32_SFloat);
            Upload();

            _blockRooms = Make("Baked GI block rooms", data.BlocksWide, data.BlocksHigh, GraphicsFormat.R32_SFloat);
            var blocks = new float[data.BlocksWide * data.BlocksHigh];
            for (int i = 0; i < blocks.Length && i < data.BlockRooms.Length; i++) {
                blocks[i] = data.BlockRooms[i];
            }
            _blockRooms.SetPixelData(blocks, 0);
            _blockRooms.Apply(false, true);

            const int pixels = BakedGiBake.BlockPixels;
            int mixed = data.MixedRooms.Length / pixels;
            _mixedRooms = Make("Baked GI mixed block rooms", MixedPerRow * pixels, Mathf.Max(1, (mixed + MixedPerRow - 1) / MixedPerRow),
                GraphicsFormat.R32_SFloat);
            var values = new float[_mixedRooms.width * _mixedRooms.height];
            for (int i = 0; i < data.MixedRooms.Length; i++) {
                values[i] = data.MixedRooms[i];
            }
            _mixedRooms.SetPixelData(values, 0);
            _mixedRooms.Apply(false, true);
        }

        static Texture2D Make(string name, int width, int height, GraphicsFormat format) =>
            new Texture2D(width, height, format, TextureCreationFlags.None) {
                name = name, filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave,
            };

        /// <summary>The scene's bounce lights as of now; each keeps the room it was in.</summary>
        public void Find(BakedGiBounceLight[] found) {
            var rooms = new Dictionary<BakedGiBounceLight, int>();
            foreach ((BakedGiBounceLight bounce, Light _, int room) in _lights) {
                if (bounce != null) {
                    rooms[bounce] = room;
                }
            }
            _lights.Clear();
            foreach (BakedGiBounceLight bounce in found) {
                _lights.Add((bounce, bounce.GetComponent<Light>(), rooms.TryGetValue(bounce, out int room) ? room : -1));
            }
        }

        /// <summary>
        /// Each room's fill from the lights in it. <paramref name="roomOf"/> gives the room at a point, or the one given
        /// where it knows none.
        /// </summary>
        public void Update(Func<Vector3, int, int> roomOf, float seconds) {
            Array.Clear(_target, 0, _target.Length);
            for (int i = 0; i < _lights.Count; i++) {
                (BakedGiBounceLight bounce, Light light, int previous) = _lights[i];
                if (bounce == null || !bounce.isActiveAndEnabled || light == null || !light.isActiveAndEnabled) {
                    continue;
                }
                int room = roomOf(light.transform.position, previous);
                _lights[i] = (bounce, light, room);
                if (room >= 0 && room < _data.RoomArea.Length) {
                    _target[room] += Bounce(light, _data.RoomArea[room], _data.RoomAlbedo[room]);
                }
            }

            float step = seconds > 0f ? 1f - Mathf.Exp(-seconds / Settle) : 1f;
            bool changed = false;
            for (int r = 0; r < _fill.Length; r++) {
                Vector3 next = Vector3.Lerp(_fill[r], _target[r], step);
                if (next.sqrMagnitude < 1e-12f) {
                    next = Vector3.zero;
                }
                changed |= !next.Equals(_fill[r]);
                _fill[r] = next;
            }
            if (changed) {
                Upload();
            }
        }

        /// <summary>
        /// The even light that a light's bounces give the inside of a closed room: what it sends out, times the share the
        /// surfaces reflect, spread over their area, with every further bounce. In the units of the baked light. Zero for a
        /// room without surfaces, as the outdoors is.
        /// </summary>
        internal static Vector3 Bounce(Light light, float area, Vector3 albedo) {
            if (area <= 0f || (light.type != LightType.Point && light.type != LightType.Spot)) {
                return Vector3.zero;
            }
            float solidAngle = 4f * Mathf.PI;
            if (light.type == LightType.Spot) {
                float half = (light.spotAngle + light.innerSpotAngle) * 0.25f * Mathf.Deg2Rad;
                solidAngle = 2f * Mathf.PI * (1f - Mathf.Cos(half));
            }
            // URP fades a light to nothing at its range. The surfaces are taken to be as far as the walls of a cube of the
            // room's area, but no further than a little over half the range: a light carried in a hall still lights what it
            // is near.
            float distance = Mathf.Min(0.5f * Mathf.Sqrt(area / 6f), 0.6f * light.range);
            float share = distance / Mathf.Max(light.range, 1e-3f);
            float window = Mathf.Clamp01(1f - share * share * share * share);
            Vector3 sent = BakedGiPlacement.Multiplier(light) * (solidAngle * window * window);
            for (int c = 0; c < 3; c++) {
                float reflected = Mathf.Clamp(albedo[c], 0f, MostAlbedo);
                sent[c] *= reflected / ((1f - reflected) * area);
            }
            return sent;
        }

        void Upload() {
            _lit = false;
            for (int r = 0; r < _fill.Length; r++) {
                _texels[r] = _fill[r];
                _lit |= _fill[r] != Vector3.zero;
            }
            _rooms.SetPixelData(_texels, 0);
            _rooms.Apply(false);
        }

        public void Bind() {
            // Nothing for the shaders to read while no room has a fill.
            Shader.SetGlobalInteger(Ids.On, _lit ? 1 : 0);
            Shader.SetGlobalVector(Ids.Atlas, new Vector4(_data.Width, _data.Height));
            Shader.SetGlobalTexture(Ids.Rooms, _rooms);
            Shader.SetGlobalTexture(Ids.BlockRooms, _blockRooms);
            Shader.SetGlobalTexture(Ids.MixedRooms, _mixedRooms);
        }

        public static void Unbind() => Shader.SetGlobalInteger(Ids.On, 0);

        public void Dispose() {
            foreach (Texture2D texture in new[] { _rooms, _blockRooms, _mixedRooms }) {
                if (Application.isPlaying) {
                    Object.Destroy(texture);
                } else {
                    Object.DestroyImmediate(texture);
                }
            }
        }

        static class Ids {
            public static readonly int On = Shader.PropertyToID("_BakedGiFillOn");
            public static readonly int Atlas = Shader.PropertyToID("_BakedGiFillAtlas");
            public static readonly int Rooms = Shader.PropertyToID("_BakedGiRoomFill");
            public static readonly int BlockRooms = Shader.PropertyToID("_BakedGiBlockRooms");
            public static readonly int MixedRooms = Shader.PropertyToID("_BakedGiMixedRooms");
        }
    }
}
