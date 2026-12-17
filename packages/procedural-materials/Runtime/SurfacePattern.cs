using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>What to do along one axis of a face with a pattern that only fits at certain lengths.</summary>
    public enum CutRule {
        /// <summary>Whole pieces, stretched to fit when the stretch allows it, else equal cut pieces at both ends.</summary>
        Centre,
        /// <summary>Starts with a whole piece; stretched to end with one when the stretch allows it, else cut at the end.</summary>
        AtEnd,
        /// <summary>No fitting: each face starts at a random place of the texture.</summary>
        Free,
    }

    /// <summary>Which way the pattern's second axis (the texture's V) runs on a face.</summary>
    public enum PatternUp {
        /// <summary>Up, so that courses are level; on floors and ceilings the courses follow the face's longest side.</summary>
        Level,
        /// <summary>Along the face's longest side, as boards and beams do.</summary>
        AlongLongest,
        /// <summary>As the mesh's own UVs say, taken as metres: for round things such as logs, unwrapped where the mesh is
        /// made. Nothing is fitted. The mesh needs tangents.</summary>
        Mesh,
    }

    /// <summary>
    /// What a surface generator's texture is, as far as laying it out on a mesh needs to know. The fitter reads this and
    /// nothing else about a type.
    /// </summary>
    [System.Serializable]
    public struct SurfacePattern {
        /// <summary>Metres the texture covers before it repeats.</summary>
        public Vector2 TileSize;
        /// <summary>The texture's size at full quality; lower quality halves it.</summary>
        public Vector2Int TileTexels;
        /// <summary>Metres between the places where the pattern may start or end, per axis; 0 for anywhere.</summary>
        public Vector2 Step;
        /// <summary>Metres of joint between two pieces, centred on a step.</summary>
        public float Gap;
        /// <summary>Metres after which a random offset repeats the phase of the pattern, per axis (a brick, two courses);
        /// 0 for any offset. A multiple of Step, and a whole part of TileSize.</summary>
        public Vector2 Period;
        /// <summary>Whether every other row is shifted by one step across, so that pieces interlock at corners.</summary>
        public bool Alternates;
        /// <summary>Whether the material goes all through a thin object, as wood does: its meshes then get, beside their
        /// UVs, each vertex's place in the solid (<see cref="SurfaceFitter.Piece.Solid"/>), so that all faces are cuts
        /// through the same material.</summary>
        public bool Solid;
        /// <summary>How much a piece may be stretched to fit, per axis, as a fraction.</summary>
        public Vector2 MaxStretch;
        public CutRule CutAcross;
        public CutRule CutUp;
        public PatternUp Up;
    }
}
