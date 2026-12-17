// Compares one floor mesh spanning a row of rooms with a floor mesh per room, both with fitted surfaces, and checks
// the meshes a player would get: coverage, fitted UVs across the cuts, chart owners on every face and padding.
// From project-demo run unity command "script run" --file <absolute path to this file> --entry FloorCompare.Run
// It builds geometry only, in a throwaway scene and folder.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.BakedGi;
using Acurati.BakedGi.Editor;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

public static class FloorCompare {
    const int Rooms = 8, Loads = 7;
    const float Side = 4f, Wall = 0.2f, Pitch = Side + Wall, Height = 2.5f;
    const string Folder = "Assets/_FloorCompare";
    // Away from the geometry of whatever scene is open.
    static Vector3 Origin;

    public static string Run() => At(100f);

    // The layout that far along z from the origin, to see how the clipping takes float precision.
    public static string At(float distance) {
        Origin = new Vector3(0f, 0f, distance);
        // A bundle build rewrites what URP strips in the pipeline assets: put them back.
        var settings = Directory.GetFiles("Assets/Settings", "*RPAsset.asset").ToDictionary(p => p, File.ReadAllBytes);
        var previous = SceneManager.GetActiveScene();
        var report = new StringBuilder();
        try {
            foreach (bool shared in new[] { true, false }) {
                var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Additive);
                SceneManager.SetActiveScene(scene);
                var owned = new List<UnityEngine.Object>();
                try {
                    try {
                        report.AppendLine((shared ? "shared floor: " : "floor per room: ") + Measure(shared, owned));
                    } catch (Exception e) {
                        report.AppendLine((e.InnerException ?? e).ToString());
                    }
                } finally {
                    SceneManager.SetActiveScene(previous);
                    EditorSceneManager.CloseScene(scene, true);
                    foreach (var o in owned) if (o) UnityEngine.Object.DestroyImmediate(o);
                }
            }
        } finally {
            AssetDatabase.DeleteAsset(Folder);
            foreach (var file in settings) File.WriteAllBytes(file.Key, file.Value);
            AssetDatabase.Refresh();
        }
        return report.ToString();
    }

    static GameObject Box(Transform parent, string name, Vector3 centre, Vector3 size) {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cube);
        go.name = name;
        go.transform.SetParent(parent);
        go.transform.position = Origin + centre;
        go.transform.localScale = size;
        GameObjectUtility.SetStaticEditorFlags(go, StaticEditorFlags.ContributeGI);
        return go;
    }

    static SurfaceType Type(string name) => AssetDatabase.FindAssets("t:SurfaceType")
        .Select(AssetDatabase.GUIDToAssetPath).Select(AssetDatabase.LoadAssetAtPath<SurfaceType>)
        .OrderByDescending(t => t.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0).ThenBy(t => t.name).First();

    static BakedGiVolume Build(bool shared, List<string> types) {
        float length = Rooms * Pitch;
        float middle = (Rooms - 1) * Pitch / 2;
        var floors = new GameObject("Floors").transform;
        var walls = new GameObject("Walls").transform;
        if (shared) {
            Box(floors, "Floor", new Vector3(middle, -0.1f, 0), new Vector3(length, 0.2f, Side + 2 * Wall));
        } else {
            for (int i = 0; i < Rooms; i++)
                Box(floors, "Floor " + i, new Vector3(i * Pitch, -0.1f, 0), new Vector3(Pitch, 0.2f, Side + 2 * Wall));
        }
        Box(floors, "Ceiling", new Vector3(middle, Height + 0.1f, 0), new Vector3(length, 0.2f, Side + 2 * Wall));
        foreach (float z in new[] { -1f, 1f })
            Box(walls, "Long wall", new Vector3(middle, Height / 2, z * (Side + Wall) / 2), new Vector3(length, Height, Wall));
        for (int i = 0; i <= Rooms; i++) {
            float x = i * Pitch - Pitch / 2;
            if (i == 0 || i == Rooms) {
                Box(walls, "End wall", new Vector3(x, Height / 2, 0), new Vector3(Wall, Height, Side));
                continue;
            }
            // A doorway 1 m wide and 2.1 m high.
            foreach (float z in new[] { -1f, 1f })
                Box(walls, "Partition", new Vector3(x, Height / 2, z * (Side + 1f) / 4), new Vector3(Wall, Height, (Side - 1f) / 2));
            Box(walls, "Lintel", new Vector3(x, (Height + 2.1f) / 2, 0), new Vector3(Wall, Height - 2.1f, 1f));
        }
        foreach (var (root, wanted) in new[] { (floors, "Flagstones"), (walls, "Granite") }) {
            var surface = root.gameObject.AddComponent<ProceduralSurface>();
            surface.BakedGi = true;
            surface.Type = Type(wanted);
            types.Add(surface.Type.name);
        }

        var volume = new GameObject("Volume").AddComponent<BakedGiVolume>();
        volume.transform.position = Origin + new Vector3(middle, Height / 2, 0);
        var rooms = Enumerable.Range(0, Rooms).Select(i => {
            var room = new GameObject("Room " + i).AddComponent<BakedGiRoom>();
            room.transform.position = Origin + Vector3.right * (i * Pitch);
            room.SetBox(Vector3.up * (Height / 2), new Vector3(Side, Height, Side));
            return room;
        }).ToArray();
        var serialized = new SerializedObject(volume);
        serialized.FindProperty("_size").vector3Value = new Vector3(length + 2, Height + 2, Side + 2);
        var list = serialized.FindProperty("_explicitRooms");
        list.arraySize = Rooms;
        for (int i = 0; i < Rooms; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = rooms[i];
        var portals = serialized.FindProperty("_portals");
        portals.arraySize = Rooms - 1;
        for (int i = 0; i < Rooms - 1; i++) {
            var passage = new GameObject("Passage " + i).transform;
            passage.SetPositionAndRotation(Origin + Vector3.right * (i * Pitch + Pitch / 2), Quaternion.Euler(0, 90, 0));
            var portal = portals.GetArrayElementAtIndex(i);
            portal.FindPropertyRelative("From").objectReferenceValue = rooms[i];
            portal.FindPropertyRelative("To").objectReferenceValue = rooms[i + 1];
            portal.FindPropertyRelative("Passage").objectReferenceValue = passage;
            portal.FindPropertyRelative("PassageSize").vector2Value = new Vector2(1f, 2.1f);
            portal.FindPropertyRelative("PassageDepth").floatValue = Wall;
        }
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return volume;
    }

    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    static object Field(object obj, string name) {
        var field = obj.GetType().GetField(name, Any);
        return field != null ? field.GetValue(obj) : obj.GetType().GetProperty(name, Any).GetValue(obj);
    }

    static string Measure(bool shared, List<UnityEngine.Object> owned) {
        var types = new List<string>();
        var volume = Build(shared, types);
        var compute = typeof(BakedGiBuilder).GetMethods(BindingFlags.Static | BindingFlags.NonPublic)
            .Single(m => m.Name == "Compute" && m.GetParameters().Length == 1);
        var built = compute.Invoke(null, new object[] { volume });
        var data = Field(built, "Data");
        var receivers = (MeshRenderer[])Field(built, "Receivers");
        var receiverUv = (Vector2[][])Field(data, "ReceiverUv");
        var cuts = ((Array)Field(data, "RenderMeshes")).Cast<object>().ToDictionary(c => (int)Field(c, "Receiver"));
        var layout = Field(data, "Layout");
        var roomAt = layout.GetType().GetMethod("RoomAt", Any);
        var charts = ((Array)Field(data, "Charts")).Cast<object>().ToArray();
        var owners = (int[])Field(data, "ChartRooms");
        int width = (int)Field(data, "AtlasWidth"), height = (int)Field(data, "AtlasHeight");
        int gutter = (int)data.GetType().GetField("Gutter", Any).GetRawConstantValue();
        var rects = charts.Select(c => new Rect((int)Field(c, "AtlasX"), (int)Field(c, "AtlasY"),
            (float)(int)Field(c, "Width") * Convert.ToSingle(Field(c, "ScaleX")),
            (float)(int)Field(c, "Height") * Convert.ToSingle(Field(c, "ScaleY")))).ToArray();
        int Room(Vector3 p) => (int)roomAt.Invoke(layout, new object[] { p });

        var meshes = new List<Mesh>();
        int slivers = 0;
        var unfitted = new List<string>();
        float areaError = 0, uvError = 0;
        int triangles = 0, sourceTriangles = 0, wrongOwner = 0, mixedCharts = 0;
        // Per room, the faces of partitions it owns looking each way along the row.
        var west = new int[Rooms];
        var east = new int[Rooms];
        for (int r = 0; r < receivers.Length; r++) {
            var renderer = receivers[r];
            var source = renderer.GetComponent<MeshFilter>().sharedMesh;
            if (AssetDatabase.Contains(source)) unfitted.Add(renderer.name);
            Mesh mesh;
            if (cuts.TryGetValue(r, out var cut)) {
                mesh = (Mesh)cut.GetType().GetMethod("Create", Any).Invoke(cut, new object[] { receiverUv[r], HideFlags.None });
                owned.Add(mesh);
            } else {
                mesh = UnityEngine.Object.Instantiate(source);
                mesh.uv2 = receiverUv[r];
                owned.Add(mesh);
            }
            meshes.Add(mesh);
            var from = source.vertices.Select(renderer.transform.TransformPoint).ToArray();
            var fromUv = source.uv;
            var fromIndices = source.triangles;
            var points = mesh.vertices.Select(renderer.transform.TransformPoint).ToArray();
            var uv = mesh.uv;
            var atlas = mesh.uv2;
            var indices = mesh.triangles;
            triangles += indices.Length / 3;
            sourceTriangles += fromIndices.Length / 3;
            areaError = Mathf.Max(areaError, Mathf.Abs(Area(points, indices) - Area(from, fromIndices)));
            for (int i = 0; i < indices.Length; i += 3) {
                Vector3 a = points[indices[i]], b = points[indices[i + 1]], c = points[indices[i + 2]];
                if (Vector3.Cross(b - a, c - a).magnitude < 1e-4f) { slivers++; continue; }
                Vector3 centre = (a + b + c) / 3, normal = Vector3.Cross(b - a, c - a).normalized;
                // The fitted texture coordinates against those of the source triangle this piece lies in.
                int s = SourceOf(from, fromIndices, centre, normal);
                for (int k = 0; k < 3; k++) {
                    Vector3 w = Weights(from, fromIndices, s, points[indices[i + k]]);
                    Vector2 expected = fromUv[fromIndices[s]] * w.x + fromUv[fromIndices[s + 1]] * w.y +
                        fromUv[fromIndices[s + 2]] * w.z;
                    uvError = Mathf.Max(uvError, Vector2.Distance(uv[indices[i + k]], expected));
                }
                var chart = new int[3];
                for (int k = 0; k < 3; k++) {
                    Vector2 p = Vector2.Scale(atlas[indices[i + k]], new Vector2(width, height));
                    chart[k] = Array.FindIndex(rects, q => p.x >= q.xMin - 0.01f && p.x <= q.xMax + 0.01f &&
                        p.y >= q.yMin - 0.01f && p.y <= q.yMax + 0.01f);
                }
                if (chart[0] < 0 || chart[1] != chart[0] || chart[2] != chart[0]) { mixedCharts++; continue; }
                // Faces against other geometry are never seen, and belong to whichever room is beside them.
                Vector3 front = centre + normal * 0.001f;
                if (Hidden(front)) continue;
                int room = Room(front);
                if (owners[chart[0]] != room) wrongOwner++;
                if (renderer.name == "Partition" && room < Rooms && Mathf.Abs(normal.x) > 0.9f)
                    (normal.x < 0 ? west : east)[room]++;
            }
        }
        // Every room but the ends looks both ways at a partition.
        for (int i = 0; i < Rooms; i++) {
            if (i < Rooms - 1 && west[i] == 0 || i > 0 && east[i] == 0) throw new Exception($"Room {i} lacks a wall face.");
        }

        int overlaps = 0, strayPadding = 0;
        var atlasOwners = Enumerable.Repeat(-1, width * height).ToArray();
        for (int i = 0; i < rects.Length; i++) {
            for (int y = -gutter; y < rects[i].height + gutter; y++) {
                for (int x = -gutter; x < rects[i].width + gutter; x++) {
                    int at = ((int)rects[i].y + y) * width + (int)rects[i].x + x;
                    if (atlasOwners[at] >= 0) overlaps++;
                    atlasOwners[at] = owners[i];
                }
            }
        }
        var padding = (uint[])Field(data, "Padding");
        var record = (int[])Field(data, "RecordChart");
        for (int i = 0; i < padding.Length; i += 2) {
            int at = (int)(padding[i] >> 16) * width + (int)(padding[i] & 65535);
            if (atlasOwners[at] != owners[record[padding[i + 1]]]) strayPadding++;
        }

        long bytes = meshes.Sum(m => Enumerable.Range(0, m.vertexBufferCount).Sum(s => (long)m.GetVertexBufferStride(s) * m.vertexCount) +
            Enumerable.Range(0, m.subMeshCount).Sum(s => (long)m.GetIndexCount(s)) *
            (m.indexFormat == UnityEngine.Rendering.IndexFormat.UInt16 ? 2 : 4));
        int vertices = meshes.Sum(m => m.vertexCount);
        // Last: a bundle build unloads the meshes.
        var (bundle, load) = Load(meshes, shared ? "shared" : "separate");
        return $"unfitted [{string.Join(",", unfitted)}]; {slivers} slivers; surfaces {string.Join(" and ", types)}; {receivers.Length} receivers, {cuts.Count} cut, " +
            $"{sourceTriangles} -> {triangles} triangles, {vertices} vertices; " +
            $"largest area error {areaError:G3} m2, UV error {uvError:G3}; {wrongOwner} wrong owners, {mixedCharts} mixed triangles; " +
            $"{charts.Length} charts, {(int)Field(data, "TexelCount")} texels, atlas {width}x{height}, " +
            $"{overlaps} gutter overlaps, {padding.Length / 2} padding pixels, {strayPadding} from another room; " +
            $"mesh data {bytes} B, bundle {bundle} B, load {load}";

        // Inside a floor, ceiling or wall box.
        bool Hidden(Vector3 p) => receivers.Any(o => {
            Vector3 local = o.transform.InverseTransformPoint(p);
            return Mathf.Abs(local.x) < 0.5f && Mathf.Abs(local.y) < 0.5f && Mathf.Abs(local.z) < 0.5f;
        });
    }

    static float Area(Vector3[] p, int[] indices) {
        float area = 0;
        for (int i = 0; i < indices.Length; i += 3)
            area += Vector3.Cross(p[indices[i + 1]] - p[indices[i]], p[indices[i + 2]] - p[indices[i]]).magnitude / 2;
        return area;
    }

    static int SourceOf(Vector3[] p, int[] indices, Vector3 at, Vector3 normal) {
        for (int i = 0; i < indices.Length; i += 3) {
            Vector3 n = Vector3.Cross(p[indices[i + 1]] - p[indices[i]], p[indices[i + 2]] - p[indices[i]]).normalized;
            if (Vector3.Dot(n, normal) < 0.99f || Mathf.Abs(Vector3.Dot(n, at - p[indices[i]])) > 0.001f) continue;
            Vector3 w = Weights(p, indices, i, at);
            if (w.x > -0.001f && w.y > -0.001f && w.z > -0.001f) return i;
        }
        throw new Exception($"No source triangle at {at - Origin}.");
    }

    static Vector3 Weights(Vector3[] p, int[] indices, int i, Vector3 at) {
        Vector3 a = p[indices[i]], u = p[indices[i + 1]] - a, v = p[indices[i + 2]] - a, d = at - a;
        float uu = Vector3.Dot(u, u), uv = Vector3.Dot(u, v), vv = Vector3.Dot(v, v);
        float du = Vector3.Dot(d, u), dv = Vector3.Dot(d, v), det = uu * vv - uv * uv;
        float y = (vv * du - uv * dv) / det, z = (uu * dv - uv * du) / det;
        return new Vector3(1 - y - z, y, z);
    }

    // What a player loads: the meshes in an asset bundle, read from disk and made. Median of several loads.
    static (long, string) Load(List<Mesh> meshes, string name) {
        if (!AssetDatabase.IsValidFolder(Folder)) AssetDatabase.CreateFolder("Assets", Folder.Substring(7));
        var paths = meshes.Select((m, i) => {
            string path = $"{Folder}/{name} {i}.asset";
            var copy = UnityEngine.Object.Instantiate(m);
            AssetDatabase.CreateAsset(copy, path);
            return path;
        }).ToArray();
        AssetDatabase.SaveAssets();
        string output = Path.GetFullPath("Temp/FloorCompare/out-" + name);
        Directory.CreateDirectory(output);
        var manifest = BuildPipeline.BuildAssetBundles(output, new[] { new AssetBundleBuild { assetBundleName = name, assetNames = paths } },
            BuildAssetBundleOptions.UncompressedAssetBundle | BuildAssetBundleOptions.ForceRebuildAssetBundle,
            BuildTarget.StandaloneWindows64);
        string file = Path.Combine(output, name);
        if (manifest == null || !File.Exists(file)) return (0, "not measured, the bundle did not build");
        var times = new List<double>();
        for (int i = 0; i < Loads; i++) {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            var bundle = AssetBundle.LoadFromFile(file);
            var loaded = bundle.LoadAllAssets<Mesh>();
            timer.Stop();
            if (loaded.Length != meshes.Count) throw new Exception("The bundle lacks meshes.");
            bundle.Unload(true);
            times.Add(timer.Elapsed.TotalMilliseconds);
        }
        times.Sort();
        return (new FileInfo(file).Length,
            FormattableString.Invariant($"{times[Loads / 2]:F2} ms ({times[0]:F2}-{times[Loads - 1]:F2})"));
    }
}
