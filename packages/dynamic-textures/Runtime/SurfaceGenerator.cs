using System;
using UnityEngine;

namespace Acurati.DynamicTextures {
    /// <summary>A map that a kind of surface draws besides its colour, smoothness and normal.</summary>
    public enum ExtraMap {
        None,
        /// <summary>URP's Metallic Map: red is how much of the surface is bare metal.</summary>
        Metallic,
        /// <summary>URP's Emission Map: the colour that a surface gives off by itself.</summary>
        Emission,
    }

    /// <summary>
    /// One kind of surface: what its pattern is and how its texture is drawn. Every non-abstract subclass appears in a
    /// surface type's Generator dropdown. All serialized fields are part of the texture cache's key, so everything that
    /// changes the pixels must be a serialized field.
    /// </summary>
    [Serializable]
    public abstract class SurfaceGenerator {
        [Tooltip("The same settings and seed give the same texture.")]
        public int Seed = 1;

        /// <summary>Raise when the shader or the maths changes the result, so cached textures are made again.</summary>
        public abstract int Version { get; }

        /// <summary>The layout the fitter lays on meshes.</summary>
        public abstract SurfacePattern Pattern { get; }

        /// <summary>
        /// The generating shader, loaded from Resources. Pass 0 draws the height in metres (r) and three per-piece values;
        /// pass 1 reads that and writes colour with smoothness (target 0) and the normal (target 1), for which
        /// DynamicTexturesDerive.hlsl has the shared parts.
        /// </summary>
        public abstract string ShaderResource { get; }

        /// <summary>
        /// A lit shader, in Resources, that works the pattern out in every pixel, with its fine grain from the shared detail
        /// texture, or null when this kind of surface is only baked into textures. It gets the same values as the
        /// generating shader, and _Detail. Its UVs are the same: in tiles of <see cref="SurfacePattern.TileSize"/>.
        /// </summary>
        public virtual string PixelShaderResource => null;

        /// <summary>
        /// A shader, in Resources, that draws a grain texture of this kind of surface's own, which the per pixel shader reads
        /// as _Grain beside the shared _Detail, or null for none. It repeats over the same metres as the shared one.
        /// </summary>
        public virtual string GrainShaderResource => null;

        /// <summary>
        /// A shader, in Resources, that draws one texture of this kind of surface's own, which its per pixel shader reads as
        /// _Field: the slowly changing values that are worked out once for the whole tile, so that the shader works out in
        /// every pixel only what has to be sharp. It is drawn with the generator's values, covers <see cref="SurfacePattern.TileSize"/>
        /// (_Tile as for the textures) and is made for each surface type that differs. Null for none.
        /// </summary>
        public virtual string FieldShaderResource => null;

        /// <summary>The texels each way of the field.</summary>
        public virtual int FieldTexels => 512;

        /// <summary>The per pixel shader that reads Baked GI's light: the same, in Resources, with " Baked GI" after its name.</summary>
        public string BakedGiPixelShaderResource => PixelShaderResource == null ? null : PixelShaderResource + " Baked GI";

        /// <summary>
        /// The map this kind of surface draws besides the usual ones, which pass 1 writes to target 2: see DtWriteExtra in
        /// DynamicTexturesDerive.hlsl. None unless overridden. A surface with one is only shown by templates that have it,
        /// and has no height map.
        /// </summary>
        public virtual ExtraMap ExtraMap => ExtraMap.None;

        /// <summary>How many times as bright as its Emission Map a surface glows.</summary>
        public virtual float Glow => 1f;

        /// <summary>The surface's colour seen from afar, sRGB, for what reads a per pixel material's base colour.</summary>
        public virtual Color MeanColour => Color.gray;

        /// <summary>
        /// The heights, in metres as pass 0 draws them, that a baked height map's black and white stand for: all it draws
        /// should lie between them. The height half way is the one that lies on the mesh, which URP's parallax leaves where
        /// it is; what is lower looks sunk. Zero, as it is unless overridden, when this kind of surface has no height map.
        /// </summary>
        public virtual Vector2 HeightRange => Vector2.zero;

        /// <summary>Sets the generating shader's own values. The tile size, texel size and seed are set already.</summary>
        public abstract void SetProperties(Material material);

        /// <summary>A copy of the settings, as the cache's key.</summary>
        internal string KeyText() => GetType().FullName + ":" + Version + ":" + JsonUtility.ToJson(this);
    }
}
