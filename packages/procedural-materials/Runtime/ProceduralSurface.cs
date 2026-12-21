using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using Unity.Profiling;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>Which way courses or boards run.</summary>
    public enum SurfaceDirection {
        /// <summary>Courses are level; boards follow each face's longest side.</summary>
        Automatic,
        /// <summary>Along this object's X axis, on the faces that axis is not square to.</summary>
        AlongX,
        AlongY,
        AlongZ,
    }

    /// <summary>
    /// Gives every Mesh Renderer below it a surface type, except those below another Procedural Surface. The renderers get
    /// generated materials, and copies of their meshes with UVs that fit the type to them all together: walls run on
    /// across objects and bricks interlock at corners. Renderers whose copies come out the same, as those of copies of an
    /// object with a surface of its own, share one. The scene keeps its own meshes and materials: they are put back
    /// when this is disabled, and while the scene is saved. A built scene is fitted as it is built. While
    /// <see cref="ProceduralTextureCache.CacheTextures"/> is on, per pixel materials give way to baked ones as those are ready.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Procedural Surface")]
    public sealed partial class ProceduralSurface : MonoBehaviour {
        // The fitted meshes of all surfaces. Kept when Play mode starts and stops: it owns meshes that surfaces have
        // taken and will give back.
        [NoAutoStaticsCleanup]
        static readonly FittedMeshes s_meshes = new FittedMeshes(HideFlags.DontSave);
        [NoAutoStaticsCleanup] // The profiler marker is reused across play sessions.
        static readonly ProfilerMarker s_refreshMarker = new ProfilerMarker("Procedural Surface.Refresh");

        [Serializable]
        public struct MaterialException {
            [Tooltip("Where a renderer has this material,")]
            public Material Material;
            [Tooltip("it gets this type instead.")]
            public SurfaceType Type;
        }

        /// <summary>
        /// How a surface is lit in place of its own settings, for code that switches a scene's lighting: see <see cref="ShownLighting"/>.
        /// </summary>
        public sealed class Lighting {
            public bool BakedGi;
            public Material Template;
            /// <summary>As <see cref="ProceduralSurface.PerPixelRenderers"/>; null: none.</summary>
            public ICollection<MeshRenderer> PerPixelRenderers;
            /// <summary>
            /// For a material now on a renderer, the one that the surface's exceptions name, where that code swapped it; null: itself.
            /// </summary>
            public Func<Material, Material> Original;
        }

        // What one renderer had, and was given.
        class Change {
            public MeshRenderer Renderer;
            public MeshFilter Filter;
            public Mesh Mesh, Copy;
            public Material[] Materials, Given;
            // The way to the renderer from its surface, child by child, by which a copy of the surface finds its own.
            public int[] Path;
        }

        [SerializeField] SurfaceType _type;
        [SerializeField, Tooltip("Optional: other types for the renderers' materials, for a model in one piece.")]
        List<MaterialException> _exceptions = new List<MaterialException>();
        [SerializeField] SurfaceDirection _direction;
        [SerializeField, Tooltip("The material to copy, which decides the shader. Empty: the package's URP Lit one.")]
        Material _template;
        [SerializeField, Tooltip("Optional, with a Template: the renderers whose per pixel types are drawn per pixel all the same, such as those that read a lightmap, while the others need the Template's shader. Cached textures get the Template.")]
        List<MeshRenderer> _perPixelRenderers = new List<MeshRenderer>();
        [SerializeField, Tooltip("The surfaces read the light of the com.acurati.baked-gi package, per pixel and, when textures are baked or cached, with them. Without the package they are lit as URP's Lit. Not for a Template of your own, which decides its shader.")]
        bool _bakedGi;
        // A duplicate of this object, or a prefab made from it, copies the generated references and needs the changes to
        // put the originals back: it finds them in s_made by this key. The list itself is not serialized: Unity keeps a
        // prefab instance's overrides for the entries of a list after it is emptied, and saves them into the scene.
        // Empty in a saved scene.
        [SerializeField, HideInInspector] string _dressed = "";
        // Every surface's changes as it last made them. Kept when Play mode starts and stops, for a prefab made just before.
        [NoAutoStaticsCleanup]
        static readonly Dictionary<string, List<Change>> s_made = new Dictionary<string, List<Change>>();
        string _key;
        [NonSerialized] Lighting _shown;
        readonly List<Change> _changes = new List<Change>();
        // The renderers whose meshes were fitted as the scene was built, or loaded for Play mode: they need materials only.
        [SerializeField, HideInInspector] List<MeshRenderer> _fitted = new List<MeshRenderer>();

        // A per pixel material on show until the baked one that is to take its place is ready.
        struct Waiting {
            public int Change, Slot;
            public Material Cached;
        }

        readonly List<Material> _held = new List<Material>();
        readonly List<Waiting> _waiting = new List<Waiting>();
        // ProceduralTextureCache.CacheTextures as the materials were last given.
        bool _cached;
        readonly List<Mesh> _copies = new List<Mesh>();
        readonly List<SurfaceType> _watched = new List<SurfaceType>();
        bool _dirty, _suspended;
        int _signature;
        SurfaceFitter.Report _report;
        readonly List<MeshRenderer> _pieces = new List<MeshRenderer>();
        Vector3 _origin;

        public SurfaceType Type {
            get => _type;
            set {
                _type = value;
                Refresh();
            }
        }

        public SurfaceDirection Direction {
            get => _direction;
            set {
                _direction = value;
                Refresh();
            }
        }

        /// <summary>
        /// Whether surfaces without a template of their own use materials that read Baked GI's light, per pixel or baked.
        /// </summary>
        public bool BakedGi {
            get => _bakedGi;
            set {
                _bakedGi = value;
                Refresh();
            }
        }

        public Material Template {
            get => _template;
            set {
                _template = value;
                Refresh();
            }
        }

        /// <summary>
        /// With a <see cref="Template"/>: the renderers whose per pixel types are drawn per pixel all the same. Their shaders read what URP's Lit
        /// reads, a lightmap among it, but no more: a template may have a shader that lights what has no lightmap. Where
        /// <see cref="ProceduralTextureCache.CacheTextures"/> is on they get textures as the others do. Call <see cref="Refresh"/> after a change.
        /// </summary>
        public List<MeshRenderer> PerPixelRenderers => _perPixelRenderers;

        /// <summary>
        /// Lighting to show in place of <see cref="BakedGi"/>, <see cref="Template"/> and <see cref="PerPixelRenderers"/>; null: the surface's own. Never saved,
        /// and not copied with the object.
        /// </summary>
        public Lighting ShownLighting {
            get => _shown;
            set {
                _shown = value;
                Refresh();
            }
        }

        public List<MaterialException> Exceptions => _exceptions;

        /// <summary>Faces that kept their old UVs because they share vertices with other faces: rounded shapes.</summary>
        public int UnfittedFaces => _report?.Unfitted ?? 0;

        /// <summary>Edges inside walls, such as a window's sides, that cut through a brick, and by how much.</summary>
        public IEnumerable<string> Misses => _report == null ? Enumerable.Empty<string>()
            : _report.Misses.Where(m => _pieces[m.Piece] != null)
                .Select(m => $"{Name(_pieces[m.Piece])}: {m.Metres * 1000f:F0} mm");

        // A model child says little: its root's name does.
        string Name(Renderer renderer) {
            Transform t = renderer.transform;
            return t.name == "Model" && t != transform && t.parent != null ? t.parent.name : t.name;
        }

        void OnEnable() {
            _suspended = false;
            // A surface above may hold renderers that are this one's from now on: it gives them back first, or this one
            // would take its copies for the originals, and a save would store no mesh at all.
            List<ProceduralSurface> above = HoldersOfMine();
            foreach (ProceduralSurface surface in above) {
                surface.Restore();
            }
            Apply();
            foreach (ProceduralSurface surface in above) {
                surface.Apply();
            }
        }

        // The surfaces higher up that have given materials or meshes to renderers under this one.
        List<ProceduralSurface> HoldersOfMine() {
            var holders = new List<ProceduralSurface>();
            for (Transform t = transform.parent; t != null; t = t.parent) {
                if (t.TryGetComponent(out ProceduralSurface surface)
                    && surface._changes.Any(c => c.Renderer != null && c.Renderer.transform.IsChildOf(transform))) {
                    holders.Add(surface);
                }
            }
            return holders;
        }

        void OnDisable() => Restore();

        void OnValidate() => MarkDirty();

        void OnTransformChildrenChanged() => MarkDirty();

        /// <summary>Whether per pixel materials still wait for the baked ones that are to take their places.</summary>
        internal bool Caching => _waiting.Count > 0;

        void Update() {
            if (!_suspended && (_dirty || _cached != ProceduralTextureCache.CacheTextures
                || (!Application.isPlaying && Signature() != _signature))) {
                Refresh();
            }
            ShowCached();
        }

        // Puts each baked material that has become ready in the place of its per pixel one.
        internal void ShowCached() {
            bool swapped = false;
            for (int i = _waiting.Count - 1; i >= 0; i--) {
                Waiting waiting = _waiting[i];
                // Destroyed by ProceduralTextureCache.Clear, as the per pixel material then is.
                if (waiting.Cached == null) {
                    _waiting.RemoveAt(i);
                    continue;
                }
                if (!ProceduralTextureCache.IsReady(waiting.Cached)) {
                    continue;
                }
                _waiting.RemoveAt(i);
                Change change = _changes[waiting.Change];
                if (change.Renderer == null) {
                    continue;
                }
                Material shown = change.Given[waiting.Slot];
                Material[] current = change.Renderer.sharedMaterials;
                // A material set by hand since stays.
                if (waiting.Slot < current.Length && current[waiting.Slot] == shown) {
                    current[waiting.Slot] = waiting.Cached;
                    change.Renderer.sharedMaterials = current;
                    change.Given[waiting.Slot] = waiting.Cached;
                    _held.Remove(shown);
                    ProceduralTextureCache.Release(shown);
                    swapped = true;
                }
            }
            if (swapped) {
                _signature = Signature();
            }
#if UNITY_EDITOR
            // Outside Play mode nothing else would call Update again.
            if (_waiting.Count > 0 && !Application.isPlaying) {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            }
#endif
        }

        /// <summary>Fits and textures the renderers again: after changing meshes, scales or children from code.</summary>
        public void Refresh() {
            using var sample = s_refreshMarker.Auto();
            if (isActiveAndEnabled && !_suspended) {
                Apply();
            }
        }

        /// <summary>
        /// Puts the originals back until <see cref="Resume"/>: for saving, and for code that changes the renderers' own materials or several of
        /// this surface's settings at once. Enabling the surface resumes it too.
        /// </summary>
        public void Suspend() {
            _suspended = true;
            Restore();
        }

        /// <summary>Fits and textures the renderers again after <see cref="Suspend"/>.</summary>
        public void Resume() {
            if (_suspended) {
                _suspended = false;
                Refresh();
            }
        }

        /// <summary>
        /// Writes the originals back into a prefab asset that was made from a surfaced object, which stored the key to the
        /// changes and nothing where the generated meshes and materials were. False if there was nothing to repair.
        /// </summary>
        internal bool RepairAsset() {
            if (_dressed.Length == 0 || !s_made.ContainsKey(_dressed)) {
                return false;
            }
            Restore();
            return true;
        }

        // A player makes no prefabs, and has copied what it will of a destroyed surface.
        void OnDestroy() {
            if (!Application.isEditor && _key != null) {
                s_made.Remove(_key);
            }
        }

        void MarkDirty() {
            _dirty = true;
#if UNITY_EDITOR
            if (!Application.isPlaying) {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            }
#endif
        }

        // One renderer to fit: what it has now, and the type of each of its materials.
        class Target {
            public MeshRenderer Renderer;
            public MeshFilter Filter;
            public Mesh Mesh, Copy;
            public Material[] Materials;
            public SurfaceType[] Types;
        }

        void Apply() {
            Restore();
            _dirty = false;
            _cached = ProceduralTextureCache.CacheTextures;
#if UNITY_EDITOR
            // A scene that is being built is fitted by BakeFit, and gets its materials when it runs.
            if (!Application.isPlaying && UnityEditor.BuildPipeline.isBuildingPlayer) {
                return;
            }
#endif
            Watch(_type);
            foreach (MaterialException exception in _exceptions) {
                Watch(exception.Type);
            }
            if (_fitted.Count > 0) {
                foreach (MeshRenderer renderer in _fitted) {
                    if (renderer != null && Owns(renderer)) {
                        Materials(renderer, null, null, renderer.sharedMaterials);
                    }
                }
            } else {
                List<Target> targets = Collect();
                // A spawned prefab may have brought its fit. While editing it is fitted anew, so that changes show.
                if (!Application.isPlaying || !TryStoredFit(targets)) {
                    // The Editor reads any mesh while not playing; a player only readable ones.
                    if (Application.isPlaying) {
                        LeaveUnreadable(targets);
                    }
                    FitMeshes(targets, s_meshes);
                    _copies.AddRange(targets.Select(t => t.Copy));
                }
                foreach (Target target in targets) {
                    target.Filter.sharedMesh = target.Copy;
                    Materials(target.Renderer, target.Filter, target, target.Materials);
                }
            }
            if (_changes.Count > 0) {
                _key ??= Guid.NewGuid().ToString("N");
                s_made[_key] = new List<Change>(_changes);
                _dressed = _key;
            }
            _signature = Signature();
            // Those that are ready at once are swapped before anything is drawn.
            ShowCached();
        }

        /// <summary>
        /// Fits the meshes for good, in a scene that is being built or has been loaded for Play mode: the fitted meshes
        /// become the scene's, so a player needs no readable meshes, and static batching sees them.
        /// </summary>
        /// <param name="meshes">The scene's fitted meshes, so that its surfaces share those that come out the same.</param>
        internal void BakeFit(FittedMeshes meshes) {
            Restore();
            _fitted.Clear();
            // The scene's own fit takes over from a prefab's, whose meshes are then left out of the build.
            _prefabFit = new PrefabFit();
            List<Target> targets = Collect();
            FitMeshes(targets, meshes);
            foreach (Target target in targets) {
                target.Filter.sharedMesh = target.Copy;
                _fitted.Add(target.Renderer);
            }
            if (Application.isPlaying) {
                Refresh();
            }
        }

        static void LeaveUnreadable(List<Target> targets) => targets.RemoveAll(target => {
            if (target.Mesh.isReadable) {
                return false;
            }
            Debug.LogWarning($"{target.Renderer.name}'s mesh {target.Mesh.name} is not readable, so its procedural surface " +
                "cannot fit it: turn on Read/Write in the model's import settings, or, for a spawned prefab, Fit In " +
                "Prefab on its Procedural Surface.", target.Renderer);
            return true;
        });

        List<Target> Collect() {
            var targets = new List<Target>();
            foreach (MeshRenderer renderer in Covered()) {
                if (!renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) {
                    continue;
                }
                Mesh mesh = filter.sharedMesh;
                Material[] materials = renderer.sharedMaterials;
                SurfaceType[] types = TypesFor(materials);
                if (types.All(t => t == null)) {
                    continue;
                }
                // A batched renderer's mesh is the whole batch, merged: a scene's own are fitted before it is made.
                if (renderer.isPartOfStaticBatch || mesh.name.StartsWith("Combined Mesh")) {
                    Debug.LogWarning($"{renderer.name} is statically batched, so its procedural surface cannot give it UVs: " +
                        "turn off its Batching Static.", renderer);
                    continue;
                }
                targets.Add(new Target { Renderer = renderer, Filter = filter, Mesh = mesh, Materials = materials, Types = types });
            }
            return targets;
        }

        // Fits all targets together, and takes each its copy of its mesh.
#if UNITY_EDITOR
        // Saving and Play transitions restore the authored meshes. Keep only the CPU fit,
        // never a scene object or generated mesh, so the next copy can reuse the same result.
        sealed class EditorFit {
            internal SurfaceFitter.Report Report;
            internal (Vector2[] uv, Vector4[] tangents, Vector3[] solid)[] Output;
            internal long Bytes;
        }

        // Survive no-domain-reload Play transitions. Bound both retained vertex data and report count.
        [NoAutoStaticsCleanup] static readonly Dictionary<Hash128, EditorFit> s_fits = new();
        [NoAutoStaticsCleanup] static readonly Queue<Hash128> s_order = new();
        [NoAutoStaticsCleanup] static long s_fitBytes;

        internal static SurfaceFitter.Report FitForEditor(List<SurfaceFitter.Piece> pieces, Vector3 axis) {
            const long budget = 32 * 1024 * 1024;
            var key = new Hash128();
            key.Append(ref axis);
            long bytes = 0;
            foreach (var piece in pieces) {
                key.Append(ref piece.ToMetres);
                key.Append(piece.Positions.Length);
                key.Append(piece.Positions);
                key.Append(piece.Uvs);
                key.Append(piece.Tangents);
                bytes += piece.Positions.Length * (piece.Solid == null ? 24L : 36L);
                key.Append(piece.Parts.Count);
                foreach (var part in piece.Parts) {
                    key.Append(part.Group);
                    key.Append(part.Triangles.Length);
                    key.Append(part.Triangles);
                    var p = part.Pattern.Value;
                    key.Append(ref p.TileSize);
                    key.Append(ref p.TileTexels);
                    key.Append(ref p.Step);
                    key.Append(p.Gap);
                    key.Append(ref p.Period);
                    key.Append(p.Alternates ? 1 : 0);
                    key.Append(p.Solid ? 1 : 0);
                    key.Append(ref p.MaxStretch);
                    key.Append((int)p.CutAcross);
                    key.Append((int)p.CutUp);
                    key.Append((int)p.Up);
                }
            }
            if (s_fits.TryGetValue(key, out var cached)) {
                for (int i = 0; i < pieces.Count; i++) {
                    var piece = pieces[i];
                    (piece.Uvs, piece.Tangents, piece.Solid) = cached.Output[i];
                }
                return cached.Report;
            }
            var report = SurfaceFitter.Fit(pieces, axis);
            if (bytes > budget || bytes == 0) return report;
            while (s_fits.Count >= 64 || s_fitBytes + bytes > budget) {
                var old = s_order.Dequeue();
                s_fitBytes -= s_fits[old].Bytes;
                s_fits.Remove(old);
            }
            s_order.Enqueue(key);
            s_fitBytes += bytes;
            s_fits.Add(key, new EditorFit {
                Report = report, Bytes = bytes,
                Output = pieces.Select(p => (p.Uvs, p.Tangents, p.Solid)).ToArray(),
            });
            return report;
        }
#endif

        void FitMeshes(List<Target> targets, FittedMeshes meshes) {
            _origin = transform.position;
            Vector3 runAxis = RunAxis();
            var groups = new List<SurfaceType>();
            var pieces = new List<SurfaceFitter.Piece>();
            _pieces.Clear();
            foreach (Target target in targets) {
                Mesh mesh = target.Mesh;
                Vector2[] uvs = mesh.uv;
                if (uvs.Length != mesh.vertexCount) {
                    uvs = new Vector2[mesh.vertexCount];
                }
                Vector4[] tangents = mesh.tangents;
                if (tangents.Length != mesh.vertexCount) {
                    tangents = new Vector4[mesh.vertexCount];
                }
                var parts = new List<SurfaceFitter.Part>();
                for (int s = 0; s < mesh.subMeshCount && s < target.Types.Length; s++) {
                    SurfaceType type = target.Types[s];
                    if (type == null || mesh.GetTopology(s) != MeshTopology.Triangles) {
                        continue;
                    }
                    if (!groups.Contains(type)) {
                        groups.Add(type);
                    }
                    parts.Add(new SurfaceFitter.Part {
                        Triangles = mesh.GetTriangles(s), Pattern = type.Generator.Pattern, Group = groups.IndexOf(type),
                    });
                }
                Vector3[] solid = null;
                foreach (SurfaceFitter.Part part in parts) {
                    if (part.Pattern.Value.Solid && solid == null) {
                        // Faces that cannot be fitted keep their UVs, and read the material by them.
                        Vector2 tile = part.Pattern.Value.TileSize;
                        solid = uvs.Select(uv => new Vector3(uv.x * tile.x, 0f, uv.y * tile.y)).ToArray();
                    }
                }
                pieces.Add(new SurfaceFitter.Piece {
                    Solid = solid,
                    Positions = mesh.vertices, Parts = parts, Uvs = uvs, Tangents = tangents,
                    ToMetres = Matrix4x4.Translate(-_origin) * target.Renderer.transform.localToWorldMatrix,
                });
                _pieces.Add(target.Renderer);
            }
#if UNITY_EDITOR
            _report = UnityEditor.BuildPipeline.isBuildingPlayer
                ? SurfaceFitter.Fit(pieces, runAxis) : FitForEditor(pieces, runAxis);
#else
            _report = SurfaceFitter.Fit(pieces, runAxis);
#endif
            for (int i = 0; i < targets.Count; i++) {
                targets[i].Copy = meshes.Take(targets[i].Mesh, pieces[i]);
            }
        }

        SurfaceType[] TypesFor(Material[] materials) {
            var types = new SurfaceType[materials.Length];
            for (int i = 0; i < types.Length; i++) {
                SurfaceType type = TypeFor(materials[i]);
                types[i] = type != null && type.Generator != null ? type : null;
            }
            return types;
        }

        // Gives a renderer its generated materials, and notes what it had.
        void Materials(MeshRenderer renderer, MeshFilter filter, Target target, Material[] materials) {
            SurfaceType[] types = target != null ? target.Types : TypesFor(materials);
            var given = (Material[])materials.Clone();
            Material textured = _shown != null ? _shown.Template : _template;
            ICollection<MeshRenderer> perPixel = _shown != null ? _shown.PerPixelRenderers : _perPixelRenderers;
            bool listed = perPixel != null && perPixel.Contains(renderer);
            bool bakedGi = _shown?.BakedGi ?? _bakedGi;
            for (int i = 0; i < given.Length; i++) {
                if (types[i] != null) {
                    // A type that is not per pixel keeps the template, which may read light that the package's own one does not.
                    Material template = listed && ProceduralTextureCache.IsPerPixel(types[i], null) ? null : textured;
                    given[i] = ProceduralTextureCache.Acquire(types[i], template, bakedGi);
                    _held.Add(given[i]);
                    if (_cached && ProceduralTextureCache.IsPerPixel(types[i], template)) {
                        Material cached = ProceduralTextureCache.AcquireBaked(types[i], textured, bakedGi);
                        _held.Add(cached);
                        _waiting.Add(new Waiting { Change = _changes.Count, Slot = i, Cached = cached });
                    }
                }
            }
            _changes.Add(new Change {
                Renderer = renderer, Filter = filter, Mesh = target?.Mesh, Copy = target?.Copy, Materials = materials, Given = given,
                Path = PathTo(renderer.transform),
            });
            renderer.sharedMaterials = given;
        }

        int[] PathTo(Transform t) {
            var path = new List<int>();
            for (; t != transform; t = t.parent) {
                path.Add(t.GetSiblingIndex());
            }
            path.Reverse();
            return path.ToArray();
        }

        // The changes of the surface this one was copied from, as they apply to this one's renderers.
        List<Change> CopiedChanges() {
            var copied = new List<Change>();
            if (!s_made.TryGetValue(_dressed, out List<Change> made)) {
                return copied;
            }
            foreach (Change change in made) {
                Transform t = transform;
                foreach (int child in change.Path) {
                    t = t != null && child < t.childCount ? t.GetChild(child) : null;
                }
                if (t == null || !t.TryGetComponent(out MeshRenderer renderer)) {
                    continue;
                }
                t.TryGetComponent(out MeshFilter filter);
                copied.Add(new Change {
                    Renderer = renderer, Filter = filter, Mesh = change.Mesh, Copy = change.Copy,
                    Materials = change.Materials, Given = change.Given, Path = change.Path,
                });
            }
            return copied;
        }

#if UNITY_EDITOR
        // A prefab instance lists what differs from its prefab, and is rebuilt from that list when the prefab is imported
        // again, as after a reload that changed what a script serializes. A generated material left in the list would be
        // gone by then, and the renderer left without one. Recording takes in the whole instance, this surface included,
        // so it is done once the changes are forgotten.
        static void ListOriginals(List<Component> restored) {
            if (Application.isPlaying) {
                return;
            }
            foreach (Component component in restored) {
                if (component != null && UnityEditor.PrefabUtility.IsPartOfPrefabInstance(component)) {
                    UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(component);
                }
            }
        }
#endif

        void Restore() {
            bool copied = _changes.Count == 0 && _dressed.Length > 0 && _dressed != _key;
            List<Change> changes = copied ? CopiedChanges() : _changes;
            // A prefab asset holds nothing where the generated meshes and materials were.
            bool asset = copied && !gameObject.scene.IsValid();
#if UNITY_EDITOR
            // This surface too, for its key.
            var restored = new List<Component> { this };
            foreach (Change change in changes) {
                restored.Add(change.Renderer);
                restored.Add(change.Filter);
            }
#endif
            foreach (Change change in changes) {
                // Only what is still as it was given: a mesh or material set by hand since stays.
                if (change.Filter != null
                    && (change.Filter.sharedMesh == change.Copy || asset && change.Filter.sharedMesh == null)) {
                    change.Filter.sharedMesh = change.Mesh;
                }
                if (change.Renderer != null) {
                    Material[] current = change.Renderer.sharedMaterials;
                    for (int i = 0; i < current.Length && i < change.Materials.Length; i++) {
                        if (current[i] == change.Given[i] || asset && current[i] == null) {
                            current[i] = change.Materials[i];
                        }
                    }
                    change.Renderer.sharedMaterials = current;
                }
            }
            _changes.Clear();
            _dressed = "";
            _waiting.Clear();
            foreach (Material material in _held) {
                ProceduralTextureCache.Release(material);
            }
            _held.Clear();
            foreach (Mesh copy in _copies) {
                s_meshes.Release(copy);
            }
            _copies.Clear();
            foreach (SurfaceType type in _watched) {
                type.Changed -= MarkDirty;
            }
            _watched.Clear();
            _report = null;
#if UNITY_EDITOR
            ListOriginals(restored);
#endif
        }

        void Watch(SurfaceType type) {
            if (type != null && !_watched.Contains(type)) {
                type.Changed += MarkDirty;
                _watched.Add(type);
            }
        }

        /// <summary>The renderers this surface covers.</summary>
        internal IEnumerable<MeshRenderer> Covered() => GetComponentsInChildren<MeshRenderer>().Where(Owns);

        // Under this surface with no enabled surface in between.
        bool Owns(MeshRenderer renderer) {
            Transform t = renderer.transform;
            while (t != null && t != transform && !(t.TryGetComponent(out ProceduralSurface other) && other.enabled)) {
                t = t.parent;
            }
            return t == transform;
        }

        SurfaceType TypeFor(Material material) {
            if (_shown?.Original != null && material != null) {
                material = _shown.Original(material);
            }
            foreach (MaterialException exception in _exceptions) {
                if (exception.Material == material && material != null) {
                    return exception.Type;
                }
            }
            return _type;
        }


        Vector3 RunAxis() {
            switch (_direction) {
                case SurfaceDirection.AlongX: return transform.TransformDirection(Vector3.right);
                case SurfaceDirection.AlongY: return transform.TransformDirection(Vector3.up);
                case SurfaceDirection.AlongZ: return transform.TransformDirection(Vector3.forward);
                default: return Vector3.zero;
            }
        }

        // The fitted walls: their courses and where whole steps fall, and in red the edges that miss them.
        void OnDrawGizmosSelected() {
            if (_report == null) {
                return;
            }
            Vector3 moved = transform.position;
            Gizmos.color = new Color(0.3f, 0.9f, 1f, 0.6f);
            foreach (SurfaceFitter.Wall wall in _report.Walls) {
                Vector3 At(float across, float up) => moved + wall.Normal * (wall.Depth + 0.003f) + wall.Across * across + wall.Up * up;
                for (float y = wall.Bottom; y <= wall.Top + 0.001f; y += wall.Course) {
                    Gizmos.DrawLine(At(wall.From, y), At(wall.To, y));
                }
                for (float x = wall.FirstStep; x <= wall.To + 0.001f; x += wall.Step) {
                    Gizmos.DrawLine(At(x, wall.Bottom), At(x, wall.Bottom + 0.05f));
                    Gizmos.DrawLine(At(x, wall.Top - 0.05f), At(x, wall.Top));
                }
            }
            Gizmos.color = Color.red;
            foreach (SurfaceFitter.Miss miss in _report.Misses) {
                Gizmos.DrawSphere(moved + miss.Position, 0.02f);
            }
        }

        // Changes in the covered renderers that call for fitting again, noticed while editing.
        int Signature() {
            var hash = new HashCode();
            hash.Add(RunAxis());
            foreach (MeshRenderer renderer in Covered()) {
                hash.Add(renderer.GetEntityId());
                hash.Add(renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null);
                // Relative to this object, so that moving it all fits nothing again.
                Matrix4x4 m = Matrix4x4.Translate(-transform.position) * renderer.transform.localToWorldMatrix;
                hash.Add((Vector3)m.GetColumn(0));
                hash.Add((Vector3)m.GetColumn(1));
                hash.Add((Vector3)m.GetColumn(2));
                hash.Add((Vector3)m.GetColumn(3));
                foreach (Material material in renderer.sharedMaterials) {
                    hash.Add(material);
                }
            }
            return hash.ToHashCode();
        }
    }
}
