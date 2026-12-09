using System;
using UnityEngine;

namespace Acurati.TracedGi {
    /// <summary>A doorway whose door changes at runtime, as authored on a <see cref="TracedGiVolume"/>, local to it.</summary>
    [Serializable]
    public struct TracedGiDoorway {
        [Tooltip("The middle of the opening's bottom edge.")]
        public Vector3 Point;
        [Tooltip("Across the doorway, from the room at Inside to the room or the outdoors beyond.")]
        public Vector3 Outward;
        [Tooltip("A point in the room behind the doorway.")]
        public Vector3 Inside;
        [Tooltip("The opening's width and height.")]
        public Vector2 Size;
    }
}
