using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.DynamicTextures {
    /// <summary>
    /// Compresses a generated texture on the GPU: each 4 x 4 block is drawn as one pixel of a 128 bit target and copied
    /// into a compressed texture. BC7 for colour with smoothness and BC5 for normals on Direct3D, ASTC 4 x 4 for both on
    /// Vulkan devices that sample it, such as a Quest.
    /// </summary>
    // Kept on entering play mode: whether the log has already said that this device cannot compress, and tables that
    // never change.
    [NoAutoStaticsCleanup]
    static class TextureCompressor {
        const string ShaderResource = "DynamicTextures/Compress";
        const GraphicsFormat BlockTarget = GraphicsFormat.R32G32B32A32_UInt;
        public const int Bc7Pass = 0, Bc5Pass = 1, AstcColourPass = 2, AstcTwoPass = 3, AstcNormalPass = 4, ReadPass = 5,
            BytesPass = 6;

        static bool s_told;
        static float[] s_astcEndpoints, s_astcTrits;

        /// <summary>Whether this device takes compressed blocks. Tested on Direct3D 12 and a Quest 3.</summary>
        public static bool Supported {
            get {
                GraphicsDeviceType device = SystemInfo.graphicsDeviceType;
                bool family = device == GraphicsDeviceType.Direct3D11 || device == GraphicsDeviceType.Direct3D12 || Astc;
                bool supported = family
                    && (SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0
                    && SystemInfo.IsFormatSupported(BlockTarget, GraphicsFormatUsage.Render);
                if (!supported && !s_told) {
                    s_told = true;
                    Debug.Log($"Dynamic Textures cannot compress textures on {device} yet: they take four times the memory.");
                }
                return supported;
            }
        }

        /// <summary>Whether this device's compressed textures are ASTC rather than BC.</summary>
        static bool Astc => SystemInfo.graphicsDeviceType == GraphicsDeviceType.Vulkan
            && SystemInfo.IsFormatSupported(GraphicsFormat.RGBA_ASTC4X4_SRGB, GraphicsFormatUsage.Sample);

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
            GraphicsFormat format;
            int pass;
            if (Astc) {
                format = srgb ? GraphicsFormat.RGBA_ASTC4X4_SRGB : GraphicsFormat.RGBA_ASTC4X4_UNorm;
                pass = normal ? AstcNormalPass : AstcColourPass;
            } else {
                format = normal ? GraphicsFormat.RG_BC5_UNorm
                    : srgb ? GraphicsFormat.RGBA_BC7_SRGB : GraphicsFormat.RGBA_BC7_UNorm;
                pass = normal ? Bc5Pass : Bc7Pass;
            }
            int mips = Mips(source.width, source.height);
            var result = new Texture2D(source.width, source.height, format, mips,
                TextureCreationFlags.MipChain | TextureCreationFlags.DontInitializePixels);
            result.Apply(false, true);

            RenderTexture previous = RenderTexture.active;
            var targets = new RenderTexture[mips];
            for (int mip = 0; mip < mips; mip++) {
                targets[mip] = Encode(source, mip, pass);
                // The region is in the source's pixels, which are the destination's blocks.
                Graphics.CopyTexture(targets[mip], 0, 0, 0, 0, targets[mip].width, targets[mip].height, result, 0, mip, 0, 0);
            }
            RenderTexture.active = previous;
            foreach (RenderTexture target in targets) {
                Release(target);
            }
            return result;
        }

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
            using (var commands = new CommandBuffer { name = "Dynamic Textures Compress" }) {
                commands.SetRenderTarget(target);
                commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, values);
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

        static void Release(Object target) {
            if (Application.isPlaying) {
                Object.Destroy(target);
            } else {
                Object.DestroyImmediate(target);
            }
        }
    }
}
