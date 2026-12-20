using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// The volume's reflection probes (Docs/texel-linked-realtime-gi/design.md, Reflection probes): every enabled probe in its box
    /// of type Custom with no cubemap of its own is rendered into memory in Play mode, and again once the light around it has
    /// changed enough. One probe at a time, a face a frame. Nothing is written to a file or saved with the scene.
    /// </summary>
    sealed class TexelLinkedGiReflectionCaptures {
        // Marks a cubemap as one of these, so that one left on a probe (a probe duplicated while it shows one) does not
        // count as the probe's own.
        internal const string TextureName = "Texel Linked GI reflection capture";
        /// <summary>The change of its room's mean light, as a share of the brighter, that makes a probe's picture old.</summary>
        public const float ChangedLight = 0.25f;
        /// <summary>
        /// How far the directional lights turn, in degrees, before every picture is old: for sunlit patches and shadows that moved
        /// without changing their room's light.
        /// </summary>
        public const float SunTurn = 15f;
        // A room's light is followed over about this long, in seconds, so that a flickering candle is its mean.
        const double SmoothTime = 1.0;
        // A room's light this near its mean over that time is steady enough for a picture, as a share of the brighter.
        const float SteadyLight = 0.1f;
        // A capture due this long, in seconds, is taken however the light moves.
        const double MaxWait = 5.0;
        // A probe rests this long after finishing a capture, even if the light changed during that capture.
        const double MinInterval = 2.0;
        // Unity normally finishes an individual-face capture in eight frames. Allow time for slow frames, then
        // give another probe the slot. Retry with all faces in one frame in case time slicing did not advance.
        const double CaptureTimeout = 5.0;
        const int CaptureFrameLimit = 16;
        const double RetryDelay = 10.0;

        sealed class Capture {
            public RenderTexture Shown, Rendering;
            public int RenderId;
            // What it was taken in: its room's light, where the suns shone, and the probe's settings. Taken: whether it was at all.
            public bool Taken;
            public Vector3 Light, Sun;
            public Hash128 Settings;
            // When the capture became due, or null while it is not.
            public double? DueSince;
            // The probe's own settings, put back when the capture is done.
            public ReflectionProbeTimeSlicingMode Slicing;
            public bool Dynamic;
            public float PreviousExposure;
            public double StartedAt;
            public double NextCaptureAt;
            public int FramesWaiting;
            public bool RetryWithoutSlicing;
        }

        readonly TexelLinkedGiRuntime _runtime;
        readonly TexelLinkedGiView.RoomBox[] _boxes;
        readonly int _exterior;
        readonly Dictionary<ReflectionProbe, Capture> _captures = new Dictionary<ReflectionProbe, Capture>();
        readonly List<ReflectionProbe> _dropped = new List<ReflectionProbe>();
        readonly HashSet<ReflectionProbe> _found = new HashSet<ReflectionProbe>();
        // Per room, the exterior last, its mean light smoothed over SmoothTime.
        readonly Vector3[] _smooth;
        bool _followed;
        bool _saidOff;
        double _last;

        public TexelLinkedGiReflectionCaptures(TexelLinkedGiRuntime runtime, TexelLinkedGiView.RoomBox[] boxes) {
            _runtime = runtime;
            _boxes = boxes;
            _exterior = runtime.RoomLight.Length - 1;
            _smooth = new Vector3[runtime.RoomLight.Length];
        }

        /// <summary>Captures finished.</summary>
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

        /// <summary>Shows the capture that has finished, or starts the one due the longest. Call once a frame.</summary>
        public void Step(double now) {
            // No light has been bounced and read back yet, so a picture would be of the dark.
            if (_runtime.RoomLightVersion == 0) {
                return;
            }
            // Unity takes the request and never renders it.
            if (!QualitySettings.realtimeReflectionProbes) {
                if (!_saidOff && _captures.Count > 0) {
                    _saidOff = true;
                    Debug.LogWarning("Texel Linked GI cannot render the reflection probes, as Realtime Reflection Probes is off in the quality level "
                        + $"{QualitySettings.names[QualitySettings.GetQualityLevel()]}. Turn it on, or give the probes cubemaps of their own.");
                }
                return;
            }
            float blend = _followed ? 1f - Mathf.Exp((float)((_last - now) / SmoothTime)) : 1f;
            _followed = true;
            _last = now;
            for (int room = 0; room < _smooth.Length; room++) {
                _smooth[room] = Vector3.Lerp(_smooth[room], _runtime.RoomLight[room], blend);
            }
            Vector3 sun = Sun();
            bool rendering = false;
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
                    } else if (capture.RenderId < 0 ||
                        (++capture.FramesWaiting >= CaptureFrameLimit && now - capture.StartedAt >= CaptureTimeout)) {
                        RetryLater(probe, capture, now);
                    } else {
                        rendering = true;
                    }
                    continue;
                }
                int room = RoomOf(probe);
                if (capture.Taken && capture.Settings == SettingsOf(probe) && !Differs(capture.Light, _smooth[room], ChangedLight)
                    && Vector3.Angle(capture.Sun, sun) < SunTurn) {
                    capture.DueSince = null;
                    continue;
                }
                capture.DueSince ??= now;
                double waited = now - capture.DueSince.Value;
                // Waits for the bounces that follow a change, which are soon over, also where the light is steady at first.
                bool steady = waited >= SmoothTime && !Differs(_smooth[room], _runtime.RoomLight[room], SteadyLight);
                if (now >= capture.NextCaptureAt && (steady || waited >= MaxWait)
                    && (nextCapture == null || capture.DueSince < nextCapture.DueSince)) {
                    nextProbe = probe;
                    nextCapture = capture;
                }
            }
            if (!rendering && nextCapture != null) {
                Start(nextProbe, nextCapture, sun, now);
            }
        }

        /// <summary>Makes every probe due again.</summary>
        public void Invalidate() {
            foreach (Capture capture in _captures.Values) {
                capture.Taken = false;
            }
        }

        int RoomOf(ReflectionProbe probe) => TexelLinkedGiView.RoomAt(_boxes, probe.transform.position, _exterior);

        // Whether two lights differ by more than a share of the brighter.
        static bool Differs(Vector3 a, Vector3 b, float share) {
            float change = 0f, largest = 0f;
            for (int c = 0; c < 3; c++) {
                change = Mathf.Max(change, Mathf.Abs(a[c] - b[c]));
                largest = Mathf.Max(largest, Mathf.Abs(a[c]), Mathf.Abs(b[c]));
            }
            return change > share * largest;
        }

        // Where the directional lights shine, the brightest counting most; zero for none, whose angle to anything is 0: their
        // coming and going shows in the rooms' light.
        Vector3 Sun() {
            Vector3 sum = Vector3.zero;
            foreach (TexelLinkedGiRuntime.DrawnLight light in _runtime.Lights) {
                if (light.Source.Kind == TexelLinkedGiLights.Kind.Directional) {
                    sum += light.Source.Forward * Mathf.Max(light.Colour.x, light.Colour.y, light.Colour.z);
                }
            }
            return sum.normalized;
        }

        // What decides the picture. The box and blend distance only decide where it is used.
        static Hash128 SettingsOf(ReflectionProbe probe) {
            var hash = new Hash128();
            Vector3 position = probe.transform.position;
            hash.Append(Mathf.RoundToInt(position.x * 100f));
            hash.Append(Mathf.RoundToInt(position.y * 100f));
            hash.Append(Mathf.RoundToInt(position.z * 100f));
            hash.Append(probe.resolution);
            hash.Append(probe.hdr ? 1 : 0);
            hash.Append(probe.nearClipPlane);
            hash.Append(probe.farClipPlane);
            hash.Append(probe.cullingMask);
            hash.Append((int)probe.clearFlags);
            Color background = probe.backgroundColor;
            hash.Append(background.r);
            hash.Append(background.g);
            hash.Append(background.b);
            return hash;
        }

        void Start(ReflectionProbe probe, Capture capture, Vector3 sun, double now) {
            // No depth: Unity draws the faces elsewhere and copies them here, and WebGPU refuses the smaller mips, which are drawn here,
            // beside a depth buffer of the full size.
            var descriptor = new RenderTextureDescriptor(probe.resolution, probe.resolution,
                probe.hdr ? RenderTextureFormat.DefaultHDR : RenderTextureFormat.Default, 0) {
                dimension = TextureDimension.Cube, useMipMap = true, autoGenerateMips = false,
            };
            capture.Rendering = new RenderTexture(descriptor) {
                name = TextureName, hideFlags = HideFlags.DontSave, filterMode = FilterMode.Trilinear,
            };
            capture.Rendering.Create();
            capture.Slicing = probe.timeSlicingMode;
            capture.Dynamic = probe.renderDynamicObjects;
            capture.PreviousExposure = probe.exposureValue;
            // Off, only what is Reflection Probe Static is drawn, and a room whose walls are not is missing from its own picture.
            probe.renderDynamicObjects = true;
            probe.timeSlicingMode = capture.RetryWithoutSlicing
                ? ReflectionProbeTimeSlicingMode.NoTimeSlicing : ReflectionProbeTimeSlicingMode.IndividualFaces;
            capture.RenderId = capture.Rendering.IsCreated() ? probe.RenderProbe(capture.Rendering) : -1;
            capture.Taken = true;
            capture.Light = _smooth[RoomOf(probe)];
            capture.Sun = sun;
            capture.Settings = SettingsOf(probe);
            capture.DueSince = null;
            capture.StartedAt = now;
            capture.FramesWaiting = 0;
        }

        static void RetryLater(ReflectionProbe probe, Capture capture, double now) {
            if (!capture.RetryWithoutSlicing) {
                Debug.LogWarning($"Texel Linked GI could not complete the reflection capture for {probe.name}. " +
                    $"It will retry without time slicing in {RetryDelay:0} seconds.", probe);
            }
            probe.timeSlicingMode = capture.Slicing;
            probe.renderDynamicObjects = capture.Dynamic;
            probe.exposureValue = capture.PreviousExposure;
            Destroy(capture.Rendering);
            capture.Rendering = null;
            capture.Taken = false;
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
            probe.renderDynamicObjects = capture.Dynamic;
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
        }

        // A probe given a cubemap of its own meanwhile keeps it.
        static void Release(ReflectionProbe probe, Capture capture) {
            if (probe != null && capture.Shown != null && probe.customBakedTexture == capture.Shown) {
                probe.customBakedTexture = null;
            }
            if (probe != null && capture.Rendering != null) {
                probe.timeSlicingMode = capture.Slicing;
                probe.renderDynamicObjects = capture.Dynamic;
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
