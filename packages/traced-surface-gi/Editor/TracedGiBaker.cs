using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Acurati.TracedGi.Editor {
    /// <summary>
    /// Bakes a volume's static light (Docs/traced-surface-gi/design.md, Baked lights): the sky and emission, and every light in the GI whose
    /// Mode is Mixed, converged with the volume's Bake Rays Per Texel and no frame budget, in the background on Editor
    /// updates, a slice of time each. Writes them next to the built data and hands them to the volume.
    /// </summary>
    // Editor-only bake state, not play state: a bake runs from EditorApplication.update and must not lose s_job under its Tick,
    // and the file caches stay valid across play mode.
    [NoAutoStaticsCleanup]
    public static class TracedGiBaker {
        // Time spent per Editor update, in milliseconds: frames are recorded and run until it is used up.
        const int SliceMilliseconds = 100;
        // Records traced per frame at most: the whole volume, below the 65,535 thread groups a dispatch may have. A frame is
        // waited for, and the budget follows its time: doubled while a frame takes under FrameTargetMs and halved when over
        // twice that, so that no frame keeps the GPU long enough for the driver to reset it (about 2 s on Windows), however
        // dear a ray is in the scene.
        const int BakeBudget = 65535;
        const int FirstBudget = 4096;
        const double FrameTargetMs = 100.0;

        sealed class Job {
            public TracedGiVolume Volume;
            public TracedGiData Data;
            public TracedGiRuntime Runtime;
            public TracedGiLights Lights;
            public Light[] Baked;
            public int ProgressId;
            public int Frames;
            public float Progress;
            public Stopwatch Clock;
        }

        static Job s_job;

        /// <summary>Whether a bake is running; one at a time.</summary>
        public static bool Baking => s_job != null;

        /// <summary>The running bake's volume, and how far it has come, 0 to 1.</summary>
        public static TracedGiVolume Volume => s_job?.Volume;
        public static float Progress => s_job?.Progress ?? 0f;

        /// <summary>
        /// The lights a bake of this scene holds: lights in the GI whose Mode is Mixed and whose component is enabled, at
        /// most eight. Their GameObject may be inactive: a lighting scenario switches its sun or moon on by activating it,
        /// and its layer then loads baked like any other (Docs/traced-surface-gi/design.md, Baked lights).
        /// </summary>
        public static Light[] StaticLights() => Object.FindObjectsByType<Light>(FindObjectsInactive.Include)
            .Where(IsStatic)
            .OrderBy(l => l.name, StringComparer.Ordinal).Take(TracedGiLights.MaxLights).ToArray();

        static bool IsStatic(Light light) =>
            light.enabled && TracedGiLights.InGi(light) && light.lightmapBakeType == LightmapBakeType.Mixed;

        // The last bake read and the last built data hashed, kept while their files are unchanged: the inspector asks
        // every time it draws, and a megabyte of built data is not hashed again each time.
        static (string path, DateTime written, TracedGiBake bake) s_bakeCache;
        static (string path, DateTime written, ulong hash) s_dataCache;

        /// <summary>
        /// Why a volume's bake no longer holds what it would bake now, one reason each, or none: built again since, a
        /// baked light moved or no longer static, a static light not in it (Docs/traced-surface-gi/design.md, Baked lights). A light's colour,
        /// intensity and Indirect Multiplier are not part of a bake, nor the sky: its layers hold for any sky.
        /// </summary>
        public static List<string> StaleReasons(TracedGiVolume volume) {
            var reasons = new List<string>();
            if (volume.Bake == null || volume.BuiltData == null) {
                return reasons;
            }
            TracedGiBake bake;
            try {
                bake = Read(volume.Bake);
            } catch (InvalidDataException e) {
                reasons.Add(e.Message);
                return reasons;
            }
            if (bake.DataHash != DataHash(volume.BuiltData)) {
                reasons.Add("built again since the bake");
            }
            var baked = new HashSet<Light>();
            foreach (TracedGiBake.Layer layer in bake.Layers) {
                if (!layer.IsLight) {
                    continue; // emission and the sky's patterns hold for any sky
                }
                Light light = layer.LightIndex >= 0 && layer.LightIndex < volume.BakedLights.Count ? volume.BakedLights[layer.LightIndex] : null;
                if (light == null) {
                    reasons.Add("a baked light has been deleted");
                    continue;
                }
                baked.Add(light);
                if (!IsStatic(light)) {
                    reasons.Add($"{light.name} is no longer a static light in the GI (component enabled, Mode Mixed, Indirect Multiplier above 0)");
                } else if (TracedGiLights.Moved(layer.Placement, TracedGiLights.Place(light))) {
                    reasons.Add($"{light.name} has moved, or its range or spot angles changed");
                }
            }
            foreach (Light light in StaticLights()) {
                if (!baked.Contains(light)) {
                    reasons.Add($"{light.name} is a static light (Mode Mixed) not in the bake");
                }
            }
            return reasons;
        }

        static TracedGiBake Read(TextAsset asset) {
            string path = AssetDatabase.GetAssetPath(asset);
            DateTime written = File.GetLastWriteTimeUtc(Path.GetFullPath(path));
            if (s_bakeCache.bake == null || s_bakeCache.path != path || s_bakeCache.written != written) {
                s_bakeCache = (path, written, TracedGiBake.FromBytes(asset.bytes));
            }
            return s_bakeCache.bake;
        }

        static ulong DataHash(TextAsset asset) {
            string path = AssetDatabase.GetAssetPath(asset);
            DateTime written = File.GetLastWriteTimeUtc(Path.GetFullPath(path));
            if (s_dataCache.path != path || s_dataCache.written != written) {
                s_dataCache = (path, written, TracedGiBake.Hash(asset.bytes));
            }
            return s_dataCache.hash;
        }

        /// <summary>Starts baking a volume in the background. Throws when it has no built data or a bake is running.</summary>
        public static void Start(TracedGiVolume volume) {
            if (s_job != null) {
                throw new InvalidOperationException("A traced GI bake is already running.");
            }
            if (TracedGiBuildJob.Building) {
                throw new InvalidOperationException("A traced GI build is running: wait for it or cancel it before baking.");
            }
            if (volume.BuiltData == null) {
                throw new InvalidOperationException($"{volume.name} is not built: build it before baking.");
            }
            var compute = Resources.Load<ComputeShader>(TracedGiRuntime.ComputeResourcePath);
            TracedGiData data = TracedGiData.FromBytes(volume.BuiltData.bytes);
            Light[] baked = StaticLights();
            var set = new HashSet<Light>(baked);
            var job = new Job {
                Volume = volume, Data = data, Baked = baked,
                Runtime = new TracedGiRuntime(compute, data) {
                    AveragedRays = volume.BakeRaysPerTexel, Budget = FirstBudget, ProbeBudget = int.MaxValue,
                    FadeInRays = volume.FadeInRays / 100f, FadeInNoise = volume.FadeInNoise / 100f,
                },
                Lights = new TracedGiLights(set.Contains, includeInactive: true),
                Clock = Stopwatch.StartNew(),
            };
            job.ProgressId = UnityEditor.Progress.Start($"Baking traced GI: {volume.name}",
                $"the sky and {baked.Length} static light{(baked.Length == 1 ? "" : "s")}");
            UnityEditor.Progress.RegisterCancelCallback(job.ProgressId, () => {
                Stop(UnityEditor.Progress.Status.Canceled);
                return true;
            });
            s_job = job;
            EditorApplication.update += Tick;
        }

        /// <summary>Stops the running bake, writing nothing.</summary>
        public static void Cancel() => Stop(UnityEditor.Progress.Status.Canceled);

        static void Tick() {
            Job job = s_job;
            if (job.Volume == null) {
                Stop(UnityEditor.Progress.Status.Failed);
                return;
            }
            var slice = Stopwatch.StartNew();
            try {
                while (slice.ElapsedMilliseconds < SliceMilliseconds) {
                    double frameStart = slice.Elapsed.TotalMilliseconds;
                    uint moved = job.Lights.Update(out bool changed, out uint fresh);
                    var commands = new CommandBuffer { name = "Traced GI bake" };
                    job.Runtime.Record(commands, TracedGiView.Off, 0, job.Lights.Occupied, moved, fresh, job.Lights.Data,
                        job.Lights.Multipliers, new SHCoefficients(RenderSettings.ambientProbe), changed);
                    Graphics.ExecuteCommandBuffer(commands);
                    commands.Release();
                    // The work lists' counts, which tell the runtime it has settled.
                    AsyncGPUReadback.WaitAllRequests();
                    double frameMs = slice.Elapsed.TotalMilliseconds - frameStart;
                    if (frameMs < FrameTargetMs) {
                        job.Runtime.Budget = Mathf.Min(job.Runtime.Budget * 2, BakeBudget);
                    } else if (frameMs > 2.0 * FrameTargetMs) {
                        job.Runtime.Budget = Mathf.Max(job.Runtime.Budget / 2, 64);
                    }
                    job.Frames++;
                    if (job.Frames > 1 && job.Runtime.Settled) {
                        Finish(job);
                        return;
                    }
                }
            } catch (Exception e) {
                Debug.LogException(e, job.Volume);
                Stop(UnityEditor.Progress.Status.Failed);
                return;
            }
            // How far: the records still listed for rays against them all, never going back.
            int listed = job.Runtime.LastListCounts.Sum();
            int layers = BitCount(job.Lights.Occupied);
            float done = 1f - Mathf.Clamp01(listed / (float)Mathf.Max(1, job.Runtime.RecordCount * layers));
            job.Progress = Mathf.Max(job.Progress, job.Frames < 4 ? 0f : done * 0.99f);
            UnityEditor.Progress.Report(job.ProgressId, job.Progress,
                $"{job.Frames:N0} frames, {(job.Runtime.RecordRays + job.Runtime.ProbeRays) / 1e6:F0}M rays, {job.Clock.Elapsed.TotalSeconds:F0} s");
        }

        // Reads every baked layer back, writes them next to the built data and hands them to the volume.
        static void Finish(Job job) {
            TracedGiRuntime runtime = job.Runtime;
            int records = runtime.RecordCount, texels = runtime.TexelCount, probes = runtime.ProbeCount;
            TracedGiBake.Layer[] layers = ReadLayers(runtime, job.Lights, job.Baked);
            var bake = new TracedGiBake {
                DataHash = TracedGiBake.Hash(job.Volume.BuiltData.bytes),
                RecordCount = records, TexelCount = texels, ProbeCount = probes, Layers = layers,
            };
            string dataPath = AssetDatabase.GetAssetPath(job.Volume.BuiltData);
            string path = $"{Path.GetDirectoryName(dataPath).Replace('\\', '/')}/{job.Volume.name} Bake.tracedgi.bytes";
            File.WriteAllBytes(Path.GetFullPath(path), bake.ToBytes());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);

            TracedGiVolume volume = job.Volume;
            Undo.RecordObject(volume, "Bake Traced GI");
            volume.SetBake(asset, job.Baked);
            EditorUtility.SetDirty(volume);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            Debug.Log($"Baked {volume.name}: the sky and {job.Baked.Length} static light{(job.Baked.Length == 1 ? "" : "s")} " +
                $"({string.Join(", ", job.Baked.Select(l => l.name))}), {volume.BakeRaysPerTexel:N0} rays per texel, " +
                $"{job.Frames:N0} frames, {(runtime.RecordRays + runtime.ProbeRays) / 1e6:F0}M rays in {job.Clock.Elapsed.TotalSeconds:F1} s; " +
                $"{new FileInfo(Path.GetFullPath(path)).Length / 1024:N0} KB.", volume);
            Stop(UnityEditor.Progress.Status.Succeeded);
        }

        /// <summary>
        /// A converged runtime's layers as baked layers: emission's (layer 0), the sky's patterns (TracedGiLights.SkyFirst
        /// on) and each light's in <paramref name="lights"/>, with its index in <paramref name="baked"/> and its placement now.
        /// </summary>
        internal static TracedGiBake.Layer[] ReadLayers(TracedGiRuntime runtime, TracedGiLights lights, Light[] baked) {
            int records = runtime.RecordCount, texels = runtime.TexelCount, probes = runtime.ProbeCount;
            var incoming = new Vector4[runtime.IncomingBuffer.count];
            runtime.IncomingBuffer.GetData(incoming);
            var direct = new float[runtime.DirectBuffer.count];
            runtime.DirectBuffer.GetData(direct);
            var probeSH = new Vector4[runtime.ProbeSHBuffer.count];
            runtime.ProbeSHBuffer.GetData(probeSH);
            var layers = new List<TracedGiBake.Layer>();
            uint occupied = lights.Occupied | TracedGiLights.SkyMask;
            for (int layer = 0; layer < TracedGiLights.Layers; layer++) {
                if ((occupied & (1u << layer)) == 0u) {
                    continue;
                }
                Light light = lights.LightOf(layer);
                bool isLight = light != null;
                var layerBake = new TracedGiBake.Layer {
                    Index = isLight ? -1 : layer,
                    LightIndex = isLight ? Array.IndexOf(baked, light) : -1,
                    Placement = isLight ? TracedGiLights.Place(light) : default,
                    Incoming = new Vector3[records],
                    Direct = new float[texels],
                    ProbeSH = new Vector4[probes * 3],
                };
                for (int r = 0; r < records; r++) {
                    layerBake.Incoming[r] = incoming[layer * records + r];
                }
                Array.Copy(direct, layer * texels, layerBake.Direct, 0, texels);
                Array.Copy(probeSH, layer * probes * 3, layerBake.ProbeSH, 0, probes * 3);
                layers.Add(layerBake);
            }
            return layers.ToArray();
        }

        static void Stop(UnityEditor.Progress.Status status) {
            Job job = s_job;
            if (job == null) {
                return;
            }
            EditorApplication.update -= Tick;
            s_job = null;
            job.Runtime.Dispose();
            if (UnityEditor.Progress.Exists(job.ProgressId)) {
                UnityEditor.Progress.Finish(job.ProgressId, status);
            }
        }

        static int BitCount(uint mask) {
            int count = 0;
            for (; mask != 0u; mask &= mask - 1u) {
                count++;
            }
            return count;
        }
    }
}
