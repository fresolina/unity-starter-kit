using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Acurati.TracedGi.Editor {
    /// <summary>
    /// Builds a volume's geometry in the background (Docs/traced-surface-gi/design.md, Load), as <see cref="TracedGiBaker"/> bakes: the
    /// scene is read on the main thread (<see cref="TracedGiBuilder.Gather"/>), the CPU stages run on a worker thread
    /// (<see cref="TracedGiBuilder.Prepare"/>), contact occlusion is traced a slice per Editor update, and the data is
    /// written and handed to the volume at the end. Shown in Unity's background tasks and in the volume's inspector, and
    /// cancellable from both. One build at a time.
    /// </summary>
    // Editor-only build state, not play state: a build runs from EditorApplication.update and must not lose s_job under it,
    // and the last summary is shown again after play mode.
    [NoAutoStaticsCleanup]
    public static class TracedGiBuildJob {
        // Time spent tracing contact occlusion per Editor update, in milliseconds.
        const int SliceMilliseconds = 100;
        // Shares of the progress bar: the CPU stages, then contact occlusion, then the rest.
        const float PrepareShare = 0.5f, OcclusionShare = 0.45f;

        sealed class Job {
            public TracedGiVolume Volume;
            public TracedGiBuilder.Work Work;
            public Task Prepare;
            public CancellationTokenSource Cancel;
            public TracedGiBuilder.Occlusion Occlusion;
            public int ProgressId;
            public Stopwatch Clock;
        }

        static Job s_job;
        static string s_lastSummary;
        static TracedGiVolume s_lastVolume;

        /// <summary>Whether a build is running.</summary>
        public static bool Building => s_job != null;

        /// <summary>The running build's volume, its stage, how far it has come (0 to 1) and how long it has run.</summary>
        public static TracedGiVolume Volume => s_job?.Volume;
        public static string Stage => s_job?.Work?.Stage ?? "";
        public static float Progress { get; private set; }
        public static TimeSpan Elapsed => s_job?.Clock.Elapsed ?? TimeSpan.Zero;

        /// <summary>The last build's summary for a volume, or why it failed; null when it has none.</summary>
        public static string LastSummary(TracedGiVolume volume) => volume == s_lastVolume ? s_lastSummary : null;

        /// <summary>
        /// Starts building a volume's geometry in the background. Reads the scene first, on the main thread. Throws when
        /// the Editor is in play mode, the scene is not saved, or a build or bake is running.
        /// </summary>
        public static void Start(TracedGiVolume volume) {
            if (s_job != null) {
                throw new InvalidOperationException("A traced GI build is already running.");
            }
            if (TracedGiBaker.Baking) {
                throw new InvalidOperationException("A traced GI bake is running: wait for it or cancel it before building.");
            }
            TracedGiBuilder.RequireBuildable(volume);
            var job = new Job { Volume = volume, Clock = Stopwatch.StartNew(), Cancel = new CancellationTokenSource() };
            job.ProgressId = UnityEditor.Progress.Start($"Building traced GI: {volume.name}", "Reading the scene");
            UnityEditor.Progress.RegisterCancelCallback(job.ProgressId, () => {
                Stop(UnityEditor.Progress.Status.Canceled, "The build was cancelled.");
                return true;
            });
            s_job = job;
            Progress = 0f;
            try {
                job.Work = TracedGiBuilder.Gather(volume);
            } catch (Exception e) {
                Fail(e);
                throw;
            }
            TracedGiBuilder.Work work = job.Work;
            CancellationToken token = job.Cancel.Token;
            job.Prepare = Task.Run(() => TracedGiBuilder.Prepare(work, token), token);
            EditorApplication.update += Tick;
            AssemblyReloadEvents.beforeAssemblyReload += OnReload;
        }

        /// <summary>Stops the running build, writing nothing.</summary>
        public static void Cancel() => Stop(UnityEditor.Progress.Status.Canceled, "The build was cancelled.");

        static void Tick() {
            Job job = s_job;
            if (job == null) {
                return;
            }
            if (job.Volume == null) {
                Stop(UnityEditor.Progress.Status.Failed, "The volume was removed while it was being built.");
                return;
            }
            try {
                if (!job.Prepare.IsCompleted) {
                    Report(job, PrepareShare * job.Work.StagesDone / (TracedGiBuilder.PrepareStages + 1f), job.Work.Stage);
                    return;
                }
                if (job.Prepare.IsCanceled) {
                    Stop(UnityEditor.Progress.Status.Canceled, "The build was cancelled.");
                    return;
                }
                if (job.Prepare.IsFaulted) {
                    Exception e = job.Prepare.Exception?.GetBaseException();
                    if (e is OperationCanceledException) {
                        Stop(UnityEditor.Progress.Status.Canceled, "The build was cancelled.");
                    } else {
                        Fail(e);
                    }
                    return;
                }
                if (job.Occlusion == null) {
                    job.Occlusion = TracedGiBuilder.BeginOcclusion(job.Work);
                    job.Work.Begin("Contact occlusion");
                }
                var slice = Stopwatch.StartNew();
                while (!job.Occlusion.Done && slice.ElapsedMilliseconds < SliceMilliseconds) {
                    TracedGiBuilder.StepOcclusion(job.Occlusion);
                }
                if (!job.Occlusion.Done) {
                    Report(job, PrepareShare + OcclusionShare * job.Occlusion.Progress,
                        $"Contact occlusion: {job.Occlusion.Offset:N0} of {job.Occlusion.Total:N0} points");
                    return;
                }
                TracedGiBuilder.EndOcclusion(job.Work, job.Occlusion);
                job.Occlusion.Dispose();
                TracedGiBuilder.Result result = TracedGiBuilder.Finish(job.Work);
                string summary = TracedGiBuilder.Apply(job.Volume, result, job.Work, job.Clock.Elapsed.TotalSeconds);
                Debug.Log(summary, job.Volume);
                Stop(UnityEditor.Progress.Status.Succeeded, summary);
            } catch (Exception e) {
                Fail(e);
            }
        }

        static void Report(Job job, float progress, string stage) {
            Progress = Mathf.Max(Progress, Mathf.Clamp01(progress));
            UnityEditor.Progress.Report(job.ProgressId, Progress, $"{stage} ({job.Clock.Elapsed.TotalSeconds:F0} s)");
        }

        static void Fail(Exception e) {
            if (s_job?.Volume != null) {
                Debug.LogException(e, s_job.Volume);
            } else {
                Debug.LogException(e);
            }
            Stop(UnityEditor.Progress.Status.Failed, $"The build failed: {e.Message}");
        }

        // A script compile while a build runs unloads its worker thread and its state: stop it first, saying so.
        static void OnReload() {
            if (s_job != null) {
                Debug.LogWarning($"The traced GI build of {s_job.Volume?.name} was stopped by a script compile: build it again.");
                Stop(UnityEditor.Progress.Status.Canceled, "Stopped by a script compile: build again.");
            }
        }

        static void Stop(UnityEditor.Progress.Status status, string summary) {
            Job job = s_job;
            if (job == null) {
                return;
            }
            EditorApplication.update -= Tick;
            AssemblyReloadEvents.beforeAssemblyReload -= OnReload;
            s_job = null;
            job.Cancel.Cancel();
            job.Occlusion?.Dispose();
            s_lastVolume = job.Volume;
            s_lastSummary = summary;
            if (UnityEditor.Progress.Exists(job.ProgressId)) {
                UnityEditor.Progress.Finish(job.ProgressId, status);
            }
        }
    }
}
