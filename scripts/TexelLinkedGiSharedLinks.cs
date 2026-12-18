using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text;
using Acurati.TexelLinkedGi;
using Acurati.TexelLinkedGi.Editor;
using UnityEngine;

// How many of a Texel Linked Realtime GI bake's links groups of 2 x 2 texels could share (Docs/texel-linked-realtime-gi/design.md,
// Shared links), counted on the open scene's baked data, with no change to the bake or the runtime. In the open Editor:
//   unity command "script run" --file C:/path/to/scripts/TexelLinkedGiSharedLinks.cs --entry TexelLinkedGiSharedLinks.Run
// A group is a node of the pyramid's first level. It shares a link when all its texels have one to the same node through the
// same openings, and the smallest of their weights is at least 1 - tau of the largest; each then reads their mean weight. Per tau:
// the links left to read, the slots left (what a gather walks: a block of 64 texels, or of 64 groups, has as many as its
// fullest), and what it does to the first bounce of a flashlight in each room, as TexelLinkedGiLinkError places them, against the
// same links unshared: the mean difference by area over the mean light, over the rooms, and the worst room's.
public static class TexelLinkedGiSharedLinks {
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
    const int Block = 64;
    // Words a node has in NodeChildren: four children, two words each.
    const int ChildWords = 8;

    public static string Run() {
        CultureInfo culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try {
            return Count(UnityEngine.Object.FindAnyObjectByType<TexelLinkedGiVolume>());
        } finally {
            CultureInfo.CurrentCulture = culture;
        }
    }

    static string Count(TexelLinkedGiVolume volume) {
        Type dataType = TypeOf("TexelLinkedGiData");
        object data = dataType.GetMethod("FromBytes", Any).Invoke(null, new object[] { volume.BakedData.bytes });
        int texels = Get<int>(data, "TexelCount");
        uint[] links = Get<uint[]>(data, "Links"), blocks = Get<uint[]>(data, "LinkBlocks"), children = Get<uint[]>(data, "NodeChildren");
        uint[] levels = Get<uint[]>(data, "LevelFirst"), rooms = Get<uint[]>(data, "TexelRooms");
        int roomCount = Get<int>(data, "RoomCount");

        // Per texel, its links' weights by node and path.
        var own = new Dictionary<ulong, float>[texels];
        for (int t = 0; t < texels; t++) {
            own[t] = new Dictionary<ulong, float>();
            for (int k = 0; k < blocks[t / Block * 2 + 1]; k++) {
                long at = (blocks[t / Block * 2] + k * Block + t % Block) * 2;
                uint weight = links[at + 1] & 0xFFFFu;
                if (weight != 0u) {
                    own[t].Add(((ulong)(links[at + 1] >> 16) << 32) | links[at], weight / 65535f);
                }
            }
        }
        var groups = new List<int[]>();
        for (int node = (int)levels[1]; node < levels[2]; node++) {
            int[] members = Enumerable.Range(0, 4).Select(slot => children[(node - texels) * ChildWords + slot * 2]).Where(c => c < texels).Select(c => (int)c).ToArray();
            if (members.Length > 1) {
                groups.Add(members);
            }
        }
        int[][] full = groups.Where(g => g.Length == 4).ToArray();
        long all = own.Sum(o => (long)o.Count), slots = 0;
        for (int b = 0; b < blocks.Length / 2; b++) {
            slots += (long)Block * blocks[b * 2 + 1];
        }
        int[] inside = Enumerable.Range(0, texels).Where(t => rooms[t] < roomCount).ToArray();
        var report = new StringBuilder();
        report.AppendLine($"{texels:N0} texels, {all:N0} links in {slots:N0} slots: {all / (double)texels:F1} a texel, {inside.Average(t => own[t].Count):F1} in the {inside.Length:N0} inside the rooms. "
            + $"{groups.Count:N0} groups, {full.Length:N0} of them of four texels, which hold {full.Length * 4.0 / texels:P1} of the texels: "
            + $"on average {full.Average(g => g.Sum(t => own[t].Count)):F1} links a group of four, to {full.Average(g => g.SelectMany(t => own[t].Keys).Distinct().Count()):F1} different nodes.")
            .AppendLine();

        float[][] sent = Flashlights(volume, data);
        float[] areas = Get<Vector4[]>(data, "TexelPositions").Select(p => p.w).ToArray();
        float[][] unshared = sent.Select(light => Gather(own, light)).ToArray();
        report.AppendLine("| Tolerance | Links left | Fewer | Slots left | Fewer | Light changed | Worst room |").AppendLine("| --- | --- | --- | --- | --- | --- | --- |");
        foreach (float tolerance in new[] { 0.02f, 0.05f, 0.1f, 0.2f, 0.5f, 1f }) {
            var with = own.Select(o => new Dictionary<ulong, float>(o)).ToArray();
            int[] left = own.Select(o => o.Count).ToArray();
            var shared = new int[groups.Count];
            for (int g = 0; g < groups.Count; g++) {
                int[] group = groups[g];
                foreach (ulong key in own[group[0]].Keys) {
                    if (!group.All(t => own[t].ContainsKey(key))) {
                        continue;
                    }
                    float[] weights = Array.ConvertAll(group, t => own[t][key]);
                    if (weights.Min() < (1f - tolerance) * weights.Max()) {
                        continue;
                    }
                    shared[g]++;
                    foreach (int t in group) {
                        with[t][key] = weights.Average();
                        left[t]--;
                    }
                }
            }
            long reads = left.Sum(c => (long)c) + shared.Sum(c => (long)c), walked = Slots(left) + Slots(shared);
            var changes = new List<double>();
            for (int f = 0; f < sent.Length; f++) {
                float[] light = Gather(with, sent[f]);
                double difference = 0.0, total = 0.0;
                for (int t = 0; t < texels; t++) {
                    difference += areas[t] * Mathf.Abs(light[t] - unshared[f][t]);
                    total += areas[t] * unshared[f][t];
                }
                changes.Add(difference / total);
            }
            report.AppendLine($"| {tolerance:P0} | {reads:N0} | {1 - reads / (double)all:P1} | {walked:N0} | {1 - walked / (double)slots:P1} | {changes.Average():P2} | {changes.Max():P2} |");
        }
        return report.ToString();
    }

    // Blocks of lists as the bake lays them out: each as many slots as its fullest list.
    static long Slots(int[] counts) {
        long slots = 0;
        for (int first = 0; first < counts.Length; first += Block) {
            int fullest = 0;
            for (int i = first; i < Math.Min(counts.Length, first + Block); i++) {
                fullest = Math.Max(fullest, counts[i]);
            }
            slots += (long)fullest * Block;
        }
        return slots;
    }

    static float[] Gather(Dictionary<ulong, float>[] links, float[] light) {
        var incoming = new float[links.Length];
        for (int t = 0; t < links.Length; t++) {
            foreach (KeyValuePair<ulong, float> link in links[t]) {
                incoming[t] += link.Value * light[(uint)link.Key];
            }
        }
        return incoming;
    }

    // Per room, the light every node sends with a flashlight in it: 1.6 m above the floor, aimed at the floor towards a corner.
    static float[][] Flashlights(TexelLinkedGiVolume volume, object data) {
        Type solver = TypeOf("TexelLinkedGiCpuSolver");
        MethodInfo spot = solver.GetMethod("SpotLight", Any), senders = solver.GetMethod("Senders", Any);
        object layout = TypeOf("TexelLinkedGiLayout").GetMethods(Any)
            .First(m => m.Name == "Of" && m.GetParameters()[0].ParameterType == typeof(TexelLinkedGiVolume)).Invoke(null, new object[] { volume });
        object[] boxes = Get<Array>(layout, "Boxes").Cast<object>().ToArray();
        return Enumerable.Range(0, Get<int>(layout, "RoomCount")).Select(room => {
            Bounds box = Get<Bounds>(boxes.First(b => Get<int>(b, "Room") == room), "Bounds");
            var position = new Vector3(box.center.x, box.min.y + 1.6f, box.center.z);
            var target = new Vector3(box.center.x + 0.6f * box.extents.x, box.min.y, box.center.z + 0.6f * box.extents.z);
            object direct = spot.Invoke(null, new object[] { data, position, (target - position).normalized, 9f, 10f, 50f, 30f });
            return ((Vector3[])senders.Invoke(null, new[] { data, direct })).Select(c => 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z).ToArray();
        }).ToArray();
    }

    // The package's internal types, in its runtime or its Editor assembly.
    static Type TypeOf(string name) =>
        typeof(TexelLinkedGiVolume).Assembly.GetType("Acurati.TexelLinkedGi." + name)
        ?? typeof(TexelLinkedGiBaker).Assembly.GetType("Acurati.TexelLinkedGi.Editor." + name, true);

    static T Get<T>(object of, string name) =>
        (T)(of.GetType().GetField(name, Any)?.GetValue(of) ?? of.GetType().GetProperty(name, Any).GetValue(of));
}
