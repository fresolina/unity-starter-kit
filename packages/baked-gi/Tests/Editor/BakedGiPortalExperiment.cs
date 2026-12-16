using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.BakedGi.Tests.Editor {
    // Whether bounced light can be carried between rooms through their doorways, instead of baked for every combination of
    // doors (Docs/baked-gi, performance log). A research prototype on the CPU: nothing at runtime uses it.
    //
    // Rooms are boxes in a grid with walls of no thickness, and light is diffuse. Full tracing follows a ray from room to
    // room. The portal scheme stops it at the first doorway and keeps where it crossed, in a few places and directions; what
    // comes back through each of those is traced once, one room on. Direct light is exact in both.
    public sealed class BakedGiPortalExperiment {
        const float Side = 2f, Tall = 2.4f, Texel = 0.2f, DoorWide = 0.8f, DoorTall = 2f, Albedo = 0.7f;
        const int Rays = 4096, ElementRays = 2048, Bounces = 24;

        struct Resolution {
            public int Across, Up, Rings, Sectors;
            public int Elements => Across * Up * Rings * Sectors;
            public override string ToString() => $"{Across} x {Up} places, {Rings} x {Sectors} directions";
        }

        sealed class Scene {
            public string Name;
            public Vector2Int[] Rooms;
            // Pairs of rooms with a doorway between them.
            public (int a, int b)[] Doors;
            public bool[] Open;

            public int Neighbour(int room, int face, out int door) {
                door = -1;
                Vector2Int step = face == 0 ? Vector2Int.left : face == 1 ? Vector2Int.right : face == 4 ? Vector2Int.down : face == 5 ? Vector2Int.up : default;
                if (step == default) return -1;
                for (int d = 0; d < Doors.Length; d++) {
                    int other = Doors[d].a == room ? Doors[d].b : Doors[d].b == room ? Doors[d].a : -1;
                    if (other >= 0 && Rooms[other] == Rooms[room] + step) {
                        door = d;
                        return other;
                    }
                }
                return -1;
            }
        }

        // The six faces of a room, in cells of Texel: -x, +x, floor, ceiling, -z, +z.
        static readonly int Wide = Mathf.RoundToInt(Side / Texel), High = Mathf.RoundToInt(Tall / Texel);
        static (int u, int v) Cells(int face) => face == 2 || face == 3 ? (Wide, Wide) : (Wide, High);
        static readonly int[] FaceStart = Enumerable.Range(0, 7)
            .Select(f => Enumerable.Range(0, f).Sum(g => Cells(g).u * Cells(g).v)).ToArray();
        static int PerRoom => FaceStart[6];
        static Vector3 Normal(int face) => face == 0 ? Vector3.right : face == 1 ? Vector3.left : face == 2 ? Vector3.up
            : face == 3 ? Vector3.down : face == 4 ? Vector3.forward : Vector3.back;

        // A point of a face, in its room, from its two coordinates in metres.
        static Vector3 Point(int face, float u, float v) => face switch {
            0 => new Vector3(0f, v, u), 1 => new Vector3(Side, v, u), 2 => new Vector3(u, 0f, v), 3 => new Vector3(u, Tall, v),
            4 => new Vector3(u, v, 0f), _ => new Vector3(u, v, Side),
        };

        static bool InDoorway(float u, float v) => Mathf.Abs(u - Side / 2f) < DoorWide / 2f && v < DoorTall;

        // Where a ray from inside a room leaves it: the face, the two coordinates on it, and the point.
        static int Exit(Vector3 from, Vector3 to, out float u, out float v, out Vector3 point) {
            float best = float.MaxValue;
            int face = 0;
            void Try(int f, float distance) {
                if (distance >= 0f && distance < best) {
                    best = distance;
                    face = f;
                }
            }
            if (to.x < 0f) Try(0, -from.x / to.x); else if (to.x > 0f) Try(1, (Side - from.x) / to.x);
            if (to.y < 0f) Try(2, -from.y / to.y); else if (to.y > 0f) Try(3, (Tall - from.y) / to.y);
            if (to.z < 0f) Try(4, -from.z / to.z); else if (to.z > 0f) Try(5, (Side - from.z) / to.z);
            point = from + to * best;
            u = face <= 1 ? point.z : point.x;
            v = face <= 1 || face >= 4 ? point.y : point.z;
            return face;
        }

        static int Patch(int room, int face, float u, float v) {
            (int across, int up) = Cells(face);
            return room * PerRoom + FaceStart[face] + Mathf.Clamp((int)(v / Texel), 0, up - 1) * across + Mathf.Clamp((int)(u / Texel), 0, across - 1);
        }

        // The point in the next room's coordinates.
        static Vector3 Into(Scene scene, int from, int to, Vector3 point) {
            Vector2Int step = scene.Rooms[to] - scene.Rooms[from];
            return point - new Vector3(step.x * Side, 0f, step.y * Side);
        }

        // The patch a ray ends on, through every open doorway on its way.
        static int Follow(Scene scene, int room, Vector3 from, Vector3 to) {
            while (true) {
                int face = Exit(from, to, out float u, out float v, out Vector3 point);
                int next = scene.Neighbour(room, face, out int door);
                if (next < 0 || !scene.Open[door] || !InDoorway(u, v)) return Patch(room, face, u, v);
                from = Into(scene, room, next, point);
                room = next;
            }
        }

        // The elements of one side of one doorway: what arrives in the room through it. Its number: door * 2, + 1 for the
        // door's second room.
        static int Side_(Scene scene, int door, int room) => door * 2 + (scene.Doors[door].b == room ? 1 : 0);

        // A ray followed to the first patch, or to the element of the doorway it leaves its room through, seen from there.
        static int Stop(Scene scene, Resolution r, int room, Vector3 from, Vector3 to) {
            int face = Exit(from, to, out float u, out float v, out _);
            int next = scene.Neighbour(room, face, out int door);
            if (next < 0 || !scene.Open[door] || !InDoorway(u, v)) return Patch(room, face, u, v);
            Vector3 through = -Normal(face), along = face <= 1 ? Vector3.forward : Vector3.right;
            float cos = Vector3.Dot(to, through);
            int x = Mathf.Clamp((int)((u - (Side - DoorWide) / 2f) / DoorWide * r.Across), 0, r.Across - 1);
            int y = Mathf.Clamp((int)(v / DoorTall * r.Up), 0, r.Up - 1);
            int ring = Mathf.Clamp((int)((1f - cos * cos) * r.Rings), 0, r.Rings - 1);
            float angle = Mathf.Atan2(to.y, Vector3.Dot(to, along)) / (2f * Mathf.PI);
            int sector = Mathf.Clamp((int)((angle < 0f ? angle + 1f : angle) * r.Sectors), 0, r.Sectors - 1);
            int element = ((y * r.Across + x) * r.Rings + ring) * r.Sectors + sector;
            return -1 - (Side_(scene, door, room) * r.Elements + element);
        }

        static Vector3 Cosine(Vector3 normal, float u, float angle) {
            Vector3 tangent = Vector3.Cross(normal, Mathf.Abs(normal.y) < 0.5f ? Vector3.up : Vector3.right).normalized;
            Vector3 other = Vector3.Cross(normal, tangent);
            return (tangent * Mathf.Cos(angle) + other * Mathf.Sin(angle)) * Mathf.Sqrt(u) + normal * Mathf.Sqrt(1f - u);
        }

        // Which patch or element (negative) each ray from a source ends on, as shares.
        struct Row {
            public int[] To;
            public float[] Share;
            public static Row Of(int rays, Func<int, System.Random, int> ray, int seed) {
                var random = new System.Random(seed);
                var counts = new Dictionary<int, int>();
                for (int i = 0; i < rays; i++) {
                    int hit = ray(i, random);
                    counts[hit] = counts.TryGetValue(hit, out int n) ? n + 1 : 1;
                }
                return new Row { To = counts.Keys.ToArray(), Share = counts.Values.Select(n => (float)n / rays).ToArray() };
            }
        }

        static Row[] Surfaces(Scene scene, Func<int, Vector3, Vector3, int> trace, int seed = 0) {
            var rows = new Row[scene.Rooms.Length * PerRoom];
            Parallel.For(0, rows.Length, i => {
                int room = i / PerRoom, local = i % PerRoom, face = 0;
                while (local >= FaceStart[face + 1]) face++;
                int cell = local - FaceStart[face], across = Cells(face).u, strata = (int)Mathf.Sqrt(Rays);
                rows[i] = Row.Of(Rays, (n, random) => {
                    float u = (cell % across + (float)random.NextDouble()) * Texel, v = (cell / across + (float)random.NextDouble()) * Texel;
                    Vector3 from = Point(face, u, v) + Normal(face) * 1e-4f;
                    float a = (n % strata + (float)random.NextDouble()) / strata, b = (n / strata + (float)random.NextDouble()) / strata;
                    return trace(room, from, Cosine(Normal(face), a, b * 2f * Mathf.PI));
                }, seed + i);
            });
            return rows;
        }

        static Row[] Elements(Scene scene, Resolution r) {
            var rows = new Row[scene.Doors.Length * 2 * r.Elements];
            Parallel.For(0, rows.Length, i => {
                int side = i / r.Elements, element = i % r.Elements, door = side / 2;
                if (!scene.Open[door]) {
                    rows[i] = new Row { To = Array.Empty<int>(), Share = Array.Empty<float>() };
                    return;
                }
                // The side's room looks through the doorway into the other one.
                int room = side % 2 == 0 ? scene.Doors[door].a : scene.Doors[door].b;
                int beyond = side % 2 == 0 ? scene.Doors[door].b : scene.Doors[door].a;
                int face = Enumerable.Range(0, 6).First(f => scene.Neighbour(room, f, out int d) >= 0 && d == door);
                int sector = element % r.Sectors, ring = element / r.Sectors % r.Rings, place = element / (r.Sectors * r.Rings);
                Vector3 through = -Normal(face), along = face <= 1 ? Vector3.forward : Vector3.right;
                rows[i] = Row.Of(ElementRays, (n, random) => {
                    float u = (Side - DoorWide) / 2f + (place % r.Across + (float)random.NextDouble()) * DoorWide / r.Across;
                    float v = (place / r.Across + (float)random.NextDouble()) * DoorTall / r.Up;
                    float s = (ring + (float)random.NextDouble()) / r.Rings;
                    float angle = (sector + (float)random.NextDouble()) / r.Sectors * 2f * Mathf.PI;
                    Vector3 to = (along * Mathf.Cos(angle) + Vector3.up * Mathf.Sin(angle)) * Mathf.Sqrt(s) + through * Mathf.Sqrt(1f - s);
                    Vector3 from = Into(scene, room, beyond, Point(face, u, v)) + through * 1e-4f;
                    return Stop(scene, r, beyond, from, to);
                }, 1_000_000 + i);
            });
            return rows;
        }

        // The lamp's direct irradiance, through open doorways.
        static float[] Direct(Scene scene) {
            var lamp = new Vector3(Side * 0.35f, Tall - 0.3f, Side * 0.6f);
            var direct = new float[scene.Rooms.Length * PerRoom];
            Parallel.For(0, direct.Length, i => {
                int room = i / PerRoom, local = i % PerRoom, face = 0;
                while (local >= FaceStart[face + 1]) face++;
                int cell = local - FaceStart[face], across = Cells(face).u;
                const int samples = 4;
                for (int a = 0; a < samples; a++) {
                    for (int b = 0; b < samples; b++) {
                        Vector3 from = Point(face, (cell % across + (a + 0.5f) / samples) * Texel, (cell / across + (b + 0.5f) / samples) * Texel)
                            + Normal(face) * 1e-4f;
                        Vector2Int step = scene.Rooms[0] - scene.Rooms[room];
                        Vector3 target = lamp + new Vector3(step.x * Side, 0f, step.y * Side);
                        Vector3 offset = target - from, to = offset.normalized;
                        float cos = Vector3.Dot(to, Normal(face));
                        if (cos <= 0f) continue;
                        // Seen when the ray gets as far as the lamp in the lamp's room.
                        int at = room;
                        Vector3 point = from;
                        while (true) {
                            int exit = Exit(point, to, out float u, out float v, out Vector3 end);
                            if (at == 0 && (lamp - point).sqrMagnitude <= (end - point).sqrMagnitude) {
                                direct[i] += cos / offset.sqrMagnitude / (samples * samples);
                                break;
                            }
                            int next = scene.Neighbour(at, exit, out int door);
                            if (next < 0 || !scene.Open[door] || !InDoorway(u, v)) break;
                            point = Into(scene, at, next, end);
                            at = next;
                        }
                    }
                }
            });
            return direct;
        }

        static float Gather(in Row row, float[] patches, float[] elements) {
            float sum = 0f;
            for (int k = 0; k < row.To.Length; k++) {
                sum += row.Share[k] * (row.To[k] >= 0 ? patches[row.To[k]] : elements[-1 - row.To[k]]);
            }
            return sum;
        }

        // Indirect irradiance after each of the bounces. Through doorways, the elements are settled within every bounce: a
        // straight line crosses no more of them than there are rooms.
        static float[][] Solve(Scene scene, float[] direct, Row[] surfaces, Row[] elements) {
            var radiosity = direct.Select(e => e * Albedo).ToArray();
            var total = new float[direct.Length];
            var after = new float[Bounces][];
            var through = new float[elements?.Length ?? 0];
            var next = new float[through.Length];
            for (int bounce = 0; bounce < Bounces; bounce++) {
                Array.Clear(through, 0, through.Length);
                for (int pass = 0; elements != null && pass < scene.Rooms.Length; pass++) {
                    Parallel.For(0, elements.Length, e => next[e] = Gather(elements[e], radiosity, through));
                    (through, next) = (next, through);
                }
                var irradiance = new float[direct.Length];
                Parallel.For(0, irradiance.Length, i => irradiance[i] = Gather(surfaces[i], radiosity, through));
                for (int i = 0; i < total.Length; i++) {
                    total[i] += irradiance[i];
                    radiosity[i] = irradiance[i] * Albedo;
                }
                after[bounce] = (float[])total.Clone();
            }
            return after;
        }

        // Patches that are wall: not the open part of a doorway.
        static bool[] Solid(Scene scene) => Enumerable.Range(0, scene.Rooms.Length * PerRoom).Select(i => {
            int room = i / PerRoom, local = i % PerRoom, face = 0;
            while (local >= FaceStart[face + 1]) face++;
            int cell = local - FaceStart[face], across = Cells(face).u;
            return scene.Neighbour(room, face, out int door) < 0 || !scene.Open[door]
                || !InDoorway((cell % across + 0.5f) * Texel, (cell / across + 0.5f) * Texel);
        }).ToArray();

        static string Errors(Scene scene, float[] direct, float[] got, float[] want) {
            bool[] solid = Solid(scene);
            float mean = Enumerable.Range(0, want.Length).Where(i => solid[i]).Average(i => direct[i] + want[i]);
            var total = new List<float>();
            var indirect = new List<float>();
            float meanIndirect = Enumerable.Range(0, want.Length).Where(i => solid[i]).Average(i => want[i]);
            for (int i = 0; i < want.Length; i++) {
                if (!solid[i]) continue;
                total.Add(Mathf.Abs(got[i] - want[i]) / Mathf.Max(direct[i] + want[i], 0.1f * mean));
                indirect.Add(Mathf.Abs(got[i] - want[i]) / Mathf.Max(want[i], 0.1f * meanIndirect));
            }
            total.Sort();
            indirect.Sort();
            var energy = Enumerable.Range(0, scene.Rooms.Length).Select(room => {
                var patches = Enumerable.Range(room * PerRoom, PerRoom).Where(i => solid[i]).ToArray();
                float exact = patches.Sum(i => want[i]);
                return exact > 0f ? $"{patches.Sum(i => got[i]) / exact:F3}" : $"{patches.Sum(i => got[i]):G2} of 0";
            });
            return $"light p99 {total[(int)(total.Count * 0.99)]:P1} max {total[^1]:P0}; indirect p99 {indirect[(int)(indirect.Count * 0.99)]:P1}; " +
                $"indirect energy by room {string.Join(" ", energy)}";
        }

        static Scene[] Scenes() {
            var two = new[] { new Vector2Int(0, 0), new Vector2Int(1, 0) };
            var chain = new[] { new Vector2Int(0, 0), new Vector2Int(1, 0), new Vector2Int(2, 0), new Vector2Int(3, 0) };
            var loop = new[] { new Vector2Int(0, 0), new Vector2Int(1, 0), new Vector2Int(1, 1), new Vector2Int(0, 1) };
            var ring = new[] { (0, 1), (1, 2), (2, 3), (3, 0) };
            return new[] {
                new Scene { Name = "One opening", Rooms = two, Doors = new[] { (0, 1) }, Open = new[] { true } },
                new Scene { Name = "Chain of four", Rooms = chain, Doors = new[] { (0, 1), (1, 2), (2, 3) }, Open = new[] { true, true, true } },
                new Scene { Name = "Loop of four", Rooms = loop, Doors = ring, Open = new[] { true, true, true, true } },
                new Scene { Name = "Loop, one door shut", Rooms = loop, Doors = ring, Open = new[] { false, true, true, true } },
            };
        }

        [Test, Explicit("A research prototype: it takes minutes."), Timeout(1800000)]
        public void LightThroughDoorwaysAgainstFullTracing() {
            var resolutions = new[] {
                new Resolution { Across = 1, Up = 1, Rings = 1, Sectors = 1 },
                new Resolution { Across = 2, Up = 4, Rings = 2, Sectors = 4 },
                new Resolution { Across = 4, Up = 8, Rings = 4, Sectors = 8 },
                new Resolution { Across = 8, Up = 16, Rings = 8, Sectors = 16 },
            };
            var report = new StringBuilder();
            foreach (Scene scene in Scenes()) {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                float[] direct = Direct(scene);
                Row[] full = Surfaces(scene, (room, from, to) => Follow(scene, room, from, to));
                float[][] exact = Solve(scene, direct, full, null);
                report.AppendLine($"{scene.Name}: {scene.Rooms.Length * PerRoom} patches, traced in {watch.Elapsed.TotalSeconds:F0} s, " +
                    $"{full.Sum(r => (long)r.To.Length)} surface values");
                // The noise of the tracing itself: full tracing again with other rays.
                float[][] again = Solve(scene, direct, Surfaces(scene, (room, from, to) => Follow(scene, room, from, to), 2_000_000), null);
                report.AppendLine($"  full tracing with other rays: {Errors(scene, direct, again[Bounces - 1], exact[Bounces - 1])}");
                foreach (Resolution r in resolutions) {
                    // The finest is for seeing that the scheme converges, in one scene: it is far too big to use.
                    if (r.Across == 8 && scene.Name != "Chain of four") continue;
                    watch.Restart();
                    Row[] surfaces = Surfaces(scene, (room, from, to) => Stop(scene, r, room, from, to));
                    Row[] elements = Elements(scene, r);
                    double traced = watch.Elapsed.TotalSeconds;
                    watch.Restart();
                    float[][] got = Solve(scene, direct, surfaces, elements);
                    double solved = watch.Elapsed.TotalMilliseconds / Bounces;
                    long graph = elements.Sum(e => (long)e.To.Length);
                    long into = surfaces.Sum(s => (long)s.To.Count(t => t < 0));
                    report.AppendLine($"  {r}: {elements.Length} elements, {graph} graph values, {into} surface values from them; " +
                        $"traced in {traced:F0} s, {solved:F0} ms a bounce on the CPU");
                    foreach (int bounce in new[] { 1, 2, 4, Bounces }) {
                        report.AppendLine($"    bounce {bounce}: {Errors(scene, direct, got[bounce - 1], exact[bounce - 1])}");
                    }
                    // Nothing gets through a shut door: a room no open way leads to stays as dark as traced.
                    for (int i = 0; i < direct.Length; i++) {
                        if (exact[Bounces - 1][i] == 0f) Assert.AreEqual(0f, got[Bounces - 1][i], 1e-6f);
                    }
                }
            }
            File.WriteAllText("Temp/PortalExperiment.txt", report.ToString());
            Debug.Log(report.ToString());
        }
    }
}
