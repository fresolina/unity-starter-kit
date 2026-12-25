using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    public static partial class TexelLinkedGiBaker {
        /// <summary>Rays a probe site traces over the sphere.</summary>
        internal const int ProbeRays = 2048;
        /// <summary>Probe sites stand this far apart in each room, in metres.</summary>
        const float ProbeSpacing = 1f;
        /// <summary>Rows of probe sites outdoors before an opening, the first half a spacing from its wall.</summary>
        const int OutdoorRows = 3;

        /// <summary>What a bake's probe sites hold, before they are written into the data.</summary>
        sealed class ProbeSet {
            public readonly List<Vector4> Positions = new List<Vector4>();
            public readonly List<uint> Sky = new List<uint>();
            public readonly List<uint> Ranges = new List<uint>();
            public readonly List<uint> Links = new List<uint>();
            public readonly List<uint> Distances = new List<uint>();
            public readonly List<uint> OpeningFirst = new List<uint> { 0u };
            public readonly List<uint> Openings = new List<uint>();
        }

        // The probe sites (Docs/texel-linked-realtime-gi/design.md, Probes): per room, on a 1 m grid inside its boxes (Along), and outdoors before the openings, those
        // whose rays mostly hit back faces dropped, as inside something. Each traces ProbeRays rays over the sphere on the
        // CPU's tree, filtered into the pyramid as a texel's are (a ray standing for 4 pi / N of the sphere) and held to the
        // budget, each link with the mean direction of its rays; its sky as a texel's, but what it sees through openings as links to no node, so that a door shuts it out; and a 16 x 16 map of how far it sees.
        static ProbeSet BakeProbes(List<Texel> texels, List<Receiver> receivers, List<TriangleOwner> owners, TriangleBvh bvh, Vector3 origin,
            TexelLinkedGiPyramid pyramid, LinkSettings settings, TexelLinkedGiLayout layout, TexelLinkedGiRays.Opening[] openings,
            TexelLinkedGiDoorway[] doorways, ParallelOptions workers) {
            var sites = new List<(Vector3 position, int room)>();
            var seen = new HashSet<(int, int, int)>();
            for (int b = 0; b < layout.Boxes.Length; b++) {
                Bounds box = layout.Boxes[b].Bounds;
                foreach (float x in Along(box.min.x, box.max.x)) {
                    foreach (float y in Along(box.min.y, box.max.y)) {
                        foreach (float z in Along(box.min.z, box.max.z)) {
                            var key = (Mathf.RoundToInt(x * 100f), Mathf.RoundToInt(y * 100f), Mathf.RoundToInt(z * 100f));
                            if (seen.Add(key)) {
                                sites.Add((new Vector3(x, y, z) - origin, layout.Boxes[b].Room));
                            }
                        }
                    }
                }
            }
            // The runtime finds a room's sites by counting, the exterior's last.
            sites.AddRange(OutdoorSites(layout, doorways).Select(site => (site - origin, layout.Exterior)));
            var results = new (bool kept, Vector4 sky, List<(int node, int path, long weight, Vector3 direction)> links, uint[] distances)[sites.Count];
            Parallel.For(0, sites.Count, workers, s => results[s] = BakeProbe(sites[s].position, s, receivers, texels, owners, bvh, pyramid, settings,
                openings));
            var probes = new ProbeSet();
            for (int s = 0; s < sites.Count; s++) {
                if (!results[s].kept) {
                    continue;
                }
                Vector3 position = origin + sites[s].position;
                probes.Positions.Add(new Vector4(position.x, position.y, position.z, sites[s].room));
                var words = new uint[2];
                PackHalf4(words, 0, results[s].sky);
                probes.Sky.AddRange(words);
                // By the first opening on their way, so that what comes through one is a run of links.
                List<(int node, int path, long weight, Vector3 direction)> links = results[s].links.OrderBy(link => link.path & 0xFF).ToList();
                SeeOpenings(probes, position, sites[s].room, links, layout, doorways);
                probes.Ranges.Add((uint)(probes.Links.Count / 3));
                probes.Ranges.Add((uint)links.Count);
                foreach ((int node, int path, long weight, Vector3 direction) in links) {
                    uint unorm = (uint)Math.Max(1L, Math.Min(65535L, (long)Math.Round(weight * 65535.0 / TexelLinkedGiLinks.One)));
                    Vector2 octahedral = TexelLinkedGiData.Octahedral(direction.sqrMagnitude > 0f ? direction : Vector3.up);
                    probes.Links.Add(node == TexelLinkedGiPyramid.NoNode ? TexelLinkedGiData.NoNode : (uint)node);
                    probes.Links.Add(unorm | ((uint)path << 16));
                    uint length = (uint)Mathf.RoundToInt(Mathf.Clamp01(direction.magnitude) * 255f);
                    probes.Links.Add((uint)Mathf.RoundToInt(octahedral.x * 4095f) | ((uint)Mathf.RoundToInt(octahedral.y * 4095f) << 12) | (length << 24));
                }
                probes.Distances.AddRange(results[s].distances);
            }
            return probes;
        }

        // Where sites stand along one side of a room's box: a spacing apart, the first half a one from its end; in the middle of one shorter than a spacing, as a closet's depth.
        static IEnumerable<float> Along(float from, float to) {
            if (to - from < ProbeSpacing) {
                yield return 0.5f * (from + to);
                yield break;
            }
            for (float at = from + ProbeSpacing * 0.5f; at < to; at += ProbeSpacing) {
                yield return at;
            }
        }

        // Outdoors there are sites only before the openings, where something carried out through one passes: a spacing apart, in as many columns as the opening is spacings
        // wide and one more on either side.
        static List<Vector3> OutdoorSites(TexelLinkedGiLayout layout, TexelLinkedGiDoorway[] doorways) {
            var sites = new List<Vector3>();
            for (int o = 0; o < doorways.Length; o++) {
                bool inFront = layout.Portals[o].Front == layout.Exterior;
                if (inFront == (layout.Portals[o].Back == layout.Exterior)) {
                    continue;
                }
                TexelLinkedGiDoorway opening = doorways[o];
                Vector3 outwards = inFront ? -opening.Outward : opening.Outward;
                int columns = Mathf.CeilToInt(2f * opening.Half.x / ProbeSpacing - 0.01f) + 2, levels = Mathf.Max(Mathf.RoundToInt(2f * opening.Half.y / ProbeSpacing), 1);
                for (int row = 0; row < OutdoorRows; row++) {
                    for (int level = 0; level < levels; level++) {
                        for (int column = 0; column < columns; column++) {
                            Vector3 site = opening.Middle + outwards * (opening.HalfDepth + (row + 0.5f) * ProbeSpacing)
                                + opening.Up * ((level - 0.5f * (levels - 1)) * ProbeSpacing) + opening.Right * ((column - 0.5f * (columns - 1)) * ProbeSpacing);
                            // Not in another room that juts out, nor a second time where those of the next opening along the wall stand.
                            if (layout.RoomAt(site) == layout.Exterior && sites.TrueForAll(other => (other - site).sqrMagnitude > 0.25f * ProbeSpacing * ProbeSpacing)) {
                                sites.Add(site);
                            }
                        }
                    }
                }
            }
            return sites;
        }

        // The openings of its room that a site looks at, each with the site's links through it, a run of those about to be added.
        static void SeeOpenings(ProbeSet probes, Vector3 position, int room, List<(int node, int path, long weight, Vector3 direction)> links,
            TexelLinkedGiLayout layout, TexelLinkedGiDoorway[] doorways) {
            for (int o = 0; o < doorways.Length; o++) {
                TexelLinkedGiLayout.Portal portal = layout.Portals[o];
                bool fromFront = portal.Front == room;
                if (portal.Front == portal.Back || !(fromFront || portal.Back == room) || !doorways[o].IsOnSide(position, fromFront)) {
                    continue;
                }
                var view = new TexelLinkedGiOpeningView(position, doorways[o], fromFront);
                if (view.Fills < TexelLinkedGiOpeningView.Least) {
                    continue;
                }
                int first = links.FindIndex(link => (link.path & 0xFF) == o), count = links.Count(link => (link.path & 0xFF) == o);
                var halves = new uint[2];
                PackHalf4(halves, 0, new Vector4(view.Towards.x, view.Towards.y, view.Towards.z, view.Share));
                probes.Openings.Add((uint)o | ((uint)count << 8));
                probes.Openings.Add((uint)(probes.Links.Count / 3 + Mathf.Max(first, 0)));
                probes.Openings.AddRange(halves);
            }
            probes.OpeningFirst.Add((uint)(probes.Openings.Count / TexelLinkedGiData.ProbeOpeningWords));
        }

        static (bool, Vector4, List<(int, int, long, Vector3)>, uint[]) BakeProbe(Vector3 site, int index, List<Receiver> receivers, List<Texel> texels,
            List<TriangleOwner> owners, TriangleBvh bvh, TexelLinkedGiPyramid pyramid, LinkSettings settings, TexelLinkedGiRays.Opening[] openings) {
            const int cells = TexelLinkedGiData.ProbeCells;
            uint pattern = TexelLinkedGiRays.Hash((uint)index * 2654435761u ^ 0x5bd1e995u);
            int back = 0;
            for (int r = 0; r < ClassifyRays; r++) {
                if (bvh.Trace(site, SphereDirection(r, ClassifyRays, pattern), 0f, MaxRayDistance, out TriangleBvh.Hit classify) && classify.BackFace) {
                    back++;
                }
            }
            if (back > ClassifyRays * MaxBackFaceShare) {
                return (false, Vector4.zero, null, null);
            }
            var candidates = new Dictionary<long, long>();
            var directions = new Dictionary<long, Vector3>();
            var ray = new Dictionary<long, long>(8);
            Vector4 sky = Vector4.zero;
            var openingSky = new SortedDictionary<int, Vector4>();
            var nearest = Enumerable.Repeat(float.PositiveInfinity, cells * cells).ToArray();
            var cellRays = new int[cells * cells];
            long share = TexelLinkedGiLinks.One / ProbeRays;
            float skyShare = 1f / ProbeRays;
            for (int r = 0; r < ProbeRays; r++) {
                Vector3 direction = SphereDirection(r, ProbeRays, pattern);
                int cell = TexelLinkedGiData.ProbeCell(direction);
                cellRays[cell]++;
                bool found = bvh.Trace(site, direction, 0f, MaxRayDistance, out TriangleBvh.Hit hit);
                int path = TexelLinkedGiRays.Path(site, direction, found ? hit.T : MaxRayDistance, openings);
                if (!found) {
                    var escaped = new Vector4(skyShare, direction.x * skyShare, direction.y * skyShare, direction.z * skyShare);
                    if (path == TexelLinkedGiLinks.NoPath) {
                        sky += escaped;
                    } else {
                        openingSky[path] = (openingSky.TryGetValue(path, out Vector4 through) ? through : Vector4.zero) + escaped;
                    }
                    continue;
                }
                nearest[cell] = Mathf.Min(nearest[cell], hit.T);
                TriangleOwner owner = owners[hit.Triangle];
                if (hit.BackFace || owner.Receiver < 0) {
                    continue;
                }
                Receiver receiver = receivers[owner.Receiver];
                Vector3 hitNormal = Vector3.Cross(receiver.Positions[owner.B] - receiver.Positions[owner.A],
                    receiver.Positions[owner.C] - receiver.Positions[owner.A]).normalized;
                int target = HitTexel(owner, hit, site + direction * hit.T, hitNormal, receivers, texels, bvh, openings, out Vector2 place);
                if (target < 0) {
                    continue;
                }
                // Over the sphere a ray stands for 4 pi / N, as a cosine-weighted one at a cosine of a quarter.
                var filtered = new TexelLinkedGiLinks.Hit {
                    Texel = target, Place = place, Distance = hit.T, Cos = 0.25f, HitCos = Mathf.Abs(Vector3.Dot(direction, hitNormal)), Sin = 0f,
                    TexelsPerMetre = receiver.TexelsPerMetre[owner.Triangle], Path = path,
                };
                ray.Clear();
                TexelLinkedGiLinks.Filter(pyramid, ProbeRays, settings.Smoothing, filtered, share, ray);
                foreach (KeyValuePair<long, long> entry in ray) {
                    candidates[entry.Key] = (candidates.TryGetValue(entry.Key, out long sum) ? sum : 0L) + entry.Value;
                    directions[entry.Key] = (directions.TryGetValue(entry.Key, out Vector3 along) ? along : Vector3.zero) + direction * entry.Value;
                }
            }
            for (int cell = 0; cell < cells * cells; cell++) {
                if (cellRays[cell] == 0 && bvh.Trace(site, ProbeCellCentre(cell), 0f, MaxRayDistance, out TriangleBvh.Hit hit)) {
                    nearest[cell] = hit.T;
                }
            }
            List<TexelLinkedGiLinks.Link> links = TexelLinkedGiLinks.Finish(pyramid, candidates, settings.Budget, settings.Merge, directions);
            var withDirections = new List<(int, int, long, Vector3)>(links.Count);
            foreach (TexelLinkedGiLinks.Link link in links) {
                // The mean of its rays' directions, weighted, with its length: a wide link's rays point many ways, and a unit
                // direction would give it too much L1. Its moment follows its weight through the merges, so the links together
                // keep the view's own mean direction.
                withDirections.Add((link.Node, link.Path, link.Weight, link.Weight > 0 ? link.Moment / link.Weight : Vector3.zero));
            }
            foreach (KeyValuePair<int, Vector4> through in openingSky) {
                withDirections.Add((TexelLinkedGiPyramid.NoNode, through.Key, (long)(through.Value.x * TexelLinkedGiLinks.One),
                    new Vector3(through.Value.y, through.Value.z, through.Value.w) / through.Value.x));
            }
            var distances = new uint[TexelLinkedGiData.ProbeDistanceWords];
            for (int cell = 0; cell < cells * cells; cell++) {
                distances[cell / 4] |= (uint)TexelLinkedGiData.EncodeDistance(nearest[cell]) << (8 * (cell % 4));
            }
            return (true, sky, withDirections, distances);
        }

        // Direction s of n over the sphere, uniform, from a correlated multi-jittered pattern.
        static Vector3 SphereDirection(int s, int n, uint pattern) {
            Vector2 u = TexelLinkedGiRays.Sample(s, n, pattern);
            float z = 1f - 2f * u.x;
            float radius = Mathf.Sqrt(Mathf.Max(0f, 1f - z * z));
            float angle = 2f * Mathf.PI * u.y;
            return new Vector3(radius * Mathf.Cos(angle), z, radius * Mathf.Sin(angle));
        }

        // The inverse of TexelLinkedGiData.Octahedral.
        internal static Vector3 FromOctahedral(Vector2 uv) {
            Vector2 o = uv * 2f - Vector2.one;
            var d = new Vector3(o.x, 1f - Mathf.Abs(o.x) - Mathf.Abs(o.y), o.y);
            if (d.y < 0f) {
                d = new Vector3((1f - Mathf.Abs(o.y)) * Mathf.Sign(o.x), d.y, (1f - Mathf.Abs(o.x)) * Mathf.Sign(o.y));
            }
            return d.normalized;
        }


        static Vector3 ProbeCellCentre(int cell) {
            const int cells = TexelLinkedGiData.ProbeCells;
            return FromOctahedral(new Vector2((cell % cells + 0.5f) / cells, (cell / cells + 0.5f) / cells));
        }
    }
}
