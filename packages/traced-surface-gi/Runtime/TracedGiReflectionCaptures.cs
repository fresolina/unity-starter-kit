using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TracedGi {
    // The volume's automatic reflection probes (Docs/traced-surface-gi/design.md, Captured probes): every enabled probe
    // in its box of type Custom with no cubemap of its own is rendered into memory once the traced light shows at its
    // coarsest level, and again after the light has changed: a sun once it has moved far enough, less far the lower it
    // is. One probe at a time, a face a frame. Nothing is written to a file or saved with the scene.
    sealed class TracedGiReflectionCaptures {
        // Marks a cubemap as one of these, so that one left on a probe (a probe duplicated while it shows one) does not
        // count as the probe's own.
        internal const string TextureName = "Traced GI reflection capture";
        // A change of the layers' multipliers (a light dimmed or switched, the sky changed) this large, of their sum,
        // makes the captures old. Such a change traces nothing, so nothing else says so.
        const float ChangedLight = 0.25f;
        // A probe rests this long after finishing a capture, even if the light changed during that capture.
        const double MinInterval = 2.0;
        // Unity normally finishes an individual-face capture in eight frames. Allow time for slow frames, then
        // give another probe the slot. Retry with all faces in one frame in case time slicing did not advance.
        const double CaptureTimeout = 5.0;
        const int CaptureFrameLimit = 16;
        const double RetryDelay = 10.0;
        // A capture due this long, in seconds, is taken as the light is: a light that never stops changing (a sun in
        // motion, its moves not deferred) never shows a solved level.
        const double MaxWait = 20.0;
        // A directional light this far under the horizon, in degrees, lights nothing worth a capture (past civil twilight).
        const float SunGone = -8f;

        /// <summary>
        /// How far a sun moves, in degrees, before the probes are captured again, by its elevation in degrees: 2 from
        /// twilight to 10 up, 6 at 30, 15 from 60.
        /// </summary>
        public static AnimationCurve DefaultSunStep() => new AnimationCurve(
            new Keyframe(SunGone, 2f, 0f, 0f), new Keyframe(10f, 2f, 0f, 0.2f), new Keyframe(30f, 6f, 0.2f, 0.3f),
            new Keyframe(60f, 15f, 0.3f, 0f));

        internal static bool SunMoved(Vector3 captured, Vector3 now, AnimationCurve step) {
            if (captured == Vector3.zero || now == Vector3.zero) {
                return false; // not a sun, or a new one: the runtime counts that as a change
            }
            float elevation = Mathf.Asin(Mathf.Clamp(now.y, -1f, 1f)) * Mathf.Rad2Deg;
            float before = Mathf.Asin(Mathf.Clamp(captured.y, -1f, 1f)) * Mathf.Rad2Deg;
            if (elevation < SunGone && before < SunGone) {
                return false;
            }
            return Vector3.Angle(captured, now) >= Mathf.Max(0.1f, step.Evaluate(elevation));
        }

        sealed class Capture {
            public RenderTexture Shown, Rendering;
            public int RenderId;
            public int Changes;
            // Taken before the light of its change was shown (MaxWait): taken again once it is.
            public bool Early;
            // When the capture became due, or null while it is not.
            public double? DueSince;
            public Hash128 Settings;
            public Vector4[] Light;
            public Vector3[] Suns;
            // The probe's own time slicing, put back when the capture is done.
            public ReflectionProbeTimeSlicingMode Slicing;
            public float PreviousExposure;
            public double StartedAt;
            public double NextCaptureAt;
            public int FramesWaiting;
            public bool RetryWithoutSlicing;
        }

        readonly Dictionary<ReflectionProbe, Capture> _captures = new Dictionary<ReflectionProbe, Capture>();
        readonly List<ReflectionProbe> _dropped = new List<ReflectionProbe>();
        readonly HashSet<ReflectionProbe> _found = new HashSet<ReflectionProbe>();

        /// <summary>Whether a probe is being rendered, or waits to be.</summary>
        public bool Pending { get; private set; }

        /// <summary>Captures finished since the volume loaded.</summary>
        public int Count { get; private set; }

        /// <summary>Whether a probe is being rendered over several frames.</summary>
        public bool Rendering {
            get {
                foreach (Capture capture in _captures.Values) {
                    if (capture.Rendering != null) {
                        return true;
                    }
                }
                return false;
            }
        }

        /// <summary>Takes the probes in the box that ask to be captured, and drops those that no longer do.</summary>
        public void Find(Bounds box) {
            _found.Clear();
            foreach (ReflectionProbe probe in Object.FindObjectsByType<ReflectionProbe>(FindObjectsInactive.Exclude)) {
                if (probe.enabled && probe.mode == ReflectionProbeMode.Custom && box.Contains(probe.transform.position)
                    && IsFree(probe.customBakedTexture)) {
                    _found.Add(probe);
                    if (!_captures.ContainsKey(probe)) {
                        _captures.Add(probe, new Capture());
                        Pending = true;
                    }
                }
            }
            _dropped.Clear();
            foreach (ReflectionProbe probe in _captures.Keys) {
                if (!_found.Contains(probe)) {
                    _dropped.Add(probe);
                }
            }
            foreach (ReflectionProbe probe in _dropped) {
                Release(probe, _captures[probe]);
                _captures.Remove(probe);
            }
        }

        static bool IsFree(Texture texture) => texture == null || texture.name == TextureName;

        /// <summary>Shows the captures that have finished, and starts those that are due once the light allows.</summary>
        public void Step(TracedGiRuntime runtime, double now, AnimationCurve sunStep) {
            bool pending = false;
            bool rendering = Rendering;
            ReflectionProbe nextProbe = null;
            Capture nextCapture = null;
            foreach (KeyValuePair<ReflectionProbe, Capture> pair in _captures) {
                ReflectionProbe probe = pair.Key;
                Capture capture = pair.Value;
                if (probe == null) {
                    continue; // destroyed: Find drops it
                }
                if (capture.Rendering != null) {
                    if (capture.RenderId >= 0 && probe.IsFinishedRendering(capture.RenderId)) {
                        Show(probe, capture, now);
                        rendering = false;
                        pending |= IsDue(probe, capture, runtime, sunStep);
                    } else if (capture.RenderId < 0 ||
                        (++capture.FramesWaiting >= CaptureFrameLimit && now - capture.StartedAt >= CaptureTimeout)) {
                        RetryLater(probe, capture, now);
                        rendering = false;
                        pending = true;
                    } else {
                        pending = true;
                    }
                    continue;
                }
                if (!IsDue(probe, capture, runtime, sunStep)) {
                    capture.DueSince = null;
                    continue;
                }
                pending = true;
                capture.DueSince ??= now;
                if (now >= capture.NextCaptureAt &&
                    (runtime.CoarseShown || capture.RetryWithoutSlicing || now - capture.DueSince >= MaxWait) &&
                    (nextCapture == null || capture.DueSince < nextCapture.DueSince)) {
                    nextProbe = probe;
                    nextCapture = capture;
                }
            }
            if (!rendering && nextCapture != null) {
                Start(nextProbe, nextCapture, runtime, now);
            }
            Pending = pending;
        }

        /// <summary>Makes every probe due again.</summary>
        public void Invalidate() {
            foreach (Capture capture in _captures.Values) {
                capture.Light = null;
            }
            Pending = _captures.Count > 0;
        }

        public void InvalidateDoorway(TracedGiRuntime runtime) {
            foreach (var pair in _captures) {
                int room = runtime.CoarseRoomAt(pair.Key.transform.position);
                if (room >= 0 && room != runtime.RoomDoorwayIndex && room != runtime.RoomDoorwayOtherIndex) continue;
                pair.Value.Light = null;
                Pending = true;
            }
        }

        static bool SunsMoved(Vector3[] captured, TracedGiRuntime runtime, AnimationCurve step) {
            for (int layer = 0; layer < captured.Length; layer++) {
                Vector4 multiplier = runtime.Multipliers[layer];
                if (((Vector3)multiplier) != Vector3.zero && SunMoved(captured[layer], runtime.TowardsSuns[layer], step)) {
                    return true;
                }
            }
            return false;
        }

        static bool IsDue(ReflectionProbe probe, Capture capture, TracedGiRuntime runtime, AnimationCurve sunStep) =>
            capture.Light == null || capture.Changes != runtime.Changes || capture.Settings != SettingsOf(probe)
            || (capture.Early && runtime.CoarseShown)
            || Differs(capture.Light, runtime) || SunsMoved(capture.Suns, runtime, sunStep);

        // What decides the picture. The box and blend distance only decide where it is used.
        static Hash128 SettingsOf(ReflectionProbe probe) {
            var hash = new Hash128();
            hash.Append(probe.transform.position.ToString("F3"));
            hash.Append(probe.resolution);
            hash.Append(probe.hdr ? 1 : 0);
            hash.Append(probe.nearClipPlane);
            hash.Append(probe.farClipPlane);
            hash.Append(probe.cullingMask);
            hash.Append((int)probe.clearFlags);
            hash.Append(probe.backgroundColor.ToString("F3"));
            return hash;
        }

        // The flickering lights' layers are left out: they change all the time, around a mean.
        static bool Differs(Vector4[] captured, TracedGiRuntime runtime) {
            Vector4[] now = runtime.Multipliers;
            float change = 0f, sum = 0f;
            for (int layer = 0; layer < now.Length; layer++) {
                if (System.Array.IndexOf(runtime.FlickerLayers, layer) >= 0 && layer > 0) {
                    continue;
                }
                Vector3 a = captured[layer], b = now[layer];
                change += Mathf.Abs(a.x - b.x) + Mathf.Abs(a.y - b.y) + Mathf.Abs(a.z - b.z);
                sum += Mathf.Max(Mathf.Abs(a.x) + Mathf.Abs(a.y) + Mathf.Abs(a.z), Mathf.Abs(b.x) + Mathf.Abs(b.y) + Mathf.Abs(b.z));
            }
            return change > ChangedLight * sum;
        }

        static void Start(ReflectionProbe probe, Capture capture, TracedGiRuntime runtime, double now) {
            var descriptor = new RenderTextureDescriptor(probe.resolution, probe.resolution,
                probe.hdr ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default, 24) {
                dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = false
            };
            capture.Rendering = new RenderTexture(descriptor) {
                name = TextureName, hideFlags = HideFlags.DontSave, filterMode = FilterMode.Trilinear
            };
            capture.Rendering.Create();
            capture.Slicing = probe.timeSlicingMode;
            capture.PreviousExposure = probe.exposureValue;
            probe.timeSlicingMode = capture.RetryWithoutSlicing
                ? ReflectionProbeTimeSlicingMode.NoTimeSlicing : ReflectionProbeTimeSlicingMode.IndividualFaces;
            capture.RenderId = capture.Rendering.IsCreated() ? probe.RenderProbe(capture.Rendering) : -1;
            capture.Suns = (Vector3[])runtime.TowardsSuns.Clone();
            capture.Changes = runtime.Changes;
            capture.DueSince = null;
            capture.Early = !runtime.CoarseShown;
            capture.Settings = SettingsOf(probe);
            capture.Light = (Vector4[])runtime.Multipliers.Clone();
            capture.StartedAt = now;
            capture.FramesWaiting = 0;
        }

        static void RetryLater(ReflectionProbe probe, Capture capture, double now) {
            if (!capture.RetryWithoutSlicing) {
                Debug.LogWarning($"Traced GI could not complete the reflection capture for {probe.name}. " +
                    $"It will retry without time slicing in {RetryDelay:0} seconds.", probe);
            }
            probe.timeSlicingMode = capture.Slicing;
            probe.exposureValue = capture.PreviousExposure;
            Destroy(capture.Rendering);
            capture.Rendering = null;
            capture.Light = null;
            capture.DueSince = now;
            capture.NextCaptureAt = now + RetryDelay;
            capture.RetryWithoutSlicing = true;
        }

        void Show(ReflectionProbe probe, Capture capture, double now) {
            RenderTexture old = capture.Shown;
            capture.Shown = capture.Rendering;
            capture.Rendering = null;
            capture.NextCaptureAt = now + MinInterval;
            capture.RetryWithoutSlicing = false;
            probe.timeSlicingMode = capture.Slicing;
            // Forward+ copies a probe into its atlas again when the count has changed.
            capture.Shown.IncrementUpdateCount();
            probe.customBakedTexture = capture.Shown;
            Destroy(old);
            Count++;
        }

        public void Clear() {
            foreach (KeyValuePair<ReflectionProbe, Capture> pair in _captures) {
                Release(pair.Key, pair.Value);
            }
            _captures.Clear();
            Pending = false;
        }

        // A probe given a cubemap of its own meanwhile keeps it.
        static void Release(ReflectionProbe probe, Capture capture) {
            if (probe != null && capture.Shown != null && probe.customBakedTexture == capture.Shown) {
                probe.customBakedTexture = null;
            }
            if (probe != null && capture.Rendering != null) {
                probe.timeSlicingMode = capture.Slicing;
                probe.exposureValue = capture.PreviousExposure;
            }
            Destroy(capture.Shown);
            Destroy(capture.Rendering);
        }

        static void Destroy(RenderTexture texture) {
            if (texture == null) {
                return;
            }
            texture.Release();
            if (Application.isPlaying) {
                Object.Destroy(texture);
            } else {
                Object.DestroyImmediate(texture);
            }
        }
    }
}
