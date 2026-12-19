using System;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace Acurati.TexelLinkedGi {
    /// <summary>
    /// Contact occlusion in pages (Docs/texel-linked-realtime-gi/design.md, Ambient occlusion), as Baked GI keeps it: a page
    /// for each block of <see cref="BlockSide"/> x <see cref="BlockSide"/> light texture pixels that holds occlusion or lies
    /// within a pixel of some, found through a table of a word per block (0: open, else the page + 1). Texel Linked GI/Lit
    /// reads it with one table read and one bilinear fetch (TexelLinkedGiLit.hlsl, TexelLinkedGiAo).
    /// </summary>
    static class TexelLinkedGiOcclusion {
        /// <summary>Light texture pixels per side of a block (TEXEL_LINKED_GI_AO_BLOCK).</summary>
        public const int BlockSide = 8;
        /// <summary>A page is a block's occlusion values and one around them for the bilinear fetch (TEXEL_LINKED_GI_AO_PAGE).</summary>
        public const int PageSide = BlockSide * TexelLinkedGiData.AoSide + 2;

        /// <summary>Blocks per row of the light texture.</summary>
        public static int BlocksWide(int lightWidth) => (lightWidth + BlockSide - 1) / BlockSide;

        /// <summary>
        /// The pages' texture and the table of a word per block, from the pixels with occlusion and their blocks. A page's
        /// surrounding values are its neighbours', so that filtering crosses from one block to the next.
        /// </summary>
        /// <summary>The pages the occlusion takes, for the bake's summary.</summary>
        public static int PageCount(uint[] aoPixels, int lightWidth, int lightHeight) {
            Table(aoPixels, lightWidth, lightHeight, out int count);
            return count;
        }

        // The table: a page for each block that holds a pixel with occlusion or lies within a pixel of one.
        static uint[] Table(uint[] aoPixels, int lightWidth, int lightHeight, out int count) {
            int across = BlocksWide(lightWidth), down = (lightHeight + BlockSide - 1) / BlockSide;
            var table = new uint[Mathf.Max(across * down, 1)];
            count = 0;
            foreach (uint pixel in aoPixels) {
                int x = (int)(pixel & 0xFFFFu), y = (int)(pixel >> 16);
                for (int by = Mathf.Max(0, y - 1) / BlockSide; by <= Mathf.Min(lightHeight - 1, y + 1) / BlockSide; by++) {
                    for (int bx = Mathf.Max(0, x - 1) / BlockSide; bx <= Mathf.Min(lightWidth - 1, x + 1) / BlockSide; bx++) {
                        if (table[by * across + bx] == 0) {
                            table[by * across + bx] = (uint)++count;
                        }
                    }
                }
            }
            return table;
        }

        public static Texture2D Pages(uint[] aoPixels, byte[] aoBlocks, int lightWidth, int lightHeight, bool readable, out uint[] table) {
            const int side = TexelLinkedGiData.AoSide, span = BlockSide * side;
            int across = BlocksWide(lightWidth);
            int width = lightWidth * side, height = lightHeight * side;
            table = Table(aoPixels, lightWidth, lightHeight, out int pageCount);
            uint count = (uint)pageCount;
            int wide = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(count))), tall = Mathf.Max(1, ((int)count + wide - 1) / wide);
            var texture = new Texture2D(wide * PageSide, tall * PageSide, GraphicsFormat.R8_UNorm, TextureCreationFlags.None) {
                name = "Texel Linked GI contact occlusion",
                filterMode = FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
                hideFlags = HideFlags.HideAndDontSave,
            };
            var open = texture.GetPixelData<byte>(0);
            open.AsSpan().Fill(255);

            // Where one occlusion value along an axis is kept: in its block's page, around the neighbour's when it is at a
            // block's edge, and past the texture's edge a copy, as clamping gives.
            static int Places(int at, int size, Span<(int block, int value)> places) {
                int b = at / span, within = at % span, n = 0;
                places[n++] = (b, within + 1);
                if (within == 0 && b > 0) {
                    places[n++] = (b - 1, span + 1);
                }
                if (within == span - 1 && at + 1 < size) {
                    places[n++] = (b + 1, 0);
                }
                if (at == 0) {
                    places[n++] = (0, 0);
                }
                if (at == size - 1) {
                    places[n++] = (b, within + 2);
                }
                return n;
            }
            Span<(int block, int value)> xs = stackalloc (int, int)[4], ys = stackalloc (int, int)[4];
            for (int i = 0; i < aoPixels.Length; i++) {
                int px = (int)(aoPixels[i] & 0xFFFFu) * side, py = (int)(aoPixels[i] >> 16) * side;
                for (int j = 0; j < side; j++) {
                    int rows = Places(py + j, height, ys);
                    for (int k = 0; k < side; k++) {
                        byte value = aoBlocks[(i * side + j) * side + k];
                        int columns = Places(px + k, width, xs);
                        for (int r = 0; r < rows; r++) {
                            for (int c = 0; c < columns; c++) {
                                int page = (int)table[ys[r].block * across + xs[c].block] - 1;
                                if (page >= 0) {
                                    open[(page / wide * PageSide + ys[r].value) * texture.width + page % wide * PageSide + xs[c].value] = value;
                                }
                            }
                        }
                    }
                }
            }
            texture.Apply(false, !readable);
            return texture;
        }
    }
}
