using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    // The fit stored in a prefab, for objects spawned while the game runs: they need no readable meshes and no fitting.
    // The Editor makes it (Editor/PrefabBake.cs). The prefab keeps its own meshes; the stored ones take their places
    // when an object is spawned the way it was fitted, and else it is fitted as any other.
    public sealed partial class ProceduralSurface {
        [SerializeField, Tooltip("In a prefab: store the fitted meshes with it, so that spawned copies need no " +
            "readable meshes and no fitting. They are made again as the prefab is saved, and before Play mode and builds.")]
        bool _fitInPrefab;
        [SerializeField, HideInInspector] PrefabFit _prefabFit = new PrefabFit();

        // How far a renderer may stand from where it was fitted, in metres and as parts of its axes.
        const float PlaceTolerance = 0.0005f;

        [Serializable]
        internal class PrefabFit {
            public SurfaceDirection Direction;
            /// <summary>The world's up in this object's axes, which courses were laid level by.</summary>
            public Vector3 Up;
            public List<PrefabPiece> Pieces = new List<PrefabPiece>();
        }

        // What one renderer's fit was made from, which can be checked without reading a mesh, and what it gave.
        [Serializable]
        internal class PrefabPiece {
            public MeshRenderer Renderer;
            public Mesh Source, Fitted;
            public int Vertices;
            /// <summary>The renderer's place beside this object's position and rotation, its scale included.</summary>
            public Matrix4x4 Place;
            /// <summary>The type of each material, or none, and each type's pattern.</summary>
            public SurfaceType[] Types;
            public SurfacePattern[] Patterns;
        }

        /// <summary>Whether the fitted meshes are to be stored in the prefab this belongs to.</summary>
        internal bool FitInPrefab {
            get => _fitInPrefab;
            set => _fitInPrefab = value;
        }

        internal PrefabFit StoredFit => _prefabFit;

        /// <summary>Fits the renderers as they stand, for storing: each piece's mesh is taken from the meshes given.</summary>
        internal PrefabFit MakePrefabFit(FittedMeshes meshes) {
            List<Target> targets = Collect();
            FitMeshes(targets, meshes);
            var fit = new PrefabFit { Direction = _direction, Up = LocalUp() };
            foreach (Target target in targets) {
                fit.Pieces.Add(new PrefabPiece {
                    Renderer = target.Renderer, Source = target.Mesh, Fitted = target.Copy, Vertices = target.Mesh.vertexCount,
                    Place = Place(target.Renderer), Types = target.Types, Patterns = Patterns(target.Types),
                });
            }
            _report = null;
            return fit;
        }

        /// <summary>Stores a fit, and says whether it differs from the one stored before.</summary>
        internal bool Store(PrefabFit fit) {
            if (Equal(_prefabFit, fit)) {
                return false;
            }
            _prefabFit = fit;
            return true;
        }

        /// <summary>Whether the stored fit is one of these renderers as they are now.</summary>
        internal bool StoredFitApplies() => TryStoredFit(Collect());

        // Gives each target its stored mesh, if there is one for every target and none of them has changed since. All or
        // none: the fits of one surface's renderers depend on each other.
        bool TryStoredFit(List<Target> targets) {
            if (!_fitInPrefab || targets.Count == 0 || targets.Count != _prefabFit.Pieces.Count
                || _prefabFit.Direction != _direction) {
                return false;
            }
            bool level = false;
            foreach (Target target in targets) {
                PrefabPiece piece = _prefabFit.Pieces.Find(p => p.Renderer == target.Renderer);
                if (piece == null || piece.Fitted == null || piece.Source != target.Mesh
                    || piece.Vertices != target.Mesh.vertexCount || !Near(piece.Place, Place(target.Renderer))
                    || !piece.Types.SequenceEqual(target.Types) || !piece.Patterns.SequenceEqual(Patterns(target.Types))) {
                    return false;
                }
                level |= target.Types.Any(t => t != null && t.Generator.Pattern.Up == PatternUp.Level);
                target.Copy = piece.Fitted;
            }
            // Turned round the vertical, courses stay level. Boards follow their faces however the object is turned.
            return !level || Vector3.Dot(_prefabFit.Up, LocalUp()) > 0.9999f;
        }

        Vector3 LocalUp() => Quaternion.Inverse(transform.rotation) * Vector3.up;

        Matrix4x4 Place(Renderer renderer) =>
            Matrix4x4.TRS(transform.position, transform.rotation, Vector3.one).inverse * renderer.transform.localToWorldMatrix;

        static SurfacePattern[] Patterns(SurfaceType[] types) =>
            types.Select(t => t != null ? t.Generator.Pattern : default).ToArray();

        static bool Near(Matrix4x4 a, Matrix4x4 b) {
            for (int i = 0; i < 16; i++) {
                if (Mathf.Abs(a[i] - b[i]) > PlaceTolerance) {
                    return false;
                }
            }
            return true;
        }

        static bool Equal(PrefabFit a, PrefabFit b) {
            if (a.Pieces.Count != b.Pieces.Count) {
                return false;
            }
            if (a.Pieces.Count == 0) {
                return true;
            }
            if (a.Direction != b.Direction || Vector3.Distance(a.Up, b.Up) > PlaceTolerance) {
                return false;
            }
            for (int i = 0; i < a.Pieces.Count; i++) {
                PrefabPiece p = a.Pieces[i], q = b.Pieces[i];
                if (p.Renderer != q.Renderer || p.Source != q.Source || p.Fitted != q.Fitted || p.Vertices != q.Vertices
                    || !Near(p.Place, q.Place) || !p.Types.SequenceEqual(q.Types) || !p.Patterns.SequenceEqual(q.Patterns)) {
                    return false;
                }
            }
            return true;
        }
    }
}
