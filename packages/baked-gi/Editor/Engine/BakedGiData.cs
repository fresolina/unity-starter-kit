using System;
using System.IO;
using UnityEngine;

namespace Acurati.BakedGi.Editor {
    /// <summary>
    /// What a volume's build derives from its static geometry alone (Docs/baked-gi/design.md, Load): the charts and their texel
    /// grids at four levels, the tiles they are laid out in, the islands of the coarse levels, the 25 cm texels' sample
    /// points, the atlas of the light texture and each receiver's UV1 in it. Nothing about any light. Written by the
    /// Editor into a <c>.bakedgi.bytes</c> asset: a header, then the arrays in the order of the fields below,
    /// little-endian.
    /// </summary>
    sealed class BakedGiData {
        const uint Magic = 0x49474354; // "TCGI"
        const int Version = 11;

        /// <summary>Texels per side of a tile, at 25 cm: a tile is 2 m x 2 m, one 2 m texel and its four levels.</summary>
        public const int TileSide = 8;
        public const int TexelsPerTile = TileSide * TileSide;
        /// <summary>25 cm, 50 cm, 1 m and 2 m.</summary>
        public const int Levels = 4;
        public const int MaxSamplePoints = 4;
        /// <summary>Marks no record: a tile slot without a texel, or a record without a parent.</summary>
        public const int NoRecord = -1;
        /// <summary>The pixels around each chart's rect in the light texture that padding may fill.</summary>
        public const int Gutter = 2;
        /// <summary>Record flag: the texel lost sample points under geometry or to a wall's other side.</summary>
        public const uint Partial = 1u;

        /// <summary>A UV chart of a receiver and where its grids lie.</summary>
        public struct Chart {
            public int Receiver;
            /// <summary>The chart's UV1 bounds' lower corner: its grid's origin.</summary>
            public Vector2 UvMin;
            /// <summary>25 cm texels per unit of UV1, along u and v.</summary>
            public Vector2 Density;
            /// <summary>Its grid at 25 cm, in texels.</summary>
            public int Width;
            public int Height;
            /// <summary>
            /// Its coarsest level: for a small chart (at most 4 x 4 texels) the first at which it is one texel, for a thin
            /// one the first at which its narrow side is, for a big one 3 (2 m).
            /// </summary>
            public int TopLevel;
            /// <summary>Its grid's blocks of 8 x 8 texels, BlocksX to a row, from FirstBlock on in <see cref="Blocks"/>.</summary>
            public int FirstBlock;
            public int BlocksX;
            /// <summary>Its grid's first pixel in the light texture, past the gutter.</summary>
            public int AtlasX;
            public int AtlasY;
            /// <summary>
            /// Pixels per texel along x and y: 1, or 2, 4, 8, 16 or 32 along an axis on which the chart runs under a wall
            /// (Docs/baked-gi/design.md, Charts that run under a wall).
            /// </summary>
            public int ScaleX;
            public int ScaleY;
            public bool Refined => ScaleX > 1 || ScaleY > 1;
        }

        public float TexelSize;
        public int AtlasWidth;
        public int AtlasHeight;
        public int TileCount;
        /// <summary>Records 0 .. TexelCount - 1 are the 25 cm texels; coarse records follow.</summary>
        public int TexelCount;
        public int RecordCount;

        /// <summary>Per record: its place in its tile, x | y &lt;&lt; 3 | level &lt;&lt; 6 | island &lt;&lt; 8 | flags &lt;&lt; 16.</summary>
        public uint[] RecordPlace = Array.Empty<uint>();
        public int[] RecordTile = Array.Empty<int>();
        public int[] RecordChart = Array.Empty<int>();
        /// <summary>Per record: the record of the level above holding it, or <see cref="NoRecord"/>.</summary>
        public int[] RecordParent = Array.Empty<int>();
        /// <summary>Per record: its albedo, rgb halves in two words (r | g &lt;&lt; 16, b), area-weighted over its island.</summary>
        public uint[] RecordAlbedo = Array.Empty<uint>();
        /// <summary>Per record: its emission, laid out as the albedo.</summary>
        public uint[] RecordEmission = Array.Empty<uint>();
        /// <summary>Per record: its surface area in square metres.</summary>
        public float[] RecordArea = Array.Empty<float>();

        /// <summary>
        /// Per texel: its pixel in the light texture, x | y &lt;&lt; 16, the first of its pixels in a refined chart, where
        /// <see cref="RefinedTexel"/> is set and <see cref="Refined"/> fills them (<see cref="PixelX"/>, <see cref="PixelY"/>).
        /// </summary>
        public uint[] TexelPixels = Array.Empty<uint>();
        /// <summary>In <see cref="TexelPixels"/>: the texel's chart is refined, so compose leaves its pixels to the refine pass.</summary>
        public const uint RefinedTexel = 1u << 15;
        /// <summary>Per texel: its cell in its chart's 25 cm grid, i | j &lt;&lt; 16.</summary>
        public uint[] TexelCells = Array.Empty<uint>();
        /// <summary>
        /// Per coarse record (record - TexelCount), nine slots, (dy + 1) * 3 + dx + 1: the record of the neighbouring
        /// cell at its level on its own side of anything standing on the surface, or <see cref="NoRecord"/>; the middle
        /// slot is the record itself. Compose interpolates a coarse level between them, never across the foot of a wall.
        /// </summary>
        public int[] RecordNeighbours = Array.Empty<int>();
        /// <summary>Per texel: how many of its <see cref="MaxSamplePoints"/> sample points it kept.</summary>
        public byte[] TexelSampleCount = Array.Empty<byte>();
        /// <summary>Per texel, <see cref="MaxSamplePoints"/> slots: its sample points' positions and normals, world space.</summary>
        public Vector3[] SamplePositions = Array.Empty<Vector3>();
        public Vector3[] SampleNormals = Array.Empty<Vector3>();

        /// <summary>Per tile, <see cref="TexelsPerTile"/> slots, row by row: the texel there, or <see cref="NoRecord"/>.</summary>
        public int[] TileTexels = Array.Empty<int>();

        public Chart[] Charts = Array.Empty<Chart>();
        /// <summary>
        /// Per block of a chart's grid: the tile it is placed in and its place there, tile &lt;&lt; 6 | y &lt;&lt; 3 | x
        /// (<see cref="Block"/>). A texel (i, j) of a chart is in block FirstBlock + (j / 8) * BlocksX + i / 8, at
        /// (x + i % 8, y + j % 8) of its tile.
        /// </summary>
        public int[] Blocks = Array.Empty<int>();
        /// <summary>Per receiver: its UV1 per vertex, remapped into the light texture's atlas.</summary>
        public Vector2[][] ReceiverUv = Array.Empty<Vector2[]>();

        /// <summary>
        /// The hierarchy over every static triangle that rays are traced against, depth-first, two uint4 per node:
        /// (min.xyz, skip) and (max.xyz, leaf), as floats' bits. Skip is the next node after its subtree; leaf is 0 for an
        /// inner node, else its first triangle &lt;&lt; 3 | its triangle count. Mirrors BakedGiTrace.hlsl.
        /// </summary>
        public uint[] BvhNodes = Array.Empty<uint>();
        /// <summary>Per triangle in the hierarchy's order: its first vertex, and its edges to the second and third.</summary>
        public Vector4[] BvhTriangles = Array.Empty<Vector4>();
        /// <summary>Per triangle in the hierarchy's order: the chart it lies in, or <see cref="NoRecord"/> for an occluder.</summary>
        public int[] TriangleChart = Array.Empty<int>();
        /// <summary>Per triangle in the hierarchy's order, three: its vertices' places in its chart's 25 cm grid.</summary>
        public Vector2[] TriangleGrid = Array.Empty<Vector2>();

        /// <summary>
        /// The probes (Docs/baked-gi/design.md, Frame step 8): a grid from ProbeOrigin, ProbeSpacing apart, ProbeDims points along
        /// x, y and z. Per grid point, x fastest, its probe, or <see cref="NoRecord"/> where the point lies inside geometry.
        /// </summary>
        public Vector3 ProbeOrigin;
        public float ProbeSpacing;
        public Vector3Int ProbeDims;
        public int[] ProbeGrid = Array.Empty<int>();
        /// <summary>Per probe: its position.</summary>
        public Vector3[] ProbePositions = Array.Empty<Vector3>();

        /// <summary>Pairs: a pixel of the light texture that holds no texel of its own (x | y &lt;&lt; 16), and the texel it copies.</summary>
        public uint[] Padding = Array.Empty<uint>();

        /// <summary>
        /// The pixels of refined charts, gutters included (Docs/baked-gi/design.md, Charts that run under a wall), <see cref="RefinedStride"/>
        /// words each: the pixel (x | y &lt;&lt; 16); four texels, or <see cref="NoRecord"/>; and their weights, a byte each
        /// (the first in the low byte), summing to 255. Its light is the texels' composed light so weighed.
        /// </summary>
        public uint[] Refined = Array.Empty<uint>();
        public const int RefinedStride = 6;

        /// <summary>
        /// The texel a ray reads where it hits a refined chart (Docs/baked-gi/design.md, Charts that run under a
        /// wall). A texel that straddles a wall holds one side's light, and a ray from the other side must not read it.
        /// HitStarts: per chart, where its pixels start in HitTexels, or <see cref="NoRecord"/> for a chart that is not
        /// refined. HitTexels: per pixel of a refined chart's rect, row by row, the texel the pixel belongs to, or
        /// <see cref="NoRecord"/>. Empty in older data.
        /// </summary>
        public int[] HitStarts = Array.Empty<int>();
        public int[] HitTexels = Array.Empty<int>();
        const uint HitTexelsExtension = 0x54544948; // HITT

        /// <summary>
        /// Contact occlusion (Docs/baked-gi/design.md, Contact occlusion): AoSide x AoSide values per 25 cm texel, finer than the
        /// texels, of how open each point is to its surroundings within a texel's size. Stored only for the texels where
        /// some value is under <see cref="AoOpen"/>: their indices, and per texel AoSide * AoSide bytes, row by row (x along
        /// the light texture's x), 255 for open.
        /// </summary>
        public const int AoSide = 4;
        public const byte AoOpen = 250;
        public int[] AoTexels = Array.Empty<int>();
        public byte[] AoBlocks = Array.Empty<byte>();
        /// <summary>
        /// Contact occlusion of refined charts: a block per pixel, not per texel, laid out as <see cref="AoBlocks"/>, for
        /// the pixels with some value under <see cref="AoOpen"/> (x | y &lt;&lt; 16). Their texels' own blocks do not apply.
        /// </summary>
        public uint[] AoPixels = Array.Empty<uint>();
        public byte[] AoPixelBlocks = Array.Empty<byte>();

        /// <summary>
        /// What the build was made from (Docs/baked-gi/design.md, Load): per input, a name (the volume's settings, or a renderer's
        /// placement, mesh or materials) and a hash of it, so the Editor can say what changed since.
        /// </summary>
        public string[] InputNames = Array.Empty<string>();
        public ulong[] InputHashes = Array.Empty<ulong>();

        /// <summary>
        /// Cells (Docs/baked-gi/design.md, Cells): the rooms of the volume, each with a hierarchy of only the triangles bordering its
        /// space, after the whole scene's in <see cref="BvhNodes"/> and <see cref="BvhTriangles"/> (its triangles copied,
        /// with their entries in <see cref="TriangleChart"/> and <see cref="TriangleGrid"/>). A ray traces its texel's cell
        /// first, and the whole scene when it leaves the cell. Empty when the volume is not split into rooms.
        /// </summary>
        public string[] CellNames = Array.Empty<string>();
        /// <summary>Per cell, its box: min and max.</summary>
        public Vector3[] CellBoxes = Array.Empty<Vector3>();
        /// <summary>Per cell, its hierarchy's first node and the node after its last.</summary>
        public uint[] CellNodes = Array.Empty<uint>();
        /// <summary>Per texel, its cell, or <see cref="NoRecord"/> for none (traced in the whole scene).</summary>
        public int[] TexelCell = Array.Empty<int>();
        /// <summary>The whole scene's hierarchy: nodes 0 to this; the cells' follow. 0 for all of <see cref="BvhNodes"/>.</summary>
        public int SceneNodeCount;
        /// <summary>The whole scene's triangles: 0 to this in <see cref="BvhTriangles"/> (three each); 0 for all of them.</summary>
        public int SceneTriangleCount;
        /// <summary>
        /// The cells at a coarse grid's points (Docs/baked-gi/design.md, Cells), to find a light's cell at runtime: per point, x fastest,
        /// the cell whose room holds all the empty space around it, or <see cref="NoCell"/> where that is not certain (beside
        /// a wall, in a doorway, in no room), so that a light there traces the whole scene.
        /// </summary>
        public Vector3 CellGridOrigin;
        public float CellGridSpacing;
        public Vector3Int CellGridDims;
        public ushort[] CellGrid = Array.Empty<ushort>();
        public const ushort NoCell = ushort.MaxValue;

        // The room analyzer's fine labels for shading, where solid and exterior have different meanings.
        public const byte RoomSolid = 255, RoomOutside = 254;
        public const ushort RoomExterior = ushort.MaxValue - 1;
        public Vector3 RoomGridOrigin;
        public Vector3Int RoomGridDims;
        public float RoomGridSpacing;
        public byte[] RoomGrid = Array.Empty<byte>();
        const uint RoomGridExtension = 0x4D4F4F52; // ROOM
        const uint RoomSurfaceExtension = 0x44495352; // RSID
        public ushort[] RoomSurfaceIds = Array.Empty<ushort>();
        internal BakedGiLayout Layout;
        internal BakedGiRenderMesh[] RenderMeshes = Array.Empty<BakedGiRenderMesh>();
        const uint ChartRoomsExtension = 0x314d5243; // CRM1
        internal int[] ChartRooms = Array.Empty<int>();

        internal void AssignChartRooms() {
            if (Layout == null || ChartRooms.Length != Charts.Length ||
                Array.Exists(ChartRooms, room => room < 0 || room > Layout.Exterior))
                throw new InvalidDataException("Invalid Baked GI chart ownership.");
            RoomSurfaceIds = new ushort[TexelCount];
            for (int t = 0; t < TexelCount; t++) {
                int room = ChartRooms[RecordChart[t]];
                RoomSurfaceIds[t] = room == Layout.Exterior ? RoomExterior : (ushort)(room + 1);
            }
        }

        // The only translation from surface ownership to a probe row. Tracing cells are acceleration hints.
        internal int SurfaceRoom(int texel, int[] roomByCell, int exterior) {
            if (RoomSurfaceIds.Length == 0) return exterior; // Legacy geometry without assignments.
            int cell = RoomSurfaceIds[texel] - 1;
            return cell >= 0 && cell < roomByCell.Length && roomByCell[cell] >= 0 ? roomByCell[cell] : exterior;
        }
        const uint RoomDoorwayExtension = 0x524F4F44; // DOOR, the one doorway of older data
        const uint RoomDoorwaysExtension = 0x53524F44; // DORS
        const uint RoomPaddingExtension = 0x44415052; // RPAD
        public bool PaddedRoomSeams;
        public Doorway[] Doorways = Array.Empty<Doorway>();

        /// <summary>A built doorway: the cell behind its plane, the cell beyond (-1 when it leads outside) and the plane.</summary>
        public struct Doorway {
            public int Cell, OtherCell;
            public Vector4 Plane;
        }
        /// <summary>Per probe, its cell, or <see cref="NoRecord"/>.</summary>
        public int[] ProbeCell = Array.Empty<int>();

        /// <summary>The cell holding a point, or -1 (none, or not certain).</summary>
        static ushort[] ReadUShorts(BinaryReader reader, int count) {
            var values = new ushort[count];
            for (int i = 0; i < count; i++) values[i] = reader.ReadUInt16();
            return values;
        }

        public int CellAt(Vector3 point) {
            if (CellGrid.Length == 0) {
                return -1;
            }
            Vector3 g = (point - CellGridOrigin) / CellGridSpacing;
            int x = Mathf.FloorToInt(g.x), y = Mathf.FloorToInt(g.y), z = Mathf.FloorToInt(g.z);
            if (x < 0 || y < 0 || z < 0 || x >= CellGridDims.x || y >= CellGridDims.y || z >= CellGridDims.z) {
                return -1;
            }
            ushort cell = CellGrid[x + CellGridDims.x * (y + CellGridDims.y * z)];
            return cell == NoCell ? -1 : cell;
        }

        /// <summary>The whole scene's node count, without the cells'.</summary>
        public int SceneNodes => SceneNodeCount > 0 ? SceneNodeCount : BvhNodes.Length / 8;
        /// <summary>The whole scene's triangle count, without the cells' copies.</summary>
        public int SceneTriangles => SceneTriangleCount > 0 ? SceneTriangleCount : BvhTriangles.Length / 3;

        public static int PixelX(uint pixel) => (int)(pixel & 0x7FFFu);
        public static int PixelY(uint pixel) => (int)(pixel >> 16);

        public static uint Place(int x, int y, int level, int island, uint flags) =>
            (uint)x | ((uint)y << 3) | ((uint)level << 6) | ((uint)island << 8) | (flags << 16);

        public static int Block(int tile, int x, int y) => (tile << 6) | (y << 3) | x;
        public static int BlockTile(int block) => block >> 6;
        public static int BlockX(int block) => block & 7;
        public static int BlockY(int block) => (block >> 3) & 7;

        public static int PlaceX(uint place) => (int)(place & 7u);
        public static int PlaceY(uint place) => (int)((place >> 3) & 7u);
        public static int PlaceLevel(uint place) => (int)((place >> 6) & 3u);
        public static int PlaceIsland(uint place) => (int)((place >> 8) & 0xFFu);
        public static uint PlaceFlags(uint place) => place >> 16;

        public static Color UnpackHalf3(uint[] words, int index) => new Color(
            Mathf.HalfToFloat((ushort)(words[index * 2] & 0xFFFFu)),
            Mathf.HalfToFloat((ushort)(words[index * 2] >> 16)),
            Mathf.HalfToFloat((ushort)(words[index * 2 + 1] & 0xFFFFu)), 1f);

        public static void PackHalf3(uint[] words, int index, Color colour) {
            words[index * 2] = Mathf.FloatToHalf(colour.r) | ((uint)Mathf.FloatToHalf(colour.g) << 16);
            words[index * 2 + 1] = Mathf.FloatToHalf(colour.b);
        }

        public byte[] ToBytes() {
            using var stream = new MemoryStream();
            using (var writer = new BinaryWriter(stream)) {
                writer.Write(Magic);
                writer.Write(Version);
                writer.Write(TexelSize);
                writer.Write(AtlasWidth);
                writer.Write(AtlasHeight);
                writer.Write(TileCount);
                writer.Write(TexelCount);
                writer.Write(RecordCount);
                Write(writer, RecordPlace);
                Write(writer, RecordTile);
                Write(writer, RecordChart);
                Write(writer, RecordParent);
                Write(writer, RecordAlbedo);
                Write(writer, RecordEmission);
                writer.Write(RecordArea.Length);
                foreach (float value in RecordArea) {
                    writer.Write(value);
                }
                Write(writer, TexelPixels);
                Write(writer, TexelCells);
                Write(writer, RecordNeighbours);
                writer.Write(TexelSampleCount.Length);
                writer.Write(TexelSampleCount);
                Write(writer, SamplePositions);
                Write(writer, SampleNormals);
                Write(writer, TileTexels);
                writer.Write(Charts.Length);
                foreach (Chart chart in Charts) {
                    writer.Write(chart.Receiver);
                    writer.Write(chart.UvMin.x);
                    writer.Write(chart.UvMin.y);
                    writer.Write(chart.Density.x);
                    writer.Write(chart.Density.y);
                    writer.Write(chart.Width);
                    writer.Write(chart.Height);
                    writer.Write(chart.TopLevel);
                    writer.Write(chart.FirstBlock);
                    writer.Write(chart.BlocksX);
                    writer.Write(chart.AtlasX);
                    writer.Write(chart.AtlasY);
                    writer.Write(chart.ScaleX);
                    writer.Write(chart.ScaleY);
                }
                Write(writer, Blocks);
                writer.Write(ReceiverUv.Length);
                foreach (Vector2[] uvs in ReceiverUv) {
                    writer.Write(uvs.Length);
                    foreach (Vector2 uv in uvs) {
                        writer.Write(uv.x);
                        writer.Write(uv.y);
                    }
                }
                Write(writer, Padding);
                Write(writer, Refined);
                Write(writer, BvhNodes);
                writer.Write(BvhTriangles.Length);
                foreach (Vector4 value in BvhTriangles) {
                    writer.Write(value.x);
                    writer.Write(value.y);
                    writer.Write(value.z);
                    writer.Write(value.w);
                }
                Write(writer, TriangleChart);
                writer.Write(TriangleGrid.Length);
                foreach (Vector2 value in TriangleGrid) {
                    writer.Write(value.x);
                    writer.Write(value.y);
                }
                writer.Write(ProbeOrigin.x);
                writer.Write(ProbeOrigin.y);
                writer.Write(ProbeOrigin.z);
                writer.Write(ProbeSpacing);
                writer.Write(ProbeDims.x);
                writer.Write(ProbeDims.y);
                writer.Write(ProbeDims.z);
                Write(writer, ProbeGrid);
                Write(writer, ProbePositions);
                Write(writer, AoTexels);
                writer.Write(AoBlocks.Length);
                writer.Write(AoBlocks);
                Write(writer, AoPixels);
                writer.Write(AoPixelBlocks.Length);
                writer.Write(AoPixelBlocks);
                writer.Write(InputNames.Length);
                for (int i = 0; i < InputNames.Length; i++) {
                    writer.Write(InputNames[i]);
                    writer.Write(InputHashes[i]);
                }
                writer.Write(CellNames.Length);
                for (int i = 0; i < CellNames.Length; i++) {
                    writer.Write(CellNames[i]);
                    for (int k = 0; k < 2; k++) {
                        writer.Write(CellBoxes[i * 2 + k].x);
                        writer.Write(CellBoxes[i * 2 + k].y);
                        writer.Write(CellBoxes[i * 2 + k].z);
                    }
                }
                Write(writer, CellNodes);
                Write(writer, TexelCell);
                writer.Write(SceneNodeCount);
                writer.Write(SceneTriangleCount);
                for (int k = 0; k < 3; k++) {
                    writer.Write(CellGridOrigin[k]);
                    writer.Write(CellGridDims[k]);
                }
                writer.Write(CellGridSpacing);
                writer.Write(CellGrid.Length);
                foreach (ushort cell in CellGrid) writer.Write(cell);
                Write(writer, ProbeCell);
                if (RoomGrid.Length != 0) {
                    writer.Write(RoomGridExtension);
                    for (int k = 0; k < 3; k++) {
                        writer.Write(RoomGridOrigin[k]);
                        writer.Write(RoomGridDims[k]);
                    }
                    writer.Write(RoomGridSpacing);
                    writer.Write(RoomGrid.Length);
                    writer.Write(RoomGrid);
                }
                if (ChartRooms.Length != 0) {
                    writer.Write(ChartRoomsExtension);
                    Write(writer, ChartRooms);
                } else if (RoomSurfaceIds.Length != 0) {
                    writer.Write(RoomSurfaceExtension);
                    writer.Write(RoomSurfaceIds.Length);
                    foreach (ushort id in RoomSurfaceIds) writer.Write(id);
                }
                if (Doorways.Length > 0) {
                    writer.Write(RoomDoorwaysExtension);
                    writer.Write(Doorways.Length);
                    foreach (Doorway doorway in Doorways) {
                        writer.Write(doorway.Cell);
                        writer.Write(doorway.OtherCell);
                        for (int k = 0; k < 4; k++) writer.Write(doorway.Plane[k]);
                    }
                }
                Layout?.Write(writer);
                if (RenderMeshes.Length > 0) BakedGiRenderMesh.Write(writer, RenderMeshes);
                if (PaddedRoomSeams) writer.Write(RoomPaddingExtension);
                if (HitTexels.Length > 0) {
                    writer.Write(HitTexelsExtension);
                    Write(writer, HitStarts);
                    Write(writer, HitTexels);
                }
            }
            return stream.ToArray();
        }

        /// <summary>Reads data written by <see cref="ToBytes"/>; throws <see cref="InvalidDataException"/> if it is not.</summary>
        public static BakedGiData FromBytes(byte[] bytes) {
            using var reader = new BinaryReader(new MemoryStream(bytes));
            try {
                if (reader.ReadUInt32() != Magic) {
                    throw new InvalidDataException("This is not baked GI data.");
                }
                int version = reader.ReadInt32();
                if (version != Version) {
                    throw new InvalidDataException($"The baked GI data is version {version}, this package reads {Version}: build it again.");
                }
                var data = new BakedGiData {
                    TexelSize = reader.ReadSingle(),
                    AtlasWidth = reader.ReadInt32(),
                    AtlasHeight = reader.ReadInt32(),
                    TileCount = reader.ReadInt32(),
                    TexelCount = reader.ReadInt32(),
                    RecordCount = reader.ReadInt32(),
                };
                data.RecordPlace = ReadUInts(reader);
                data.RecordTile = ReadInts(reader);
                data.RecordChart = ReadInts(reader);
                data.RecordParent = ReadInts(reader);
                data.RecordAlbedo = ReadUInts(reader);
                data.RecordEmission = ReadUInts(reader);
                data.RecordArea = new float[reader.ReadInt32()];
                for (int i = 0; i < data.RecordArea.Length; i++) {
                    data.RecordArea[i] = reader.ReadSingle();
                }
                data.TexelPixels = ReadUInts(reader);
                data.TexelCells = ReadUInts(reader);
                data.RecordNeighbours = ReadInts(reader);
                data.TexelSampleCount = reader.ReadBytes(reader.ReadInt32());
                data.SamplePositions = ReadVectors(reader);
                data.SampleNormals = ReadVectors(reader);
                data.TileTexels = ReadInts(reader);
                data.Charts = new Chart[reader.ReadInt32()];
                for (int i = 0; i < data.Charts.Length; i++) {
                    data.Charts[i] = new Chart {
                        Receiver = reader.ReadInt32(),
                        UvMin = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                        Density = new Vector2(reader.ReadSingle(), reader.ReadSingle()),
                        Width = reader.ReadInt32(),
                        Height = reader.ReadInt32(),
                        TopLevel = reader.ReadInt32(),
                        FirstBlock = reader.ReadInt32(),
                        BlocksX = reader.ReadInt32(),
                        AtlasX = reader.ReadInt32(),
                        AtlasY = reader.ReadInt32(),
                        ScaleX = reader.ReadInt32(),
                        ScaleY = reader.ReadInt32(),
                    };
                }
                data.Blocks = ReadInts(reader);
                data.ReceiverUv = new Vector2[reader.ReadInt32()][];
                for (int r = 0; r < data.ReceiverUv.Length; r++) {
                    var uvs = new Vector2[reader.ReadInt32()];
                    for (int v = 0; v < uvs.Length; v++) {
                        uvs[v] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                    }
                    data.ReceiverUv[r] = uvs;
                }
                data.Padding = ReadUInts(reader);
                data.Refined = ReadUInts(reader);
                data.BvhNodes = ReadUInts(reader);
                data.BvhTriangles = new Vector4[reader.ReadInt32()];
                for (int i = 0; i < data.BvhTriangles.Length; i++) {
                    data.BvhTriangles[i] = new Vector4(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                }
                data.TriangleChart = ReadInts(reader);
                data.TriangleGrid = new Vector2[reader.ReadInt32()];
                for (int i = 0; i < data.TriangleGrid.Length; i++) {
                    data.TriangleGrid[i] = new Vector2(reader.ReadSingle(), reader.ReadSingle());
                }
                data.ProbeOrigin = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                data.ProbeSpacing = reader.ReadSingle();
                data.ProbeDims = new Vector3Int(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
                data.ProbeGrid = ReadInts(reader);
                data.ProbePositions = ReadVectors(reader);
                data.AoTexels = ReadInts(reader);
                data.AoBlocks = reader.ReadBytes(reader.ReadInt32());
                data.AoPixels = ReadUInts(reader);
                data.AoPixelBlocks = reader.ReadBytes(reader.ReadInt32());
                int inputs = reader.ReadInt32();
                data.InputNames = new string[inputs];
                data.InputHashes = new ulong[inputs];
                for (int i = 0; i < inputs; i++) {
                    data.InputNames[i] = reader.ReadString();
                    data.InputHashes[i] = reader.ReadUInt64();
                }
                int cells = reader.ReadInt32();
                data.CellNames = new string[cells];
                data.CellBoxes = new Vector3[cells * 2];
                for (int i = 0; i < cells; i++) {
                    data.CellNames[i] = reader.ReadString();
                    for (int k = 0; k < 2; k++) {
                        data.CellBoxes[i * 2 + k] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                    }
                }
                data.CellNodes = ReadUInts(reader);
                data.TexelCell = ReadInts(reader);
                data.SceneNodeCount = reader.ReadInt32();
                data.SceneTriangleCount = reader.ReadInt32();
                for (int k = 0; k < 3; k++) {
                    data.CellGridOrigin[k] = reader.ReadSingle();
                    data.CellGridDims[k] = reader.ReadInt32();
                }
                data.CellGridSpacing = reader.ReadSingle();
                data.CellGrid = ReadUShorts(reader, reader.ReadInt32());
                data.ProbeCell = ReadInts(reader);
                while (reader.BaseStream.Position < reader.BaseStream.Length) {
                    uint extension = reader.ReadUInt32();
                    if (extension == RoomGridExtension) {
                        for (int k = 0; k < 3; k++) {
                            data.RoomGridOrigin[k] = reader.ReadSingle();
                            data.RoomGridDims[k] = reader.ReadInt32();
                        }
                        data.RoomGridSpacing = reader.ReadSingle();
                        int count = reader.ReadInt32();
                        Vector3Int dims = data.RoomGridDims;
                        if (dims.x < 1 || dims.y < 1 || dims.z < 1 || !(data.RoomGridSpacing > 0f)
                            || count != (long)dims.x * dims.y * dims.z || count > reader.BaseStream.Length - reader.BaseStream.Position) {
                            throw new InvalidDataException("Invalid Baked GI room labels. Build geometry again.");
                        }
                        data.RoomGrid = reader.ReadBytes(count);
                    } else if (extension == RoomSurfaceExtension) {
                        int count = reader.ReadInt32();
                        if (count != data.TexelCount || count > reader.BaseStream.Length - reader.BaseStream.Position) {
                            throw new InvalidDataException("Invalid Baked GI surface room IDs. Build geometry again.");
                        }
                        data.RoomSurfaceIds = ReadUShorts(reader, count);
                    } else if (extension == RoomDoorwayExtension) {
                        var only = new Doorway { Cell = reader.ReadInt32(), OtherCell = -1 };
                        for (int k = 0; k < 4; k++) only.Plane[k] = reader.ReadSingle();
                        data.Doorways = new[] { only };
                    } else if (extension == RoomDoorwaysExtension) {
                        int count = reader.ReadInt32();
                        if (count < 0) {
                            throw new InvalidDataException("Invalid Baked GI doorways. Build geometry again.");
                        }
                        data.Doorways = new Doorway[count];
                        for (int i = 0; i < count; i++) {
                            data.Doorways[i] = new Doorway { Cell = reader.ReadInt32(), OtherCell = reader.ReadInt32() };
                            for (int k = 0; k < 4; k++) data.Doorways[i].Plane[k] = reader.ReadSingle();
                        }
                    } else if (extension == ChartRoomsExtension) {
                        data.ChartRooms = ReadInts(reader);
                    } else if (extension == BakedGiRenderMesh.Tag) {
                        data.RenderMeshes = BakedGiRenderMesh.Read(reader, data.ReceiverUv);
                    } else if (extension == BakedGiLayout.Tag) {
                        data.Layout = BakedGiLayout.Read(reader, data.CellNames.Length);
                    } else if (extension == RoomPaddingExtension) {
                        data.PaddedRoomSeams = true;
                    } else if (extension == HitTexelsExtension) {
                        data.HitStarts = ReadInts(reader);
                        data.HitTexels = ReadInts(reader);
                        if (data.HitStarts.Length != data.Charts.Length) {
                            throw new InvalidDataException("Invalid Baked GI hit texels. Build geometry again.");
                        }
                    } else {
                        throw new InvalidDataException("Unknown Baked GI data extension.");
                    }
                }

                if (data.ChartRooms.Length != 0) data.AssignChartRooms();
                return data;
            } catch (EndOfStreamException) {
                throw new InvalidDataException("The baked GI data ends early: build it again.");
            }
        }

        static void Write(BinaryWriter writer, uint[] values) {
            writer.Write(values.Length);
            foreach (uint value in values) {
                writer.Write(value);
            }
        }

        static void Write(BinaryWriter writer, int[] values) {
            writer.Write(values.Length);
            foreach (int value in values) {
                writer.Write(value);
            }
        }

        static void Write(BinaryWriter writer, Vector3[] values) {
            writer.Write(values.Length);
            foreach (Vector3 value in values) {
                writer.Write(value.x);
                writer.Write(value.y);
                writer.Write(value.z);
            }
        }

        static uint[] ReadUInts(BinaryReader reader) {
            var values = new uint[reader.ReadInt32()];
            for (int i = 0; i < values.Length; i++) {
                values[i] = reader.ReadUInt32();
            }
            return values;
        }

        static int[] ReadInts(BinaryReader reader) {
            var values = new int[reader.ReadInt32()];
            for (int i = 0; i < values.Length; i++) {
                values[i] = reader.ReadInt32();
            }
            return values;
        }

        static Vector3[] ReadVectors(BinaryReader reader) {
            var values = new Vector3[reader.ReadInt32()];
            for (int i = 0; i < values.Length; i++) {
                values[i] = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
            }
            return values;
        }
    }
}
