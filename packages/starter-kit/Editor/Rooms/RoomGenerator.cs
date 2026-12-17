using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Makes box rooms as plain meshes: per room a Floor, Walls, Ceiling and Outside object, each a mesh renderer with a mesh collider,
    /// and nothing else, so what it makes needs no script of this kit. Each room has its own floor, ceiling and walls, which
    /// are solids with thickness; rooms side by side stand their walls' thicknesses apart. A face that touches another room's
    /// face is left out, so two walls back to back make one solid with no faces inside it, and an opening declared by one room
    /// is cut through the neighbour's wall too. No face holds a T-junction. UV0 is in metres; UV1 holds each flat face as a
    /// chart of its own, packed without overlap, for light maps. Rooms are aligned to their parent's axes.
    /// From the window: <b>Window > Acurati Starter Kit > Room Generator</b>. From code:
    /// <code>RoomGenerator.Generate(new[] { new RoomGenerator.Room { Name = "Hall", Size = new Vector3(4f, 2.5f, 6f) } });</code>
    /// </summary>
    public static class RoomGenerator {
        /// <summary>A wall: North is +Z, East is +X.</summary>
        public enum Side { North, South, East, West }

        /// <summary>A rectangular hole through a wall: a doorway (sill 0) or a window.</summary>
        [Serializable]
        public struct Opening {
            [Tooltip("The wall it is in: North is +Z, East is +X.")]
            public Side Wall;
            [Tooltip("From the middle of the wall to the middle of the opening, along +X on North and South walls and along +Z on " +
                "East and West walls, in metres.")]
            public float Offset;
            [Min(0.01f)] public float Width;
            [Min(0.01f)] public float Height;
            [Tooltip("From the floor to the opening's bottom edge, in metres: 0 for a doorway.")]
            [Min(0f)] public float Sill;

            /// <summary>A doorway, standing on the floor.</summary>
            public static Opening Door(Side wall, float offset = 0f, float width = 0.9f, float height = 2f) =>
                new Opening { Wall = wall, Offset = offset, Width = width, Height = height };

            /// <summary>A window whose bottom edge is <paramref name="sill"/> above the floor.</summary>
            public static Opening Window(Side wall, float offset, float width, float height, float sill) =>
                new Opening { Wall = wall, Offset = offset, Width = width, Height = height, Sill = sill };
        }

        /// <summary>A box room: its inside, the thickness of what bounds it, its openings and materials.</summary>
        [Serializable]
        public sealed class Room {
            [Tooltip("The room's object, and the start of its meshes' names. A room of the same name under the same parent is " +
                "replaced.")]
            public string Name = "Room";
            [Tooltip("The middle of the floor's top, in the parent's space.")]
            public Vector3 Position;
            [Tooltip("Inside width (X), height and depth (Z), in metres.")]
            public Vector3 Size = new Vector3(4f, 2.5f, 4f);
            [Tooltip("Thickness of the walls, in metres. Two rooms side by side stand both their walls' thicknesses apart.")]
            [Min(0.01f)] public float Wall = 0.1f;
            [Tooltip("Thickness of the floor, in metres.")]
            [Min(0.01f)] public float Floor = 0.1f;
            [Tooltip("Thickness of the ceiling, in metres: 0 for a room open to the sky, whose walls end at its height.")]
            [Min(0f)] public float Ceiling = 0.1f;
            public List<Opening> Openings = new List<Opening>();
            public Material FloorMaterial;
            public Material WallMaterial;
            public Material CeilingMaterial;
            [Tooltip("The outside of the walls, the roof and the underside of the floor; the wall material when empty.")]
            public Material OutsideMaterial;

            /// <summary>The outside of the room: walls, floor and ceiling included, in the parent's space.</summary>
            public Bounds OuterBounds => new Bounds(Position + Vector3.up * ((Size.y + Ceiling - Floor) * 0.5f),
                new Vector3(Size.x + 2f * Wall, Size.y + Floor + Ceiling, Size.z + 2f * Wall));
        }

        /// <summary>The default space between charts in UV1, in metres of surface: two texels of 25 cm.</summary>
        public const float DefaultChartGap = 0.5f;
        const float Epsilon = 1e-4f;

        /// <summary>
        /// Makes the rooms under <paramref name="parent"/> (the scene's root when null), each replacing a child of the same name.
        /// With <paramref name="meshFolder"/> (a project folder such as "Assets/Rooms") the meshes are saved there as assets,
        /// named after the room and part, and an asset already there is written over in place, so what uses it still does;
        /// without it the scene keeps them. Rooms are made together so that their shared walls are cut and joined; rooms made
        /// in another call are not seen. Throws <see cref="InvalidOperationException"/>, before changing anything, when an
        /// opening does not fit its wall or overlaps another. One undo step.
        /// </summary>
        public static GameObject[] Generate(IList<Room> rooms, Transform parent = null, string meshFolder = null,
            float chartGap = DefaultChartGap) {
            if (rooms == null || rooms.Count == 0) {
                return Array.Empty<GameObject>();
            }
            List<Face>[] faces = Faces(rooms);
            Undo.SetCurrentGroupName("Generate Rooms");
            int group = Undo.GetCurrentGroup();
            var made = new GameObject[rooms.Count];
            for (int r = 0; r < rooms.Count; r++) {
                Room room = rooms[r];
                if (parent != null) {
                    Transform old = parent.Find(room.Name);
                    if (old != null) {
                        Undo.DestroyObjectImmediate(old.gameObject);
                    }
                } else {
                    foreach (GameObject old in UnityEngine.SceneManagement.SceneManager.GetActiveScene().GetRootGameObjects()
                        .Where(g => g.name == room.Name)) {
                        Undo.DestroyObjectImmediate(old);
                    }
                }
                var root = new GameObject(room.Name);
                Undo.RegisterCreatedObjectUndo(root, "Generate Rooms");
                if (parent != null) {
                    root.transform.SetParent(parent, false);
                }
                root.transform.localPosition = room.Position;
                foreach (Part part in new[] { Part.Floor, Part.Walls, Part.Ceiling, Part.Outside }) {
                    Face[] own = faces[r].Where(f => f.Part == part).ToArray();
                    Mesh mesh = Build(own, room.Position, chartGap);
                    if (mesh == null) {
                        continue;
                    }
                    mesh.name = $"{room.Name} {part}";
                    mesh = Save(mesh, meshFolder);
                    var go = new GameObject(part.ToString(), typeof(MeshFilter), typeof(MeshRenderer), typeof(MeshCollider));
                    go.transform.SetParent(root.transform, false);
                    go.GetComponent<MeshFilter>().sharedMesh = mesh;
                    go.GetComponent<MeshRenderer>().sharedMaterial = (part switch {
                        Part.Floor => room.FloorMaterial,
                        Part.Walls => room.WallMaterial,
                        Part.Ceiling => room.CeilingMaterial,
                        _ => room.OutsideMaterial != null ? room.OutsideMaterial : room.WallMaterial,
                    }) ?? AssetDatabase.GetBuiltinExtraResource<Material>("Default-Material.mat");
                    go.GetComponent<MeshCollider>().sharedMesh = mesh;
                    GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
                }
                made[r] = root;
            }
            Undo.CollapseUndoOperations(group);
            return made;
        }

        enum Part { Floor, Walls, Ceiling, Outside }

        // An axis-aligned rectangle in the parent's space: the plane where coordinate Axis (0 x, 1 y, 2 z) is Plane, facing
        // +Axis when Sign > 0, spanning Area in (u, v), the two other axes: (z, y) for x, (x, z) for y, (x, y) for z. An outer
        // face may touch another room's outer face, which hides that part of both.
        sealed class Face {
            public Part Part;
            public int Axis;
            public float Plane;
            public int Sign;
            public Rect Area;
            public bool Outer;
            public readonly List<Rect> Holes = new List<Rect>();
            // Parts another room's face covers, less that face's holes, through which this face still shows.
            public readonly List<(Rect area, List<Rect> holes)> Hidden = new List<(Rect, List<Rect>)>();
        }

        static (int u, int v) Plane(int axis) => axis == 0 ? (2, 1) : axis == 1 ? (0, 2) : (0, 1);

        // A wall's frame: the axis it faces along, its sign, and the axis along it.
        static (int axis, int sign, int along) Frame(Side side) => side switch {
            Side.North => (2, 1, 0),
            Side.South => (2, -1, 0),
            Side.East => (0, 1, 2),
            _ => (0, -1, 2),
        };

        // Where one room's wall is: its faces' planes and extents, in the parent's space.
        struct WallPlace {
            public int Axis, Sign, Along;
            public float Inner, Outer;          // the planes of its inside and outside faces
            public float AlongMin, AlongMax;    // the inside face's extent along the wall
            public float EndMin, EndMax;        // the solid's extent along the wall
            public float Bottom, Top;           // the solid's extent in height
            public float InsideBottom, InsideTop;
        }

        static WallPlace Place(Room room, Side side) {
            (int axis, int sign, int along) = Frame(side);
            Vector3 p = room.Position;
            float d = room.Size[axis] * 0.5f, half = room.Size[along] * 0.5f;
            // North and South walls run through the corners, East and West walls stand between them.
            float end = axis == 2 ? half + room.Wall : half;
            return new WallPlace {
                Axis = axis, Sign = sign, Along = along,
                Inner = p[axis] + sign * d,
                Outer = p[axis] + sign * (d + room.Wall),
                AlongMin = p[along] - half, AlongMax = p[along] + half,
                EndMin = p[along] - end, EndMax = p[along] + end,
                Bottom = p.y - room.Floor, Top = p.y + room.Size.y + room.Ceiling,
                InsideBottom = p.y, InsideTop = p.y + room.Size.y,
            };
        }

        static Side[] Sides => new[] { Side.North, Side.South, Side.East, Side.West };

        // Every room's faces, with the holes of its own openings and of those its neighbours cut through it, and with what
        // touches another room hidden.
        static List<Face>[] Faces(IList<Room> rooms) {
            // The holes of each wall in (along, y): its own openings, and those of a room whose wall it stands against.
            var holes = new Dictionary<(int room, Side side), List<Rect>>();
            for (int r = 0; r < rooms.Count; r++) {
                Room room = rooms[r];
                if (room.Size.x <= 0f || room.Size.y <= 0f || room.Size.z <= 0f) {
                    throw new InvalidOperationException($"{room.Name}: give the room a size above zero.");
                }
                foreach (Side side in Sides) {
                    holes[(r, side)] = new List<Rect>();
                }
            }
            for (int r = 0; r < rooms.Count; r++) {
                Room room = rooms[r];
                foreach (Opening opening in room.Openings) {
                    WallPlace wall = Place(room, opening.Wall);
                    float middle = room.Position[wall.Along] + opening.Offset;
                    var hole = new Rect(middle - opening.Width * 0.5f, room.Position.y + opening.Sill, opening.Width, opening.Height);
                    AddHole(holes[(r, opening.Wall)], hole, room, opening.Wall, room.Name);
                    for (int o = 0; o < rooms.Count; o++) {
                        if (o == r) {
                            continue;
                        }
                        foreach (Side side in Sides) {
                            WallPlace other = Place(rooms[o], side);
                            if (other.Axis == wall.Axis && other.Sign == -wall.Sign && Mathf.Abs(other.Outer - wall.Outer) < Epsilon
                                && Overlap(hole, new Rect(other.EndMin, other.Bottom, other.EndMax - other.EndMin, other.Top - other.Bottom))) {
                                AddHole(holes[(o, side)], hole, rooms[o], side, room.Name);
                            }
                        }
                    }
                }
            }

            var faces = new List<Face>[rooms.Count];
            for (int r = 0; r < rooms.Count; r++) {
                Room room = rooms[r];
                var list = faces[r] = new List<Face>();
                Vector3 p = room.Position;
                float hx = room.Size.x * 0.5f, hz = room.Size.z * 0.5f;
                var inside = new Rect(p.x - hx, p.z - hz, 2f * hx, 2f * hz);
                list.Add(new Face { Part = Part.Floor, Axis = 1, Plane = p.y, Sign = 1, Area = inside });
                list.Add(new Face { Part = Part.Floor, Axis = 1, Plane = p.y - room.Floor, Sign = -1, Area = inside, Outer = true });
                if (room.Ceiling > 0f) {
                    list.Add(new Face { Part = Part.Ceiling, Axis = 1, Plane = p.y + room.Size.y, Sign = -1, Area = inside });
                    list.Add(new Face { Part = Part.Ceiling, Axis = 1, Plane = p.y + room.Size.y + room.Ceiling, Sign = 1, Area = inside, Outer = true });
                }
                foreach (Side side in Sides) {
                    WallPlace w = Place(room, side);
                    List<Rect> cut = holes[(r, side)];
                    float across = Mathf.Min(w.Inner, w.Outer), thickness = room.Wall;
                    var inner = new Face { Part = Part.Walls, Axis = w.Axis, Plane = w.Inner, Sign = -w.Sign,
                        Area = new Rect(w.AlongMin, w.InsideBottom, w.AlongMax - w.AlongMin, w.InsideTop - w.InsideBottom) };
                    var outer = new Face { Part = Part.Walls, Axis = w.Axis, Plane = w.Outer, Sign = w.Sign, Outer = true,
                        Area = new Rect(w.EndMin, w.Bottom, w.EndMax - w.EndMin, w.Top - w.Bottom) };
                    inner.Holes.AddRange(cut);
                    outer.Holes.AddRange(cut);
                    list.Add(inner);
                    list.Add(outer);
                    // Its top and bottom, in (x, z).
                    Rect band = w.Along == 0
                        ? new Rect(w.EndMin, across, w.EndMax - w.EndMin, thickness)
                        : new Rect(across, w.EndMin, thickness, w.EndMax - w.EndMin);
                    list.Add(new Face { Part = Part.Walls, Axis = 1, Plane = w.Top, Sign = 1, Area = band, Outer = true });
                    list.Add(new Face { Part = Part.Walls, Axis = 1, Plane = w.Bottom, Sign = -1, Area = band, Outer = true });
                    // The ends of the walls that run through the corners, in (z, y).
                    if (w.Axis == 2) {
                        var end = new Rect(across, w.Bottom, thickness, w.Top - w.Bottom);
                        list.Add(new Face { Part = Part.Walls, Axis = 0, Plane = w.EndMin, Sign = -1, Area = end, Outer = true });
                        list.Add(new Face { Part = Part.Walls, Axis = 0, Plane = w.EndMax, Sign = 1, Area = end, Outer = true });
                    }
                    // The reveals of each hole: its jambs, its sill (or threshold) and its head.
                    foreach (Rect hole in cut) {
                        // In (across, y) for either wall: (z, y) on a jamb facing x, (x, y) on one facing z.
                        var jambArea = new Rect(across, hole.yMin, thickness, hole.height);
                        list.Add(new Face { Part = Part.Walls, Axis = w.Along, Plane = hole.xMin, Sign = 1, Area = jambArea });
                        list.Add(new Face { Part = Part.Walls, Axis = w.Along, Plane = hole.xMax, Sign = -1, Area = jambArea });
                        Rect flat = w.Along == 0
                            ? new Rect(hole.xMin, across, hole.width, thickness)
                            : new Rect(across, hole.xMin, thickness, hole.width);
                        list.Add(new Face { Part = Part.Walls, Axis = 1, Plane = hole.yMin, Sign = 1, Area = flat });
                        if (hole.yMax < w.Top - Epsilon) {
                            list.Add(new Face { Part = Part.Walls, Axis = 1, Plane = hole.yMax, Sign = -1, Area = flat });
                        }
                    }
                }
            }

            // What faces out of the room, rather than into it or into an opening, is the room's Outside.
            foreach (Face face in faces.SelectMany(f => f).Where(f => f.Outer)) {
                face.Part = Part.Outside;
            }

            // What of an outer face touches another room's outer face, facing it, is hidden, unless that face has a hole there.
            for (int r = 0; r < rooms.Count; r++) {
                foreach (Face face in faces[r].Where(f => f.Outer)) {
                    for (int o = 0; o < rooms.Count; o++) {
                        if (o == r) {
                            continue;
                        }
                        foreach (Face other in faces[o].Where(f => f.Outer && f.Axis == face.Axis && f.Sign == -face.Sign
                            && Mathf.Abs(f.Plane - face.Plane) < Epsilon && Overlap(f.Area, face.Area))) {
                            face.Hidden.Add((other.Area, other.Holes));
                        }
                    }
                }
            }
            return faces;
        }

        // One mesh of the faces, relative to origin. Each face is a grid over the edges of its area, its holes and what is
        // hidden of it, less the cells in a hole or hidden, with its corners shared: no face holds a T-junction. In UV1 each
        // face is a chart, packed in shelves with gap metres between them and scaled into the unit square as one.
        static Mesh Build(Face[] faces, Vector3 origin, float gap) {
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uv0 = new List<Vector2>();
            var uv1 = new List<Vector2>();
            var triangles = new List<int>();
            var charts = new List<(Rect area, int first, int count)>();
            foreach (Face face in faces) {
                (int ua, int va) = Plane(face.Axis);
                IEnumerable<Rect> cuts = face.Holes.Concat(face.Hidden.SelectMany(h => h.holes.Append(h.area)));
                List<float> us = Edges(face.Area.xMin, face.Area.xMax, cuts.SelectMany(c => new[] { c.xMin, c.xMax }));
                List<float> vs = Edges(face.Area.yMin, face.Area.yMax, cuts.SelectMany(c => new[] { c.yMin, c.yMax }));
                bool Kept(float u, float v) => Inside(face.Area, u, v) && !face.Holes.Any(h => Inside(h, u, v))
                    && !face.Hidden.Any(h => Inside(h.area, u, v) && !h.holes.Any(x => Inside(x, u, v)));
                Vector3 Point(float u, float v) {
                    Vector3 p = Vector3.zero;
                    p[face.Axis] = face.Plane;
                    p[ua] = u;
                    p[va] = v;
                    return p - origin;
                }
                Vector3 normal = Vector3.zero;
                normal[face.Axis] = face.Sign;
                // Unity draws a triangle whose vertices turn clockwise as seen from its front.
                Vector3 a0 = Point(0f, 0f);
                bool flip = Vector3.Dot(Vector3.Cross(Point(1f, 0f) - a0, Point(1f, 1f) - a0), normal) < 0f;
                var index = new int[us.Count, vs.Count];
                for (int i = 0; i < us.Count; i++) {
                    for (int j = 0; j < vs.Count; j++) {
                        index[i, j] = -1;
                    }
                }
                int first = vertices.Count;
                int Corner(int i, int j) {
                    if (index[i, j] < 0) {
                        index[i, j] = vertices.Count;
                        vertices.Add(Point(us[i], vs[j]));
                        normals.Add(normal);
                        uv0.Add(new Vector2(us[i], vs[j]));
                        uv1.Add(new Vector2(us[i] - face.Area.xMin, vs[j] - face.Area.yMin));
                    }
                    return index[i, j];
                }
                for (int i = 0; i + 1 < us.Count; i++) {
                    for (int j = 0; j + 1 < vs.Count; j++) {
                        if (!Kept((us[i] + us[i + 1]) * 0.5f, (vs[j] + vs[j + 1]) * 0.5f)) {
                            continue;
                        }
                        int a = Corner(i, j), b = Corner(i + 1, j), c = Corner(i + 1, j + 1), d = Corner(i, j + 1);
                        if (flip) {
                            triangles.AddRange(new[] { a, c, b, a, d, c });
                        } else {
                            triangles.AddRange(new[] { a, b, c, a, c, d });
                        }
                    }
                }
                if (vertices.Count > first) {
                    charts.Add((face.Area, first, vertices.Count - first));
                }
            }
            if (charts.Count == 0) {
                return null;
            }

            float shelf = Mathf.Max(charts.Max(c => c.area.width),
                Mathf.Sqrt(charts.Sum(c => (c.area.width + gap) * (c.area.height + gap))));
            float x = 0f, y = 0f, row = 0f, width = 0f;
            foreach ((Rect area, int chartFirst, int count) in charts.OrderByDescending(c => c.area.height)) {
                if (x > 0f && x + area.width > shelf) {
                    y += row + gap;
                    x = 0f;
                    row = 0f;
                }
                for (int k = chartFirst; k < chartFirst + count; k++) {
                    uv1[k] += new Vector2(x, y);
                }
                x += area.width + gap;
                width = Mathf.Max(width, x - gap);
                row = Mathf.Max(row, area.height);
            }
            float scale = 1f / Mathf.Max(width, y + row);
            for (int k = 0; k < uv1.Count; k++) {
                uv1[k] *= scale;
            }

            var mesh = new Mesh();
            if (vertices.Count > 65535) {
                mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            }
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uv0);
            mesh.SetUVs(1, uv1);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            mesh.RecalculateTangents();
            return mesh;
        }

        // The sorted, distinct cuts strictly inside [min, max], with min and max.
        static List<float> Edges(float min, float max, IEnumerable<float> cuts) {
            var edges = new List<float> { min, max };
            edges.AddRange(cuts.Where(c => c > min + Epsilon && c < max - Epsilon));
            edges.Sort();
            var distinct = new List<float>();
            foreach (float e in edges) {
                if (distinct.Count == 0 || e - distinct[distinct.Count - 1] > Epsilon) {
                    distinct.Add(e);
                }
            }
            return distinct;
        }

        // The mesh kept by the scene, or saved in the folder over an asset of the same name, which keeps its GUID.
        static Mesh Save(Mesh mesh, string folder) {
            if (string.IsNullOrEmpty(folder)) {
                Undo.RegisterCreatedObjectUndo(mesh, "Generate Rooms");
                return mesh;
            }
            MakeFolder(folder.TrimEnd('/'));
            string path = $"{folder.TrimEnd('/')}/{mesh.name}.asset";
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null) {
                AssetDatabase.CreateAsset(mesh, path);
                return mesh;
            }
            // Through the mesh's own methods: EditorUtility.CopySerialized changes the asset but leaves the mesh the Editor has
            // loaded drawing its old buffers, so walls vanish until the asset is imported again.
            Undo.RecordObject(existing, "Generate Rooms");
            existing.Clear();
            existing.indexFormat = mesh.indexFormat;
            existing.SetVertices(mesh.vertices);
            existing.SetNormals(mesh.normals);
            existing.SetTangents(mesh.tangents);
            var uv = new List<Vector2>();
            mesh.GetUVs(0, uv);
            existing.SetUVs(0, uv);
            mesh.GetUVs(1, uv);
            existing.SetUVs(1, uv);
            existing.SetTriangles(mesh.triangles, 0);
            existing.RecalculateBounds();
            UnityEngine.Object.DestroyImmediate(mesh);
            EditorUtility.SetDirty(existing);
            AssetDatabase.SaveAssetIfDirty(existing);
            return existing;
        }

        static void MakeFolder(string folder) {
            if (AssetDatabase.IsValidFolder(folder)) {
                return;
            }
            int slash = folder.LastIndexOf('/');
            if (slash <= 0) {
                throw new InvalidOperationException($"{folder} is not a folder of the project.");
            }
            MakeFolder(folder.Substring(0, slash));
            AssetDatabase.CreateFolder(folder.Substring(0, slash), folder.Substring(slash + 1));
        }

        static void AddHole(List<Rect> wallHoles, Rect hole, Room room, Side side, string declaredBy) {
            WallPlace w = Place(room, side);
            if (hole.xMin < w.AlongMin - Epsilon || hole.xMax > w.AlongMax + Epsilon || hole.yMin < w.InsideBottom - Epsilon
                || hole.yMax > w.InsideTop + Epsilon || hole.width <= 0f || hole.height <= 0f) {
                throw new InvalidOperationException($"{declaredBy}: an opening does not fit {room.Name}'s {side} wall.");
            }
            if (hole.yMax >= w.Top - Epsilon) {
                throw new InvalidOperationException($"{declaredBy}: an opening reaches the top of {room.Name}'s {side} wall.");
            }
            foreach (Rect other in wallHoles) {
                if (Same(other, hole)) {
                    return;
                }
                if (Overlap(other, hole)) {
                    throw new InvalidOperationException($"{declaredBy}: openings overlap in {room.Name}'s {side} wall.");
                }
            }
            wallHoles.Add(hole);
        }

        static bool Overlap(Rect a, Rect b) =>
            a.xMin < b.xMax - Epsilon && b.xMin < a.xMax - Epsilon && a.yMin < b.yMax - Epsilon && b.yMin < a.yMax - Epsilon;

        static bool Same(Rect a, Rect b) =>
            Mathf.Abs(a.xMin - b.xMin) < Epsilon && Mathf.Abs(a.xMax - b.xMax) < Epsilon
            && Mathf.Abs(a.yMin - b.yMin) < Epsilon && Mathf.Abs(a.yMax - b.yMax) < Epsilon;

        static bool Inside(Rect r, float u, float v) => u > r.xMin && u < r.xMax && v > r.yMin && v < r.yMax;
    }
}
