using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// What Check Geometry found in a volume: the surfaces built in a way that shows light where it does not belong, or that
    /// takes texels without need. It only tells: nothing in the scene is changed, and no bake is stopped.
    /// </summary>
    internal sealed class TexelLinkedGiGeometryReport {
        /// <summary>
        /// The texels a surface wastes outdoors before it is worth a warning, and worth the exterior's large texels, which miss
        /// narrow faces, once it is cut: open ground, not a house's roof and its eaves.
        /// </summary>
        internal const int WorthSaving = 5000;

        /// <summary>One renderer, and how many of its texels have each problem.</summary>
        internal sealed class Finding {
            public MeshRenderer Renderer;
            /// <summary>Texels that show the light of another room, behind something standing on the same surface.</summary>
            public int ThroughWalls;
            /// <summary>Texels that show the light of another room from another of the mesh's UV charts, too close beside theirs.</summary>
            public int FromCharts;
            /// <summary>Texels a separate outdoor surface would save, as it would take the exterior's texel size.</summary>
            public int Wasted;
            /// <summary>Texels straddling something standing on the surface (Texel.Split): common under furniture, and no warning.</summary>
            public int Split;
            /// <summary>Where the texels that show another room's light are, in the world.</summary>
            public Vector3[] Places = Array.Empty<Vector3>();

            public bool IsWarning => ThroughWalls > 0 || FromCharts > 0 || Wasted >= WorthSaving;

            /// <summary>What is wrong and what to do about it, a line for each problem.</summary>
            public string Describe() {
                var lines = new List<string>();
                if (ThroughWalls > 0) {
                    lines.Add(Text("{0} with light from the other side of a wall. Give each room its own surface, ending at its walls.", Blending(ThroughWalls)));
                }
                if (FromCharts > 0) {
                    lines.Add(Text("{0} with a face in another room, close by in the lightmap UVs. Leave more space between " +
                        "the UV charts, or make the faces separate objects.", Blending(FromCharts)));
                }
                if (Wasted >= WorthSaving) {
                    lines.Add(Text("Its outdoor part takes the rooms' small texels. As an object of its own it would save about {0:N0}.", Wasted));
                }
                return string.Join("\n", lines);
            }

            static string Blending(int texels) => texels == 1 ? "1 texel blends" : Text("{0:N0} texels blend", texels);
        }

        public TexelLinkedGiVolume Volume;
        public int Texels;
        /// <summary>Every renderer with a problem or a split texel: the warnings first, worst first.</summary>
        public Finding[] Findings = Array.Empty<Finding>();

        public IEnumerable<Finding> Warnings => Findings.Where(f => f.IsWarning);
        public int SplitTexels => Findings.Sum(f => f.Split);

        /// <summary>One line for the Console, or null without a warning.</summary>
        public string Summary() {
            Finding[] warnings = Warnings.ToArray();
            return warnings.Length == 0 ? null : Text("{0}: the geometry of {1:N0} {2} leaks light between rooms or wastes texels: {3}{4}. " +
                "The volume's Inspector lists them under Check Geometry.", Volume.name, warnings.Length, warnings.Length == 1 ? "surface" : "surfaces",
                string.Join(", ", warnings.Take(5).Select(f => f.Renderer != null ? f.Renderer.name : "?")), warnings.Length > 5 ? ", ..." : "");
        }

        static string Text(string format, params object[] values) => string.Format(CultureInfo.InvariantCulture, format, values);
    }

    public static partial class TexelLinkedGiBaker {
        // What the last bake or check found, until scripts reload.
        static TexelLinkedGiGeometryReport s_geometry;
        static bool s_checkingGeometry;

        /// <summary>Whether a check started with <see cref="StartGeometryCheck"/> is running.</summary>
        internal static bool IsCheckingGeometry => s_checkingGeometry;

        /// <summary>What the last bake or check of this volume found; null before one.</summary>
        internal static TexelLinkedGiGeometryReport GeometryOf(TexelLinkedGiVolume volume) =>
            s_geometry != null && s_geometry.Volume == volume ? s_geometry : null;

        /// <summary>Lays out the volume's texels as a bake does, without tracing, and returns what is wrong with its geometry. Waits for it.</summary>
        internal static TexelLinkedGiGeometryReport CheckGeometry(TexelLinkedGiVolume volume) {
            using var job = new Job(volume, gpu: false);
            while (job.StepLayout(true)) {
            }
            return job.GeometryReport();
        }

        /// <summary>As <see cref="CheckGeometry"/>, with the work on worker threads: returns at once, and the Inspector shows the result.</summary>
        internal static void StartGeometryCheck(TexelLinkedGiVolume volume) {
            var job = new Job(volume, gpu: false);
            s_checkingGeometry = true;
            EditorApplication.CallbackFunction update = null;
            update = () => {
                bool more = false;
                try {
                    more = job.StepLayout(false);
                    if (!more && volume != null) {
                        s_geometry = job.GeometryReport();
                    }
                } finally {
                    if (!more) {
                        EditorApplication.update -= update;
                        job.Dispose();
                        s_checkingGeometry = false;
                        InternalEditorUtility.RepaintAllViews();
                    }
                }
            };
            EditorApplication.update += update;
        }

        // Per receiver, what is wrong with its texels. A renderer's light is read with a bilinear filter, so a point on it shows the
        // texel it lies in and those beside it, on the side of the texel's middle the point is on. Where one of those is, or copies
        // (Padding), a texel of another room, that room's light shows: through a wall thinner than two texels standing on the
        // surface, or from another chart. Texels on both sides of an opening's plane with nothing standing between them blend as they
        // should. What stands in one room cannot leak to another: the underside of something on the floor only counts as outdoors, as
        // it lies just below the room's box.
        static TexelLinkedGiGeometryReport.Finding[] FindBadGeometry(List<Receiver> receivers, List<Texel> texels, TriangleBvh bvh,
            TexelLinkedGiLayout layout, Vector3 origin, float texelSize, float exteriorTexelSize, ParallelOptions workers) {
            var none = Array.Empty<TexelLinkedGiRays.Opening>();
            bool[] inOneRoom = receivers.Select(r => InOneRoom(r, layout, origin)).ToArray();
            var throughWall = new bool[texels.Count];
            var fromChart = new bool[texels.Count];
            Parallel.For(0, texels.Count, workers, i => {
                Texel texel = texels[i];
                Receiver receiver = receivers[texel.Receiver];
                if (inOneRoom[texel.Receiver]) {
                    return;
                }
                for (int side = 0; side < 4; side++) {
                    if ((texel.Shown & s_halves[side]) == 0) {
                        continue;
                    }
                    int dx = side == 0 ? -1 : side == 1 ? 1 : 0, dy = side == 2 ? -1 : side == 3 ? 1 : 0;
                    // The border keeps a texel's neighbours inside the rect's pixels.
                    int other = receiver.PixelTexel[(texel.Y + dy) * receiver.Side + texel.X + dx];
                    if (other < 0 || other == i || texels[other].Room == texel.Room) {
                        continue;
                    }
                    if (texels[other].Chart != texel.Chart) {
                        fromChart[i] = true;
                    } else if (!NearestSeeEachOther(texel, texels[other], bvh, none)) {
                        throughWall[i] = true;
                    }
                }
            });

            var findings = new List<TexelLinkedGiGeometryReport.Finding>();
            foreach (IGrouping<int, int> own in Enumerable.Range(0, texels.Count).GroupBy(i => texels[i].Receiver)) {
                int outdoors = own.Count(i => texels[i].Room == layout.Exterior);
                // A receiver with a texel in a room has the rooms' texel size all over (Outdoors).
                bool mixed = outdoors > 0 && outdoors < own.Count();
                float share = Mathf.Clamp01(texelSize / exteriorTexelSize);
                var finding = new TexelLinkedGiGeometryReport.Finding {
                    Renderer = receivers[own.Key].Renderer,
                    ThroughWalls = own.Count(i => throughWall[i]),
                    FromCharts = own.Count(i => fromChart[i]),
                    Wasted = mixed ? Mathf.RoundToInt(outdoors * (1f - share * share)) : 0,
                    Split = own.Count(i => texels[i].Split),
                    Places = own.Where(i => throughWall[i] || fromChart[i]).Select(i => origin + texels[i].Position).ToArray(),
                };
                if (finding.IsWarning || finding.Split > 0) {
                    findings.Add(finding);
                }
            }
            return findings.OrderByDescending(f => f.IsWarning).ThenByDescending(f => f.ThroughWalls + f.FromCharts)
                .ThenByDescending(f => f.Wasted).ThenByDescending(f => f.Split).ToArray();
        }

        // Whether a receiver's every vertex lies in one of the rooms' boxes, or at most this far outside it, in metres.
        const float RoomMargin = 0.05f;

        static bool InOneRoom(Receiver receiver, TexelLinkedGiLayout layout, Vector3 origin) =>
            InOneRoom(receiver.Triangles.Select(v => receiver.Positions[v]), layout, origin);

        /// <summary>Whether points, relative to the origin, all lie in one box of a room, or just outside it, as what stands on its floor does.</summary>
        internal static bool InOneRoom(IEnumerable<Vector3> points, TexelLinkedGiLayout layout, Vector3 origin) => layout.Boxes.Any(box => {
            Bounds bounds = box.Bounds;
            bounds.Expand(2f * RoomMargin);
            return points.All(p => bounds.Contains(origin + p));
        });

        // The parts of a texel (Texel.Shown) on each side of its middle: left, right, below, above.
        static readonly int[] s_halves = Enumerable.Range(0, 4).Select(side => Enumerable.Range(0, Supersampling * Supersampling).Where(sub => {
            int along = side < 2 ? sub % Supersampling : sub / Supersampling;
            return side % 2 == 0 ? along < Supersampling / 2 : along >= Supersampling / 2;
        }).Aggregate(0, (mask, sub) => mask | 1 << sub)).ToArray();
    }
}
