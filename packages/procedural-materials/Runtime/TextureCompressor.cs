using System;
using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Compresses a generated texture on the GPU: each 4 x 4 block is drawn as one pixel of a 128 bit target, and the
    /// blocks end up in a compressed texture: BC7 and BC5, or ASTC 4 x 4. Direct3D and Vulkan copy them there on the GPU
    /// (<see cref="Compress"/>). WebGPU has no such copy, so there they are read back and uploaded again, which takes some
    /// frames (<see cref="CompressThroughCpu"/>).
    /// </summary>
    // Kept on entering play mode: whether the log has already said that this device cannot compress, and tables that
    // never change.
    [NoAutoStaticsCleanup]
    static class TextureCompressor {
        const string ShaderResource = "ProceduralMaterials/Compress";
        const GraphicsFormat BlockTarget = GraphicsFormat.R32G32B32A32_UInt;
        public const int Bc7Pass = 0, Bc5Pass = 1, AstcColourPass = 2, AstcTwoPass = 3, AstcNormalPass = 4, ReadPass = 5,
            NormalFitsPass = 6, BytesPass = 7;

        static bool s_told;
        // What the probe of this build's normal encoding said, once asked.
        static bool? s_normalFits;
        static float[] s_astcEndpoints, s_astcTrits;

        /// <summary>Whether this device takes compressed blocks. Tested on Direct3D 12 and a Quest 3.</summary>
        public static bool Supported {
            get {
                GraphicsDeviceType device = SystemInfo.graphicsDeviceType;
                bool copies = (device == GraphicsDeviceType.Direct3D11 || device == GraphicsDeviceType.Direct3D12 || Astc)
                    && (SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0;
                bool reads = ThroughCpu && SystemInfo.supportsAsyncGPUReadback && (SamplesBc || SamplesAstc);
                bool supported = (copies || reads) && SystemInfo.IsFormatSupported(BlockTarget, GraphicsFormatUsage.Render);
                if (!supported && !s_told) {
                    s_told = true;
                    Debug.Log($"Procedural Materials cannot compress textures on {device} yet: they take four times the memory.");
                }
                return supported;
            }
        }

        /// <summary>Whether blocks reach their texture through the CPU: <see cref="CompressThroughCpu"/>.</summary>
        public static bool ThroughCpu => ForceThroughCpu || SystemInfo.graphicsDeviceType == GraphicsDeviceType.WebGPU;

        /// <summary>For the tests, which run the web's path on the device they have.</summary>
        internal static bool ForceThroughCpu { get; set; }

        /// <summary>Whether this device's compressed textures are ASTC rather than BC, where blocks are copied.</summary>
        static bool Astc => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan && SamplesAstc;

        static bool SamplesAstc => SystemInfo.IsFormatSupported(GraphicsFormat.RGBA_ASTC4X4_SRGB, GraphicsFormatUsage.Sample);

        static bool SamplesBc => SystemInfo.IsFormatSupported(GraphicsFormat.RGBA_BC7_SRGB, GraphicsFormatUsage.Sample)
            && SystemInfo.IsFormatSupported(GraphicsFormat.RG_BC5_UNorm, GraphicsFormatUsage.Sample);

        /// <summary>
        /// The compressed format of a texture and the pass that writes its blocks.
        /// </summary>
        /// <param name="twoChannels">Whether this build reads a normal's x and y where BC5 keeps them. Where it does not,
        /// a BC normal map is BC7, which holds all four channels. The ASTC pass follows the encoding by itself.</param>
        internal static (GraphicsFormat format, int pass) Choose(bool srgb, bool normal, bool astc, bool twoChannels) {
            if (astc) {
                return (srgb ? GraphicsFormat.RGBA_ASTC4X4_SRGB : GraphicsFormat.RGBA_ASTC4X4_UNorm,
                    normal ? AstcNormalPass : AstcColourPass);
            }
            if (normal && twoChannels) {
                return (GraphicsFormat.RG_BC5_UNorm, Bc5Pass);
            }
            return (srgb ? GraphicsFormat.RGBA_BC7_SRGB : GraphicsFormat.RGBA_BC7_UNorm, Bc7Pass);
        }

        // Which family a browser's device gets. Desktops sample BC and phones ASTC; where one samples both, BC, except
        // for a normal map that BC5 cannot hold.
        static bool PrefersAstc(bool normal, bool twoChannels) =>
            SamplesAstc && (!SamplesBc || (normal && !twoChannels));

        /// <summary>Mipmaps down to the last that is still a whole block across.</summary>
        public static int Mips(int width, int height) {
            int count = 1;
            while (Mathf.Min(width, height) >> count >= 4) {
                count++;
            }
            return count;
        }

        /// <summary>
        /// A compressed copy of a target and its mipmaps. The size must be a power of two of at least 4 each way. An sRGB
        /// target gives an sRGB texture.
        /// </summary>
        /// <param name="normal">Whether it is a normal map, stored as DtNormal stores one.</param>
        public static Texture2D Compress(RenderTexture source, bool normal) {
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            (GraphicsFormat format, int pass) = Choose(srgb, normal, Astc, !normal || Astc || NormalFitsTwoChannels());
            Texture2D result = Empty(source, format);
            result.Apply(false, true);

            RenderTexture[] targets = EncodeMips(source, result.mipmapCount, pass);
            for (int mip = 0; mip < targets.Length; mip++) {
                // The region is in the source's pixels, which are the destination's blocks.
                Graphics.CopyTexture(targets[mip], 0, 0, 0, 0, targets[mip].width, targets[mip].height, result, 0, mip, 0, 0);
            }
            foreach (RenderTexture target in targets) {
                Release(target);
            }
            return result;
        }

        /// <summary>
        /// As <see cref="Compress"/>, with the blocks read back from the GPU and uploaded again, for devices that cannot
        /// copy them. The source is read before this returns, and may be destroyed then; the texture arrives some frames
        /// later.
        /// </summary>
        public static async Awaitable<Texture2D> CompressThroughCpu(Texture source, bool normal) {
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            // Everything that reads the source comes before the first wait.
            bool twoChannels = true;
            RenderTexture copy = null;
            if (normal) {
                if (s_normalFits == null) {
                    // The source may be gone when the answer arrives: keep what it holds.
                    // In a target, which unlike a texture is not uploaded first.
                    copy = new RenderTexture(new RenderTextureDescriptor(source.width, source.height, source.graphicsFormat, GraphicsFormat.None) {
                        useMipMap = source.mipmapCount > 1, autoGenerateMips = false, mipCount = source.mipmapCount,
                    }) { hideFlags = HideFlags.HideAndDontSave };
                    copy.Create();
                    Graphics.CopyTexture(source, copy);
                    source = copy;
                    s_normalFits = await ProbeNormalEncoding();
                }
                twoChannels = s_normalFits.Value;
            }
            bool astc = PrefersAstc(normal, twoChannels);
            (GraphicsFormat format, int pass) = Choose(srgb, normal, astc, twoChannels);
            Texture2D result = Empty(source, format);
            // Scene unload can collect a texture held only by readback callbacks. Protect it until
            // the cache takes ownership or releases the result of a cancelled request.
            result.hideFlags = HideFlags.HideAndDontSave;
            RenderTexture[] targets = EncodeMips(source, result.mipmapCount, pass);
            for (int mip = 0; mip < targets.Length; mip++) {
                RenderTexture blocks = targets[mip];
                targets[mip] = AsBytes(blocks);
                Release(blocks);
            }
            if (copy != null) {
                Release(copy);
            }

            int waiting = targets.Length;
            bool failed = false;
            // Completed by the last block to arrive, rather than waited for frame by frame.
            var arrived = new AwaitableCompletionSource();
            for (int mip = 0; mip < targets.Length; mip++) {
                int level = mip;
                // The data is only there during the callback.
                AsyncGPUReadback.Request(targets[mip], 0, request => {
                    if (request.hasError) {
                        failed = true;
                    } else {
                        result.SetPixelData(request.GetData<byte>(), level);
                    }
                    if (--waiting == 0) {
                        arrived.SetResult();
                    }
                });
            }
            await arrived.Awaitable;
            foreach (RenderTexture target in targets) {
                Release(target);
            }
            if (failed) {
                Release(result);
                throw new InvalidOperationException($"Could not read back the {format} blocks of a texture.");
            }
            // Uploads, and frees the CPU's copy.
            result.Apply(false, true);
            return result;
        }

        /// <summary>
        /// A target of blocks, as <see cref="Encode"/> gives, as bytes in an ordinary target four times as wide. The caller
        /// releases it.
        /// </summary>
        internal static RenderTexture AsBytes(RenderTexture blocks) {
            var target = new RenderTexture(blocks.width * 4, blocks.height, 0, GraphicsFormat.R8G8B8A8_UNorm) {
                hideFlags = HideFlags.HideAndDontSave,
            };
            target.Create();
            var values = new MaterialPropertyBlock();
            values.SetTexture("_Blocks", blocks);
            Draw(target, BytesPass, values);
            return target;
        }

        static void Draw(RenderTexture target, int pass, MaterialPropertyBlock values = null) {
            var material = new Material(Resources.Load<Shader>(ShaderResource)) { hideFlags = HideFlags.HideAndDontSave };
            RenderTexture previous = RenderTexture.active;
            using (var commands = new CommandBuffer { name = "Procedural Materials Compress" }) {
                commands.BeginSample(commands.name);
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, values);
                commands.EndSample(commands.name);
                Graphics.ExecuteCommandBuffer(commands);
            }
            RenderTexture.active = previous;
            Release(material);
        }

        static Texture2D Empty(Texture source, GraphicsFormat format) => new Texture2D(source.width, source.height, format,
            Mips(source.width, source.height), TextureCreationFlags.MipChain | TextureCreationFlags.DontInitializePixels);

        static RenderTexture[] EncodeMips(Texture source, int mips, int pass) {
            RenderTexture previous = RenderTexture.active;
            var targets = new RenderTexture[mips];
            for (int mip = 0; mip < mips; mip++) {
                targets[mip] = Encode(source, mip, pass);
            }
            RenderTexture.active = previous;
            return targets;
        }

        /// <summary>
        /// Whether this build's shaders read a normal's x and y where BC5 keeps them. Asked of the GPU, since the answer is
        /// what the shaders were compiled with. Blocks until it is there: not for WebGPU, which cannot.
        /// </summary>
        internal static bool NormalFitsTwoChannels() {
            if (s_normalFits == null) {
                RenderTexture target = DrawProbe();
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(target);
                request.WaitForCompletion();
                s_normalFits = Answer(request);
                Release(target);
            }
            return s_normalFits.Value;
        }

        static async Awaitable<bool> ProbeNormalEncoding() {
            RenderTexture target = DrawProbe();
            var arrived = new AwaitableCompletionSource<bool>();
            AsyncGPUReadback.Request(target, 0, request => {
                try {
                    arrived.SetResult(Answer(request));
                } catch (Exception e) {
                    arrived.SetException(e);
                }
            });
            try {
                return await arrived.Awaitable;
            } finally {
                Release(target);
            }
        }

        static RenderTexture DrawProbe() {
            var target = new RenderTexture(1, 1, 0, GraphicsFormat.R8G8B8A8_UNorm) { hideFlags = HideFlags.HideAndDontSave };
            target.Create();
            Draw(target, NormalFitsPass);
            return target;
        }

        static bool Answer(AsyncGPUReadbackRequest request) => request.hasError
            ? throw new InvalidOperationException("Could not read back how this build encodes normals.")
            : request.GetData<byte>()[0] > 127;

        /// <summary>
        /// The blocks of a mip of a texture, a pixel each, as a pass writes them. The caller releases the target and sets
        /// <see cref="RenderTexture.active"/> back.
        /// </summary>
        internal static RenderTexture Encode(Texture source, int mip, int pass) {
            var material = new Material(Resources.Load<Shader>(ShaderResource)) { hideFlags = HideFlags.HideAndDontSave };
            var values = new MaterialPropertyBlock();
            values.SetTexture("_Source", source);
            values.SetFloat("_Mip", mip);
            values.SetFloat("_Srgb", GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat) ? 1f : 0f);
            if (pass == AstcColourPass || pass == AstcNormalPass) {
                values.SetFloatArray("_AstcEndpoints", s_astcEndpoints ??= AstcEndpointTable());
                values.SetFloatArray("_AstcTrits", s_astcTrits ??= AstcTritTable());
            }
            var descriptor = new RenderTextureDescriptor((source.width >> mip) / 4, (source.height >> mip) / 4, BlockTarget,
                GraphicsFormat.None);
            var target = new RenderTexture(descriptor) { hideFlags = HideFlags.HideAndDontSave };
            target.Create();
            using (var commands = new CommandBuffer { name = "Procedural Materials Compress" }) {
                commands.BeginSample(commands.name);
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, values);
                commands.EndSample(commands.name);
                Graphics.ExecuteCommandBuffer(commands);
            }
            Release(material);
            return target;
        }

        // The ASTC colour block's endpoints have 192 levels, each coded as a trit and six bits that spread unevenly over
        // 0 to 255. This is the value of one, as the specification has the decoder work it out.
        static int AstcEndpoint(int trit, int bits) {
            int flip = (bits & 1) != 0 ? 0x1FF : 0;
            int high = bits >> 1;
            int value = (trit * 5 + ((high << 4) | (high >> 4))) ^ flip;
            return (flip & 0x80) | (value >> 2);
        }

        // As Compress.shader's _AstcEndpoints.
        static float[] AstcEndpointTable() {
            var table = new float[256];
            for (int wanted = 0; wanted < 256; wanted++) {
                int best = 256;
                for (int code = 0; code < 192; code++) {
                    int value = AstcEndpoint(code >> 6, code & 63);
                    if (Mathf.Abs(value - wanted) < best) {
                        best = Mathf.Abs(value - wanted);
                        table[wanted] = value | (code << 8);
                    }
                }
            }
            return table;
        }

        // As Compress.shader's _AstcTrits. The specification says how the decoder takes five trits from eight bits: the
        // table is that read backwards, with the lowest code where several give the same trits.
        static float[] AstcTritTable() {
            var table = new float[243];
            for (int code = 255; code >= 0; code--) {
                int c, t3, t4;
                if (((code >> 2) & 7) == 7) {
                    c = ((code >> 5) << 2) | (code & 3);
                    t4 = t3 = 2;
                } else {
                    c = code & 31;
                    bool two = ((code >> 5) & 3) == 3;
                    t4 = two ? 2 : code >> 7;
                    t3 = two ? code >> 7 : (code >> 5) & 3;
                }
                int t0, t1, t2;
                if ((c & 3) == 3) {
                    t2 = 2;
                    t1 = c >> 4;
                    t0 = (((c >> 3) & 1) << 1) | ((c >> 2) & ~(c >> 3) & 1);
                } else if (((c >> 2) & 3) == 3) {
                    t2 = 2;
                    t1 = 2;
                    t0 = c & 3;
                } else {
                    t2 = c >> 4;
                    t1 = (c >> 2) & 3;
                    t0 = (((c >> 1) & 1) << 1) | (c & ~(c >> 1) & 1);
                }
                table[t0 + 3 * t1 + 9 * t2 + 27 * t3 + 81 * t4] = code;
            }
            return table;
        }

        static void Release(UnityEngine.Object target) {
            if (Application.isPlaying) {
                UnityEngine.Object.Destroy(target);
            } else {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }
    }
}
