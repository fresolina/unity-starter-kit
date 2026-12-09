using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// Bakes a volume's light (Docs/baked-gi/design.md, Bake): the emission, the sky's four patterns and every static light (Mode
    /// Mixed), each converged alone by the ray engine, once for every combination of the switches' states, in the background
    /// on Editor updates a slice of time each. Each converged layer is composed at unit strength into the light texture and
    /// the rooms' probes, read back, and written next to the built data as the only thing a player needs. A layer a switch does
    /// not change is kept once.
    /// </summary>
    // Editor-only bake state, not play state: a bake runs from EditorApplication.update and must not lose s_job under its Tick,
    // and the file caches stay valid across play mode.
    [NoAutoStaticsCleanup]
    public static class BakedGiBaker {
        // Time spent per Editor update, in milliseconds: frames are recorded and run until it is used up.
        const int SliceMilliseconds = 100;
        // Records traced per frame at most: the whole volume, below the 65,535 thread groups a dispatch may have. A frame is
        // waited for, and the budget follows its time: doubled while a frame takes under FrameTargetMs and halved when over
        // twice that, so that no frame keeps the GPU long enough for the driver to reset it (about 2 s on Windows), however
        // dear a ray is in the scene.
        const int BakeBudget = 65535;
        const int FirstBudget = 4096;
        const double FrameTargetMs = 100.0;
        // Updates composed with a layer alone before its light texture is read: the engine fades its records in over some.
        const int ComposeFrames = 24;
        // A switch changes a layer when the light texture differs between its two states by more than this share of the
        // layer's own light, summed over the texels: the rays of two bakes differ by noise below it.
        const float DependencyThreshold = 0.03f;
        const int Rays = 16384;

        sealed class Job {
            public BakedGiVolume Volume;
            public BakedGiData Data;
            public BakedGiSwitch[] Switches;
            public Light[] Baked;
            public BakedGiRuntime Runtime;
            public BakedGiLights Lights;
            public int Variant; // the combination being baked: bit s set, switch s open
            public int ProgressId;
            public int Frames;
            public float Progress;
            public Stopwatch Clock;
            public long RayCount;
            // Per layer (BakedGiLights.Layers), per variant: its light texture and its rooms' probes.
            public uint[][][] Images;
            public Vector4[][][] RoomSH;
            public byte[] Ao;
            public int[] RoomByCell;
            public int RoomCount;
        }

        static Job s_job;

        /// <summary>Whether a bake is running; one at a time.</summary>
        public static bool Baking => s_job != null;

        /// <summary>The running bake's volume, and how far it has come, 0 to 1.</summary>
        public static BakedGiVolume Volume => s_job?.Volume;
        public static float Progress => s_job?.Progress ?? 0f;

        /// <summary>
        /// The lights a bake of this scene holds: lights in the GI whose Mode is Mixed and whose component is enabled, at
        /// most eight. Their GameObject may be inactive: a light switched on by activating its object is baked too, and
        /// its layer is composed with its multiplier when it comes on.
        /// </summary>
        public static Light[] StaticLights() => Object.FindObjectsByType<Light>(FindObjectsInactive.Include)
            .Where(IsStatic)
            .OrderBy(l => l.name, StringComparer.Ordinal).Take(BakedGiLights.MaxLights).ToArray();

        static bool IsStatic(Light light) =>
            light.enabled && BakedGiPlacement.InGi(light) && light.lightmapBakeType == LightmapBakeType.Mixed;

        /// <summary>The switches a bake of this volume holds: its listed ones, up to <see cref="BakedGiBake.MaxSwitches"/>.</summary>
        public static BakedGiSwitch[] SwitchesOf(BakedGiVolume volume) => volume.Switches.Take(BakedGiBake.MaxSwitches).ToArray();

        // The last bake read and the last built data hashed, kept while their files are unchanged: the inspector asks
        // every time it draws, and a megabyte of built data is not hashed again each time.
        static (string path, DateTime written, BakedGiBake bake) s_bakeCache;
        static (string path, DateTime written, ulong hash) s_dataCache;

        /// <summary>
        /// Why a volume's bake no longer holds what it would bake now, one reason each, or none: built again since, a
        /// baked light moved or no longer static, a static light not in it (Docs/baked-gi/design.md, Bake). A light's colour,
        /// intensity and Indirect Multiplier are not part of a bake, nor the sky: its layers hold for any sky.
        /// </summary>
        public static List<string> StaleReasons(BakedGiVolume volume) {
            var reasons = new List<string>();
            if (volume.Bake == null || volume.BuiltData == null) {
                return reasons;
            }
            BakedGiBake bake;
            try {
                bake = Read(volume.Bake);
            } catch (InvalidDataException e) {
                reasons.Add(e.Message);
                return reasons;
            }
            if (bake.BuildHash != DataHash(volume.BuiltData)) {
                reasons.Add("built again since the bake");
            }
            if (bake.SwitchNames.Length != SwitchesOf(volume).Length) {
                reasons.Add("the volume's switches changed");
            }
            var baked = new HashSet<Light>();
            foreach (BakedGiBake.Layer layer in bake.Layers) {
                if (layer.Source != BakedGiBake.Source.Light) {
                    continue; // emission and the sky's patterns hold for any sky
                }
                Light light = layer.Index >= 0 && layer.Index < volume.BakedLights.Count ? volume.BakedLights[layer.Index] : null;
                if (light == null) {
                    reasons.Add("a baked light has been deleted");
                    continue;
                }
                baked.Add(light);
                if (!IsStatic(light)) {
                    reasons.Add($"{light.name} is no longer a static light in the GI (component enabled, Mode Mixed, Indirect Multiplier above 0)");
                } else if (BakedGiPlacement.Moved(layer.Placement, BakedGiPlacement.Of(light))) {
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

        static BakedGiBake Read(TextAsset asset) {
            string path = AssetDatabase.GetAssetPath(asset);
            DateTime written = File.GetLastWriteTimeUtc(Path.GetFullPath(path));
            if (s_bakeCache.bake == null || s_bakeCache.path != path || s_bakeCache.written != written) {
                s_bakeCache = (path, written, BakedGiBake.FromBytes(asset.bytes));
            }
            return s_bakeCache.bake;
        }

        internal static ulong DataHash(TextAsset asset) {
            string path = AssetDatabase.GetAssetPath(asset);
            DateTime written = File.GetLastWriteTimeUtc(Path.GetFullPath(path));
            if (s_dataCache.path != path || s_dataCache.written != written) {
                s_dataCache = (path, written, BakedGiBake.Hash(asset.bytes));
            }
            return s_dataCache.hash;
        }

        /// <summary>Starts baking a volume in the background. Throws when it has no built data or a bake is running.</summary>
        public static void Start(BakedGiVolume volume) {
            if (s_job != null) {
                throw new InvalidOperationException("A baked GI bake is already running.");
            }
            if (BakedGiBuildJob.Building) {
                throw new InvalidOperationException("A baked GI build is running: wait for it or cancel it before baking.");
            }
            if (volume.BuiltData == null) {
                throw new InvalidOperationException($"{volume.name} is not built: build it before baking.");
            }
            BakedGiData data = BakedGiData.FromBytes(volume.BuiltData.bytes);
            BakedGiSwitch[] switches = SwitchesOf(volume);
            Light[] baked = StaticLights();
            int layers = BakedGiLights.Layers;
            var job = new Job {
                Volume = volume, Data = data, Baked = baked, Switches = switches,
                Images = new uint[layers][][], RoomSH = new Vector4[layers][][],
                Clock = Stopwatch.StartNew(),
            };
            for (int l = 0; l < layers; l++) {
                job.Images[l] = new uint[1 << switches.Length][];
                job.RoomSH[l] = new Vector4[1 << switches.Length][];
            }
            job.ProgressId = UnityEditor.Progress.Start($"Baking GI: {volume.name}",
                $"the sky, emission and {baked.Length} static light{(baked.Length == 1 ? "" : "s")}, {1 << switches.Length} door state{(switches.Length == 0 ? "" : "s")}");
            UnityEditor.Progress.RegisterCancelCallback(job.ProgressId, () => {
                Stop(UnityEditor.Progress.Status.Canceled);
                return true;
            });
            s_job = job;
            BeginVariant(job);
            EditorApplication.update += Tick;
        }

        /// <summary>Stops the running bake, writing nothing.</summary>
        public static void Cancel() => Stop(UnityEditor.Progress.Status.Canceled);

        // A fresh engine for the combination of the switches' states: closed doors are slabs in the light's way.
        static void BeginVariant(Job job) {
            job.Runtime?.Dispose();
            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            job.Runtime = new BakedGiRuntime(compute, job.Data, roomProbes: true) {
                RaysPerTexel = job.Volume.BakeRaysPerTexel, Budget = FirstBudget, ProbeBudget = int.MaxValue,
            };
            job.Lights = new BakedGiLights(new HashSet<Light>(job.Baked).Contains, includeInactive: true);
            job.Frames = 0;
            SetSlabs(job);
        }

        static void SetSlabs(Job job) {
            var mins = new Vector4[BakedGiBake.MaxSwitches];
            var maxs = new Vector4[BakedGiBake.MaxSwitches];
            int count = 0;
            for (int s = 0; s < job.Switches.Length; s++) {
                if ((job.Variant & (1 << s)) != 0 || job.Switches[s] == null) {
                    continue;
                }
                Bounds slab = job.Switches[s].ClosedSlab();
                mins[count] = slab.min;
                maxs[count++] = slab.max;
            }
            Shader.SetGlobalInteger("_BakedGiSlabCount", count);
            Shader.SetGlobalVectorArray("_BakedGiSlabMins", mins);
            Shader.SetGlobalVectorArray("_BakedGiSlabMaxs", maxs);
        }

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
                    var commands = new CommandBuffer { name = "Baked GI bake" };
                    job.Runtime.Record(commands, BakedGiView.Off, 0, job.Lights.Occupied, moved, fresh, job.Lights.Data,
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
                        Harvest(job);
                        if (++job.Variant == 1 << job.Switches.Length) {
                            Finish(job);
                            return;
                        }
                        BeginVariant(job);
                    }
                }
            } catch (Exception e) {
                Debug.LogException(e, job.Volume);
                Stop(UnityEditor.Progress.Status.Failed);
                return;
            }
            // How far: the variants done, and in this one the records still listed for rays against them all, never going back.
            int listed = job.Runtime.LastListCounts.Sum();
            int layers = BitCount(job.Lights.Occupied);
            float done = 1f - Mathf.Clamp01(listed / (float)Mathf.Max(1, job.Runtime.RecordCount * layers));
            float variants = 1 << job.Switches.Length;
            job.Progress = Mathf.Max(job.Progress, (job.Variant + (job.Frames < 4 ? 0f : done)) / variants * 0.99f);
            UnityEditor.Progress.Report(job.ProgressId, job.Progress,
                $"door state {job.Variant + 1} of {variants}, {job.Frames:N0} frames, {job.Clock.Elapsed.TotalSeconds:F0} s");
        }

        // The converged engine's every layer, composed alone at unit strength: its light texture and its rooms' probes.
        static void Harvest(Job job) {
            BakedGiRuntime runtime = job.Runtime;
            BakedGiData data = job.Data;
            job.RayCount += runtime.RecordRays;
            uint occupied = job.Lights.Occupied | BakedGiLights.SkyMask;
            for (int layer = 0; layer < BakedGiLights.Layers; layer++) {
                if ((occupied & (1u << layer)) == 0u) {
                    continue;
                }
                var multipliers = new Vector4[BakedGiLights.Layers];
                multipliers[layer] = new Vector4(1f, 1f, 1f, 0f);
                runtime.ComposeMultipliers = multipliers;
                for (int i = 0; i < ComposeFrames; i++) {
                    var commands = new CommandBuffer { name = "Baked GI harvest" };
                    runtime.Record(commands, BakedGiView.Off, 0, occupied, 0u, 0u, job.Lights.Data, multipliers,
                        new SHCoefficients(RenderSettings.ambientProbe), true);
                    Graphics.ExecuteCommandBuffer(commands);
                    commands.Release();
                }
                // Kept by slot: the emission's 0, a light's 1 + its place in the baked lights, then the sky's: the engine may give lights
                // other layers in another variant.
                int slot = layer;
                if (layer > 0 && layer < BakedGiLights.LightLayers) {
                    slot = 1 + Array.IndexOf(job.Baked, job.Lights.LightOf(layer));
                    if (slot == 0) {
                        continue;
                    }
                }
                job.Images[slot][job.Variant] = ReadLight(runtime.LightTexture);
                job.RoomSH[slot][job.Variant] = ReadRooms(runtime.RoomLighting);
            }
            runtime.ComposeMultipliers = null;
            if (job.Variant == 0) {
                job.Ao = runtime.AoTexture != null ? ReadBytes(runtime.AoTexture) : Enumerable.Repeat((byte)255, data.AtlasWidth * data.AtlasHeight * BakedGiBake.AoSide * BakedGiBake.AoSide).ToArray();
                job.RoomByCell = (int[])runtime.RoomByCell.Clone();
                job.RoomCount = runtime.RoomProbeCount;
            }
        }

        // The light texture as R11G11B10 words, as the GPU stores them and the volume uploads them.
        static uint[] ReadLight(RenderTexture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            var floats = request.GetData<float>();
            var words = new uint[texture.width * texture.height];
            for (int i = 0; i < words.Length; i++) {
                words[i] = BakedGiPacking.Pack(new Vector3(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2]));
            }
            return words;
        }

        // The rooms' probes: a texture of three texels (the colours' SH) a row per room.
        static Vector4[] ReadRooms(RenderTexture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            var floats = request.GetData<float>();
            var sh = new Vector4[texture.width * texture.height];
            for (int i = 0; i < sh.Length; i++) {
                sh[i] = new Vector4(floats[i * 4], floats[i * 4 + 1], floats[i * 4 + 2], floats[i * 4 + 3]);
            }
            return sh;
        }

        static byte[] ReadBytes(Texture2D texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0);
            request.WaitForCompletion();
            return request.GetData<byte>().ToArray();
        }

        // Writes the baked layers next to the built data and hands them to the volume.
        static void Finish(Job job) {
            BakedGiVolume volume = job.Volume;
            BakedGiData data = job.Data;
            int switches = job.Switches.Length;
            var bake = new BakedGiBake {
                BuildHash = BakedGiBake.Hash(volume.BuiltData.bytes),
                Width = data.AtlasWidth, Height = data.AtlasHeight,
                ReceiverUv = data.ReceiverUv,
                SwitchNames = job.Switches.Select(s => s != null ? s.name : "").ToArray(),
            };
            SparseOcclusion(job.Ao, data.AtlasWidth, data.AtlasHeight, out bake.AoPixels, out bake.AoBlocks);
            Rooms(job, bake);

            var layers = new List<BakedGiBake.Layer>();
            var notes = new List<string>();
            uint occupied = BakedGiLights.SkyMask | 1u;
            for (int slot = 1; slot < BakedGiLights.LightLayers; slot++) {
                if (job.Images[slot][0] != null) {
                    occupied |= 1u << slot;
                }
            }
            for (int layer = 0; layer < BakedGiLights.Layers; layer++) {
                if ((occupied & (1u << layer)) == 0u || job.Images[layer][0] == null) {
                    continue;
                }
                var baked = new BakedGiBake.Layer();
                if (layer == 0) {
                    baked.Source = BakedGiBake.Source.Emission;
                } else if (layer >= BakedGiLights.SkyFirst) {
                    baked.Source = BakedGiBake.Source.Sky;
                    baked.Index = layer - BakedGiLights.SkyFirst;
                } else {
                    Light light = job.Baked[layer - 1];
                    baked.Source = BakedGiBake.Source.Light;
                    baked.Index = layer - 1;
                    baked.Placement = BakedGiPlacement.Of(light);
                }
                baked.SwitchMask = DependsOn(job.Images[layer], switches, out float worst);
                if (baked.SwitchMask != 0u) {
                    notes.Add($"{LayerName(baked, job.Baked)} follows {BakedGiBake.BitCount(baked.SwitchMask)} door{(BakedGiBake.BitCount(baked.SwitchMask) == 1 ? "" : "s")}");
                }
                int variants = baked.VariantCount;
                baked.Images = new uint[variants][];
                baked.RoomSH = new Vector4[variants][];
                for (int v = 0; v < variants; v++) {
                    // The variant's states of the switches the layer depends on; the others are as when open.
                    int full = (1 << switches) - 1, bit = 0;
                    for (int s = 0; s < switches; s++) {
                        if ((baked.SwitchMask & (1u << s)) == 0u) {
                            continue;
                        }
                        full = ((v >> bit) & 1) == 1 ? full | (1 << s) : full & ~(1 << s);
                        bit++;
                    }
                    baked.Images[v] = job.Images[layer][full];
                    baked.RoomSH[v] = job.RoomSH[layer][full];
                }
                layers.Add(baked);
            }
            bake.Layers = layers.ToArray();

            string dataPath = AssetDatabase.GetAssetPath(volume.BuiltData);
            string path = $"{Path.GetDirectoryName(dataPath).Replace('\\', '/')}/{volume.name} Bake.bakedgi.bytes";
            File.WriteAllBytes(Path.GetFullPath(path), bake.ToBytes());
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            var asset = AssetDatabase.LoadAssetAtPath<TextAsset>(path);

            Undo.RecordObject(volume, "Bake Baked GI");
            volume.SetSwitches(job.Switches);
            volume.SetBake(asset, job.Baked);
            EditorUtility.SetDirty(volume);
            UnityEditor.SceneManagement.EditorSceneManager.MarkSceneDirty(volume.gameObject.scene);
            int images = bake.Layers.Sum(l => l.VariantCount);
            Debug.Log($"Baked {volume.name}: the sky, emission and {job.Baked.Length} static light{(job.Baked.Length == 1 ? "" : "s")} " +
                $"({string.Join(", ", job.Baked.Select(l => l.name))}) in {1 << switches} door state{(switches == 0 ? "" : "s")}, " +
                $"{volume.BakeRaysPerTexel:N0} rays per texel, {job.RayCount / 1e6:F0}M rays in {job.Clock.Elapsed.TotalSeconds:F1} s; " +
                $"{bake.Layers.Length} layers in {images} textures of {bake.Width} x {bake.Height}, {bake.RoomCount} rooms, " +
                $"{new FileInfo(Path.GetFullPath(path)).Length / 1024:N0} KB." + (notes.Count > 0 ? " " + string.Join("; ", notes) + "." : ""), volume);
            Stop(UnityEditor.Progress.Status.Succeeded);
        }

        static string LayerName(BakedGiBake.Layer layer, Light[] baked) => layer.Source switch {
            BakedGiBake.Source.Emission => "emission",
            BakedGiBake.Source.Sky => $"sky {layer.Index}",
            _ => baked[layer.Index].name,
        };

        /// <summary>
        /// The switches a layer depends on, as a mask: those whose two states give light textures that differ, summed over
        /// the texels, by more than <see cref="DependencyThreshold"/> of the layer's own light, in any state of the others.
        /// <paramref name="worst"/> is the largest share found.
        /// </summary>
        internal static uint DependsOn(uint[][] images, int switches, out float worst) {
            uint mask = 0u;
            worst = 0f;
            for (int s = 0; s < switches; s++) {
                for (int v = 0; v < images.Length; v++) {
                    if ((v & (1 << s)) != 0) {
                        continue;
                    }
                    float share = Difference(images[v], images[v | (1 << s)]);
                    worst = Mathf.Max(worst, share);
                    if (share > DependencyThreshold) {
                        mask |= 1u << s;
                    }
                }
            }
            return mask;
        }

        static float Difference(uint[] a, uint[] b) {
            double difference = 0, total = 0;
            for (int i = 0; i < a.Length; i++) {
                Vector3 x = BakedGiPacking.Unpack(a[i]), y = BakedGiPacking.Unpack(b[i]);
                difference += Mathf.Abs(x.x - y.x) + Mathf.Abs(x.y - y.y) + Mathf.Abs(x.z - y.z);
                total += x.x + x.y + x.z;
            }
            return total > 0 ? (float)(difference / total) : 0f;
        }

        // Contact occlusion as only its blocks that hold some: the light texture pixels whose 4 x 4 square is not all open.
        static void SparseOcclusion(byte[] dense, int width, int height, out uint[] pixels, out byte[] blocks) {
            int side = BakedGiBake.AoSide, stride = width * side;
            var list = new List<uint>();
            var bytes = new List<byte>();
            for (int y = 0; y < height; y++) {
                for (int x = 0; x < width; x++) {
                    bool any = false;
                    for (int j = 0; j < side && !any; j++) {
                        for (int i = 0; i < side; i++) {
                            if (dense[(y * side + j) * stride + x * side + i] < 255) {
                                any = true;
                                break;
                            }
                        }
                    }
                    if (!any) {
                        continue;
                    }
                    list.Add((uint)x | ((uint)y << 16));
                    for (int j = 0; j < side; j++) {
                        for (int i = 0; i < side; i++) {
                            bytes.Add(dense[(y * side + j) * stride + x * side + i]);
                        }
                    }
                }
            }
            pixels = list.ToArray();
            blocks = bytes.ToArray();
        }

        // The rooms the engine made probes for, named by their cells, the exterior last, and the grid that finds the room at a point.
        static void Rooms(Job job, BakedGiBake bake) {
            BakedGiData data = job.Data;
            int exterior = job.RoomCount - 1;
            var names = new string[job.RoomCount];
            for (int cell = 0; cell < job.RoomByCell.Length; cell++) {
                if (job.RoomByCell[cell] >= 0) {
                    names[job.RoomByCell[cell]] = cell < data.CellNames.Length ? data.CellNames[cell] : $"Room {cell + 1}";
                }
            }
            names[exterior] = "Exterior";
            bake.RoomNames = names;
            bake.RoomOrigin = data.CellGridOrigin;
            bake.RoomDims = data.CellGridDims;
            bake.RoomSpacing = data.CellGridSpacing;
            bake.RoomVoxels = new byte[data.CellGrid.Length];
            for (int i = 0; i < bake.RoomVoxels.Length; i++) {
                int cell = data.CellGrid[i];
                bake.RoomVoxels[i] = cell == BakedGiData.NoCell || cell >= job.RoomByCell.Length || job.RoomByCell[cell] < 0
                    ? BakedGiBake.NoRoom : (byte)job.RoomByCell[cell];
            }
        }

        static void Stop(UnityEditor.Progress.Status status) {
            Job job = s_job;
            if (job == null) {
                return;
            }
            EditorApplication.update -= Tick;
            s_job = null;
            job.Runtime?.Dispose();
            Shader.SetGlobalInteger("_BakedGiSlabCount", 0);
            if (UnityEditor.Progress.Exists(job.ProgressId)) {
                UnityEditor.Progress.Finish(job.ProgressId, status);
            }
        }

        static int BitCount(uint mask) => BakedGiBake.BitCount(mask);
    }
}
