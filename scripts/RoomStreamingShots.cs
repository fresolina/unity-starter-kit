// What keeping only the rooms near the camera resident would show and cost, against the whole bake (BakedGiChunks).
// From project-demo, with no unsaved scenes:
//   unity command "script run" --file <this file> --entry RoomStreamingShots.Run --timeout 900
// Views the Baked GI Rooms sample from both sides of every door and passage, and from the middle of every room in four
// directions, with the doors open and shut. Resident: the camera's room, the rooms up to n doors away, and the exterior.
// Writes project-demo/VisualChecks/Baked GI/streaming/ (the worst views as .png) and returns the report.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.BakedGi;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

public static class RoomStreamingShots {
    const int Width = 960, Height = 540;
    const string Output = "VisualChecks/Baked GI/streaming";
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    static object Field(object o, string name) {
        var field = o.GetType().GetField(name, Any);
        return field != null ? field.GetValue(o) : o.GetType().GetProperty(name, Any).GetValue(o);
    }

    static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);

    static object Call(Type type, object target, string name, params object[] args) =>
        type.GetMethods(Any).Single(m => m.Name == name && m.GetParameters().Length == args.Length).Invoke(target, args);

    class View {
        public string Name;
        public int Room;
        public Vector3 From, To;
    }

    public static string Run() {
        string previous = EditorSceneManager.GetActiveScene().path;
        for (int i = 0; i < EditorSceneManager.sceneCount; i++) {
            if (EditorSceneManager.GetSceneAt(i).isDirty) throw new InvalidOperationException("Save the open scenes first.");
        }
        Directory.CreateDirectory(Output);
        try {
            EditorSceneManager.OpenScene("Assets/_Samples/baked-gi/Rooms/Rooms.unity");
            var volume = Object.FindObjectsByType<BakedGiVolume>().Single();
            return Measure(volume);
        } finally {
            // Nothing was saved: the scene is read anew.
            if (!string.IsNullOrEmpty(previous)) EditorSceneManager.OpenScene(previous);
            else EditorSceneManager.NewScene(NewSceneSetup.DefaultGameObjects);
        }
    }

    static string Measure(BakedGiVolume volume) {
        Type bakeType = Find("Acurati.BakedGi.BakedGiBake"), chunkType = Find("Acurati.BakedGi.BakedGiChunks");
        object bake = Call(bakeType, null, "FromBytes", volume.Bake.bytes);
        object data = Call(Find("Acurati.BakedGi.Editor.BakedGiBuilder"), null, "BuiltData", volume);
        object charts = Call(Find("Acurati.BakedGi.Editor.BakedGiChunkCharts"), null, "Of", data);
        object chunks = Call(chunkType, null, "Split", bake, charts);
        var ids = (ulong[])Field(chunks, "RoomIds");
        var stored = (IDictionary)Field(chunks, "Chunks");
        var shared = (IDictionary)Field(chunks, "Shared");
        var names = (string[])Field(bake, "RoomNames");
        object layout = Field(bake, "Layout");
        int exterior = ids.Length - 1;
        var portals = ((IEnumerable)Field(layout, "Portals")).Cast<object>()
            .Select(p => (from: (int)Field(p, "From"), to: (int)Field(p, "To"), bounds: (Bounds)Field(p, "Bounds"), outward: (Vector3)Field(p, "Outward")))
            .ToList();
        var boxes = ((IEnumerable)Field(layout, "Boxes")).Cast<object>()
            .Select(b => (room: (int)Field(b, "Room"), bounds: (Bounds)Field(b, "Bounds"))).ToList();

        // The camera's room and the rooms up to this many openings away. The exterior is always there, and a path does not
        // go on through it: two rooms with a door outside each are not neighbours.
        HashSet<int> Near(int room, int hops) {
            var set = new HashSet<int> { room, exterior };
            var front = new List<int> { room };
            for (int h = 0; h < hops; h++) {
                front = front.Where(r => r != exterior).SelectMany(r => portals.Where(p => p.from == r).Select(p => p.to)
                    .Concat(portals.Where(p => p.to == r).Select(p => p.from))).Where(set.Add).ToList();
            }
            return set;
        }
        object Join(HashSet<int> rooms) => Call(chunkType, chunks, "Join", (object)rooms.Select(r => ids[r]).ToArray());
        void Show(object shown) {
            Call(typeof(BakedGiVolume), volume, "ShowInstead", shown);
            Call(typeof(BakedGiVolume), volume, "Update");
        }
        long ChunkBytes(HashSet<int> rooms) {
            long bytes = ((byte[])Field(chunks, "Index")).Length;
            foreach (DictionaryEntry chunk in stored) {
                ulong id = (ulong)chunk.Key;
                bool needed = shared.Contains(id) ? ((ulong[])shared[id]).Any(member => rooms.Any(r => ids[r] == member))
                    : rooms.Any(r => ids[r] == id);
                if (needed) bytes += ((byte[])chunk.Value).Length;
            }
            return bytes;
        }

        var views = new List<View>();
        foreach (var (from, to, bounds, outward) in portals) {
            float floor = bounds.min.y;
            foreach ((int room, Vector3 back) in new[] { (from, -outward), (to, outward) }) {
                if (room == exterior) continue;
                Vector3 at = new Vector3(bounds.center.x, floor + 1.6f, bounds.center.z) + back * 1.4f;
                Vector3 look = new Vector3(bounds.center.x, floor + 1f, bounds.center.z) - back * 1.5f;
                views.Add(new View { Name = $"door {names[from]}-{names[to]} from {names[room]}", Room = room, From = at, To = look });
            }
        }
        for (int room = 0; room < exterior; room++) {
            Bounds box = boxes.First(b => b.room == room).bounds;
            Vector3 at = new Vector3(box.center.x, box.min.y + 1.6f, box.center.z);
            foreach (Vector3 way in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back }) {
                views.Add(new View { Name = $"middle of {names[room]} {way}", Room = room, From = at, To = at + way * 2f - Vector3.up * 0.4f });
            }
        }

        var all = new HashSet<int>(Enumerable.Range(0, ids.Length));
        var report = new StringBuilder();
        report.AppendLine($"{views.Count} views at {Width}x{Height}, {names.Length - 1} rooms, {portals.Count} openings. A pixel differs when off by over 2 % + 0.002.");
        foreach (bool open in new[] { true, false }) {
            SetDoors(open);
            Show(Join(all));
            var full = views.Select(v => Capture(v, null)).ToArray();
            // A second full set: what two captures of the same data differ by.
            report.AppendLine($"doors {(open ? "open" : "shut")}: full again, views with differing pixels {views.Where((v, i) => Differing(full[i], Capture(v, null)) > 0).Count()}");
            foreach (int hops in new[] { 1, 2, 3 }) {
                var results = new List<(View view, int pixels, int resident)>();
                foreach (var group in views.Select((view, i) => (view, i)).GroupBy(v => v.view.Room)) {
                    var rooms = Near(group.Key, hops);
                    Show(Join(rooms));
                    foreach (var (view, i) in group) {
                        results.Add((view, Differing(full[i], Capture(view, null)), rooms.Count));
                    }
                }
                var worst = results.OrderByDescending(r => r.pixels).First();
                report.AppendLine($"doors {(open ? "open" : "shut")}, {hops} away: views with differing pixels {results.Count(r => r.pixels > 0)}/{results.Count}, " +
                    $"over 1 % of the image {results.Count(r => r.pixels > Width * Height / 100)}, worst {100f * worst.pixels / (Width * Height):F1} % ({worst.view.Name}); " +
                    $"rooms resident {results.Average(r => r.resident):F1} of {ids.Length} on average");
                if (worst.pixels > 0) {
                    string name = $"{(open ? "open" : "shut")} away{hops}";
                    Show(Join(Near(worst.view.Room, hops)));
                    Capture(worst.view, Path.Combine(Output, name + " resident.png"));
                    Show(Join(all));
                    Capture(worst.view, Path.Combine(Output, name + " full.png"));
                }
            }
        }

        // Bytes and stalls, at the camera's room, doors open.
        SetDoors(true);
        Show(Join(all));
        report.AppendLine($"full: chunks and index {ChunkBytes(all)} B, GPU {GpuBytes(volume)}");
        foreach (int hops in new[] { 1, 2 }) {
            var data_ = new List<long>();
            var gpu = new List<string>();
            var joins = new List<double>();
            var shows = new List<double>();
            for (int room = 0; room < exterior; room++) {
                var rooms = Near(room, hops);
                var watch = System.Diagnostics.Stopwatch.StartNew();
                object joined = Join(rooms);
                joins.Add(watch.Elapsed.TotalMilliseconds);
                watch.Restart();
                Show(joined);
                shows.Add(watch.Elapsed.TotalMilliseconds);
                data_.Add(ChunkBytes(rooms));
                gpu.Add(GpuBytes(volume));
            }
            // At each opening between two rooms, what crossing it loads and drops.
            var loads = portals.Where(p => p.from != exterior && p.to != exterior).Select(p => {
                var before = Near(p.from, hops);
                var after = Near(p.to, hops);
                return (load: ChunkBytes(after) - ChunkBytes(after.Intersect(before).ToHashSet()),
                    both: ChunkBytes(after.Union(before).ToHashSet()));
            }).ToList();
            int largest = data_.IndexOf(data_.Max());
            report.AppendLine($"{hops} away: chunks and index {data_.Min()} to {data_.Max()} B, GPU at the largest {gpu[largest]}; " +
                $"crossing loads up to {loads.Max(l => l.load)} B and holds up to {loads.Max(l => l.both)} B while it does; " +
                $"join {Median(joins):F0} ms (max {joins.Max():F0}), rebuild {Median(shows):F0} ms (max {shows.Max():F0})");
        }
        var fullShows = new List<double>();
        for (int i = 0; i < 5; i++) {
            object joined = Join(all);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Show(joined);
            fullShows.Add(watch.Elapsed.TotalMilliseconds);
        }
        report.AppendLine($"full: rebuild {Median(fullShows):F0} ms");
        return report.ToString();
    }

    static double Median(List<double> values) => values.OrderBy(v => v).ElementAt(values.Count / 2);

    // What the volume, its masks and its room fill hold on the GPU: buffers by size, textures as Unity counts them.
    static string GpuBytes(BakedGiVolume volume) {
        long buffers = 0, textures = 0;
        foreach (object owner in new[] { volume, Field(volume, "_masks"), Field(volume, "_fill") }) {
            foreach (FieldInfo field in owner.GetType().GetFields(Any).Where(f => !f.IsStatic)) {
                object value = field.GetValue(owner);
                if (value is GraphicsBuffer buffer) buffers += (long)buffer.count * buffer.stride;
                else if (value is Texture texture && field.Name != "_bake") textures += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(texture);
            }
        }
        return $"{buffers} B in buffers + {textures} B in textures";
    }

    // The sample's doors swing to where they are set and drive their switches.
    static void SetDoors(bool open) {
        foreach (var door in Object.FindObjectsByType<MonoBehaviour>().Where(b => b.GetType().Name == "RoomsDoor")) {
            var serialized = new SerializedObject(door);
            serialized.FindProperty("_open").boolValue = open;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Call(door.GetType(), door, "OnEnable");
            Call(door.GetType(), door, "LateUpdate");
        }
    }

    static Color[] Capture(View view, string png) {
        var go = new GameObject("Shot camera") { hideFlags = HideFlags.HideAndDontSave };
        var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear);
        var image = new Texture2D(Width, Height, TextureFormat.RGBAHalf, false, true);
        try {
            go.transform.position = view.From;
            go.transform.rotation = Quaternion.LookRotation(view.To - view.From);
            var camera = go.AddComponent<Camera>();
            camera.fieldOfView = 70f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            camera.targetTexture = target;
            camera.GetUniversalAdditionalCameraData().renderPostProcessing = false;
            camera.Render();
            camera.Render();
            var active = RenderTexture.active;
            RenderTexture.active = target;
            image.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
            RenderTexture.active = active;
            Color[] pixels = image.GetPixels();
            if (png != null) {
                var preview = new Texture2D(Width, Height, TextureFormat.RGB24, false);
                preview.SetPixels(pixels.Select(c => new Color(c.r / (1f + c.r), c.g / (1f + c.g), c.b / (1f + c.b)).gamma).ToArray());
                File.WriteAllBytes(png, preview.EncodeToPNG());
                Object.DestroyImmediate(preview);
            }
            camera.targetTexture = null;
            return pixels;
        } finally {
            Object.DestroyImmediate(go);
            Object.DestroyImmediate(target);
            Object.DestroyImmediate(image);
        }
    }

    static int Differing(Color[] full, Color[] other) {
        int count = 0;
        for (int i = 0; i < full.Length; i++) {
            float delta = Mathf.Abs(full[i].r - other[i].r) + Mathf.Abs(full[i].g - other[i].g) + Mathf.Abs(full[i].b - other[i].b);
            if (delta > 0.02f * (full[i].r + full[i].g + full[i].b) + 0.002f) count++;
        }
        return count;
    }
}
