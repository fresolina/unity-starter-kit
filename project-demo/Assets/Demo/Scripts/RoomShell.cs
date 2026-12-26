using System;
using System.Collections.Generic;
using UnityEngine;

namespace Acurati.Demo {
    /// <summary>
    /// A box-shaped room as a description: its inside size and its openings. **Rebuild** in the Inspector makes its floor,
    /// walls and ceiling, a <see cref="BakedGi.BakedGiRoom"/> and a <see cref="TexelLinkedGi.TexelLinkedGiRoom"/> that state it to the bakes, with its openings
    /// for the latter, and a door with its light switch per door opening. The object
    /// stands in the middle of the floor. Rooms side by side stand two wall thicknesses apart, each with its own walls, and
    /// an opening declared by one is cut through its neighbour's wall too.
    /// </summary>
    [AddComponentMenu("Demo/Room Shell")]
    public sealed class RoomShell : MonoBehaviour {
        public enum Side { North, South, East, West }

        [Serializable]
        public struct Opening {
            [Tooltip("The wall it is in: North is +Z, East is +X.")]
            public Side Wall;
            [Tooltip("From the middle of the wall, along +X on North and South and +Z on East and West, in metres.")]
            public float Offset;
            public float Width;
            public float Height;
            [Tooltip("From the floor to the opening's bottom edge: 0 for a doorway.")]
            public float Sill;
            [Tooltip("Gets a door, and a Baked GI Switch so that opening and closing it changes the light.")]
            public bool Door;
        }

        [Tooltip("Inside width (X), height and depth (Z), in metres.")]
        [SerializeField] Vector3 _size = new Vector3(4f, 2.6f, 4f);
        [Tooltip("Thickness of walls, floor and ceiling, in metres.")]
        [SerializeField, Min(0.1f)] float _wall = 0.1f;
        [SerializeField] List<Opening> _openings = new List<Opening>();
        [Tooltip("Holes in the floor, such as for a hatch: x and z from the middle of the room, in metres. They may not overlap. State what they lead to by hand.")]
        [SerializeField] List<Rect> _floorHoles = new List<Rect>();
        [SerializeField] Material _floorMaterial;
        [SerializeField] Material _wallMaterial;
        [SerializeField] Material _ceilingMaterial;

        public Vector3 Size { get => _size; set => _size = value; }
        public float Wall => _wall;
        public List<Opening> Openings => _openings;
        public List<Rect> FloorHoles => _floorHoles;
        public Material FloorMaterial { get => _floorMaterial; set => _floorMaterial = value; }
        public Material WallMaterial { get => _wallMaterial; set => _wallMaterial = value; }
        public Material CeilingMaterial { get => _ceilingMaterial; set => _ceilingMaterial = value; }

        /// <summary>A wall's direction out of the room and the direction its offsets grow in, local to the room.</summary>
        public static (Vector3 outward, Vector3 along) Axes(Side side) => side switch {
            Side.North => (Vector3.forward, Vector3.right),
            Side.South => (Vector3.back, Vector3.right),
            Side.East => (Vector3.right, Vector3.forward),
            _ => (Vector3.left, Vector3.forward),
        };

        /// <summary>From the middle of the floor to a wall's inside face, and the wall's inside length.</summary>
        public (float distance, float length) Extent(Side side) => side == Side.North || side == Side.South
            ? (_size.z * 0.5f, _size.x) : (_size.x * 0.5f, _size.z);

        /// <summary>The middle of an opening's bottom edge on the wall's inside face, in the world.</summary>
        public Vector3 Foot(Opening opening) {
            (Vector3 outward, Vector3 along) = Axes(opening.Wall);
            return transform.TransformPoint(outward * Extent(opening.Wall).distance + along * opening.Offset + Vector3.up * opening.Sill);
        }

        /// <summary>Whether a point in the world is inside the room, between its walls, floor and ceiling.</summary>
        public bool Contains(Vector3 point) {
            Vector3 p = transform.InverseTransformPoint(point);
            return Mathf.Abs(p.x) < _size.x * 0.5f && Mathf.Abs(p.z) < _size.z * 0.5f && p.y > 0f && p.y < _size.y;
        }
    }
}
