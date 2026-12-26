using System.Collections.Generic;
using System.Linq;
using Acurati.ProceduralMaterials;
using UnityEditor;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Makes what turns Playground's small house in the yard into a garden shed, <c>Assets/Playground/Shed</c>: boards and
    /// battens round its walls, a roof of corrugated iron, and the tools, pots and sacks inside. The room itself, with its
    /// door, frame and bench, is in the scene. The prefab stands in the middle of the room's floor. **Demo > Build Shed
    /// Prefab** writes over hand edits; after it, bake Playground's light again and save the scene.
    /// </summary>
    sealed class ShedBuilder : PrefabBuilder {
        protected override string Name => "Shed";

        // The walls' outer faces and top, and the room's inner faces.
        const float OutX = 2.75f, OutZ = 2.3f, Top = 2.955f, InX = 2.5f, InZ = 2.05f;
        const float Pitch = 21f, Eave = 0.32f, Verge = 0.26f, Board = 0.02f;
        // The doorway in the north wall, with its frame.
        const float DoorHalf = 0.6f, DoorTop = 2.12f;

        static float Slope => Mathf.Tan(Pitch * Mathf.Deg2Rad);
        static float Ridge => Top + OutZ * Slope;

        System.Random _random = new System.Random(23);
        float Rand(float a, float b) => Mathf.Lerp(a, b, (float)_random.NextDouble());

        // ---------------------------------------------------------------- outside

        void Boards(Transform outside) {
            var boards = new Shape();
            var battens = new Shape();
            // One wall: upright boards with a batten over every joint, up to a height that may differ along it.
            void Wall(Vector3 outward, float distance, float half, System.Func<float, float> top, System.Func<float, float> bottom) {
                Vector3 along = Vector3.Cross(Vector3.up, outward);
                Quaternion turn = Quaternion.LookRotation(outward);
                int count = Mathf.RoundToInt(2f * half / 0.165f);
                float step = 2f * half / count;
                for (int k = 0; k <= count; k++) {
                    float x = -half + k * step;
                    if (k < count) {
                        float middle = x + step / 2f, low = bottom(middle), high = top(middle);
                        // Weathered at the foot, each to its own length.
                        if (low < 0.1f) low = Rand(0.02f, 0.06f);
                        if (high - low > 0.05f) {
                            boards.Box(outward * (distance + Board / 2f + Rand(0f, 0.003f)) + along * middle + Vector3.up * (low + high) / 2f,
                                new Vector3(step - Rand(0.002f, 0.007f), high - low, Board), turn * Quaternion.Euler(0f, 0f, Rand(-0.12f, 0.12f)));
                        }
                    }
                    if (k == 0 || k == count) continue;
                    float from = Mathf.Max(bottom(x - 0.03f), bottom(x + 0.03f)), to = Mathf.Min(top(x - 0.03f), top(x + 0.03f));
                    if (from < 0.1f) from = Rand(0.03f, 0.08f);
                    if (to - from < 0.05f) continue;
                    battens.Box(outward * (distance + Board + 0.007f) + along * x + Vector3.up * (from + to) / 2f, new Vector3(0.044f, to - from, 0.013f), turn);
                }
            }
            float Gable(float z) => Top + (OutZ - Mathf.Abs(z)) * Slope - 0.03f;
            // The north wall's boards stop round the doorway.
            Wall(Vector3.forward, OutZ, OutX + Board, _ => Top, x => Mathf.Abs(x) < DoorHalf ? DoorTop + 0.14f : 0f);
            Wall(Vector3.back, OutZ, OutX + Board, _ => Top, _ => 0f);
            Wall(Vector3.right, OutX, OutZ, Gable, _ => 0f);
            Wall(Vector3.left, OutX, OutZ, Gable, _ => 0f);
            // Posts over the corners, where two walls' boards meet.
            foreach (int sx in new[] { -1, 1 }) {
                foreach (int sz in new[] { -1, 1 }) {
                    battens.Box(new Vector3(sx * (OutX + Board + 0.012f), Top / 2f, sz * (OutZ - 0.035f)), new Vector3(0.024f, Top, 0.11f));
                    battens.Box(new Vector3(sx * (OutX - 0.035f), Top / 2f, sz * (OutZ + Board + 0.012f)), new Vector3(0.135f, Top, 0.024f));
                }
            }
            // Behind the gables' boards.
            foreach (int s in new[] { -1, 1 }) {
                float x = s * (OutX - 0.03f);
                boards.Face(new[] { new Vector3(x, Top, -OutZ), new Vector3(x, Top, OutZ), new Vector3(x, Ridge, 0f) }, Enumerable.Repeat(Vector3.right * s, 3).ToArray());
                boards.Face(new[] { new Vector3(x, Top, -OutZ), new Vector3(x, Top, OutZ), new Vector3(x, Ridge, 0f) }, Enumerable.Repeat(Vector3.left * s, 3).ToArray());
            }
            Outdoors(Part(outside, "Boards", "Boards", boards, 1));
            Outdoors(Part(outside, "Battens", "Boards", battens, 1));
            // The boards stand on edge whichever way a wall is longest.
            Surface(outside.gameObject, (_materials["Boards"], Own("Shed Boards")));
            var data = new SerializedObject(outside.GetComponent<ProceduralSurface>());
            data.FindProperty("_direction").intValue = (int)SurfaceDirection.AlongY;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        void Roof(Transform root) {
            Transform frame = Group(root, "Roof Timber").transform;
            var timber = new Shape();
            float run = OutZ + Eave, length = run / Mathf.Cos(Pitch * Mathf.Deg2Rad), wide = 2f * (OutX + Verge);
            foreach (int s in new[] { -1, 1 }) {
                Vector3 down = new Vector3(0f, -Mathf.Sin(Pitch * Mathf.Deg2Rad), s * Mathf.Cos(Pitch * Mathf.Deg2Rad));
                Vector3 up = new Vector3(0f, Mathf.Cos(Pitch * Mathf.Deg2Rad), s * Mathf.Sin(Pitch * Mathf.Deg2Rad));
                Quaternion turn = Quaternion.LookRotation(down, up);
                var ridge = new Vector3(0f, Ridge, 0f);
                // Rafters, whose ends show under the eaves, laths across them, and boards along the verges.
                for (int k = 0; k <= 7; k++) {
                    float x = Mathf.Lerp(-OutX + 0.05f, OutX - 0.05f, k / 7f);
                    timber.Box(ridge + down * (length / 2f - 0.02f) + up * 0.035f + Vector3.right * x, new Vector3(0.05f, 0.09f, length - 0.05f), turn);
                }
                foreach (float at in new[] { 0.12f, 0.9f, 1.7f, length - 0.1f }) {
                    timber.Box(ridge + down * at + up * 0.09f, new Vector3(wide - 0.06f, 0.022f, 0.06f), turn);
                }
                foreach (int e in new[] { -1, 1 }) {
                    timber.Box(ridge + down * (length / 2f) + up * 0.03f + Vector3.right * (e * (wide / 2f - 0.03f + (s > 0 ? 0.004f : 0f))), new Vector3(0.024f, 0.14f, length), turn);
                }
            }
            Outdoors(Part(frame, "Rafters", "Boards", timber, 1));
            Surface(frame.gameObject, (_materials["Boards"], "Weathered Boards"));

            // The sheets, on their own surface: metal has a map that wood's material must not share.
            Transform sheets = Group(root, "Roof Sheets").transform;
            var iron = new Shape();
            var edge = new Shape();
            foreach (int s in new[] { -1, 1 }) {
                Vector3 down = new Vector3(0f, -Mathf.Sin(Pitch * Mathf.Deg2Rad), s * Mathf.Cos(Pitch * Mathf.Deg2Rad));
                Vector3 up = new Vector3(0f, Mathf.Cos(Pitch * Mathf.Deg2Rad), s * Mathf.Sin(Pitch * Mathf.Deg2Rad));
                Vector3 across = Vector3.right * s;
                Vector3 origin = new Vector3(0f, Ridge, 0f) + up * 0.112f;
                float reach = length + 0.05f, half = wide / 2f + 0.02f;
                // UVs in metres: over the ridges, and up the slope.
                Vector3 On(float x, float d, float lift) => origin + across * x + down * d + up * lift;
                Vector2 Uv(float x, float d) => new Vector2(x + half, reach - d);
                foreach (int side in new[] { 1, -1 }) {
                    float lift = side > 0 ? 0.002f : -0.002f;
                    iron.Face(new[] { On(-half, 0f, lift), On(half, 0f, lift), On(half, reach - 0.07f, lift), On(-half, reach - 0.07f, lift) },
                        Enumerable.Repeat(up * side, 4).ToArray(), new[] { Uv(-half, 0f), Uv(half, 0f), Uv(half, reach - 0.07f), Uv(-half, reach - 0.07f) });
                }
                // The lower edge is wavy in earnest, as that is where one sees it from the side.
                const int PerWave = 8;
                int columns = Mathf.RoundToInt(2f * half / CorrugatedPitch * PerWave);
                foreach (int side in new[] { 1, -1 }) {
                    var points = new Vector3[columns + 1, 3];
                    var uv = new Vector2[columns + 1, 3];
                    for (int i = 0; i <= columns; i++) {
                        float x = -half + i * CorrugatedPitch / PerWave;
                        float wave = CorrugatedDepth / 2f * Mathf.Sin((x + half) / CorrugatedPitch * 2f * Mathf.PI + WavePhase);
                        for (int j = 0; j < 3; j++) {
                            float d = reach - 0.09f + j * 0.045f;
                            points[i, j] = On(x, d, wave * (j == 0 ? 0f : 1f) + side * 0.002f);
                            uv[i, j] = Uv(x, d);
                        }
                    }
                    edge.Sheet(points, uv, _ => up * side);
                }
                // The cap over the ridge.
                iron.Face(new[] { On(-half, -0.004f, 0.016f), On(half, -0.004f, 0.016f), On(half, 0.16f, 0.012f), On(-half, 0.16f, 0.012f) },
                    Enumerable.Repeat(up, 4).ToArray(), new[] { new Vector2(0f, 0.0f), new Vector2(0f, 2f * half), new Vector2(0.004f, 2f * half), new Vector2(0.004f, 0f) });
            }
            Outdoors(Part(sheets, "Sheets", "Roof", iron, 1));
            Outdoors(Part(sheets, "Eaves", "Roof", edge, 1));
            Surface(sheets.gameObject, (_materials["Roof"], Own("Shed Roof")));
            // Nobody walks on it, but a thing thrown on it must not fall through.
            foreach (int s in new[] { -1, 1 }) {
                BoxCollider box = Collider(root, new Vector3(0f, Ridge - Slope * run / 2f + 0.06f, s * run / 2f), new Vector3(wide, 0.1f, length), "Roof Collider");
                box.transform.localRotation = Quaternion.Euler(s * Pitch, 0f, 0f);
            }
        }

        const float CorrugatedPitch = 0.076f, CorrugatedDepth = 0.018f, WavePhase = Mathf.PI / 2f;

        Transform _outdoorAnchor;

        // Lit by the open sky, as the cabin's outside: high above the roof, out of the reach of the probes before the door.
        void Outdoors(GameObject part) => part.GetComponent<MeshRenderer>().probeAnchor = _outdoorAnchor;

        // ---------------------------------------------------------------- inside

        void Loose(Transform parent, string name, string material, Shape shape, Vector3 light, int gi = 0) {
            var renderer = Part(parent, name, material, shape, gi).GetComponent<MeshRenderer>();
            renderer.probeAnchor = Group(parent, name + " Probe Anchor").transform;
            renderer.probeAnchor.localPosition = light;
        }

        void ToolWall(Transform inside) {
            // Along the west wall, leaning on a rail.
            var handles = new Shape();
            var iron = new Shape();
            var rail = new Shape();
            const float X = -InX;
            rail.Box(new Vector3(X + 0.02f, 1.0f, -0.2f), new Vector3(0.04f, 0.09f, 2.6f));
            foreach (float z in new[] { -1.35f, -0.95f, -0.5f, -0.05f, 0.4f, 0.85f }) {
                foreach (int s in new[] { -1, 1 }) rail.Log(new Vector3(X + 0.03f, 1.0f, z + s * 0.05f), new Vector3(X + 0.13f, 1.03f, z + s * 0.05f), 0.008f, 6);
            }
            // Turned to the wall, with their feet out from it.
            Quaternion Against(float lean, float sway) => Quaternion.Euler(0f, -90f, 0f) * Quaternion.Euler(lean, 0f, sway);
            Tools.Spade(handles, iron, new Vector3(X + 0.27f, 0f, -1.35f), Against(12f, 1f));
            Tools.Fork(handles, iron, new Vector3(X + 0.28f, 0f, -0.95f), Against(12f, -2f));
            Tools.Rake(handles, iron, new Vector3(X + 0.26f, 0f, -0.5f), Against(10f, 2f));
            Tools.Hoe(handles, iron, new Vector3(X + 0.25f, 0f, -0.05f), Against(9.5f, -1f));
            Tools.Spade(handles, iron, new Vector3(X + 0.26f, 0f, 0.4f), Against(11.5f, -1.5f));
            // A coil of rope on the last pegs.
            var rope = new Shape();
            for (int coil = 0; coil < 4; coil++) {
                Vector3 On(int i) {
                    float t = i * 2f * Mathf.PI / 18f;
                    return new Vector3(X + 0.06f + coil * 0.019f, 0.83f + Mathf.Cos(t) * (0.2f + coil * 0.006f), 0.85f + Mathf.Sin(t) * (0.14f - coil * 0.004f));
                }
                for (int i = 0; i < 18; i++) rope.Log(On(i), On(i + 1), 0.011f, 6);
            }
            var light = new Vector3(X + 0.6f, 0.9f, -0.3f);
            Loose(inside, "Tool Rail", "Wood", rail, light);
            Loose(inside, "Tool Handles", "Handles", handles, light);
            Loose(inside, "Tool Iron", "Iron", iron, light);
            Loose(inside, "Rope", "Rope", rope, light);
        }

        void Shelves(Transform inside) {
            // Along the east wall: planks on uprights, with pots and tins.
            const float X = InX - 0.21f, Z = 0.25f, Long = 1.7f, Deep = 0.34f;
            var wood = new Shape();
            float[] heights = { 0.42f, 0.95f, 1.45f };
            foreach (int sz in new[] { -1, 1 }) {
                foreach (int sx in new[] { -1, 1 }) wood.Box(new Vector3(X + sx * (Deep / 2f - 0.02f), 0.85f, Z + sz * (Long / 2f - 0.03f)), new Vector3(0.045f, 1.7f, 0.045f));
                foreach (float y in heights) wood.Box(new Vector3(X, y - 0.035f, Z + sz * (Long / 2f - 0.065f)), new Vector3(Deep - 0.05f, 0.045f, 0.025f));
            }
            foreach (float y in heights) {
                wood.Box(new Vector3(X - Deep / 4f, y, Z), new Vector3(Deep / 2f - 0.004f, 0.025f, Long));
                wood.Box(new Vector3(X + Deep / 4f, y, Z), new Vector3(Deep / 2f - 0.004f, 0.025f, Long + 0.03f));
            }
            Loose(inside, "Shelves", "Wood", wood, new Vector3(X - 0.5f, 1f, Z), 1);
            Collider(inside, new Vector3(X, 0.85f, Z), new Vector3(Deep, 1.7f, Long), "Shelves Collider");

            var pots = new Shape();
            void Pot(Vector3 foot, float r, Quaternion turn = default, bool rim = true) {
                float h = r * 1.75f, wall = Mathf.Max(0.005f, r * 0.08f);
                var profile = new List<Vector2> { new Vector2(0f, 0f), new Vector2(r * 0.66f, 0f), new Vector2(r * 0.66f, 0f), new Vector2(r * 0.92f, h * 0.78f) };
                if (rim) profile.AddRange(new[] { new Vector2(r * 0.92f, h * 0.78f), new Vector2(r * 1.02f, h * 0.78f), new Vector2(r * 1.02f, h * 0.78f), new Vector2(r * 1.05f, h), new Vector2(r * 1.05f, h) });
                else profile.Add(new Vector2(r, h));
                profile.AddRange(new[] { new Vector2(r * 1.05f - wall * 1.6f, h), new Vector2(r * 1.05f - wall * 1.6f, h), new Vector2(r * 0.66f - wall, wall * 1.5f), new Vector2(0f, wall * 1.5f) });
                pots.Lathe(foot, turn == default ? Quaternion.identity : turn, profile, 18);
            }
            // Stacked in each other, standing about, and one that fell over.
            float shelf = heights[1] + 0.0125f;
            foreach ((float z, int count, float r) in new[] { (-0.42f, 4, 0.085f), (-0.2f, 3, 0.075f), (0.02f, 1, 0.1f) }) {
                for (int k = 0; k < count; k++) Pot(new Vector3(X + Rand(-0.02f, 0.03f), shelf + k * r * 0.5f, Z + z), r, Quaternion.Euler(k * Rand(-2f, 2f), Rand(0f, 360f), k * Rand(-2f, 2f)));
            }
            Pot(new Vector3(X - 0.02f, shelf + 0.082f, Z + 0.25f), 0.08f, Quaternion.Euler(83f, 24f, 0f));
            Pot(new Vector3(X, heights[0] + 0.0125f, Z - 0.55f), 0.15f);
            Pot(new Vector3(X, heights[0] + 0.0125f, Z - 0.2f), 0.13f);
            Pot(new Vector3(2.12f, 0f, 1.32f - 2.2f), 0.19f);
            Pot(new Vector3(2.12f, 0.17f, 1.32f - 2.2f), 0.185f, Quaternion.Euler(2f, 0f, -3f));
            Pot(new Vector3(1.72f, 0f, -0.95f), 0.14f);
            Loose(inside, "Pots", "Pots", pots, new Vector3(1.6f, 0.9f, -0.3f));

            var tins = new Shape();
            foreach ((float x, float y, float z, float r, float h) in new[] { (0f, 0, 0.12f, 0.085f, 0.19f), (0.04f, 0, 0.33f, 0.085f, 0.19f), (-0.02f, 0, 0.55f, 0.055f, 0.12f),
                (0f, 2, -0.6f, 0.05f, 0.11f), (0.03f, 2, -0.47f, 0.05f, 0.11f), (0f, 1, 0.5f, 0.06f, 0.14f) }) {
                float foot = heights[(int)y] + 0.0125f;
                tins.Lathe(new Vector3(X + x, foot, Z + z), Quaternion.Euler(0f, Rand(0f, 90f), 0f), new[] { new Vector2(0f, 0f), new Vector2(r, 0f), new Vector2(r, 0f), new Vector2(r, h),
                    new Vector2(r, h), new Vector2(r * 0.93f, h + 0.002f), new Vector2(r * 0.93f, h + 0.002f), new Vector2(r * 0.9f, h - 0.004f), new Vector2(0f, h - 0.004f) }, 16);
            }
            Loose(inside, "Tins", "Iron", tins, new Vector3(1.7f, 0.9f, 0.4f));
            // Seed boxes on the top shelf.
            var boxes = new Shape();
            foreach ((float z, float turn) in new[] { (0.1f, 3f), (0.52f, -5f) }) {
                boxes.Box(new Vector3(X, heights[2] + 0.0125f + 0.05f, Z + z), new Vector3(0.24f, 0.1f, 0.36f), Quaternion.Euler(0f, turn, 0f));
            }
            Loose(inside, "Seed Boxes", "Wood", boxes, new Vector3(1.6f, 1.6f, 0.4f));
        }

        void Sacks(Transform inside) {
            // Full sacks in the south-east corner, two standing and one on its side over them.
            var sacks = new Shape();
            void Sack(Vector3 foot, Quaternion turn, Vector3 size, float seed) {
                const int Round = 20, Up = 14;
                var p = new Vector3[Round + 1, Up + 1];
                var uv = new Vector2[Round + 1, Up + 1];
                for (int i = 0; i <= Round; i++) {
                    float t = i % Round * 2f * Mathf.PI / Round;
                    for (int j = 0; j <= Up; j++) {
                        float v = j / (float)Up;
                        // Fuller below, and sewn flat along the top.
                        float girth = Mathf.Lerp(Mathf.Pow(Mathf.Sin(Mathf.PI * Mathf.Lerp(0.16f, 0.62f, v)), 0.5f), 0.86f, v * v), flat = Mathf.Lerp(1f, 0.09f, Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.45f, 0.97f, v)));
                        if (j == 0) girth = 0f;
                        float fold = 1f + 0.05f * Mathf.Sin(t * 5f + seed) * v + 0.09f * (Mathf.PerlinNoise(seed + Mathf.Cos(t) * 1.3f + v * 2f, seed + Mathf.Sin(t) * 1.3f) - 0.5f);
                        float c = Mathf.Cos(t), s = Mathf.Sin(t), square = 1f / Mathf.Pow(Mathf.Pow(Mathf.Abs(c), 2.8f) + Mathf.Pow(Mathf.Abs(s), 2.8f), 1f / 2.8f);
                        p[i, j] = foot + turn * new Vector3(c * square * girth * fold * size.x / 2f, Mathf.Max(0f, j - 1) / (Up - 1f) * size.y, s * square * girth * fold * flat * size.z / 2f);
                        uv[i, j] = new Vector2(i / (float)Round * (size.x + size.z) * 1.5f, v * size.y * 1.2f);
                    }
                }
                Vector3 middle = foot + turn * new Vector3(0f, size.y * 0.45f, 0f);
                sacks.Sheet(p, uv, at => {
                    Vector3 from = Quaternion.Inverse(turn) * (at - middle);
                    return turn * new Vector3(from.x * 0.4f, from.y < -size.y * 0.42f ? from.y * 4f : 0f, from.z);
                });
            }
            Sack(new Vector3(2.14f, 0f, -1.68f), Quaternion.Euler(3f, 20f, 2f), new Vector3(0.5f, 0.78f, 0.38f), 1.3f);
            Sack(new Vector3(1.62f, 0f, -1.72f), Quaternion.Euler(-5f, -8f, -4f), new Vector3(0.48f, 0.74f, 0.38f), 4.1f);
            Sack(new Vector3(1.5f, 0.17f, -1.24f), Quaternion.Euler(88f, 78f, 0f), new Vector3(0.46f, 0.72f, 0.34f), 8.6f);
            Loose(inside, "Sacks", "Sacks", sacks, new Vector3(1.2f, 0.8f, -1.0f), 1);
            Collider(inside, new Vector3(1.88f, 0.34f, -1.7f), new Vector3(1.05f, 0.68f, 0.45f), "Sacks Collider");
            Collider(inside, new Vector3(1.85f, 0.17f, -1.24f), new Vector3(0.75f, 0.34f, 0.46f), "Sacks Collider");
        }

        void Wheelbarrow(Transform inside) {
            // Tipped down on its legs by the west wall, its wheel towards the door.
            Transform barrow = Group(inside, "Wheelbarrow").transform;
            barrow.localPosition = new Vector3(-1.45f, 0f, 1.15f);
            barrow.localRotation = Quaternion.Euler(0f, -24f, 0f);
            var wood = new Shape();
            var iron = new Shape();
            // Along Z, the wheel in front. The shafts rise to the handles behind.
            var axle = new Vector3(0f, 0.2f, 0.62f);
            foreach (int s in new[] { -1, 1 }) {
                Vector3 front = axle + new Vector3(s * 0.09f, 0.02f, 0.06f), back = new Vector3(s * 0.27f, 0.5f, -0.72f);
                wood.Box((front + back) / 2f, new Vector3(0.04f, 0.05f, Vector3.Distance(front, back)), Quaternion.LookRotation(front - back));
                Vector3 leg = Vector3.Lerp(back, front, 0.3f);
                wood.Box(new Vector3(leg.x, leg.y / 2f, leg.z), new Vector3(0.04f, leg.y, 0.045f), Quaternion.Euler(0f, 0f, s * 3f));
                // The sides lean out.
                wood.Box(new Vector3(s * 0.285f, 0.56f, 0.02f), new Vector3(0.02f, 0.25f, 0.74f), Quaternion.Euler(9f, 0f, s * -24f));
            }
            for (int k = 0; k < 4; k++) wood.Box(new Vector3(0f, 0.425f - k * 0.0265f, -0.24f + k * 0.17f), new Vector3(0.46f, 0.02f, 0.165f), Quaternion.Euler(9f, 0f, 0f));
            wood.Box(new Vector3(0f, 0.52f, 0.41f), new Vector3(0.54f, 0.3f, 0.02f), Quaternion.Euler(28f, 0f, 0f));
            // The wheel: a rim of iron round spokes.
            const int Sides = 18;
            for (int k = 0; k < Sides; k++) {
                Vector3 On(int i, float r) => axle + Quaternion.Euler(i * 360f / Sides, 0f, 0f) * Vector3.up * r;
                iron.Box((On(k, 0.19f) + On(k + 1, 0.19f)) / 2f, new Vector3(0.045f, 0.009f, 0.069f), Quaternion.LookRotation(On(k + 1, 0.19f) - On(k, 0.19f), On(k, 1f) - axle));
                wood.Box((On(k, 0.17f) + On(k + 1, 0.17f)) / 2f, new Vector3(0.038f, 0.035f, 0.064f), Quaternion.LookRotation(On(k + 1, 0.17f) - On(k, 0.17f), On(k, 1f) - axle));
            }
            for (int k = 0; k < 3; k++) wood.Box(axle, new Vector3(0.028f, 0.32f, 0.034f), Quaternion.Euler(k * 60f + 10f, 0f, 0f));
            iron.Log(axle + Vector3.left * 0.11f, axle + Vector3.right * 0.11f, 0.014f, 8);
            Loose(barrow, "Wood", "Wood", wood, new Vector3(0f, 0.9f, 0f));
            Loose(barrow, "Iron", "Iron", iron, new Vector3(0f, 0.7f, 0.5f));
            Collider(barrow, new Vector3(0f, 0.35f, 0f), new Vector3(0.62f, 0.66f, 1.4f), "Wheelbarrow Collider");
        }

        void Bench(Transform inside) {
            // On the bench by the south wall, which the scene has: a saw, a hammer, nails in a tin, and flowerpots to mend.
            const float Y = 0.79f, Z = -1.73f;
            var iron = new Shape();
            var handles = new Shape();
            Quaternion saw = Quaternion.Euler(0f, 14f, 0f);
            var at = new Vector3(0.33f, Y + 0.004f, Z + 0.1f);
            iron.Flat(at + saw * new Vector3(-0.3f, 0f, -0.02f), at + saw * new Vector3(-0.3f, 0f, 0.03f), at + saw * new Vector3(0.12f, 0f, 0.06f), at + saw * new Vector3(0.12f, 0f, -0.05f));
            handles.Box(at + saw * new Vector3(0.17f, 0.008f, 0f), new Vector3(0.11f, 0.022f, 0.11f), saw);
            Quaternion hammer = Quaternion.Euler(0f, 62f, 0f);
            at = new Vector3(-0.38f, Y + 0.014f, Z + 0.12f);
            handles.Log(at + hammer * Vector3.left * 0.15f, at + hammer * Vector3.right * 0.12f, 0.013f, 8);
            iron.Box(at + hammer * new Vector3(0.12f, 0f, 0f), new Vector3(0.028f, 0.028f, 0.11f), hammer);
            var light = new Vector3(0f, 1.3f, Z + 0.4f);
            Loose(inside, "Bench Iron", "Iron", iron, light);
            Loose(inside, "Bench Handles", "Handles", handles, light);
        }

        // ---------------------------------------------------------------- build

        string Own(string name) => $"{Dir}/{name}.asset";

        [MenuItem("Demo/Build Shed Prefab", true)]
        static bool CanBuild() => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("Demo/Build Shed Prefab")]
        static void BuildFromMenu() => Run(() => new ShedBuilder().Build());

        /// <summary>Builds what is on and in the shed in a new, empty scene and saves it as the prefab.</summary>
        string Build() {
            Begin();
            Color C(float r, float g, float b) => new Color(r, g, b);
            // No board of a wall is so long that it needs a joint. The roof's waves have to meet those of its lower edge.
            SurfaceTypes.Make(Own("Shed Boards"), Types + "Weathered Boards.asset", (WoodGenerator g) => {
                g.EndJoints = WoodEndJoints.None;
                g.BoardWidth = 0.16f;
            });
            SurfaceTypes.Make(Own("Shed Roof"), Types + "Corrugated Iron.asset", (CorrugatedGenerator g) => {
                g.OwnUvs = true;
                g.Pitch = CorrugatedPitch;
                g.Depth = CorrugatedDepth;
            });
            // Boards, roof and frame have surfaces of their own, on their groups.
            AddMaterial("Boards", C(0.45f, 0.43f, 0.40f));
            AddMaterial("Roof", C(0.38f, 0.33f, 0.30f), null, 0.4f, 0.4f);
            AddMaterial("Wood", C(0.40f, 0.36f, 0.31f), "Weathered Boards");
            AddMaterial("Pots", C(0.60f, 0.33f, 0.21f), "Terracotta");
            AddMaterial("Sacks", C(0.46f, 0.37f, 0.25f), "Burlap Sacking");
            AddMaterial("Handles", C(0.42f, 0.32f, 0.21f), null, 0.3f);
            AddMaterial("Rope", C(0.46f, 0.38f, 0.26f), null, 0.05f);
            AddMaterial("Iron", C(0.15f, 0.13f, 0.12f), null, 0.4f, 0.8f);

            var shed = new GameObject(Name);
            Transform root = shed.transform;
            _outdoorAnchor = Group(root, "Outdoor Probe Anchor").transform;
            _outdoorAnchor.localPosition = new Vector3(0f, 8f, 0f);
            Boards(Group(root, "Outside").transform);
            Roof(root);
            Transform inside = Group(root, "Inside").transform;
            ToolWall(inside);
            Shelves(inside);
            Sacks(inside);
            Wheelbarrow(inside);
            Bench(inside);
            return Save(shed);
        }
    }
}
