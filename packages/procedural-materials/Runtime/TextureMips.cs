using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.ProceduralMaterials {
    /// <summary>
    /// Fills the mipmaps of a baked set's colour and normal targets on the GPU, lowering the smoothness where the normals
    /// under a texel disagree.
    /// </summary>
    static class TextureMips {
        const string ShaderResource = "ProceduralMaterials/Mips";
        const int MomentsPass = 0, AveragePass = 1, ColourPass = 2, NormalPass = 3;

        /// <summary>Fills mip 1 and on of both targets from their mip 0.</summary>
        public static void Fill(RenderTexture colour, RenderTexture normal) {
            var material = new Material(Resources.Load<Shader>(ShaderResource)) { hideFlags = HideFlags.HideAndDontSave };
            var values = new MaterialPropertyBlock();
            RenderTexture moments = Temporary(colour.width, colour.height, GraphicsFormat.R16G16B16A16_SFloat);
            // The mean colour of the level above, linear.
            RenderTexture above = null;
            RenderTexture previous = RenderTexture.active;
            using (var commands = new CommandBuffer { name = "Procedural Materials Mips" }) {
                values.SetTexture("_Source", normal);
                values.SetTexture("_Smooth", colour);
                Draw(commands, material, MomentsPass, values, moments, 0);
                for (int mip = 1; mip < colour.mipmapCount; mip++) {
                    int width = Mathf.Max(1, colour.width >> mip), height = Mathf.Max(1, colour.height >> mip);
                    RenderTexture next = Temporary(width, height, GraphicsFormat.R16G16B16A16_SFloat);
                    // Of the level above, which both averages read.
                    var last = new Vector4(Mathf.Max(1, colour.width >> (mip - 1)) - 1, Mathf.Max(1, colour.height >> (mip - 1)) - 1);
                    values.Clear();
                    values.SetTexture("_Source", moments);
                    values.SetVector("_Last", last);
                    Draw(commands, material, AveragePass, values, next, 0);
                    RenderTexture.ReleaseTemporary(moments);
                    moments = next;

                    RenderTexture mean = Temporary(width, height, GraphicsFormat.R16G16B16A16_SFloat);
                    values.Clear();
                    values.SetTexture("_Source", above != null ? above : colour);
                    values.SetVector("_Last", last);
                    Draw(commands, material, AveragePass, values, mean, 0);
                    if (above != null) {
                        RenderTexture.ReleaseTemporary(above);
                    }
                    above = mean;

                    values.Clear();
                    values.SetTexture("_Source", mean);
                    values.SetTexture("_Moments", moments);
                    Draw(commands, material, ColourPass, values, colour, mip);
                    Draw(commands, material, NormalPass, values, normal, mip);
                }
            }
            RenderTexture.active = previous;
            RenderTexture.ReleaseTemporary(moments);
            if (above != null) {
                RenderTexture.ReleaseTemporary(above);
            }
            if (Application.isPlaying) {
                Object.Destroy(material);
            } else {
                Object.DestroyImmediate(material);
            }
        }

        static RenderTexture Temporary(int width, int height, GraphicsFormat format) =>
            RenderTexture.GetTemporary(new RenderTextureDescriptor(width, height, format, GraphicsFormat.None));

        // Each draw is run at once: a temporary target may be handed out again as soon as it is released.
        static void Draw(CommandBuffer commands, Material material, int pass, MaterialPropertyBlock values,
            RenderTexture target, int mip) {
            commands.Clear();
            commands.BeginSample(commands.name);
            commands.SetRenderTarget(target, mip);
            commands.DrawProcedural(Matrix4x4.identity, material, pass, MeshTopology.Triangles, 3, 1, values);
            commands.EndSample(commands.name);
            Graphics.ExecuteCommandBuffer(commands);
        }
    }
}
