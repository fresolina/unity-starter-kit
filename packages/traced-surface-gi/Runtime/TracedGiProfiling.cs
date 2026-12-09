using System.Collections.Generic;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi {
    /// <summary>
    /// The profiling samplers around Traced Surface GI's GPU work (Docs/traced-surface-gi/design.md, Profiling): one for a frame's whole update
    /// and one per stage. They name the work in the Profiler, the Frame Debugger and GPU captures in every build, at the
    /// cost of a marker each. Their timings are measured only while <see cref="Recording"/> is on: then each sampler's
    /// <see cref="ProfilingSampler.gpuElapsedTime"/> and <see cref="ProfilingSampler.cpuElapsedTime"/> give the last
    /// frame's milliseconds, in a player too.
    /// </summary>
    // Kept on entering play mode: the samplers are fixed for the process, and whether they record is the benchmark's to
    // switch, not something a new play session should reset.
    [NoAutoStaticsCleanup]
    public static class TracedGiProfiling {
        /// <summary>A frame's whole update: every stage below that ran.</summary>
        public static readonly ProfilingSampler Update = new("Traced Surface GI");
        /// <summary>Clearing layers that start empty, and loading baked ones into them.</summary>
        public static readonly ProfilingSampler Clear = new("Traced GI Clear");
        /// <summary>Cutting the samples of layers whose light moved.</summary>
        public static readonly ProfilingSampler Cut = new("Traced GI Cut");
        /// <summary>The direct light of layers whose light moved: a shadow ray per sample point.</summary>
        public static readonly ProfilingSampler Direct = new("Traced GI Direct");
        /// <summary>Re-gathering cached hits after a light moved.</summary>
        public static readonly ProfilingSampler Regather = new("Traced GI Regather");
        /// <summary>Choosing the records that still need rays, and the trace's indirect arguments.</summary>
        public static readonly ProfilingSampler Schedule = new("Traced GI Schedule");
        /// <summary>The records' rays, one dispatch per level.</summary>
        public static readonly ProfilingSampler Trace = new("Traced GI Trace");
        /// <summary>The probes' rays.</summary>
        public static readonly ProfilingSampler ProbeTrace = new("Traced GI Probe Trace");
        /// <summary>The priority room estimate used at a door transition.</summary>
        public static readonly ProfilingSampler RoomPreview = new("Traced GI Room Preview");
        /// <summary>The light probes for dynamic objects' positions.</summary>
        public static readonly ProfilingSampler Readers = new("Traced GI Readers");
        /// <summary>Easing records toward their new weights.</summary>
        public static readonly ProfilingSampler Fade = new("Traced GI Fade");
        /// <summary>Writing the light texture from the layers.</summary>
        public static readonly ProfilingSampler Compose = new("Traced GI Compose");
        /// <summary>The pixels around charts.</summary>
        public static readonly ProfilingSampler Pad = new("Traced GI Pad");
        /// <summary>The finer pixels of refined charts.</summary>
        public static readonly ProfilingSampler Refine = new("Traced GI Refine");

        static bool s_recording; // ProfilingSampler.enableRecording has no getter

        /// <summary>
        /// <see cref="Time.frameCount"/> of the last frame whose update did any GPU work; -1 before the first. A sampler's
        /// timings only say how long it took the last time it ran, which may be long ago (on a Quest, in another level
        /// too): compare this with the frame to know whether this frame's update ran at all.
        /// </summary>
        public static int LastUpdateFrame { get; internal set; } = -1;

        /// <summary>The stages, in the order a frame runs them (without <see cref="Update"/>).</summary>
        public static IReadOnlyList<ProfilingSampler> Stages { get; } = new[] {
            Clear, Cut, Direct, Regather, Schedule, Trace, ProbeTrace, RoomPreview, Readers, Fade, Compose, Pad, Refine,
        };

        /// <summary>
        /// Whether the samplers measure their time. Off by default: measuring adds GPU timestamp queries around each stage.
        /// Turn it on for a benchmark, and read the timings a few frames later.
        /// </summary>
        public static bool Recording {
            get => s_recording;
            set {
                s_recording = value;
                Update.enableRecording = value;
                foreach (ProfilingSampler sampler in Stages) {
                    sampler.enableRecording = value;
                }
            }
        }
    }
}
