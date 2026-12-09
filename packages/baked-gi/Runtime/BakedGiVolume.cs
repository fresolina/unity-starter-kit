using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.BakedGi {
    /// <summary>
    /// The baked light of a scene's static geometry (Docs/baked-gi/design.md). The Editor builds the geometry into texels
    /// and bakes the light of each source alone, at unit strength: the emission, the sky's four patterns and every static
    /// light, in every state of the switches (doors) it depends on. At runtime this component composes them: the light
    /// texture is the sum of the layers, each times its light's colour and intensity and the weights of its switches, redone
    /// only when one of those changed, so switching, dimming or recolouring a light, changing the sky or opening a door
    /// costs one compute dispatch and nothing is traced. Surfaces read the texture with one fetch (Baked GI/Lit); moving
    /// objects read the probe of the room they stand in.
    /// </summary>
    // The volumes stay enabled into play mode (the demo enters it without a domain reload), so clearing the list would lose
    // them. Ids are shader property IDs, fixed for the process.
    [NoAutoStaticsCleanup]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Baked GI Volume")]
    public sealed class BakedGiVolume : MonoBehaviour {
        /// <summary>The global keyword that makes Baked GI/Lit read the light texture.</summary>
        public const string Keyword = "_BAKED_GI";
        /// <summary>The shader that reads the baked light: texel receivers through the light texture, moving objects from their room's probe.</summary>
        public const string LitShaderName = "Baked GI/Lit";
        /// <summary>
        /// A SubShader tag with which another shader says that it reads the baked light as Baked GI/Lit does (by including
        /// BakedGiLit.hlsl): "BakedGi" = "Lit". Without it, moving objects with that shader are given no light.
        /// </summary>
        public const string LightTag = "BakedGi";
        /// <summary>The most doorways (switches) a volume can have.</summary>
        public const int MaxDoorways = BakedGiBake.MaxSwitches;
        /// <summary>The most baked layers a volume composes at once; a bake with more terms shows the largest.</summary>
        const int MaxTerms = 128;
        const string ComputePath = "BakedGi/BakedGiCompose";
        // How often the scene is searched for moving objects that read the light, in frames.
        const int ReaderSearchInterval = 30;
        static readonly List<BakedGiVolume> s_volumes = new List<BakedGiVolume>();

        [Header("Build")]
        [Tooltip("The size of the box, centred on this object and aligned with the world's axes, whose static geometry " +
            "(renderers with Contribute Global Illumination) is built.")]
        [SerializeField] Vector3 _size = new Vector3(10f, 5f, 10f);

        [Tooltip("The size of a texel on a surface, in metres: the only level of detail. Each renderer's Scale In Lightmap " +
            "scales it. Smaller is sharper light and a larger bake. Build Geometry after changing it.")]
        [SerializeField, Min(0.05f)] float _texelSize = 0.25f;

        [Tooltip("How far contact occlusion reaches from where surfaces meet, in metres: how wide the shading along a corner " +
            "is. Short, it stays a line at the seam; long, it spreads into a broad band. Build again after changing it.")]
        [SerializeField, Range(0.02f, 1f)] float _occlusionRadius = 0.12f;

        [Tooltip("The doors whose state changes the light, up to four (Docs/baked-gi/design.md, Switches): every layer " +
            "they change is baked in each of their states. Build Geometry and Bake after changing them.")]
        [SerializeField] BakedGiSwitch[] _switches = Array.Empty<BakedGiSwitch>();

#if UNITY_EDITOR
        // Only the Editor reads what a build derived from the static geometry (the BVH and everything to trace it): a field
        // that does not exist in the player does not pull the asset into a build.
        [Header("Built")]
        [Tooltip("What Build Geometry derived from the static geometry, for the Editor's bake. It is not part of a player build.")]
        [SerializeField] TextAsset _builtData;
        internal TextAsset BuiltData => _builtData;
#endif

        [SerializeField, HideInInspector] MeshRenderer[] _receivers = Array.Empty<MeshRenderer>();

        [Header("Baked")]
        [Tooltip("The baked layers, written by Bake: what a build of the player holds of the light.")]
        [SerializeField] TextAsset _bake;

        [SerializeField, HideInInspector] Light[] _bakedLights = Array.Empty<Light>();

        [Tooltip("Rays traced per texel by each bake, for every layer and door state: more is less noise and a longer bake.")]
        [SerializeField, Min(1024)] int _bakeRaysPerTexel = 16384;

        [Header("Light")]
        [Tooltip("How much the emissive surfaces' own light, and what they bounce, is multiplied by. Their layer is baked once, " +
            "at their material's emission.")]
        [SerializeField, Min(0f)] float _emissionScale = 1f;

        [Header("Shading")]
        [Tooltip("Darken the indirect light and reflections where surfaces meet, in the corners and gaps finer than the texels: " +
            "contact occlusion, traced at build time four times finer than the texels, within Occlusion Radius. Off, the " +
            "texels' light is shown as it is.")]
        [SerializeField] bool _ambientOcclusion = true;

        [Tooltip("How dark contact occlusion is: the traced value raised to this power. 1 is as traced; above 1 deepens it, " +
            "most where it is already dark, at a seam or the foot of a thin leg; below 1 softens it.")]
        [SerializeField, Range(0f, 4f)] float _occlusionStrength = 2f;

        [Tooltip("How much contact occlusion also darkens the direct light, as URP's SSAO does by its Direct Lighting Strength: " +
            "0 leaves it to the lights' own shadows, 1 darkens it fully. Forward and Forward+ only.")]
        [SerializeField, Range(0f, 1f)] float _occlusionOnDirect = 0.5f;

        [Tooltip("Scale the reflections to the baked light, so a closed room does not mirror the bright sky (Docs/baked-gi/design.md, " +
            "Reflections). It evaluates the reflection probes a second time per pixel; off, the reflections are the probes' as they are.")]
        [SerializeField] bool _reflectionsFollowLight = true;

        // Loaded state.
        BakedGiBake _data;
        ComputeShader _compute;
        int _kernel;
        GraphicsBuffer _images;
        int _imageCount;
        RenderTexture _light;
        Texture2D _ao;
        Mesh[] _streams = Array.Empty<Mesh>();
        int[] _firstImage = Array.Empty<int>();
        string _status = "";

        readonly Vector4[] _terms = new Vector4[MaxTerms];
        readonly Vector4[] _applied = new Vector4[MaxTerms];
        int _termCount, _appliedCount = -1;
        readonly Vector4[] _roomSH = new Vector4[BakedGiBake.MaxRooms * 3];
        readonly Vector3[] _sky = new Vector3[4];
        bool _warnedTerms;

        readonly List<MeshRenderer> _readers = new List<MeshRenderer>();
        readonly Dictionary<MeshRenderer, int> _readerRooms = new Dictionary<MeshRenderer, int>();
        int _sinceReaderSearch = ReaderSearchInterval;

        public Bounds Bounds => new Bounds(transform.position, _size);
        public float TexelSize => _texelSize;
        /// <summary>The builder's levels of texels: one, the texel size.</summary>
        public int LevelCount => 1;
        public float OcclusionRadius => _occlusionRadius;
        /// <summary>The rooms are always found: they are what a moving object's probe and a door's two sides are.</summary>
        public bool SplitIntoRooms => true;
        public bool BuildRoomShading => true;
        public int BakeRaysPerTexel => _bakeRaysPerTexel;
        public TextAsset Bake => _bake;
        public IReadOnlyList<MeshRenderer> Receivers => _receivers;
        public IReadOnlyList<Light> BakedLights => _bakedLights;
        public IReadOnlyList<BakedGiSwitch> Switches => _switches;
        /// <summary>What the bake last said about itself when the volume loaded it, for the Inspector.</summary>
        public string Status => _status;
        /// <summary>Whether a bake is loaded and composed.</summary>
        public bool IsLoaded => _data != null && _light != null;
        /// <summary>The composed light texture, null while nothing is loaded.</summary>
        public RenderTexture LightTexture => _light;
        /// <summary>The layers composed from, and the variants of them, as the bake holds them.</summary>
        public int LayerCount => _data?.Layers.Length ?? 0;
        public int ImageCount => _images != null ? _imageCount : 0;
        /// <summary>The rooms the bake found, the exterior last.</summary>
        public int RoomCount => _data?.RoomCount ?? 0;

        public float OcclusionStrength {
            get => _occlusionStrength;
            set { _occlusionStrength = Mathf.Clamp(value, 0f, 4f); BindGlobals(); }
        }

        public float OcclusionOnDirect {
            get => _occlusionOnDirect;
            set { _occlusionOnDirect = Mathf.Clamp01(value); BindGlobals(); }
        }

        public bool AmbientOcclusion {
            get => _ambientOcclusion;
            set { _ambientOcclusion = value; BindGlobals(); }
        }

        public bool ReflectionsFollowLight {
            get => _reflectionsFollowLight;
            set { _reflectionsFollowLight = value; BindGlobals(); }
        }

        /// <summary>The volume that Baked GI/Lit reads: the first enabled one with its bake loaded, or null.</summary>
        internal static BakedGiVolume Active {
            get {
                foreach (BakedGiVolume volume in s_volumes) {
                    if (volume.IsLoaded) {
                        return volume;
                    }
                }
                return null;
            }
        }

        /// <summary>The doorways the build separates the rooms by: the switches, as listed.</summary>
        public int RoomDoorwayCount => _switches.Length;

        /// <summary>A doorway's plane, facing outward, and a point identifying the room behind it, in the world.</summary>
        public bool TryGetRoomDoorway(int index, out Plane plane, out Vector3 inside) {
            plane = default;
            inside = default;
            return index >= 0 && index < _switches.Length && _switches[index] != null && _switches[index].TryGetDoorway(out plane, out inside);
        }

        // A doorway's opening in the world: the middle of its bottom edge, its up and sideways directions, its size.
        internal (Vector3 bottom, Vector3 up, Vector3 right, Vector2 size) RoomOpening(int index) => _switches[index].Opening();

#if UNITY_EDITOR
        /// <summary>Replaces the built data and the renderers that read it. Called by the build; what was baked is out of date then.</summary>
        internal void SetBuilt(TextAsset data, MeshRenderer[] receivers) {
            Unload();
            _builtData = data;
            _receivers = receivers;
            if (isActiveAndEnabled) {
                Load();
            }
        }

        /// <summary>Hands the volume a bake and the lights it holds, by the indices of its light layers. Called by the bake.</summary>
        internal void SetBake(TextAsset bake, Light[] lights) {
            Unload();
            _bake = bake;
            _bakedLights = lights;
            if (isActiveAndEnabled) {
                Load();
            }
        }

        /// <summary>Sets the doors the light depends on, in their order. Called by the build and the bake.</summary>
        internal void SetSwitches(BakedGiSwitch[] switches) => _switches = switches;
#endif

        void OnEnable() {
            s_volumes.Add(this);
            Load();
        }

        void OnDisable() {
            s_volumes.Remove(this);
            Unload();
        }

        void OnValidate() {
            if (IsLoaded) {
                BindGlobals();
            }
        }

        void Update() {
            if (!IsLoaded) {
                return;
            }
            Compose();
            if (Active == this) {
                FindReaders();
            }
        }

        void Load() {
            _status = "";
            if (_bake == null) {
                return;
            }
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Baked GI needs compute shaders, which this platform does not support.", this);
                return;
            }
            _compute = Resources.Load<ComputeShader>(ComputePath);
            if (_compute == null) {
                Debug.LogError("Baked GI could not load its compute shader from Resources/BakedGi.", this);
                return;
            }
            try {
                _data = BakedGiBake.FromBytes(_bake.bytes);
            } catch (InvalidDataException e) {
                _status = e.Message;
                Debug.LogError($"{name}: {e.Message}", this);
                return;
            }
            if (_data.ReceiverUv.Length != _receivers.Length) {
                _status = $"The bake has {_data.ReceiverUv.Length} receivers and the volume lists {_receivers.Length}: build and bake again.";
                Debug.LogError($"{name}: {_status}", this);
                _data = null;
                return;
            }
            _kernel = _compute.FindKernel("Compose");
            CreateTextures();
            AttachStreams();
            _appliedCount = -1;
            _status = $"{_data.Layers.Length} layers in {_imageCount} images of {_data.Width} x {_data.Height}, {_data.RoomCount} rooms.";
            Compose();
            BindGlobals();
        }

        void CreateTextures() {
            int count = 0;
            _firstImage = new int[_data.Layers.Length];
            for (int l = 0; l < _data.Layers.Length; l++) {
                _firstImage[l] = count;
                count += _data.Layers[l].VariantCount;
            }
            // A buffer, not a texture array: R11G11B10 is not a format every device samples, and the compose pass only loads.
            _imageCount = Mathf.Max(1, count);
            int pixels = _data.Width * _data.Height;
            _images = new GraphicsBuffer(GraphicsBuffer.Target.Structured, _imageCount * pixels, 4) { name = "Baked GI layers" };
            for (int l = 0; l < _data.Layers.Length; l++) {
                for (int v = 0; v < _data.Layers[l].VariantCount; v++) {
                    _images.SetData(_data.Layers[l].Images[v], 0, (_firstImage[l] + v) * pixels, pixels);
                }
            }

            GraphicsFormat format = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32, GraphicsFormatUsage.LoadStore)
                ? GraphicsFormat.B10G11R11_UFloatPack32 : GraphicsFormat.R16G16B16A16_SFloat;
            _light = new RenderTexture(new RenderTextureDescriptor(_data.Width, _data.Height, format, GraphicsFormat.None) { enableRandomWrite = true }) {
                name = "Baked GI light", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            _light.Create();

            // Contact occlusion: R8, AoSide texels to a light texture pixel per axis, so one filtered fetch reads it.
            int side = BakedGiBake.AoSide;
            int width = _data.Width * side, height = _data.Height * side;
            var open = new byte[width * height];
            Array.Fill(open, (byte)255);
            for (int i = 0; i < _data.AoPixels.Length; i++) {
                int px = (int)(_data.AoPixels[i] & 0xFFFFu) * side, py = (int)(_data.AoPixels[i] >> 16) * side;
                for (int j = 0; j < side; j++) {
                    Array.Copy(_data.AoBlocks, (i * side + j) * side, open, (py + j) * width + px, side);
                }
            }
            _ao = new Texture2D(width, height, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Baked GI contact occlusion", filterMode = FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp,
            };
            _ao.SetPixelData(open, 0);
            _ao.Apply(false, true);
        }

        // Each receiver's UV1 in the atlas, as an additional vertex stream that overrides the mesh's own UV1 without
        // changing the mesh asset (Docs/baked-gi/design.md, Atlas). The streams are not saved with the scene: they are made at
        // every load from the bake.
        void AttachStreams() {
            _streams = new Mesh[_receivers.Length];
            for (int r = 0; r < _receivers.Length; r++) {
                MeshRenderer receiver = _receivers[r];
                if (receiver == null || !receiver.TryGetComponent(out MeshFilter filter) || filter.sharedMesh == null) {
                    continue;
                }
                Vector2[] uvs = _data.ReceiverUv[r];
                if (receiver.isPartOfStaticBatch) {
                    Debug.LogWarning($"{receiver.name} is statically batched, which drops its baked GI light: turn off its " +
                        "Batching Static (building the volume does). It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                if (filter.sharedMesh.vertexCount != uvs.Length) {
                    Debug.LogWarning($"{receiver.name}'s mesh has changed since the baked GI was built: build it again. " +
                        "It keeps URP's ambient light until then.", receiver);
                    continue;
                }
                var stream = new Mesh { name = $"{receiver.name} (baked GI UV1)", hideFlags = HideFlags.DontSave };
                stream.SetVertexBufferParams(uvs.Length, new VertexAttributeDescriptor(VertexAttribute.TexCoord1, VertexAttributeFormat.Float32, 2));
                stream.SetVertexBufferData(uvs, 0, 0, uvs.Length);
                stream.UploadMeshData(true);
                receiver.additionalVertexStreams = stream;
                receiver.SetShaderUserValue(1u);
                _streams[r] = stream;
            }
        }

        void Unload() {
            for (int r = 0; r < _streams.Length; r++) {
                if (_streams[r] == null) {
                    continue;
                }
                if (r < _receivers.Length && _receivers[r] != null) {
                    _receivers[r].additionalVertexStreams = null;
                    _receivers[r].SetShaderUserValue(0u);
                }
                DestroyUnityObject(_streams[r]);
            }
            _streams = Array.Empty<Mesh>();
            foreach (MeshRenderer reader in _readers) {
                if (reader != null) {
                    reader.SetShaderUserValue(0u);
                }
            }
            _readers.Clear();
            _readerRooms.Clear();
            _sinceReaderSearch = ReaderSearchInterval;
            if (_light != null) {
                _light.Release();
            }
            DestroyUnityObject(_light);
            _images?.Release();
                        DestroyUnityObject(_ao);
            _light = null;
            _images = null;
            _ao = null;
            _data = null;
            _appliedCount = -1;
            BindGlobals();
        }

        static void DestroyUnityObject(UnityEngine.Object o) {
            if (o == null) {
                return;
            }
            if (Application.isPlaying) {
                Destroy(o);
            } else {
                DestroyImmediate(o);
            }
        }

        // The sum of the layers: what each source's multiplier is now, times the weight of each of its variants by the
        // switches it depends on. Composed only when a term differs from the last compose.
        void Compose() {
            BuildTerms();
            bool same = _termCount == _appliedCount;
            for (int i = 0; same && i < _termCount; i++) {
                same = _terms[i] == _applied[i];
            }
            if (same) {
                return;
            }
            Array.Copy(_terms, _applied, MaxTerms);
            _appliedCount = _termCount;
            _compute.SetBuffer(_kernel, "_Images", _images);
            _compute.SetTexture(_kernel, "_Result", _light);
            _compute.SetVectorArray("_Terms", _terms);
            _compute.SetInt("_TermCount", _termCount);
            _compute.SetInts("_Size", _data.Width, _data.Height);
            _compute.Dispatch(_kernel, (_data.Width + 7) / 8, (_data.Height + 7) / 8, 1);
            if (Active == this) {
                Shader.SetGlobalVectorArray(Ids.RoomSH, _roomSH);
            }
        }

        void BuildTerms() {
            Array.Clear(_terms, 0, MaxTerms);
            Array.Clear(_roomSH, 0, _roomSH.Length);
            _termCount = 0;
            SkyMultipliers(new SHCoefficients(RenderSettings.ambientProbe), _sky);
            for (int l = 0; l < _data.Layers.Length; l++) {
                BakedGiBake.Layer layer = _data.Layers[l];
                Vector3 m;
                switch (layer.Source) {
                    case BakedGiBake.Source.Emission:
                        m = Vector3.one * _emissionScale;
                        break;
                    case BakedGiBake.Source.Sky:
                        m = layer.Index >= 0 && layer.Index < 4 ? _sky[layer.Index] : Vector3.zero;
                        break;
                    default:
                        m = layer.Index >= 0 && layer.Index < _bakedLights.Length ? BakedGiPlacement.Multiplier(_bakedLights[layer.Index]) : Vector3.zero;
                        break;
                }
                if (m == Vector3.zero) {
                    continue;
                }
                for (int v = 0; v < layer.VariantCount; v++) {
                    float weight = VariantWeight(layer.SwitchMask, v);
                    if (weight <= 1e-3f) {
                        continue;
                    }
                    if (_termCount == MaxTerms) {
                        if (!_warnedTerms) {
                            _warnedTerms = true;
                            Debug.LogWarning($"{name}: more than {MaxTerms} layers and variants are lit at once; the rest are left out.", this);
                        }
                        return;
                    }
                    _terms[_termCount++] = new Vector4(m.x * weight, m.y * weight, m.z * weight, _firstImage[l] + v);
                    Vector4[] sh = layer.RoomSH[v];
                    for (int i = 0; i < sh.Length; i++) {
                        float channel = (i % 3) switch { 0 => m.x, 1 => m.y, _ => m.z };
                        _roomSH[i] += sh[i] * (channel * weight);
                    }
                }
            }
        }

        // A variant's weight: the product over the layer's switches of how far the switch is open (the variant has it open)
        // or closed.
        float VariantWeight(uint mask, int variant) {
            float weight = 1f;
            int bit = 0;
            for (int s = 0; s < BakedGiBake.MaxSwitches; s++) {
                if ((mask & (1u << s)) == 0u) {
                    continue;
                }
                float open = s < _switches.Length && _switches[s] != null ? _switches[s].Open : 1f;
                weight *= ((variant >> bit) & 1) == 1 ? open : 1f - open;
                bit++;
            }
            return weight;
        }

        /// <summary>
        /// The sky's layers' multipliers for an ambient probe (Docs/baked-gi/design.md, Layers). URP's probe is stored convolved for
        /// diffuse light, so the sky's radiance in a direction d is, per colour, L0 + 1.5 L1 . d. The layers hold the light
        /// under the patterns 1, 1 + x, 1 + y and 1 + z, all non-negative so that their light is too; any such radiance is a sum of
        /// them: a0 + ax (1 + x) + ay (1 + y) + az (1 + z), with ax = 1.5 L1x and so on, and a0 = L0 - ax - ay - az. The
        /// multipliers may be negative; what they compose is the sky's light.
        /// </summary>
        internal static void SkyMultipliers(SHCoefficients sky, Vector3[] multipliers) {
            Vector4 r = sky.SHAr, g = sky.SHAg, b = sky.SHAb;
            var l0 = new Vector3(r.w, g.w, b.w);
            var ax = 1.5f * new Vector3(r.x, g.x, b.x);
            var ay = 1.5f * new Vector3(r.y, g.y, b.y);
            var az = 1.5f * new Vector3(r.z, g.z, b.z);
            multipliers[0] = l0 - ax - ay - az;
            multipliers[1] = ax;
            multipliers[2] = ay;
            multipliers[3] = az;
        }

        /// <summary>Points Baked GI/Lit at the active volume's light texture, or turns its keyword off when there is none.</summary>
        static void BindGlobals() {
            BakedGiVolume active = Active;
            BindShadowState(active != null);
            if (active == null) {
                Shader.DisableKeyword(Keyword);
                Shader.SetGlobalInteger(Ids.RoomCount, 0);
                return;
            }
            Shader.SetGlobalTexture(Ids.Light, active._light);
            Shader.SetGlobalTexture(Ids.Ao, active._ao);
            Shader.SetGlobalInteger(Ids.AoOn, active._ambientOcclusion ? 1 : 0);
            Shader.SetGlobalFloat(Ids.AoStrength, active._occlusionStrength);
            Shader.SetGlobalFloat(Ids.AoDirect, active._occlusionOnDirect);
            Shader.SetGlobalInteger(Ids.ReflectionsFollowLight, active._reflectionsFollowLight ? 1 : 0);
            Shader.SetGlobalInteger(Ids.RoomCount, active._data.RoomCount);
            Shader.SetGlobalVectorArray(Ids.RoomSH, active._roomSH);
            Shader.EnableKeyword(Keyword);
        }

        // The render state of the shadow caster pass of Baked GI/Lit: while a volume lights the scene, both sides
        // (BakedGiShadowPass.hlsl), else URP's. Such a pass has Cull [_BakedGiShadowCull] and Offset [_BakedGiShadowSlope],
        // [_BakedGiShadowUnits], and declares none of the three as a property.
        static void BindShadowState(bool baked) {
            Shader.SetGlobalFloat(Ids.ShadowCull, (float)(baked ? CullMode.Off : CullMode.Back));
            // Cancels the depth bias URP sets around every shadow slice (slope 2.5, constant 1), and then moves casters 3
            // texels of slope towards the light, for lamps: BakedGiShadowPass.hlsl takes those back for the sun.
            Shader.SetGlobalFloat(Ids.ShadowSlope, baked ? -5.5f : 0f);
            Shader.SetGlobalFloat(Ids.ShadowUnits, baked ? -1f : 0f);
            Shader.SetGlobalFloat(Ids.ShadowTexels, baked ? ShadowTexels() : 0f);
        }

        // The texels across one cascade of the main light's shadow map, as URP lays them out: for BakedGiShadowPass.hlsl.
        static float ShadowTexels() {
            if (GraphicsSettings.currentRenderPipeline is not UniversalRenderPipelineAsset pipeline) {
                return 0f;
            }
            return pipeline.mainLightShadowmapResolution / (pipeline.shadowCascadeCount > 1 ? 2f : 1f);
        }

        // A global nobody has set is zero, which for Cull means off: set them before anything renders.
#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void BindInitialShadowState() => BindShadowState(Active != null);

        // The probe readers: every so many frames, the renderers in the box with Baked GI/Lit that are not texel receivers
        // (small and moving objects); every frame, each is given the room it stands in (user value 2 + room).
        void FindReaders() {
            if (_data.RoomCount == 0) {
                return;
            }
            if (++_sinceReaderSearch >= ReaderSearchInterval) {
                _sinceReaderSearch = 0;
                foreach (MeshRenderer reader in _readers) {
                    if (reader != null) {
                        reader.SetShaderUserValue(0u);
                    }
                }
                _readers.Clear();
                var receivers = new HashSet<MeshRenderer>(_receivers);
                Bounds box = Bounds;
                foreach (MeshRenderer renderer in FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) {
                    if (receivers.Contains(renderer) || !renderer.enabled || !box.Contains(renderer.bounds.center)
                        || !Array.Exists(renderer.sharedMaterials, ReadsLight)) {
                        continue;
                    }
                    _readers.Add(renderer);
                }
                _readerRooms.Clear();
                foreach (MeshRenderer reader in _readers) {
                    _readerRooms.Add(reader, -1);
                }
            }
            int exterior = _data.RoomCount - 1;
            foreach (MeshRenderer reader in _readers) {
                if (reader == null) {
                    continue;
                }
                Vector3 position = reader.bounds.center;
                int room = _data.RoomAt(position);
                if (room < 0) {
                    room = _data.RoomAt(position + Vector3.up * 0.25f);
                }
                if (room < 0) {
                    // Beside a wall or in a doorway the grid knows no room: a reader that was in one stays there, and one that
                    // never was is outside.
                    room = _readerRooms.TryGetValue(reader, out int previous) && previous >= 0 ? previous : exterior;
                }
                _readerRooms[reader] = room;
                reader.SetShaderUserValue(2u + (uint)room);
            }
        }

        internal static bool ReadsLight(Material material) => material != null && material.shader != null
            && (material.shader.name == LitShaderName || material.GetTag(LightTag, false) == "Lit");

        void OnDrawGizmosSelected() {
            Gizmos.color = new Color(0.4f, 0.8f, 1f, 0.8f);
            Gizmos.DrawWireCube(transform.position, _size);
        }

        static class Ids {
            public static readonly int Light = Shader.PropertyToID("_BakedGiLight");
            public static readonly int Ao = Shader.PropertyToID("_BakedGiAo");
            public static readonly int AoOn = Shader.PropertyToID("_BakedGiAoOn");
            public static readonly int AoStrength = Shader.PropertyToID("_BakedGiAoStrength");
            public static readonly int AoDirect = Shader.PropertyToID("_BakedGiAoDirect");
            public static readonly int ReflectionsFollowLight = Shader.PropertyToID("_BakedGiReflectionsFollowLight");
            public static readonly int RoomSH = Shader.PropertyToID("_BakedGiRoomSH");
            public static readonly int RoomCount = Shader.PropertyToID("_BakedGiRoomCount");
            public static readonly int ShadowCull = Shader.PropertyToID("_BakedGiShadowCull");
            public static readonly int ShadowSlope = Shader.PropertyToID("_BakedGiShadowSlope");
            public static readonly int ShadowUnits = Shader.PropertyToID("_BakedGiShadowUnits");
            public static readonly int ShadowTexels = Shader.PropertyToID("_BakedGiShadowTexels");
        }
    }
}
