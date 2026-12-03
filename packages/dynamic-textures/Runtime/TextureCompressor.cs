using Unity.Scripting.LifecycleManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.DynamicTextures {
    /// <summary>
    /// Compresses a generated texture on the GPU: each 4 x 4 block is drawn as one pixel of a 128 bit target and copied
    /// into a compressed texture. BC7 for colour with smoothness and BC5 for normals, on Direct3D.
    /// </summary>
    // Kept on entering play mode: whether the log has already said that this device cannot compress.
    [NoAutoStaticsCleanup]
    static class TextureCompressor {
        const string ShaderResource = "DynamicTextures/Compress";
        const GraphicsFormat BlockTarget = GraphicsFormat.R32G32B32A32_UInt;
        public const int Bc7Pass = 0, Bc5Pass = 1, ReadPass = 2;

        static bool s_told;

        /// <summary>Whether this device takes the compressed blocks. Tested on Direct3D 12 only.</summary>
        public static bool Supported {
            get {
                GraphicsDeviceType device = SystemInfo.graphicsDeviceType;
                bool supported = (device == GraphicsDeviceType.Direct3D11 || device == GraphicsDeviceType.Direct3D12)
                    && (SystemInfo.copyTextureSupport & CopyTextureSupport.RTToTexture) != 0
                    && SystemInfo.IsFormatSupported(BlockTarget, GraphicsFormatUsage.Render);
                if (!supported && !s_told) {
                    s_told = true;
                    Debug.Log($"Dynamic Textures cannot compress textures on {device} yet: they take four times the memory.");
                }
                return supported;
            }
        }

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
        /// <param name="pass"><see cref="Bc7Pass"/> or <see cref="Bc5Pass"/>.</param>
        public static Texture2D Compress(RenderTexture source, int pass) {
            var shader = Resources.Load<Shader>(ShaderResource);
            var material = new Material(shader) { hideFlags = HideFlags.HideAndDontSave };
            bool srgb = GraphicsFormatUtility.IsSRGBFormat(source.graphicsFormat);
            GraphicsFormat format = pass == Bc5Pass ? GraphicsFormat.RG_BC5_UNorm
                : srgb ? GraphicsFormat.RGBA_BC7_SRGB : GraphicsFormat.RGBA_BC7_UNorm;
            int mips = Mips(source.width, source.height);
            var result = new Texture2D(source.width, source.height, format, mips,
                TextureCreationFlags.MipChain | TextureCreationFlags.DontInitializePixels);
            result.Apply(false, true);

            var targets = new RenderTexture[mips];
            var values = new MaterialPropertyBlock();
            values.SetTexture("_Source", source);
            values.SetFloat("_Srgb", srgb ? 1f : 0f);
            RenderTexture previous = RenderTexture.active;
            using (var commands = new CommandBuffer { name = "Dynamic Textures Compress" }) {
                for (int mip = 0; mip < mips; mip++) {
                    int width = (source.width >> mip) / 4, height = (source.height >> mip) / 4;
                    var descriptor = new RenderTextureDescriptor(width, height, BlockTarget, GraphicsFormat.None);
                    targets[mip] = new RenderTexture(descriptor) { hideFlags = HideFlags.HideAndDontSave };
                    targets[mip].Create();
                    values.SetFloat("_Mip", mip);
                    commands.SetRenderTarget(targets[mip]);
                    commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, values);
                    // The region is in the source's pixels, which are the destination's blocks.
                    commands.CopyTexture(targets[mip], 0, 0, 0, 0, width, height, result, 0, mip, 0, 0);
                    Graphics.ExecuteCommandBuffer(commands);
                    commands.Clear();
                }
            }
            RenderTexture.active = previous;
            foreach (RenderTexture target in targets) {
                Release(target);
            }
            Release(material);
            return result;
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
