using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// The scene as boxes: one per mesh renderer, fitted to its mesh bounds. The boxes are kept in
    /// spatial (Morton) order, so boxes near each other in the world are near each other in memory.
    /// </summary>
    sealed class SceneBoxes {
        struct Source {
            public MeshRenderer Renderer;
            public MeshFilter Filter;
            public Transform Transform;
            public Matrix4x4 LocalToWorld;
            public bool Active;
        }

        /// <summary>Below 1, so light bouncing back and forth between two boxes always fades out.</summary>
        const float MaxAlbedo = 0.98f;
        const int MortonBits = 10;

        static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int s_colorId = Shader.PropertyToID("_Color");

        readonly List<Source> _sources = new List<Source>();
        GpuBox[] _boxes = Array.Empty<GpuBox>();
        PackedHalf4[] _surfaces = Array.Empty<PackedHalf4>();
        float _minHalfSize;

        public int Count => _sources.Count;
        public GpuBox[] Boxes => _boxes;
        public PackedHalf4[] Surfaces => _surfaces;

        /// <summary>Finds every mesh renderer on the given layers, active or not, and fits its box.</summary>
        public void Collect(int layerMask, float minHalfSize) {
            _minHalfSize = minHalfSize;
            _sources.Clear();
            MeshRenderer[] renderers = UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include);
            foreach (MeshRenderer renderer in renderers) {
                if ((layerMask & (1 << renderer.gameObject.layer)) == 0
                    || (renderer.gameObject.hideFlags & HideFlags.HideInHierarchy) != 0
                    || !renderer.TryGetComponent(out MeshFilter filter)
                    || filter.sharedMesh == null) {
                    continue;
                }
                _sources.Add(new Source { Renderer = renderer, Filter = filter, Transform = renderer.transform });
            }
            SortSpatially();

            _boxes = new GpuBox[_sources.Count];
            _surfaces = new PackedHalf4[_sources.Count];
            for (int i = 0; i < _sources.Count; i++) {
                Refit(i);
                _surfaces[i] = PackedHalf4.From(AlbedoOf(_sources[i].Renderer));
            }
        }

        /// <summary>
        /// Refits every box whose renderer moved, was scaled, or was switched on or off since the last call,
        /// and lists their indices in <paramref name="changed"/>.
        /// </summary>
        public void FindChanges(List<int> changed) {
            changed.Clear();
            for (int i = 0; i < _sources.Count; i++) {
                Source source = _sources[i];
                bool active = IsActive(source);
                if (active == source.Active && (!active || source.Transform.localToWorldMatrix == source.LocalToWorld)) {
                    continue;
                }
                Refit(i);
                changed.Add(i);
            }
        }

        void Refit(int index) {
            Source source = _sources[index];
            source.Active = IsActive(source);
            _boxes[index] = default;
            if (source.Active) {
                source.LocalToWorld = source.Transform.localToWorldMatrix;
                if (BoxFit.TryFit(source.LocalToWorld, source.Filter.sharedMesh.bounds, _minHalfSize, out GpuBox box)) {
                    _boxes[index] = box;
                }
            }
            _sources[index] = source;
        }

        static bool IsActive(Source source) =>
            source.Renderer != null && source.Renderer.enabled && source.Renderer.gameObject.activeInHierarchy
            && source.Filter != null && source.Filter.sharedMesh != null;

        /// <summary>
        /// The renderer's base colour, averaged over its materials, in linear space. Textures are not read
        /// yet: a textured material counts as its tint colour.
        /// </summary>
        static Vector4 AlbedoOf(Renderer renderer) {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            Color sum = Color.black;
            int count = 0;
            foreach (Material material in renderer.sharedMaterials) {
                if (material == null) {
                    continue;
                }
                Color color = material.HasProperty(s_baseColorId) ? material.GetColor(s_baseColorId)
                    : material.HasProperty(s_colorId) ? material.GetColor(s_colorId)
                    : Color.gray;
                sum += linear ? color.linear : color;
                count++;
            }
            Color albedo = count > 0 ? sum / count : (linear ? Color.gray.linear : Color.gray);
            return new Vector4(
                Mathf.Clamp(albedo.r, 0f, MaxAlbedo),
                Mathf.Clamp(albedo.g, 0f, MaxAlbedo),
                Mathf.Clamp(albedo.b, 0f, MaxAlbedo),
                1f);
        }

        void SortSpatially() {
            int count = _sources.Count;
            if (count < 2) {
                return;
            }
            var centers = new Vector3[count];
            Vector3 min = Vector3.positiveInfinity;
            Vector3 max = Vector3.negativeInfinity;
            for (int i = 0; i < count; i++) {
                centers[i] = _sources[i].Renderer.bounds.center;
                min = Vector3.Min(min, centers[i]);
                max = Vector3.Max(max, centers[i]);
            }
            Vector3 size = max - min;
            float scale = ((1 << MortonBits) - 1) / Mathf.Max(Mathf.Max(size.x, size.y), Mathf.Max(size.z, 1e-6f));

            var keys = new uint[count];
            var order = new int[count];
            for (int i = 0; i < count; i++) {
                Vector3 cell = (centers[i] - min) * scale;
                keys[i] = Spread((uint)cell.x) | (Spread((uint)cell.y) << 1) | (Spread((uint)cell.z) << 2);
                order[i] = i;
            }
            Array.Sort(keys, order);

            var sorted = new Source[count];
            for (int i = 0; i < count; i++) {
                sorted[i] = _sources[order[i]];
            }
            _sources.Clear();
            _sources.AddRange(sorted);
        }

        /// <summary>Spreads the low 10 bits of <paramref name="value"/> to every third bit, for a Morton code.</summary>
        static uint Spread(uint value) {
            value &= 0x3FF;
            value = (value | (value << 16)) & 0x030000FF;
            value = (value | (value << 8)) & 0x0300F00F;
            value = (value | (value << 4)) & 0x030C30C3;
            value = (value | (value << 2)) & 0x09249249;
            return value;
        }
    }
}
