using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Acurati.DynamicTextures {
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
    /// Gives every Mesh Renderer below it a surface type, except those below another Dynamic Surface. The renderers get
    /// generated materials, and copies of their meshes with UVs that fit the type to each face. The scene keeps its own
    /// meshes and materials: they are put back when this is disabled, and while the scene is saved.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Dynamic Surface")]
    public sealed class DynamicSurface : MonoBehaviour {
        [Serializable]
        public struct MaterialException {
            [Tooltip("Where a renderer has this material,")]
            public Material Material;
            [Tooltip("it gets this type instead.")]
            public SurfaceType Type;
        }

        // What one renderer had, and was given. Serialized, so that a duplicate of this object, or a prefab made from
        // it, which both copy the generated references, can put the originals back. Empty in a saved scene.
        [Serializable]
        class Change {
            public MeshRenderer Renderer;
            public MeshFilter Filter;
            public Mesh Mesh, Copy;
            public Material[] Materials, Given;
        }

        [SerializeField] SurfaceType _type;
        [SerializeField, Tooltip("Optional: other types for the renderers' materials, for a model in one piece.")]
        List<MaterialException> _exceptions = new List<MaterialException>();
        [SerializeField] SurfaceDirection _direction;
        [SerializeField, Tooltip("The material to copy, which decides the shader. Empty: the package's URP Lit one.")]
        Material _template;
        [SerializeField, HideInInspector] List<Change> _changes = new List<Change>();

        readonly List<Material> _held = new List<Material>();
        readonly List<Mesh> _copies = new List<Mesh>();
        readonly List<SurfaceType> _watched = new List<SurfaceType>();
        bool _dirty, _suspended;
        int _signature;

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

        public Material Template {
            get => _template;
            set {
                _template = value;
                Refresh();
            }
        }

        public List<MaterialException> Exceptions => _exceptions;

        /// <summary>Faces that kept their old UVs because they share vertices with other faces: rounded shapes.</summary>
        public int UnfittedFaces { get; private set; }

        void OnEnable() {
            _suspended = false;
            Apply();
        }

        void OnDisable() => Restore();

        void OnValidate() => MarkDirty();

        void OnTransformChildrenChanged() => MarkDirty();

        void Update() {
            if (!_suspended && (_dirty || (!Application.isPlaying && Signature() != _signature))) {
                Refresh();
            }
        }

        /// <summary>Fits and textures the renderers again: after changing meshes, scales or children from code.</summary>
        public void Refresh() {
            if (isActiveAndEnabled && !_suspended) {
                Apply();
            }
        }

        /// <summary>Puts the originals back until <see cref="Resume"/>, for saving.</summary>
        internal void Suspend() {
            _suspended = true;
            Restore();
        }

        internal void Resume() {
            if (_suspended) {
                _suspended = false;
                Refresh();
            }
        }

        /// <summary>
        /// Writes the originals back into a prefab asset that was made from a surfaced object, which stored the list of
        /// changes and nothing where the generated meshes and materials were. False if there was nothing to repair.
        /// </summary>
        internal bool RepairAsset() {
            if (_changes.Count == 0) {
                return false;
            }
            Restore();
            return true;
        }

        void MarkDirty() {
            _dirty = true;
#if UNITY_EDITOR
            if (!Application.isPlaying) {
                UnityEditor.EditorApplication.QueuePlayerLoopUpdate();
            }
#endif
        }

        void Apply() {
            Restore();
            _dirty = false;
            Watch(_type);
            foreach (MaterialException exception in _exceptions) {
                Watch(exception.Type);
            }
            var shared = new Dictionary<string, (Mesh copy, int unfitted)>();
            foreach (MeshRenderer renderer in Covered()) {
                Give(renderer, shared);
            }
            _signature = Signature();
        }

        void Restore() {
            foreach (Change change in _changes) {
                // Only what is still as it was given: a mesh or material set by hand since stays. In a prefab made from a
                // surfaced object both are missing, and compare equal.
                if (change.Filter != null && change.Filter.sharedMesh == change.Copy) {
                    change.Filter.sharedMesh = change.Mesh;
                }
                if (change.Renderer != null) {
                    Material[] current = change.Renderer.sharedMaterials;
                    for (int i = 0; i < current.Length && i < change.Materials.Length; i++) {
                        if (current[i] == change.Given[i]) {
                            current[i] = change.Materials[i];
                        }
                    }
                    change.Renderer.sharedMaterials = current;
                }
            }
            _changes.Clear();
            foreach (Material material in _held) {
                DynamicTextureCache.Release(material);
            }
            _held.Clear();
            foreach (Mesh copy in _copies) {
                if (Application.isPlaying) {
                    Destroy(copy);
                } else {
                    DestroyImmediate(copy);
                }
            }
            _copies.Clear();
            foreach (SurfaceType type in _watched) {
                type.Changed -= MarkDirty;
            }
            _watched.Clear();
            UnfittedFaces = 0;
        }

        void Watch(SurfaceType type) {
            if (type != null && !_watched.Contains(type)) {
                type.Changed += MarkDirty;
                _watched.Add(type);
            }
        }

        IEnumerable<MeshRenderer> Covered() {
            foreach (MeshRenderer renderer in GetComponentsInChildren<MeshRenderer>()) {
                Transform t = renderer.transform;
                while (t != transform && !(t.TryGetComponent(out DynamicSurface other) && other.enabled)) {
                    t = t.parent;
                }
                if (t == transform) {
                    yield return renderer;
                }
            }
        }

        SurfaceType TypeFor(Material material) {
            foreach (MaterialException exception in _exceptions) {
                if (exception.Material == material && material != null) {
                    return exception.Type;
                }
            }
            return _type;
        }

        void Give(MeshRenderer renderer, Dictionary<string, (Mesh copy, int unfitted)> shared) {
            if (!renderer.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) {
                return;
            }
            Mesh mesh = filter.sharedMesh;
            Material[] materials = renderer.sharedMaterials;
            var types = new SurfaceType[materials.Length];
            for (int i = 0; i < types.Length; i++) {
                SurfaceType type = TypeFor(materials[i]);
                types[i] = type != null && type.Generator != null ? type : null;
            }
            if (types.All(t => t == null)) {
                return;
            }
            if (renderer.isPartOfStaticBatch) {
                Debug.LogWarning($"{renderer.name} is statically batched, so its dynamic surface cannot give it UVs: turn off " +
                    "its Batching Static.", renderer);
                return;
            }
            // The Editor reads any mesh while not playing; a player and Play mode only readable ones.
            if (Application.isPlaying && !mesh.isReadable) {
                Debug.LogWarning($"{renderer.name}'s mesh {mesh.name} is not readable, so its dynamic surface cannot fit it: " +
                    "turn on Read/Write in the model's import settings.", renderer);
                return;
            }

            Matrix4x4 toMetres = renderer.transform.localToWorldMatrix;
            toMetres.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
            Vector3 runAxis = RunAxis();
            string key = mesh.GetEntityId() + "|" + toMetres.ToString("F4") + "|" + runAxis.ToString("F4") + "|"
                + string.Join(",", types.Select(t => t != null ? t.GetEntityId().ToString() : ""));
            if (!shared.TryGetValue(key, out (Mesh copy, int unfitted) fitted)) {
                fitted = FitCopy(mesh, types, toMetres, runAxis);
                shared.Add(key, fitted);
                _copies.Add(fitted.copy);
            }
            UnfittedFaces += fitted.unfitted;

            var given = (Material[])materials.Clone();
            for (int i = 0; i < given.Length; i++) {
                if (types[i] != null) {
                    given[i] = DynamicTextureCache.Acquire(types[i], _template);
                    _held.Add(given[i]);
                }
            }
            _changes.Add(new Change {
                Renderer = renderer, Filter = filter, Mesh = mesh, Copy = fitted.copy, Materials = materials, Given = given,
            });
            filter.sharedMesh = fitted.copy;
            renderer.sharedMaterials = given;
        }

        static (Mesh, int) FitCopy(Mesh mesh, SurfaceType[] types, Matrix4x4 toMetres, Vector3 runAxis) {
            Mesh copy = Instantiate(mesh);
            // The same name: other tools tell meshes apart by it.
            copy.name = mesh.name;
            copy.hideFlags = HideFlags.DontSave;
            Vector2[] uvs = mesh.uv;
            if (uvs.Length != mesh.vertexCount) {
                uvs = new Vector2[mesh.vertexCount];
            }
            Vector4[] tangents = mesh.tangents;
            if (tangents.Length != mesh.vertexCount) {
                tangents = new Vector4[mesh.vertexCount];
            }
            var parts = new List<SurfaceFitter.Part>();
            for (int s = 0; s < mesh.subMeshCount && s < types.Length; s++) {
                if (types[s] != null && mesh.GetTopology(s) == MeshTopology.Triangles) {
                    parts.Add(new SurfaceFitter.Part { Triangles = mesh.GetTriangles(s), Pattern = types[s].Generator.Pattern });
                }
            }
            int unfitted = SurfaceFitter.Fit(mesh.vertices, parts, toMetres, runAxis, uvs, tangents);
            copy.uv = uvs;
            copy.tangents = tangents;
            return (copy, unfitted);
        }

        Vector3 RunAxis() {
            switch (_direction) {
                case SurfaceDirection.AlongX: return transform.TransformDirection(Vector3.right);
                case SurfaceDirection.AlongY: return transform.TransformDirection(Vector3.up);
                case SurfaceDirection.AlongZ: return transform.TransformDirection(Vector3.forward);
                default: return Vector3.zero;
            }
        }

        // Changes in the covered renderers that call for fitting again, noticed while editing.
        int Signature() {
            var hash = new HashCode();
            hash.Add(RunAxis());
            foreach (MeshRenderer renderer in Covered()) {
                hash.Add(renderer.GetEntityId());
                hash.Add(renderer.TryGetComponent(out MeshFilter filter) ? filter.sharedMesh : null);
                Matrix4x4 m = renderer.transform.localToWorldMatrix;
                hash.Add((Vector3)m.GetColumn(0));
                hash.Add((Vector3)m.GetColumn(1));
                hash.Add((Vector3)m.GetColumn(2));
                foreach (Material material in renderer.sharedMaterials) {
                    hash.Add(material);
                }
            }
            return hash.ToHashCode();
        }
    }
}
