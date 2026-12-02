using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.SimpleGi {
    /// <summary>
    /// The scene as boxes: one per mesh renderer, fitted to its mesh bounds. <see cref="Collect"/> puts the boxes in
    /// spatial (Morton) order, so boxes near each other in the world are near each other in memory;
    /// <see cref="Refresh"/> keeps that order and adds new boxes after it, in their own spatial order.
    /// </summary>
    sealed class SceneBoxes {
        struct Source {
            public MeshRenderer Renderer;
            public MeshFilter Filter;
            public Transform Transform;
            public Matrix4x4 LocalToWorld;
            public bool Active;
            /// <summary>The mesh its box, coverage and texel layout were made from.</summary>
            public Mesh Mesh;
            /// <summary>The materials its albedo was taken from.</summary>
            public Material[] Materials;
            /// <summary>Its part of the texel layout, from its coverage; null until <see cref="BuildParts"/>.</summary>
            public TexelLayout.Box Part;
        }

        const int MortonBits = 10;

        static readonly int s_baseColorId = Shader.PropertyToID("_BaseColor");
        static readonly int s_colorId = Shader.PropertyToID("_Color");
        static readonly int s_baseMapId = Shader.PropertyToID("_BaseMap");
        static readonly int s_mainTexId = Shader.PropertyToID("_MainTex");

        readonly List<Source> _sources = new List<Source>();
        readonly List<SurfaceAlbedo.TexturedSurface> _texturedSurfaces = new List<SurfaceAlbedo.TexturedSurface>();
        GpuBox[] _boxes = Array.Empty<GpuBox>();
        PackedHalf4[] _surfaces = Array.Empty<PackedHalf4>();
        float _minHalfSize;

        public int Count => _sources.Count;
        public GpuBox[] Boxes => _boxes;
        /// <summary>Each box's albedo from its untextured materials; <see cref="TexturedSurfaces"/> adds the rest on the GPU.</summary>
        public PackedHalf4[] Surfaces => _surfaces;

        /// <summary>The textured materials of every box, for <see cref="SurfaceAlbedo.Apply"/>.</summary>
        public List<SurfaceAlbedo.TexturedSurface> TexturedSurfaces => _texturedSurfaces;

        /// <summary>Every box's part of the texel layout, in box order, once <see cref="BuildParts"/> has made them.</summary>
        public TexelLayout.Box[] Parts {
            get {
                var parts = new TexelLayout.Box[_sources.Count];
                for (int i = 0; i < parts.Length; i++) {
                    parts[i] = _sources[i].Part;
                }
                return parts;
            }
        }

        /// <summary>Finds every mesh renderer on the given layers, active or not, and fits its box, all anew.</summary>
        public void Collect(int layerMask, float minHalfSize) {
            _minHalfSize = minHalfSize;
            _sources.Clear();
            foreach (MeshRenderer renderer in UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include)) {
                if (TryCreateSource(renderer, layerMask, out Source source)) {
                    _sources.Add(source);
                }
            }
            SortSpatially(_sources);

            _boxes = new GpuBox[_sources.Count];
            for (int i = 0; i < _sources.Count; i++) {
                Refit(i);
            }
            TakeAlbedo();
        }

        /// <summary>
        /// Finds the mesh renderers on the given layers again, keeping the boxes it already has: a box whose renderer is
        /// still there with the same mesh keeps its place in the order, its box as last fitted, and its part of the texel
        /// layout. Boxes whose renderer was destroyed, left the layers or lost its mesh are dropped, and new renderers'
        /// boxes come after the kept ones (a renderer whose mesh changed counts as dropped and new). Every box's albedo is
        /// taken again.
        /// </summary>
        /// <param name="previousOf">Per box now: its index before, or -1 for a new box.</param>
        /// <param name="dropped">The dropped boxes, as they were.</param>
        /// <param name="restyled">Kept boxes whose renderer's materials changed.</param>
        public void Refresh(int layerMask, List<int> previousOf, List<GpuBox> dropped, List<int> restyled) {
            previousOf.Clear();
            dropped.Clear();
            restyled.Clear();
            var found = new List<Source>();
            var foundRenderers = new HashSet<MeshRenderer>();
            foreach (MeshRenderer renderer in UnityEngine.Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include)) {
                if (TryCreateSource(renderer, layerMask, out Source source)) {
                    found.Add(source);
                    foundRenderers.Add(renderer);
                }
            }

            var kept = new List<Source>(_sources.Count);
            var keptBoxes = new List<GpuBox>(_sources.Count);
            for (int i = 0; i < _sources.Count; i++) {
                Source source = _sources[i];
                bool stays = source.Renderer != null && foundRenderers.Contains(source.Renderer)
                    && source.Renderer.TryGetComponent(out MeshFilter filter) && filter == source.Filter
                    && filter.sharedMesh == source.Mesh;
                if (!stays) {
                    dropped.Add(_boxes[i]);
                    if (source.Renderer != null) {
                        source.Renderer.SetShaderUserValue(0u);
                    }
                    continue;
                }
                foundRenderers.Remove(source.Renderer);
                if (!SameMaterials(source.Materials, source.Renderer.sharedMaterials)) {
                    restyled.Add(kept.Count);
                }
                previousOf.Add(i);
                kept.Add(source);
                keptBoxes.Add(_boxes[i]);
            }

            var added = new List<Source>();
            foreach (Source source in found) {
                if (foundRenderers.Contains(source.Renderer)) {
                    added.Add(source);
                }
            }
            SortSpatially(added);

            _sources.Clear();
            _sources.AddRange(kept);
            _sources.AddRange(added);
            _boxes = new GpuBox[_sources.Count];
            keptBoxes.CopyTo(_boxes);
            for (int i = kept.Count; i < _sources.Count; i++) {
                previousOf.Add(-1);
                Refit(i);
            }
            TakeAlbedo();
        }

        /// <summary>
        /// Gives every box without a part of the texel layout its part: its coverage drawn on the GPU (one wait for all of
        /// them), its texel counts from its size now, and its surfaces labelled. Boxes that have a part keep it.
        /// </summary>
        public void BuildParts(Material draw, ComputeShader pack, float texelSize, int maxPerSide) {
            if (FindMissingParts(out List<int> missing, out Renderer[] renderers, out int[] subMeshCounts, out GpuBox[] boxes)) {
                SetParts(missing, boxes, BoxCoverage.Capture(renderers, subMeshCounts, boxes, draw, pack), texelSize, maxPerSide);
            }
        }

        /// <summary>
        /// <see cref="BuildParts"/> without waiting for the GPU. <paramref name="wanted"/> is asked when the coverage arrives:
        /// false, when the boxes have been collected again since, drops it. <paramref name="done"/> follows once every box has its
        /// part; boxes whose coverage could not be read are solid.
        /// </summary>
        public void BuildPartsLater(Material draw, ComputeShader pack, float texelSize, int maxPerSide, System.Func<bool> wanted,
            System.Action done) {
            if (!FindMissingParts(out List<int> missing, out Renderer[] renderers, out int[] subMeshCounts, out GpuBox[] boxes)) {
                done();
                return;
            }
            BoxCoverage.CaptureLater(renderers, subMeshCounts, boxes, draw, pack, coverage => {
                if (!wanted()) {
                    return;
                }
                if (coverage == null) {
                    Debug.LogWarning("Simple GI could not read where the meshes cover their boxes, so every box is solid.");
                }
                SetParts(missing, boxes, coverage ?? BoxCoverage.AllCovered(boxes.Length), texelSize, maxPerSide);
                done();
            });
        }

        bool FindMissingParts(out List<int> missing, out Renderer[] renderers, out int[] subMeshCounts, out GpuBox[] boxes) {
            missing = new List<int>();
            for (int i = 0; i < _sources.Count; i++) {
                if (_sources[i].Part == null) {
                    missing.Add(i);
                }
            }
            renderers = new Renderer[missing.Count];
            subMeshCounts = new int[missing.Count];
            boxes = new GpuBox[missing.Count];
            for (int k = 0; k < missing.Count; k++) {
                Source source = _sources[missing[k]];
                renderers[k] = source.Renderer;
                subMeshCounts[k] = source.Mesh != null ? source.Mesh.subMeshCount : 0;
                boxes[k] = _boxes[missing[k]];
            }
            return missing.Count > 0;
        }

        void SetParts(List<int> missing, GpuBox[] boxes, uint[] coverage, float texelSize, int maxPerSide) {
            for (int k = 0; k < missing.Count; k++) {
                Source source = _sources[missing[k]];
                Vector3 halfSize = boxes[k].HalfSize;
                source.Part = new TexelLayout.Box(FaceTexels.Counts(halfSize, texelSize, maxPerSide),
                    BoxCoverage.IsOpen(coverage, k), coverage, k, halfSize);
                _sources[missing[k]] = source;
            }
        }

        static bool TryCreateSource(MeshRenderer renderer, int layerMask, out Source source) {
            source = default;
            if ((layerMask & (1 << renderer.gameObject.layer)) == 0
                || (renderer.gameObject.hideFlags & HideFlags.HideInHierarchy) != 0
                || !renderer.TryGetComponent(out MeshFilter filter)
                || filter.sharedMesh == null) {
                return false;
            }
            source = new Source { Renderer = renderer, Filter = filter, Transform = renderer.transform, Mesh = filter.sharedMesh };
            return true;
        }

        static bool SameMaterials(Material[] before, Material[] now) {
            if (before == null || before.Length != now.Length) {
                return false;
            }
            for (int i = 0; i < now.Length; i++) {
                if (before[i] != now[i]) {
                    return false;
                }
            }
            return true;
        }

        /// <summary>Takes every box's albedo from its renderer's materials (the untextured part, and the textured list).</summary>
        void TakeAlbedo() {
            _texturedSurfaces.Clear();
            _surfaces = new PackedHalf4[_sources.Count];
            for (int i = 0; i < _sources.Count; i++) {
                Source source = _sources[i];
                source.Materials = source.Renderer != null ? source.Renderer.sharedMaterials : Array.Empty<Material>();
                _sources[i] = source;
                _surfaces[i] = PackedHalf4.From(UntexturedAlbedoOf(source.Materials, i));
            }
        }

        /// <summary>
        /// Tells every renderer which box is its own, through its shader user value (box index + 1; Simple GI/Lit
        /// reads it as <c>unity_RendererUserValue</c>). Call it again whenever the boxes are collected.
        /// </summary>
        public void AssignRendererValues() {
            for (int i = 0; i < _sources.Count; i++) {
                if (_sources[i].Renderer != null) {
                    _sources[i].Renderer.SetShaderUserValue((uint)i + 1u);
                }
            }
        }

        /// <summary>Sets every renderer's shader user value back to 0, so Simple GI/Lit gives it URP's ambient light.</summary>
        public void ClearRendererValues() {
            foreach (Source source in _sources) {
                if (source.Renderer != null) {
                    source.Renderer.SetShaderUserValue(0u);
                }
            }
        }

        /// <summary>
        /// Refits every box whose renderer moved, was scaled, or was switched on or off since the last call,
        /// and lists their indices in <paramref name="changed"/> and each one's box before the change in
        /// <paramref name="previous"/>.
        /// </summary>
        public void FindChanges(List<int> changed, List<GpuBox> previous) {
            changed.Clear();
            previous.Clear();
            for (int i = 0; i < _sources.Count; i++) {
                Source source = _sources[i];
                bool active = IsActive(source);
                if (active == source.Active && (!active || source.Transform.localToWorldMatrix == source.LocalToWorld)) {
                    continue;
                }
                previous.Add(_boxes[i]);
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
        /// The renderer's albedo averaged over its materials, in linear space, from its untextured materials only.
        /// Each textured material (a <c>_BaseMap</c> or <c>_MainTex</c>) is listed in <see cref="TexturedSurfaces"/>
        /// instead, for the GPU to add as base colour times the texture's average colour.
        /// </summary>
        Vector4 UntexturedAlbedoOf(Material[] materials, int box) {
            bool linear = QualitySettings.activeColorSpace == ColorSpace.Linear;
            int count = 0;
            foreach (Material material in materials) {
                if (material != null) {
                    count++;
                }
            }
            if (count == 0) {
                Color gray = linear ? Color.gray.linear : Color.gray;
                return new Vector4(gray.r, gray.g, gray.b, 1f);
            }
            Color sum = Color.black;
            foreach (Material material in materials) {
                if (material == null) {
                    continue;
                }
                Color color = material.HasProperty(s_baseColorId) ? material.GetColor(s_baseColorId)
                    : material.HasProperty(s_colorId) ? material.GetColor(s_colorId)
                    : Color.gray;
                color = (linear ? color.linear : color) / count;
                Texture texture = material.HasProperty(s_baseMapId) ? material.GetTexture(s_baseMapId)
                    : material.HasProperty(s_mainTexId) ? material.GetTexture(s_mainTexId)
                    : null;
                if (texture != null) {
                    _texturedSurfaces.Add(new SurfaceAlbedo.TexturedSurface {
                        Texture = texture, Box = box, Color = new Vector3(color.r, color.g, color.b),
                    });
                } else {
                    sum += color;
                }
            }
            return new Vector4(
                Mathf.Clamp(sum.r, 0f, SurfaceAlbedo.MaxAlbedo),
                Mathf.Clamp(sum.g, 0f, SurfaceAlbedo.MaxAlbedo),
                Mathf.Clamp(sum.b, 0f, SurfaceAlbedo.MaxAlbedo),
                1f);
        }

        static void SortSpatially(List<Source> sources) {
            int count = sources.Count;
            if (count < 2) {
                return;
            }
            var centers = new Vector3[count];
            Vector3 min = Vector3.positiveInfinity;
            Vector3 max = Vector3.negativeInfinity;
            for (int i = 0; i < count; i++) {
                centers[i] = sources[i].Renderer.bounds.center;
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
                sorted[i] = sources[order[i]];
            }
            sources.Clear();
            sources.AddRange(sorted);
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
