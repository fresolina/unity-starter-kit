using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.BakedGi.Tests.Editor {
    // How much of a room's light under several doors can be put together from fewer traced states (Docs/baked-gi,
    // performance log). An offline experiment: nothing at runtime uses it.
    sealed partial class BakedGiRoomStorageTests {
        const int ExperimentRays = 4096;

        [Test, Explicit("An experiment: it traces every combination of the doors, and takes minutes."), Timeout(1500000)]
        public void DoorCombinationsAgainstFewerStates() {
            var report = new StringBuilder();
            BakedGiSwitch[] switches = Junction(out int width);
            Compare("Junction, 4 doors", Volume(width, switches), switches, true, report);
            DestroyCreated();
            _created.Clear();
            switches = Corridor(4, 3);
            for (int room = 0; room < 4; room++) Lamp(room);
            Compare("Chain, 3 doors", Volume(4, switches), switches, false, report);
            File.WriteAllText("Temp/DoorExperiment.txt", report.ToString());
            Debug.Log(report.ToString());
        }

        // A room with a door in each of its walls, a room behind each, a lamp in all five. The corners are solid.
        BakedGiSwitch[] Junction(out int width) {
            width = 3;
            float span = 3f * Pitch + Wall;
            var middle = new Vector3(Pitch, 0f, 0f); // where Volume(3, ...) stands
            Box("Floor", middle + new Vector3(0f, -0.1f, 0f), new Vector3(span, 0.2f, span));
            Box("Ceiling", middle + new Vector3(0f, Height + 0.1f, 0f), new Vector3(span, 0.2f, span));
            foreach (float x in new[] { -Pitch, Pitch }) {
                foreach (float z in new[] { -Pitch, Pitch }) {
                    Box("Corner", middle + new Vector3(x, Height / 2f, z), new Vector3(Pitch + Wall, Height, Pitch + Wall));
                }
            }
            var switches = new List<BakedGiSwitch>();
            var lamps = new List<Vector3> { Vector3.zero };
            foreach (Vector3 out_ in new[] { Vector3.right, Vector3.left, Vector3.forward, Vector3.back }) {
                var along = new Vector3(Mathf.Abs(out_.z), 0f, Mathf.Abs(out_.x));
                var thin = new Vector3(Mathf.Abs(out_.x), 0f, Mathf.Abs(out_.z));
                Vector3 Size(float length, float height) => thin * Wall + along * length + Vector3.up * height;
                Box("End", middle + out_ * (1.5f * Pitch) + Vector3.up * (Height / 2f), Size(Room, Height));
                Vector3 wall = middle + out_ * (0.5f * Pitch);
                Box("Jamb", wall + along * 0.7f + Vector3.up * (Height / 2f), Size(0.6f, Height));
                Box("Jamb", wall - along * 0.7f + Vector3.up * (Height / 2f), Size(0.6f, Height));
                Box("Lintel", wall + Vector3.up * ((2f + Height) / 2f), Size(0.8f, Height - 2f));
                var go = new GameObject($"Experiment door {switches.Count}");
                _created.Add(go);
                go.transform.position = wall;
                var door = go.AddComponent<BakedGiSwitch>();
                var serialized = new SerializedObject(door);
                serialized.FindProperty("_outward").vector3Value = out_;
                serialized.FindProperty("_inside").vector3Value = -out_ + Vector3.up;
                serialized.FindProperty("_size").vector2Value = new Vector2(0.8f, 2f);
                serialized.FindProperty("_thickness").floatValue = Wall;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                switches.Add(door);
                lamps.Add(out_ * Pitch);
            }
            foreach (Vector3 at in lamps) Lamp(0).transform.position = middle + at + Vector3.up * (Height - 0.3f);
            return switches.ToArray();
        }


        void Compare(string name, BakedGiVolume volume, BakedGiSwitch[] switches, bool wide, StringBuilder report) {
            var serialized = new SerializedObject(volume);
            if (wide) {
                serialized.FindProperty("_size").vector3Value = new Vector3(3f * Pitch + 2f, 5f, 3f * Pitch + 2f);
            }
            serialized.FindProperty("_bakeRaysPerTexel").intValue = ExperimentRays;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            BakedGiData data = BakedGiBuilder.Compute(volume).Data;
            int doors = switches.Length, states = 1 << doors, all = states - 1;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            BakedGiBake ships = BakedGiBaker.BakeNow(volume, data);
            double shipsSeconds = watch.Elapsed.TotalSeconds;
            watch.Restart();
            BakedGiBake exact = BakedGiBaker.BakeNow(volume, data, everySwitch: true);
            double exactSeconds = watch.Elapsed.TotalSeconds;
            Assert.That(exact.Parts.All(p => p.Switches.Length == doors), "every part follows every door");

            // The exact light in floats: part, state, pixel.
            Vector3[][][] light = exact.Parts.Select(p => p.Pixels.Select(v => v.Select(BakedGiPacking.Unpack).ToArray()).ToArray()).ToArray();
            static int Bits(int x) { int n = 0; for (; x != 0; x &= x - 1) n++; return n; }

            // What each set of shut doors adds beyond all its smaller sets.
            var deltas = light.Select(part => {
                var delta = new Vector3[states][];
                for (int shut = 0; shut < states; shut++) {
                    delta[shut] = (Vector3[])part[all & ~shut].Clone();
                    for (int less = (shut - 1) & shut; shut != 0; less = (less - 1) & shut) {
                        for (int i = 0; i < delta[shut].Length; i++) delta[shut][i] -= delta[less][i];
                        if (less == 0) break;
                    }
                }
                return delta;
            }).ToArray();
            static float Sum(Vector3[] v) { float s = 0f; foreach (Vector3 x in v) s += Mathf.Abs(x.x) + Mathf.Abs(x.y) + Mathf.Abs(x.z); return s; }

            // Put together from the sets up to an order; with a floor, of the pairs only those that matter.
            Vector3[][][] Truncated(int order, float floor, out long terms, out long stored) {
                var result = new Vector3[light.Length][][];
                terms = stored = 0;
                for (int p = 0; p < light.Length; p++) {
                    float open = Sum(light[p][all]);
                    var kept = Enumerable.Range(0, states)
                        .Where(s => Bits(s) <= order && (Bits(s) < 2 || Sum(deltas[p][s]) > floor * open)).ToArray();
                    stored += kept.Length * light[p][0].Length;
                    result[p] = new Vector3[states][];
                    for (int state = 0; state < states; state++) {
                        var sum = new Vector3[light[p][0].Length];
                        foreach (int s in kept) {
                            if ((s & ~(all & ~state)) != 0) continue;
                            terms += sum.Length;
                            for (int i = 0; i < sum.Length; i++) sum[i] += deltas[p][s][i];
                        }
                        for (int i = 0; i < sum.Length; i++) sum[i] = Vector3.Max(sum[i], Vector3.zero);
                        result[p][state] = sum;
                    }
                }
                return result;
            }

            // The atlas at a door state, every source at unit strength: a part is the multilinear blend of its variants.
            int pixels = exact.Parts.SelectMany(p => p.Blocks).Concat(ships.Parts.SelectMany(p => p.Blocks)).Max() * BakedGiBake.BlockPixels
                + BakedGiBake.BlockPixels;
            float[] Compose(BakedGiBake bake, Vector3[][][] variants, float[] open) {
                var atlas = new float[pixels];
                for (int p = 0; p < bake.Parts.Length; p++) {
                    BakedGiBake.Part part = bake.Parts[p];
                    for (int v = 0; v < variants[p].Length; v++) {
                        float weight = 1f;
                        for (int k = 0; k < part.Switches.Length; k++) {
                            weight *= (v & (1 << k)) != 0 ? open[part.Switches[k]] : 1f - open[part.Switches[k]];
                        }
                        if (weight <= 0f) continue;
                        for (int i = 0; i < variants[p][v].Length; i++) {
                            Vector3 x = variants[p][v][i];
                            int at = part.Blocks[i / BakedGiBake.BlockPixels] * BakedGiBake.BlockPixels + i % BakedGiBake.BlockPixels;
                            atlas[at] += weight * (0.2126f * x.x + 0.7152f * x.y + 0.0722f * x.z);
                        }
                    }
                }
                return atlas;
            }

            var binary = Enumerable.Range(0, states).Select(s => Enumerable.Range(0, doors).Select(k => (s >> k & 1) * 1f).ToArray()).ToList();
            var random = new System.Random(1);
            var between = Enumerable.Range(0, 8).Select(n => Enumerable.Range(0, doors)
                .Select(_ => n == 0 ? 0.5f : (float)random.NextDouble()).ToArray()).ToList();
            float[][] truth = binary.Concat(between).Select(o => Compose(exact, light, o)).ToArray();
            float mean = truth[all].Where(v => v > 0f).Average();

            // Error as a share of the exact light, with a floor of a tenth of the mean so that the dark does not rule it.
            string Errors(BakedGiBake bake, Vector3[][][] variants) {
                string Over(IEnumerable<(float[] open, int index)> set) {
                    var errors = new List<float>();
                    var lit = new List<float>();
                    long black = 0;
                    float worst = 0f;
                    long leaking = 0;
                    foreach ((float[] open, int index) in set) {
                        float[] got = Compose(bake, variants, open), want = truth[index];
                        for (int i = 0; i < pixels; i++) {
                            if (got[i] == 0f && want[i] == 0f) continue;
                            errors.Add(Mathf.Abs(got[i] - want[i]) / Mathf.Max(want[i], 0.1f * mean));
                            if (want[i] < 0.02f * mean && got[i] - want[i] > 0.05f * mean) leaking++;
                            // Black in the exact light: buried in a shut door's slab, or a place no lamp reaches.
                            if (want[i] > 0f) lit.Add(errors[^1]);
                            else if (got[i] > 0.05f * mean) black++;
                        }
                    }
                    errors.Sort();
                    lit.Sort();
                    worst = errors[^1];
                    return $"mean {errors.Average():P2}, p99 {errors[(int)(errors.Count * 0.99)]:P1}, max {worst:P0}, leaking {(double)leaking / errors.Count:P3}, of it exactly black {(double)black / errors.Count:P3}; where lit p99 {lit[(int)(lit.Count * 0.99)]:P1}, max {lit[^1]:P0}";
                }
                return $"binary: {Over(binary.Select((o, i) => (o, i)))} | between: {Over(between.Select((o, i) => (o, states + i)))}";
            }

            // Bytes once deflated, as the file is.
            static long Deflated(IEnumerable<uint> words) {
                byte[] bytes = words.SelectMany(BitConverter.GetBytes).ToArray();
                return BakedGiBake.Pack(bytes).Length;
            }
            // Exact, but stored as what each field differs by from the sum of the single doors' changes. Reversible: the
            // prediction uses only words stored before it, and the difference wraps within its field.
            static uint Residual(uint word, uint predicted) {
                uint result = 0u;
                foreach ((int shift, int bits) in new[] { (0, 11), (11, 11), (22, 10) }) {
                    int mask = (1 << bits) - 1;
                    int d = ((int)(word >> shift) - (int)(predicted >> shift)) & mask;
                    if (d > mask / 2) d -= mask + 1;
                    result |= (uint)(((d << 1) ^ (d >> 31)) & mask) << shift;
                }
                return result;
            }
            Vector3[][][] singles = Truncated(1, 0f, out _, out _);
            long plain = Deflated(exact.Parts.SelectMany(p => p.Pixels.SelectMany(v => v)));
            long residual = Deflated(exact.Parts.SelectMany((part, p) => part.Pixels.SelectMany((words, state) =>
                Bits(all & ~state) < 2 ? words : words.Select((w, i) => Residual(w, BakedGiPacking.Pack(singles[p][state][i]))))));

            long Stored(BakedGiBake bake) => bake.Parts.Sum(p => (long)p.Pixels.Length * p.Blocks.Length * BakedGiBake.BlockPixels);
            long exactPixels = Stored(exact), exactTerms = exact.Parts.Sum(p => (long)p.Blocks.Length * BakedGiBake.BlockPixels) * states;
            Vector3[][][] shipsLight = ships.Parts.Select(p => p.Pixels.Select(v => v.Select(BakedGiPacking.Unpack).ToArray()).ToArray()).ToArray();

            report.AppendLine($"{name}: {exact.Parts.Length} parts, {states} door states, {ExperimentRays} rays; baked in {shipsSeconds:F0} s as it ships, {exactSeconds:F0} s exact");
            report.AppendLine($"  exact: {exactPixels} stored pixels, {plain} B deflated; as residuals {residual} B");
            report.AppendLine($"  as it ships (doors that change a part by over 3 % alone): {Stored(ships)} pixels, {Deflated(ships.Parts.SelectMany(p => p.Pixels.SelectMany(v => v)))} B, " +
                $"doors per part {string.Join(" ", ships.Parts.GroupBy(p => p.Switches.Length).OrderBy(g => g.Key).Select(g => $"{g.Key}:{g.Count()}"))}");
            report.AppendLine($"    {Errors(ships, shipsLight)}");
            // Where what ships is wrong: per part, the doors it follows and how far it is from exact at its worst state.
            var worstParts = new List<(float error, string what)>();
            foreach (BakedGiBake.Part part in exact.Parts) {
                int p = Array.IndexOf(exact.Parts, part);
                BakedGiBake.Part shipped = ships.Parts.FirstOrDefault(q => q.Layer == part.Layer && q.Room == part.Room);
                var needed = new List<int>();
                for (int k = 0; k < doors; k++) {
                    var shutOne = light[p][all & ~(1 << k)];
                    if (shutOne.Zip(light[p][all], (a, b) => (a - b).magnitude).Sum() > 0.03f * Sum(light[p][all])) needed.Add(k);
                }
                float error = 0f;
                int at = 0;
                for (int state = 0; state < states; state++) {
                    var got = new float[pixels];
                    var want = new float[pixels];
                    void Add(float[] into, BakedGiBake.Part from, Vector3[] v) {
                        for (int i = 0; i < v.Length; i++) {
                            into[from.Blocks[i / BakedGiBake.BlockPixels] * BakedGiBake.BlockPixels + i % BakedGiBake.BlockPixels] += v[i].x + v[i].y + v[i].z;
                        }
                    }
                    Add(want, part, light[p][state]);
                    if (shipped != null) {
                        int variant = 0;
                        for (int k = 0; k < shipped.Switches.Length; k++) variant |= (state >> shipped.Switches[k] & 1) << k;
                        Add(got, shipped, shipped.Pixels[variant].Select(BakedGiPacking.Unpack).ToArray());
                    }
                    float e = 0f;
                    for (int i = 0; i < pixels; i++) e += Mathf.Abs(got[i] - want[i]);
                    if (e > error) { error = e; at = state; }
                }
                worstParts.Add((error, $"layer {part.Layer} room {exact.RoomNames[part.Room]}: open {Sum(light[p][all]):F1}, follows [{(shipped == null ? "none" : string.Join(",", shipped.Switches))}]" +
                    $", over 3 % alone [{string.Join(",", needed)}], off by {error:F1} with open doors {Convert.ToString(at, 2).PadLeft(doors, '0')}"));
            }
            foreach ((float _, string what) in worstParts.OrderByDescending(w => w.error).Take(6)) report.AppendLine("    " + what);
            foreach ((string what, int order, float floor) in new[] { ("singles", 1, 0f), ("singles and pairs", 2, 0f), ("singles and pairs over 3 %", 2, 0.03f), ("up to threes", 3, 0f) }) {
                if (order >= doors) continue;
                Vector3[][][] made = Truncated(order, floor, out long terms, out long stored);
                long bytes = Deflated(exact.Parts.SelectMany((part, p) => Enumerable.Range(0, states)
                    .Where(s => Bits(s) <= order && (Bits(s) < 2 || Sum(deltas[p][s]) > floor * Sum(light[p][all])))
                    .SelectMany(s => Bits(s) == 0 ? part.Pixels[all] : part.Pixels[all & ~s].Select((w, i) =>
                        Residual(w, part.Pixels[all][i])))));
                report.AppendLine($"  {what}: {stored} pixels ({(double)stored / exactPixels:P0}), {bytes} B as differences, " +
                    $"{(double)terms / exactTerms:F1} terms read per exact one");
                report.AppendLine($"    {Errors(exact, made)}");
            }
        }
    }
}
