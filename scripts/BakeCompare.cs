// Compares two bake files part by part: the doors each follows and how far its light is apart.
// From project-demo run unity command "script run" --file <absolute path to this file> --entry BakeCompare.Run
// --args "[\"<first>\", \"<second>\"]"
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.BakedGi;
using UnityEngine;

public static class BakeCompare {
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;

    static object Field(object obj, string name) {
        var field = obj.GetType().GetField(name, Any);
        return field != null ? field.GetValue(obj) : obj.GetType().GetProperty(name, Any).GetValue(obj);
    }

    static Type Find(string name) => AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(name)).First(t => t != null);

    class Part {
        public string Doors;
        // Per variant, per light pixel by its place in the atlas.
        public Dictionary<long, Vector3>[] Light;
    }

    static Dictionary<(int layer, int room), Part> Parts(string path) {
        var type = Find("Acurati.BakedGi.BakedGiBake");
        var bake = type.GetMethod("FromBytes", Any).Invoke(null, new object[] { File.ReadAllBytes(path) });
        var unpack = Find("Acurati.BakedGi.BakedGiPacking").GetMethod("Unpack", Any);
        var result = new Dictionary<(int, int), Part>();
        foreach (var part in (Array)Field(bake, "Parts")) {
            var blocks = (int[])Field(part, "Blocks");
            var pixels = (uint[][])Field(part, "Pixels");
            var switches = (int[])Field(part, "Switches");
            result[((int)Field(part, "Layer"), (int)Field(part, "Room"))] = new Part {
                Doors = string.Join(" ", switches),
                Light = pixels.Select(variant => {
                    var light = new Dictionary<long, Vector3>();
                    for (int i = 0; i < variant.Length; i++) {
                        if (variant[i] != 0u) light[blocks[i / 64] * 64L + i % 64] = (Vector3)unpack.Invoke(null, new object[] { variant[i] });
                    }
                    return light;
                }).ToArray(),
            };
        }
        return result;
    }

    static float Sum(Vector3 v) => v.x + v.y + v.z;

    static string Rooms(string path) {
        var bake = Find("Acurati.BakedGi.BakedGiBake").GetMethod("FromBytes", Any).Invoke(null, new object[] { File.ReadAllBytes(path) });
        return string.Join(", ", ((string[])Field(bake, "RoomNames")).Zip((float[])Field(bake, "RoomArea"), (n, m) => $"{n} {m:F1}"));
    }

    public static string Run(string first, string second) {
        var a = Parts(first);
        var b = Parts(second);
        var text = new StringBuilder();
        text.AppendLine($"{a.Count} and {b.Count} parts, {a.Keys.Except(b.Keys).Count()} only in the first, " +
            $"{b.Keys.Except(a.Keys).Count()} only in the second");
        double difference = 0, total = 0;
        var other = new List<string>();
        foreach (var key in a.Keys.Intersect(b.Keys).OrderBy(k => k)) {
            Part x = a[key], y = b[key];
            double apart = 0, sum = 0;
            // The variant with every door open is the last.
            var open = x.Light.Last();
            var open2 = y.Light.Last();
            foreach (long pixel in open.Keys.Union(open2.Keys)) {
                open.TryGetValue(pixel, out Vector3 p);
                open2.TryGetValue(pixel, out Vector3 q);
                apart += Sum(new Vector3(Mathf.Abs(p.x - q.x), Mathf.Abs(p.y - q.y), Mathf.Abs(p.z - q.z)));
                sum += Sum(p);
            }
            difference += apart;
            total += sum;
            if (x.Doors != y.Doors) other.Add($"layer {key.layer} room {key.room}: doors [{x.Doors}] / [{y.Doors}], " +
                $"open light {sum:G4}, {apart / Math.Max(sum, 1e-9):P1} apart");
        }
        text.AppendLine($"light with doors open {difference / total:P2} apart; {other.Count} parts follow other doors");
        foreach (string line in other) text.AppendLine(line);
        text.AppendLine("rooms: " + Rooms(first));
        text.AppendLine("rooms: " + Rooms(second));
        foreach (var key in a.Keys.Except(b.Keys)) text.AppendLine($"only first: layer {key.layer} room {key.room}, light {a[key].Light.Last().Values.Sum(Sum):G4} in {a[key].Light.Last().Count} pixels");
        foreach (var key in b.Keys.Except(a.Keys)) text.AppendLine($"only second: layer {key.layer} room {key.room}, light {b[key].Light.Last().Values.Sum(Sum):G4} in {b[key].Light.Last().Count} pixels");
        return text.ToString();
    }
}
