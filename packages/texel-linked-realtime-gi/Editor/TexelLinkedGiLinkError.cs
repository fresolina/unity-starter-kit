using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Acurati.TexelLinkedGi.Editor {
    /// <summary>
    /// How far a bake's links are from the light they stand for (Docs/texel-linked-realtime-gi/design.md, Filtering rays into links): a flashlight
    /// in each room of a scene's volume (the first eight), its first bounce gathered through the links of bakes at each link
    /// budget and smoothing (<see cref="TexelLinkedGiCpuSolver"/>), against a reference with no links at all: the light along
    /// four times the rays, added up on the GPU. A room's error is the mean difference from the reference over every texel,
    /// weighted by area, over the reference's mean; a bake's is the mean over the rooms. A row of the light along the bake's
    /// own rays, with no links, shows the rays' noise. It runs in the Editor's updates, a bake at a time, and writes its table
    /// to a file. In the open Editor:
    ///   unity command "script eval" --code 'return Acurati.TexelLinkedGi.Editor.TexelLinkedGiLinkError.Start("Assets/_Samples/texel-linked-realtime-gi/Rooms/Rooms.unity", 4096, "Logs/TexelLinkedGiLinkError.md");'
    ///   ... --code 'return Acurati.TexelLinkedGi.Editor.TexelLinkedGiLinkError.Status;'   until it gives the table
    /// It refuses while the open scene has unsaved changes, and opens the scene as saved again when it ends.
    /// </summary>
    [AutoStaticsCleanup]
    public static partial class TexelLinkedGiLinkError {
        static IEnumerator s_run;
        static string s_status = "Not run.";

        /// <summary>What the measurement is doing, or its table once it has ended.</summary>
        public static string Status => s_status;

        /// <summary>Starts measuring and returns at once.</summary>
        public static string Start(string scenePath, int rays, string outputPath) {
            if (s_run != null) {
                return "Already running: " + s_status;
            }
            var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
            if (open.isDirty) {
                return "Refused: unsaved changes in " + open.path;
            }
            s_status = "Starting";
            s_run = Run(scenePath, rays, outputPath);
            EditorApplication.update += Update;
            return "Started; read Status for its progress.";
        }

        static void Update() {
            try {
                if (s_run != null && s_run.MoveNext()) {
                    return;
                }
            } catch (Exception e) {
                s_status = "Failed: " + e.Message;
                Debug.LogException(e);
            }
            EditorApplication.update -= Update;
            s_run = null;
        }

        static IEnumerator Run(string scenePath, int rays, string outputPath) {
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            TexelLinkedGiVolume volume = UnityEngine.Object.FindAnyObjectByType<TexelLinkedGiVolume>();
            TexelLinkedGiLayout layout = TexelLinkedGiLayout.Of(volume);
            var watch = Stopwatch.StartNew();

            // A flashlight per room: 1.6 m above the floor of its first box, aimed at the floor 60 % of the way to a corner.
            var flashlights = new List<(string room, Vector3 position, Vector3 forward)>();
            for (int room = 0; room < layout.RoomCount && flashlights.Count < TexelLinkedGiTracer.ReferenceLights; room++) {
                Bounds box = layout.Boxes.First(b => b.Room == room).Bounds;
                var position = new Vector3(box.center.x, box.min.y + 1.6f, box.center.z);
                var target = new Vector3(box.center.x + 0.6f * box.extents.x, box.min.y, box.center.z + 0.6f * box.extents.z);
                flashlights.Add((layout.RoomNames[room], position, (target - position).normalized));
            }

            // The texels and their visibility maps, the same for every budget and smoothing at these rays: each flashlight's
            // direct light on them, and the light they send back.
            s_status = "Baking the texels";
            var first = new TexelLinkedGiBaker.Job(volume, rays: rays);
            foreach (object _ in Steps(first)) {
                yield return null;
            }
            TexelLinkedGiData data0 = first.Result.Data;
            int texels = data0.TexelCount;
            var areas = new float[texels];
            for (int t = 0; t < texels; t++) {
                areas[t] = data0.TexelPositions[t].w;
            }
            var direct = new Vector3[flashlights.Count][];
            var sent = new float[flashlights.Count * texels];
            for (int f = 0; f < flashlights.Count; f++) {
                direct[f] = TexelLinkedGiCpuSolver.SpotLight(data0, flashlights[f].position, flashlights[f].forward, 9f, 10f, 50f, 30f);
                for (int t = 0; t < texels; t++) {
                    Vector3 albedo = Unpack(data0.TexelAlbedo, t);
                    sent[f * texels + t] = Luminance(Vector3.Scale(albedo, direct[f][t]));
                }
            }

            s_status = "Tracing the reference";
            float[] reference = null;
            foreach (object _ in Gather(volume, rays * 4, sent, flashlights.Count, light => reference = light)) {
                yield return null;
            }
            s_status = "Tracing the bake's own rays without links";
            float[] alone = null;
            foreach (object _ in Gather(volume, rays, sent, flashlights.Count, light => alone = light)) {
                yield return null;
            }

            var text = new StringBuilder();
            text.AppendLine(string.Format(CultureInfo.InvariantCulture,
                "{0}: {1} flashlights, one a room, {2:N0} texels, {3} rays a texel; the reference is the light along {4} rays a texel. " +
                "The error of each flashlight's first bounce against it, the mean over the rooms, and the worst room's:", scenePath,
                flashlights.Count, texels, rays, rays * 4));
            text.AppendLine();
            text.AppendLine("| Budget | Smoothing | Links a texel | Error | Worst room |");
            text.AppendLine("| --- | --- | --- | --- | --- |");
            text.AppendLine(Row("no links", "none", 0f, Errors(f => Slice(alone, f, texels), reference, areas, flashlights)));
            foreach (int budget in new[] { 64, 32, 16 }) {
                foreach (float smoothing in new[] { 0.5f, 1f, 2f, 4f }) {
                    s_status = string.Format(CultureInfo.InvariantCulture, "Baking at a budget of {0} and a smoothing of {1}", budget, smoothing);
                    var job = new TexelLinkedGiBaker.Job(volume, budget: budget, smoothing: smoothing, rays: rays);
                    foreach (object _ in Steps(job)) {
                        yield return null;
                    }
                    TexelLinkedGiData data = job.Result.Data;
                    var bounces = new float[flashlights.Count][];
                    for (int f = 0; f < flashlights.Count; f++) {
                        Vector3[] incoming = TexelLinkedGiCpuSolver.Run(data, direct[f], 1, emission: false);
                        bounces[f] = incoming.Select(Luminance).ToArray();
                        yield return null;
                    }
                    text.AppendLine(Row(budget.ToString(CultureInfo.InvariantCulture), smoothing.ToString(CultureInfo.InvariantCulture),
                        job.Result.LinksMean, Errors(f => bounces[f], reference, areas, flashlights)));
                }
            }
            text.AppendLine();
            text.Append(string.Format(CultureInfo.InvariantCulture, "In {0:N0} s, in the Editor's updates. {1}, {2}.", watch.Elapsed.TotalSeconds,
                SystemInfo.graphicsDeviceName, SystemInfo.processorType));
            File.WriteAllText(outputPath, text.ToString());
            EditorSceneManager.OpenScene(scenePath, OpenSceneMode.Single);
            s_status = text.ToString();
        }

        // Steps a job a few times an update until it ends, disposing of it either way.
        static IEnumerable Steps(TexelLinkedGiBaker.Job job) {
            using (job) {
                while (true) {
                    bool more = true;
                    for (int step = 0; step < 4 && more; step++) {
                        more = job.Step(false);
                    }
                    if (!more) {
                        yield break;
                    }
                    yield return null;
                }
            }
        }

        // The light along each texel's rays from the light each texel sends, per light per texel.
        static IEnumerable Gather(TexelLinkedGiVolume volume, int rays, float[] sent, int lights, Action<float[]> done) {
            var job = new TexelLinkedGiBaker.Job(volume, rays: rays) { ReferenceLight = sent, ReferenceLightCount = lights };
            foreach (object _ in Steps(job)) {
                yield return null;
            }
            done(job.ReferenceIncoming);
        }

        static float[] Slice(float[] light, int f, int texels) {
            var slice = new float[texels];
            Array.Copy(light, f * texels, slice, 0, texels);
            return slice;
        }

        static List<(float error, string room)> Errors(Func<int, float[]> light, float[] reference, float[] areas,
            List<(string room, Vector3 position, Vector3 forward)> flashlights) {
            var errors = new List<(float, string)>();
            for (int f = 0; f < flashlights.Count; f++) {
                float[] a = light(f);
                double difference = 0.0, sum = 0.0;
                for (int t = 0; t < areas.Length; t++) {
                    float b = reference[f * areas.Length + t];
                    difference += areas[t] * Mathf.Abs(a[t] - b);
                    sum += areas[t] * b;
                }
                errors.Add((sum > 0.0 ? (float)(difference / sum) : 0f, flashlights[f].room));
            }
            return errors;
        }

        static string Row(string budget, string smoothing, float links, List<(float error, string room)> errors) {
            (float worst, string worstRoom) = errors.OrderByDescending(e => e.error).First();
            return string.Format(CultureInfo.InvariantCulture, "| {0} | {1} | {2} | {3:P1} | {4:P1} ({5}) |", budget, smoothing,
                links > 0f ? links.ToString("N1", CultureInfo.InvariantCulture) : "", errors.Average(e => e.error), worst, worstRoom);
        }

        static float Luminance(Vector3 c) => 0.2126f * c.x + 0.7152f * c.y + 0.0722f * c.z;

        static Vector3 Unpack(uint[] words, int index) {
            return new Vector3(Mathf.HalfToFloat((ushort)(words[index * 2] & 0xFFFF)), Mathf.HalfToFloat((ushort)(words[index * 2] >> 16)),
                Mathf.HalfToFloat((ushort)(words[index * 2 + 1] & 0xFFFF)));
        }
    }
}
