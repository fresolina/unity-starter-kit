using System.Collections.Generic;
using UnityEngine;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// The fitted meshes of one prefab's Procedural Surfaces, made by the Editor for those with <b>Fit In Prefab</b> on.
    /// The meshes are inside this asset. Not to be edited: it is written again when the prefab's fit changes.
    /// </summary>
    class SurfaceFitAsset : ScriptableObject {
        /// <summary>The prefab's GUID: a copy of a prefab gets an asset of its own.</summary>
        public string Prefab;
        public List<Mesh> Meshes = new List<Mesh>();
    }
}
