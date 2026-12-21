using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    // The layout of a receiver's UV charts in the light texture (Docs/texel-linked-realtime-gi/design.md, Charts): each on whole texels
    // of its own, apart from the next, whatever space the mesh's UV1 leaves; and what the pixels show that hold no texel.
    public static partial class TexelLinkedGiBaker {
        /// <summary>
        /// Pixels between two charts: one for each, as the shader's bilinear read reaches half a pixel past a chart's edge. Rays and
        /// light look for a texel at most this far away, and so never reach another chart's.
        /// </summary>
        const int ChartGap = 2;
        /// <summary>How far away, in texels of its own size, a hidden pixel may take its light from.</summary>
        const float FillReach = 4f;
        /// <summary>A hidden pixel takes light from what faces at most about 70 degrees away from it.</summary>
        const float FillNormalDot = 0.3f;

        /// <summary>A chart's place in its receiver's rect, in texels, without the border.</summary>
        sealed class Chart {
            public Vector2 UvMin = Vector2.positiveInfinity;
            public Vector2 UvMax = Vector2.negativeInfinity;
            public readonly List<int> Triangles = new List<int>();
            /// <summary>Texels it measures on its surface along U and along V, before they are rounded.</summary>
            public Vector2 Extent;
            /// <summary>The fewest texels along U and along V: two where it runs through an opening, one for each room.</summary>
            public Vector2Int Fewest = Vector2Int.one;
            /// <summary>Whether nobody can see it (MarkHidden): it then gets the fewest texels, whatever it measures.</summary>
            public bool Hidden;
            public int Width;
            public int Height;
            public int X;
            public int Y;
        }

        // Per vertex its chart, -1 for one that no triangle uses. A chart is the triangles that share vertices, or have vertices at one place
        // in the world and in UV1 that face the same way, as where only the texture's UVs split them. So a vertex lies in one chart, and
        // charts can be moved without adding any.
        static int[] FindCharts(Receiver receiver, out int count) {
            int vertices = receiver.Positions.Length;
            var parent = new int[vertices];
            for (int v = 0; v < vertices; v++) {
                parent[v] = v;
            }
            int Find(int v) {
                while (parent[v] != v) {
                    parent[v] = parent[parent[v]];
                    v = parent[v];
                }
                return v;
            }
            List<int> triangles = receiver.Triangles;
            var places = new Dictionary<(Vector3Int, Vector2Int), List<int>>();
            var used = new bool[vertices];
            for (int i = 0; i < triangles.Count; i++) {
                int v = triangles[i];
                if (i % 3 != 0) {
                    parent[Find(v)] = Find(triangles[i - i % 3]);
                }
                if (used[v]) {
                    continue;
                }
                used[v] = true;
                var place = (Vector3Int.RoundToInt(receiver.Positions[v] * 5000f), Vector2Int.RoundToInt(receiver.Uv1[v] * 20000f));
                if (!places.TryGetValue(place, out List<int> others)) {
                    places.Add(place, others = new List<int>());
                }
                foreach (int other in others) {
                    if (Vector3.Dot(receiver.Normals[v], receiver.Normals[other]) >= NeighbourNormalDot) {
                        parent[Find(v)] = Find(other);
                    }
                }
                others.Add(v);
            }
            var numbers = new Dictionary<int, int>();
            var charts = new int[vertices];
            Array.Fill(charts, -1);
            foreach (int v in triangles) {
                int root = Find(v);
                if (!numbers.TryGetValue(root, out int number)) {
                    numbers.Add(root, number = numbers.Count);
                }
                charts[v] = number;
            }
            count = numbers.Count;
            return charts;
        }

        // A receiver's charts, measured but without their places.
        static void MakeCharts(Receiver receiver, float texelSize, TexelLinkedGiRays.Opening[] openings) {
            receiver.VertexChart = FindCharts(receiver, out int count);
            var charts = new Chart[count];
            for (int c = 0; c < count; c++) {
                charts[c] = new Chart();
            }
            int triangles = receiver.Triangles.Count / 3;
            receiver.Chart = new int[triangles];
            for (int t = 0; t < triangles; t++) {
                receiver.Chart[t] = receiver.VertexChart[receiver.Triangles[t * 3]];
                charts[receiver.Chart[t]].Triangles.Add(t);
            }
            foreach (Chart chart in charts) {
                Measure(receiver, chart);
                foreach (TexelLinkedGiRays.Opening opening in openings) {
                    Divide(receiver, chart, opening, 2f * texelSize);
                }
            }
            receiver.Charts = charts;
        }

        /// <summary>
        /// Lays a receiver's charts (MakeCharts) out in its rect, on whole texels with <see cref="ChartGap"/> between them, and puts their new
        /// places in its UV1. A chart is as many texels long and wide as it measures in the world, each way by itself, so that an unevenly
        /// scaled box has square texels, and at least one; stretched to fill them, it ends where a texel does. A door's reveal has two from
        /// one room to the other.
        /// </summary>
        static void LayOutCharts(Receiver receiver, float texelSize) {
            Chart[] charts = receiver.Charts;
            // A surface too large for a rect takes larger texels.
            float texel = texelSize;
            int side;
            while ((side = PackCharts(charts, texel)) > MaxRectSize) {
                texel *= Mathf.Max((float)side / MaxRectSize, 1.01f);
            }
            receiver.TexelSize = texel;
            receiver.Size = side;
            var places = new Vector2[receiver.Uv1.Length];
            for (int v = 0; v < places.Length; v++) {
                if (receiver.VertexChart[v] < 0) {
                    continue;
                }
                Chart chart = charts[receiver.VertexChart[v]];
                Vector2 size = chart.UvMax - chart.UvMin, at = receiver.Uv1[v] - chart.UvMin;
                places[v] = new Vector2(chart.X + (size.x > 0f ? at.x / size.x : 0f) * chart.Width, chart.Y + (size.y > 0f ? at.y / size.y : 0f) * chart.Height) / side;
            }
            receiver.Uv1 = places;
        }

        // How many metres a chart measures along U and V: the length of a step on the surface, the mean of its triangles' by area.
        static void Measure(Receiver receiver, Chart chart) {
            float alongU = 0f, alongV = 0f, weight = 0f;
            foreach (int t in chart.Triangles) {
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                Vector2 a = receiver.Uv1[ia], b = receiver.Uv1[ib], c = receiver.Uv1[ic];
                chart.UvMin = Vector2.Min(chart.UvMin, Vector2.Min(a, Vector2.Min(b, c)));
                chart.UvMax = Vector2.Max(chart.UvMax, Vector2.Max(a, Vector2.Max(b, c)));
                if (!Steps(receiver.Positions[ia], receiver.Positions[ib], receiver.Positions[ic], a, b, c, out Vector3 u, out Vector3 v)) {
                    continue;
                }
                float area = Vector3.Cross(receiver.Positions[ib] - receiver.Positions[ia], receiver.Positions[ic] - receiver.Positions[ia]).magnitude;
                alongU += u.magnitude * area;
                alongV += v.magnitude * area;
                weight += area;
            }
            chart.Extent = weight > 0f ? Vector2.Scale(chart.UvMax - chart.UvMin, new Vector2(alongU, alongV) / weight) : Vector2.zero;
        }

        // A chart that runs through an opening, such as a jamb's side or a lintel's underside, and is too narrow for a texel in each room, gets
        // two across: one would gather on one side of the door and show, and send, its light on the other.
        static void Divide(Receiver receiver, Chart chart, TexelLinkedGiRays.Opening opening, float deepest) {
            const float margin = 0.05f, past = 0.02f;
            Vector3 min = Vector3.positiveInfinity, max = Vector3.negativeInfinity;
            float alongU = 0f, alongV = 0f;
            foreach (int t in chart.Triangles) {
                int ia = receiver.Triangles[t * 3], ib = receiver.Triangles[t * 3 + 1], ic = receiver.Triangles[t * 3 + 2];
                foreach (int v in new[] { ia, ib, ic }) {
                    Vector3 offset = receiver.Positions[v] - opening.Centre;
                    var at = new Vector3(Vector3.Dot(offset, opening.Right), Vector3.Dot(offset, opening.Up), Vector3.Dot(offset, opening.Outward));
                    min = Vector3.Min(min, at);
                    max = Vector3.Max(max, at);
                }
                if (Steps(receiver.Positions[ia], receiver.Positions[ib], receiver.Positions[ic], receiver.Uv1[ia], receiver.Uv1[ib], receiver.Uv1[ic],
                        out Vector3 u, out Vector3 v1)) {
                    alongU += Mathf.Abs(Vector3.Dot(u.normalized, opening.Outward));
                    alongV += Mathf.Abs(Vector3.Dot(v1.normalized, opening.Outward));
                }
            }
            if (min.z > -past || max.z < past || max.z - min.z > deepest || min.x > opening.HalfWidth + margin || max.x < -opening.HalfWidth - margin
                || min.y > opening.HalfHeight + margin || max.y < -opening.HalfHeight - margin) {
                return;
            }
            chart.Fewest = Vector2Int.Max(chart.Fewest, alongU > alongV ? new Vector2Int(2, 1) : new Vector2Int(1, 2));
        }

        // How far a triangle's surface moves per unit of its first coordinate and of its second; false for one without area in either.
        static bool Steps(Vector3 pa, Vector3 pb, Vector3 pc, Vector2 a, Vector2 b, Vector2 c, out Vector3 first, out Vector3 second) {
            Vector2 e = b - a, f = c - a;
            float determinant = e.x * f.y - f.x * e.y;
            first = second = Vector3.zero;
            if (Mathf.Abs(determinant) < 1e-12f) {
                return false;
            }
            first = ((pb - pa) * f.y - (pc - pa) * e.y) / determinant;
            second = ((pc - pa) * e.x - (pb - pa) * f.x) / determinant;
            return true;
        }

        // Places the charts in shelves, the tallest first, in the smallest square that holds them, and returns its side.
        static int PackCharts(Chart[] charts, float texelSize) {
            long cells = 0;
            int side = MinRectSize;
            foreach (Chart chart in charts) {
                Vector2 extent = chart.Hidden ? Vector2.zero : chart.Extent / texelSize;
                chart.Width = Mathf.Max(chart.Fewest.x, Mathf.RoundToInt(extent.x));
                chart.Height = Mathf.Max(chart.Fewest.y, Mathf.RoundToInt(extent.y));
                cells += (long)(chart.Width + ChartGap) * (chart.Height + ChartGap);
                side = Mathf.Max(side, Mathf.Max(chart.Width, chart.Height));
            }
            side = Mathf.Max(side, Mathf.CeilToInt(Mathf.Sqrt(cells)) - ChartGap);
            // OrderBy keeps the order of equals, so the same mesh is laid out the same every time.
            Chart[] order = charts.OrderByDescending(c => c.Height).ThenByDescending(c => c.Width).ToArray();
            while (!Fits(order, side)) {
                side++;
            }
            return side;
        }

        static bool Fits(Chart[] order, int side) {
            int x = 0, y = 0, shelf = 0;
            foreach (Chart chart in order) {
                if (x + chart.Width > side) {
                    x = 0;
                    y += shelf;
                    shelf = 0;
                }
                if (y + chart.Height > side) {
                    return false;
                }
                chart.X = x;
                chart.Y = y;
                x += chart.Width + ChartGap;
                shelf = Mathf.Max(shelf, chart.Height + ChartGap);
            }
            return true;
        }

        // Every pixel of a chart, and of the ring around it that the bilinear read reaches, gets the texel it holds, or else the nearest of
        // its chart in a straight line, so that a ray or light landing between texels still finds one; none where the chart has none.
        // By steps from pixel to pixel instead, a corner's pixel got the texel diagonally across a wall. A buried pixel gets the nearest in reach
        // that sees it, and is marked where none does.
        static void MapPixels(List<Receiver> receivers, List<Texel> texels, List<Texel> dropped, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            foreach (Receiver receiver in receivers) {
                receiver.Unseen = new bool[receiver.Side * receiver.Side];
                receiver.PixelTexel = Enumerable.Repeat(-1, receiver.Side * receiver.Side).ToArray();
                receiver.OwnTexel = new bool[receiver.Side * receiver.Side];
            }
            for (int i = 0; i < texels.Count; i++) {
                Receiver receiver = receivers[texels[i].Receiver];
                int pixel = texels[i].Y * receiver.Side + texels[i].X;
                receiver.PixelTexel[pixel] = i;
                receiver.OwnTexel[pixel] = true;
            }
            foreach (Receiver receiver in receivers) {
                foreach (Chart chart in receiver.Charts) {
                    foreach ((int x, int y) in Cell(chart)) {
                        int pixel = y * receiver.Side + x;
                        if (!receiver.OwnTexel[pixel]) {
                            receiver.PixelTexel[pixel] = Nearest(receiver, chart, x, y);
                        }
                    }
                }
            }
            SeeBuried(receivers, texels, dropped, bvh, openings);
        }

        static void SeeBuried(List<Receiver> receivers, List<Texel> texels, List<Texel> dropped, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
            foreach (Texel texel in dropped) {
                Receiver receiver = receivers[texel.Receiver];
                Chart chart = receiver.Charts[texel.Chart];
                int pixel = texel.Y * receiver.Side + texel.X;
                receiver.Unseen[pixel] = true;
                for (int distance = 1; distance <= ChartGap * ChartGap * 2 && receiver.Unseen[pixel]; distance++) {
                    for (int y = Mathf.Max(texel.Y - ChartGap, chart.Y + Border); y <= Mathf.Min(texel.Y + ChartGap, chart.Y + Border + chart.Height - 1); y++) {
                        for (int x = Mathf.Max(texel.X - ChartGap, chart.X + Border); x <= Mathf.Min(texel.X + ChartGap, chart.X + Border + chart.Width - 1); x++) {
                            int other = y * receiver.Side + x;
                            if (receiver.Unseen[pixel] && receiver.OwnTexel[other]
                                && (x - texel.X) * (x - texel.X) + (y - texel.Y) * (y - texel.Y) == distance
                                && Reaches(texel.Position, texel.Normal, texels[receiver.PixelTexel[other]], bvh, openings)) {
                                receiver.PixelTexel[pixel] = receiver.PixelTexel[other];
                                receiver.Unseen[pixel] = false;
                            }
                        }
                    }
                }
            }
        }

        // The pixels of a chart and of the ring around it, in its receiver's bordered rect.
        static IEnumerable<(int x, int y)> Cell(Chart chart) {
            for (int y = chart.Y + Border - 1; y <= chart.Y + Border + chart.Height; y++) {
                for (int x = chart.X + Border - 1; x <= chart.X + Border + chart.Width; x++) {
                    yield return (x, y);
                }
            }
        }

        // The texel of a chart nearest to a pixel, looked for in growing squares; -1 for a chart without any.
        static int Nearest(Receiver receiver, Chart chart, int x, int y) {
            int left = chart.X + Border, bottom = chart.Y + Border, right = left + chart.Width - 1, top = bottom + chart.Height - 1;
            int best = -1, bestDistance = int.MaxValue;
            for (int reach = 1; reach <= Mathf.Max(chart.Width, chart.Height) && reach * reach < bestDistance; reach++) {
                for (int ny = Mathf.Max(y - reach, bottom); ny <= Mathf.Min(y + reach, top); ny++) {
                    // Only the square's edge: what lies within it was looked at before.
                    int step = Mathf.Abs(ny - y) == reach ? 1 : 2 * reach;
                    for (int nx = x - reach; nx <= x + reach; nx += step) {
                        int distance = (nx - x) * (nx - x) + (ny - y) * (ny - y);
                        if (nx >= left && nx <= right && distance < bestDistance && receiver.OwnTexel[ny * receiver.Side + nx]) {
                            best = receiver.PixelTexel[ny * receiver.Side + nx];
                            bestDistance = distance;
                        }
                    }
                }
            }
            return best;
        }

        /// <summary>What the pixels without a texel of their own show.</summary>
        sealed class PaddingSet {
            /// <summary>Per such pixel, two words: the pixel (x | y &lt;&lt; 16) and the texel it copies (TexelLinkedGiData.Padding).</summary>
            public readonly List<uint> Pixels = new List<uint>();
            /// <summary>Per pixel, the texel of its own chart nearest to it, whose contact occlusion it takes; NoNode for a filled one.</summary>
            public readonly List<uint> Own = new List<uint>();
            /// <summary>How many of them, the last, are hidden pixels whose texel does not see them, and so takes no light from them.</summary>
            public int Unlit;

            public void Add(Receiver receiver, int x, int y, int shown, uint own) {
                Pixels.Add((uint)(receiver.AtlasX + x) | ((uint)(receiver.AtlasY + y) << 16));
                Pixels.Add((uint)shown);
                Own.Add(own);
            }
        }

        // The padding. A pixel of a chart or its ring within two pixels of one of its texels copies the nearest, so that the bilinear read at the
        // chart's edges and over its buried texels shows its own light; in the ring, where the surface runs on in another chart, that one's
        // texel, so that the light does too. What lies further from any texel of its chart is hidden, all but what shows through a gap: a wall
        // behind logs. It shows the nearest surface's light in the world.
        static PaddingSet Padding(List<Receiver> receivers, List<Texel> texels, List<Texel> dropped, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings,
            TexelLinkedGiLayout layout, Vector3 origin) {
            var padding = new PaddingSet();
            var grid = new TexelGrid(texels);
            var seams = new Seams(receivers, texels, grid, bvh, openings);
            var unseen = new List<(Receiver receiver, int x, int y, int own)>();
            foreach (Receiver receiver in receivers) {
                foreach (Chart chart in receiver.Charts) {
                    foreach ((int x, int y) in Cell(chart)) {
                        int pixel = y * receiver.Side + x, own = receiver.PixelTexel[pixel];
                        if (own < 0 || receiver.OwnTexel[pixel]) {
                            continue;
                        }
                        int dx = x - texels[own].X, dy = y - texels[own].Y;
                        if (Mathf.Abs(dx) > ChartGap || Mathf.Abs(dy) > ChartGap) {
                            continue;
                        }
                        if (receiver.Unseen[pixel]) {
                            unseen.Add((receiver, x, y, own));
                            continue;
                        }
                        bool outside = x < chart.X + Border || y < chart.Y + Border || x >= chart.X + Border + chart.Width || y >= chart.Y + Border + chart.Height;
                        bool beside = Mathf.Abs(dx) <= 1 && Mathf.Abs(dy) <= 1;
                        padding.Add(receiver, x, y, outside && beside ? seams.Shown(own, dx, dy) : own, (uint)own);
                    }
                }
            }
            int before = padding.Own.Count;
            foreach ((Receiver receiver, int x, int y, int own) in unseen) {
                padding.Add(receiver, x, y, own, (uint)own);
            }
            Fill(receivers, dropped, grid, layout, origin, padding);
            padding.Unlit = padding.Own.Count - before;
            return padding;
        }

        // Pixels whose texels were dropped as buried, too far from any their chart kept: each shows the nearest texel in the world that
        // faces much the same way and lies in the room the pixel looks into, and so do those around it that show nothing.
        static void Fill(List<Receiver> receivers, List<Texel> dropped, TexelGrid grid, TexelLinkedGiLayout layout, Vector3 origin, PaddingSet padding) {
            var taken = new HashSet<(int receiver, int pixel)>();
            var filled = new List<(Texel texel, int shown)>();
            foreach (Texel texel in dropped) {
                Receiver receiver = receivers[texel.Receiver];
                if (Shows(receiver, texel.X, texel.Y)) {
                    continue;
                }
                int room = layout.RoomAt(origin + texel.Position + texel.Normal * SideLift);
                int shown = grid.Nearest(texel.Position, FillReach * receiver.TexelSize,
                    (_, other) => other.Room == room && Vector3.Dot(other.Normal, texel.Normal) > FillNormalDot);
                if (shown >= 0) {
                    taken.Add((texel.Receiver, texel.Y * receiver.Side + texel.X));
                    filled.Add((texel, shown));
                    padding.Add(receiver, texel.X, texel.Y, shown, TexelLinkedGiData.NoNode);
                }
            }
            foreach ((Texel texel, int shown) in filled) {
                Receiver receiver = receivers[texel.Receiver];
                for (int y = texel.Y - 1; y <= texel.Y + 1; y++) {
                    for (int x = texel.X - 1; x <= texel.X + 1; x++) {
                        if (!Shows(receiver, x, y) && taken.Add((texel.Receiver, y * receiver.Side + x))) {
                            padding.Add(receiver, x, y, shown, TexelLinkedGiData.NoNode);
                        }
                    }
                }
            }

            // Whether a pixel holds a texel, or is near enough to one of its chart to copy it.
            bool Shows(Receiver receiver, int x, int y) {
                int own = receiver.PixelTexel[y * receiver.Side + x];
                return own >= 0 && Mathf.Abs(x - grid.Texels[own].X) <= ChartGap && Mathf.Abs(y - grid.Texels[own].Y) <= ChartGap;
            }
        }

        /// <summary>The texels by their place in the world.</summary>
        sealed class TexelGrid {
            public readonly List<Texel> Texels;
            readonly Dictionary<Vector3Int, List<int>> _cells = new Dictionary<Vector3Int, List<int>>();

            public TexelGrid(List<Texel> texels) {
                Texels = texels;
                for (int i = 0; i < texels.Count; i++) {
                    Vector3Int cell = Vector3Int.FloorToInt(texels[i].Position);
                    if (!_cells.TryGetValue(cell, out List<int> inCell)) {
                        _cells.Add(cell, inCell = new List<int>());
                    }
                    inCell.Add(i);
                }
            }

            /// <summary>The texel nearest to a point, nearer than <paramref name="reach"/>, of those that suit; -1 for none.</summary>
            public int Nearest(Vector3 point, float reach, Func<int, Texel, bool> suits) {
                Vector3Int from = Vector3Int.FloorToInt(point - Vector3.one * reach), to = Vector3Int.FloorToInt(point + Vector3.one * reach);
                int best = -1;
                float nearest = reach * reach;
                for (int z = from.z; z <= to.z; z++) {
                    for (int y = from.y; y <= to.y; y++) {
                        for (int x = from.x; x <= to.x; x++) {
                            if (!_cells.TryGetValue(new Vector3Int(x, y, z), out List<int> inCell)) {
                                continue;
                            }
                            foreach (int i in inCell) {
                                float distance = (Texels[i].Position - point).sqrMagnitude;
                                // The lower number on a tie, so that the cells' order does not matter.
                                if ((distance < nearest || distance == nearest && i < best) && suits(i, Texels[i])) {
                                    nearest = distance;
                                    best = i;
                                }
                            }
                        }
                    }
                }
                return best;
            }
        }

        /// <summary>
        /// Where a surface runs on from one chart into another: the texel on the other side of the seam. Either in one plane and in sight, or
        /// where the mesh runs on smoothly, however it curves. Without it each chart shows its own texels up to its edge, and the light steps there.
        /// </summary>
        sealed class Seams {
            // Of the step from one texel to the next: how far the other texel may lie from where the next would be.
            const float Near = 0.7f;
            // Normals of one plane, and of a surface that curves on; and how far off the plane, of a texel's size.
            const float FlatDot = 0.98f, CurvedDot = 0.5f, OffPlane = 0.15f;

            readonly List<Receiver> _receivers;
            readonly List<Texel> _texels;
            readonly TexelGrid _grid;
            readonly TriangleBvh _bvh;
            readonly TexelLinkedGiRays.Opening[] _openings;
            // The pairs of a receiver's charts that meet at vertices with the same place and normal, in both orders.
            readonly HashSet<(int receiver, int chart, int other)> _joined = new HashSet<(int, int, int)>();

            public Seams(List<Receiver> receivers, List<Texel> texels, TexelGrid grid, TriangleBvh bvh, TexelLinkedGiRays.Opening[] openings) {
                _receivers = receivers;
                _texels = texels;
                _grid = grid;
                _bvh = bvh;
                _openings = openings;
                for (int r = 0; r < receivers.Count; r++) {
                    var at = new Dictionary<(Vector3Int, Vector3Int), HashSet<int>>();
                    for (int v = 0; v < receivers[r].Positions.Length; v++) {
                        int chart = receivers[r].VertexChart[v];
                        if (chart < 0) {
                            continue;
                        }
                        var key = (Vector3Int.RoundToInt(receivers[r].Positions[v] * 5000f), Vector3Int.RoundToInt(receivers[r].Normals[v] * 100f));
                        if (!at.TryGetValue(key, out HashSet<int> charts)) {
                            at.Add(key, charts = new HashSet<int>());
                        }
                        foreach (int other in charts) {
                            _joined.Add((r, chart, other));
                            _joined.Add((r, other, chart));
                        }
                        charts.Add(chart);
                    }
                }
            }

            /// <summary>What the ring's pixel beside a chart's texel shows, (dx, dy) from it: the texel across the seam, or itself.</summary>
            public int Shown(int texel, int dx, int dy) {
                if (dx == 0 || dy == 0) {
                    int across = Across(texel, dx, dy);
                    return across >= 0 ? across : texel;
                }
                // Past a corner: the one chart that goes on there, or where four texels meet, the one diagonally across.
                int x = Across(texel, dx, 0), y = Across(texel, 0, dy);
                if (x < 0 || y < 0 || x == y) {
                    return x >= 0 ? x : y >= 0 ? y : texel;
                }
                int corner = Beyond(texel, dx, dy, x, y);
                return corner >= 0 ? corner : Mathf.Min(texel, Mathf.Min(x, y));
            }

            int Across(int index, int dx, int dy) {
                Texel texel = _texels[index];
                Vector3 step = texel.StepX * dx + texel.StepY * dy;
                return _grid.Nearest(texel.Position + step, Near * step.magnitude, (i, other) => RunsOn(index, texel, i, other));
            }

            int Beyond(int index, int dx, int dy, int x, int y) {
                Texel texel = _texels[index];
                Vector3 expected = _texels[x].Position + _texels[y].Position - texel.Position;
                float reach = 0.5f * Near * Mathf.Min(texel.StepX.magnitude, texel.StepY.magnitude);
                return _grid.Nearest(expected, reach, (i, other) => i != x && i != y && RunsOn(index, texel, i, other));
            }

            bool RunsOn(int index, Texel texel, int i, Texel other) {
                if (i == index || other.Room != texel.Room || other.Receiver == texel.Receiver && other.Chart == texel.Chart) {
                    return false;
                }
                float facing = Vector3.Dot(other.Normal, texel.Normal);
                // On a surface that curves outward the line between two texels runs inside it, so sight is not asked for.
                if (facing >= CurvedDot && other.Receiver == texel.Receiver && _joined.Contains((texel.Receiver, texel.Chart, other.Chart))) {
                    return true;
                }
                return facing >= FlatDot
                    && Mathf.Abs(Vector3.Dot(other.Position - texel.Position, texel.Normal)) <= OffPlane * _receivers[texel.Receiver].TexelSize
                    && NearestSeeEachOther(texel, other, _bvh, _openings);
            }
        }
    }
}
