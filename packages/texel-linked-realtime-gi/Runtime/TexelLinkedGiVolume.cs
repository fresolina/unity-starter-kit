using System;
using System.Collections.Generic;
using System.IO;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Texel Linked Realtime GI for the static geometry in a box: diffuse light that bounces between surfaces, from lights
    /// that can all move and change. Bake it in the Editor (the Bake button): the bake stores how the surfaces see each
    /// other and the sky, never light. At runtime the lights are injected and the light is gathered once per frame on
    /// the GPU, and materials using Texel Linked GI/Lit read it as their ambient light. See Docs/texel-linked-realtime-gi/design.md.
    /// </summary>
    [AutoStaticsCleanup]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Rendering/Texel Linked GI Volume")]
    public sealed partial class TexelLinkedGiVolume : MonoBehaviour {
        /// <summary>The global keyword that makes Texel Linked GI/Lit read the light texture.</summary>
        public const string Keyword = "_TEXEL_LINKED_GI";

        static readonly List<TexelLinkedGiVolume> s_volumes = new List<TexelLinkedGiVolume>();

        [Header("Bake")]
        [Tooltip("The size of the box, centred on this object and aligned with the world's axes, whose static geometry " +
            "(renderers with Contribute Global Illumination) is baked.")]
        [SerializeField] Vector3 _size = new Vector3(10f, 5f, 10f);

        [Tooltip("The size of a light texel on a surface, in metres. Each renderer's Scale In Lightmap scales it.")]
        [SerializeField, Min(0.05f)] float _texelSize = 0.25f;

        [Tooltip("The size of a light texel on surfaces outside every room (no Texel Linked GI Room holds them), in metres: " +
            "bounce light outdoors is soft, so coarser texels cost less for the same look.")]
        [SerializeField, Min(0.05f)] float _exteriorTexelSize = 1f;

        [Tooltip("Rays traced from each texel at bake time. More gives less noise in how surfaces see each other and a " +
            "slower bake.")]
        [SerializeField, Range(64, 16384)] int _raysPerTexel = 4096;

        [Tooltip("The most links a texel keeps to the surfaces it sees, at most 64, what a Quest 3 gathers in its frame. Fewer " +
            "cost less at runtime; past them, the weakest links are coarsened, so far surfaces are seen through larger patches.")]
        [SerializeField, Range(8, 64)] int _linkBudget = 64;

        [Tooltip("How widely each ray's hit is spread over the surface it lands on, against how far apart the rays land " +
            "there. More gives coarser links, fewer of them and smoother light; less, sharper bounce and more noise.")]
        [SerializeField, Range(0.25f, 8f)] float _smoothing = 1f;

        [Header("Reading")]
        [Tooltip("Scale the reflections to the light received, so a closed room does not mirror the bright sky " +
            "(Docs/texel-linked-realtime-gi/design.md, Reading the light). It evaluates the reflection probes a second time per pixel; off, " +
            "the reflections are the probes' as they are.")]
        [SerializeField] bool _reflectionsFollowLight = true;

        [Header("Baked")]
        [Tooltip("The baked occlusion and materials, written by Bake. It holds no light.")]
        [SerializeField] TextAsset _bakedData;

        [SerializeField, HideInInspector] MeshRenderer[] _receivers = Array.Empty<MeshRenderer>();
        [SerializeField, HideInInspector] Vector4[] _receiverRects = Array.Empty<Vector4>();

        TexelLinkedGiRuntime _runtime;
        TexelLinkedGiLights _lights;
        CommandBuffer _commands;
        GraphicsBuffer _rects;

        /// <summary>The box whose static geometry is baked, in world space.</summary>
        public Bounds Bounds => new Bounds(transform.position, _size);
        public float TexelSize => _texelSize;
        public float ExteriorTexelSize => _exteriorTexelSize;
        public int RaysPerTexel => _raysPerTexel;
        public int LinkBudget => _linkBudget;
        public float Smoothing => _smoothing;
        public TextAsset BakedData => _bakedData;

        /// <summary>Whether Texel Linked GI/Lit scales the environment reflection to the light a surface receives.</summary>
        public bool ReflectionsFollowLight {
            get => _reflectionsFollowLight;
            set { _reflectionsFollowLight = value; BindGlobals(); }
        }
        /// <summary>True when baked data is loaded and the light is being updated.</summary>
        public bool IsRunning => _runtime != null;
        internal TexelLinkedGiRuntime Runtime => _runtime;
        internal IReadOnlyList<MeshRenderer> Receivers => _receivers;

        /// <summary>The volume Texel Linked GI/Lit reads: the first enabled one with its data loaded, or null.</summary>
        internal static TexelLinkedGiVolume Active {
            get {
                foreach (TexelLinkedGiVolume volume in s_volumes) {
                    if (volume._runtime != null) {
                        return volume;
                    }
                }
                return null;
            }
        }

        /// <summary>Replaces the baked data and the renderers that read it, and loads them. Called by the bake.</summary>
        internal void SetBaked(TextAsset data, MeshRenderer[] receivers, Vector4[] rects) {
            Unload();
            _bakedData = data;
            _receivers = receivers;
            _receiverRects = rects;
            if (isActiveAndEnabled) {
                Load();
            }
        }

        void OnEnable() {
            s_volumes.Add(this);
            RenderPipelineManager.beginContextRendering += OnBeginContextRendering;
            Load();
        }

        void OnDisable() {
            RenderPipelineManager.beginContextRendering -= OnBeginContextRendering;
            s_volumes.Remove(this);
            Unload();
        }

        void Load() {
            if (_bakedData == null) {
                return;
            }
            if (!SystemInfo.supportsComputeShaders) {
                Debug.LogWarning("Texel Linked GI needs compute shaders, which this platform does not support.", this);
                return;
            }
            if (SystemInfo.maxComputeBufferInputsCompute < TexelLinkedGiRuntime.StorageBuffers) {
                Debug.LogWarning($"Texel Linked GI needs {TexelLinkedGiRuntime.StorageBuffers} storage buffers in a compute shader, and "
                    + $"this device has {SystemInfo.maxComputeBufferInputsCompute}. It stays off.", this);
                return;
            }
            var compute = Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath);
            if (compute == null) {
                Debug.LogError("Texel Linked GI could not load its compute shader from Resources/TexelLinkedGi.", this);
                return;
            }
            TexelLinkedGiData data;
            try {
                data = Decode(_bakedData);
            } catch (InvalidDataException e) {
                Debug.LogError($"{name}: {e.Message}", this);
                return;
            }
            _runtime = new TexelLinkedGiRuntime(compute, data);
            _lights = new TexelLinkedGiLights();
            _commands = new CommandBuffer { name = "Texel Linked GI" };

            // Index 0 is no rect, so a renderer whose user value Unity left at 0 keeps URP's ambient light.
            var rects = new Vector4[_receivers.Length + 1];
            for (int i = 0; i < _receivers.Length && i < _receiverRects.Length; i++) {
                rects[i + 1] = _receiverRects[i];
                if (_receivers[i] != null) {
                    _receivers[i].SetShaderUserValue((uint)i + 1u);
                }
            }
            _rects = new GraphicsBuffer(GraphicsBuffer.Target.Structured, rects.Length, 16);
            _rects.SetData(rects);
            BindGlobals();
        }

        void Unload() {
            foreach (MeshRenderer receiver in _receivers) {
                if (receiver != null) {
                    receiver.SetShaderUserValue(0u);
                }
            }
            _runtime?.Dispose();
            _runtime = null;
            _rects?.Release();
            _rects = null;
            _commands?.Release();
            _commands = null;
            BindGlobals();
        }

#if UNITY_EDITOR
        // Decoded data kept in the Editor across Play mode, by asset and its contents' hash: entering Play mode decoded the
        // file again each time, which took most of Baked GI's entry time. Kept on entering Play mode, which reloads no
        // domain: that is what it is for.
        [NoAutoStaticsCleanup] static readonly Dictionary<string, (Hash128 hash, TexelLinkedGiData data)> s_decoded =
            new Dictionary<string, (Hash128, TexelLinkedGiData)>();
#endif

        // The data in a baked asset, from the Editor's cache where it was decoded before.
        static TexelLinkedGiData Decode(TextAsset asset) {
#if UNITY_EDITOR
            string path = UnityEditor.AssetDatabase.GetAssetPath(asset);
            if (!string.IsNullOrEmpty(path)) {
                Hash128 hash = UnityEditor.AssetDatabase.GetAssetDependencyHash(path);
                if (s_decoded.TryGetValue(path, out (Hash128 hash, TexelLinkedGiData data) cached) && cached.hash == hash) {
                    return cached.data;
                }
                TexelLinkedGiData decoded = TexelLinkedGiData.FromBytes(asset.bytes);
                s_decoded[path] = (hash, decoded);
                return decoded;
            }
#endif
            return TexelLinkedGiData.FromBytes(asset.bytes);
        }

        /// <summary>Points Texel Linked GI/Lit at the active volume's light, or turns its keyword off when there is none.</summary>
        internal static void BindGlobals() {
            TexelLinkedGiVolume active = Active;
            if (active == null) {
                Shader.DisableKeyword(Keyword);
                return;
            }
            Shader.SetGlobalTexture(Ids.Light, active._runtime.LightTexture);
            Shader.SetGlobalBuffer(Ids.Rects, active._rects);
            Shader.SetGlobalInteger(Ids.RectCount, active._rects.count);
            Shader.SetGlobalInteger(Ids.ReflectionsFollowLight, active._reflectionsFollowLight ? 1 : 0);
            Shader.EnableKeyword(Keyword);
        }

        // Once per frame, before any camera renders: the light doesn't depend on the view, so it is updated once for
        // every camera and both eyes.
        void OnBeginContextRendering(ScriptableRenderContext context, List<Camera> cameras) {
            if (_runtime == null || Active != this) {
                return;
            }
            int lightCount = _lights.Update();
            _commands.Clear();
            _runtime.Record(_commands, _lights.Data, lightCount, new SHCoefficients(RenderSettings.ambientProbe));
            context.ExecuteCommandBuffer(_commands);
        }

        void OnValidate() {
            if (Active == this) {
                BindGlobals();
            }
        }

        void OnDrawGizmosSelected() {
            Gizmos.color = new Color(1f, 0.8f, 0.3f, 0.8f);
            Gizmos.DrawWireCube(transform.position, _size);
        }

        static class Ids {
            public static readonly int Light = Shader.PropertyToID("_TexelLinkedGiLight");
            public static readonly int Rects = Shader.PropertyToID("_TexelLinkedGiRects");
            public static readonly int RectCount = Shader.PropertyToID("_TexelLinkedGiRectCount");
            public static readonly int ReflectionsFollowLight = Shader.PropertyToID("_TexelLinkedGiReflectionsFollowLight");
        }
    }
}
