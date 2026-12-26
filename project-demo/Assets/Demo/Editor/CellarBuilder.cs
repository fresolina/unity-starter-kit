using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi;
using Acurati.ProceduralMaterials;
using Acurati.StarterKit;
using Acurati.StarterKit.Samples;
using Acurati.TexelLinkedGi;
using UnityEditor;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Makes the cellar dug under Playground's cabin, <c>Assets/Playground/Cellar</c>: its prefab, meshes and materials. It was
    /// dug by hand: roughly a rectangle, its walls uneven. The west side and both ends are walled with stones, and the
    /// masonry stops in steps where its maker got to; the east side is still bare earth. The ladder comes down at the south
    /// end, from the hatch in the cabin's floor (<see cref="CabinBuilder"/>), and the locked door is at the north end. The
    /// prefab stands on the cellar's floor, right below the hatch's middle. **Demo > Build Cellar Prefab** writes over hand
    /// edits; after it, bake Playground's light again and save the scene.
    /// </summary>
    sealed class CellarBuilder : PrefabBuilder {
        protected override string Name => "Cellar";

        /// <summary>From the cabin's origin to the cellar's.</summary>
        internal static readonly Vector3 FromCabin = new Vector3(CabinBuilder.Hatch.center.x, -Depth, CabinBuilder.Hatch.center.y);

        // The floor under the ground's top. The room as it is meant, inside the stones; the walls wander off it.
        const float Depth = 2.45f, West = -1.75f, East = 1.65f, South = -1.25f, North = 5.65f, Corner = 0.32f;
        const float Ceiling = 2.24f, WallTop = 2.34f, RoomTop = Depth + CabinBuilder.CellarTop, CabinFloor = Depth + 0.16f;
        // The height of a grid row in the masonry, two to a course of its stones, and how many reach the top.
        const float Row = 0.12f;
        const int Full = 20;
        // How far the earth lies behind the stones' faces.
        const float Behind = 0.1f;
        // The far door: its middle, width and height.
        const float DoorX = -0.35f, DoorWidth = 1f, DoorHeight = 16 * Row;
        // Where the walls' way round starts, on the east side, and where the masonry starts and ends on it.
        const float StartZ = 2.2f, StoneStartZ = 0.6f, StoneEndX = 1.1f;

        System.Random _random = new System.Random(11);
        float Rand(float a, float b) => Mathf.Lerp(a, b, (float)_random.NextDouble());

        // ---------------------------------------------------------------- the way round the walls

        // Straight pieces and quarter turns, from the east wall's StartZ south, west, north, east and back.
        static readonly (Vector2 from, Vector2 to, Vector2 centre)[] s_way = Way();

        static (Vector2, Vector2, Vector2)[] Way() {
            Vector2 V(float x, float z) => new Vector2(x, z);
            const float C = Corner;
            Vector2 none = V(float.NaN, 0f);
            return new[] {
                (V(East, StartZ), V(East, South + C), none), (V(East, South + C), V(East - C, South), V(East - C, South + C)),
                (V(East - C, South), V(West + C, South), none), (V(West + C, South), V(West, South + C), V(West + C, South + C)),
                (V(West, South + C), V(West, North - C), none), (V(West, North - C), V(West + C, North), V(West + C, North - C)),
                (V(West + C, North), V(East - C, North), none), (V(East - C, North), V(East, North - C), V(East - C, North - C)),
                (V(East, North - C), V(East, StartZ), none),
            };
        }

        static float Length((Vector2 from, Vector2 to, Vector2 centre) piece) =>
            float.IsNaN(piece.centre.x) ? Vector2.Distance(piece.from, piece.to) : Corner * Mathf.PI / 2f;

        static float Around => s_way.Sum(Length);

        // How far round a place on one of the straight pieces is.
        static float At(int piece, Vector2 place) => s_way.Take(piece).Sum(Length) + Vector2.Distance(s_way[piece].from, place);

        // The meant wall line at a distance round, and the direction out of the room there.
        static (Vector2 at, Vector2 outward) Plan(float u) {
            u = Mathf.Repeat(u, Around);
            foreach (var piece in s_way) {
                float length = Length(piece);
                if (u > length) {
                    u -= length;
                    continue;
                }
                if (!float.IsNaN(piece.centre.x)) {
                    Vector2 a = piece.from - piece.centre, b = piece.to - piece.centre;
                    float turn = u / length * Mathf.PI / 2f;
                    Vector2 outward = (a * Mathf.Cos(turn) + b * Mathf.Sin(turn)).normalized;
                    return (piece.centre + outward * Corner, outward);
                }
                Vector2 along = (piece.to - piece.from).normalized;
                return (piece.from + along * u, new Vector2(-along.y, along.x));
            }
            return (s_way[0].from, Vector2.right);
        }

        // The room is not quite straight: it wanders sideways along its length, but not at the door.
        static Vector3 Wander(Vector2 plan, float y) =>
            new Vector3(plan.x + 0.08f * Mathf.Sin(plan.y * 0.85f + 0.4f) * Mathf.InverseLerp(North - 0.2f, North - 1.4f, plan.y), y, plan.y);

        static float Noise(float x, float y, float seed) => Mathf.PerlinNoise(x + seed, y + seed * 1.7f) * 2f - 1f;

        static Vector3 StonePoint(float u, float v) {
            (Vector2 at, Vector2 outward) = Plan(u);
            // Level where the door's frame stands against it.
            bool north = outward.y > 0.99f;
            float free = north ? Mathf.InverseLerp(DoorWidth / 2f + 0.12f, DoorWidth / 2f + 0.4f, Mathf.Abs(at.x - DoorX)) : 1f;
            float off = free * (0.045f * Noise(u * 0.8f, v * 0.8f, 5.3f) + 0.012f * Noise(u * 3.3f, v * 3.3f, 9.1f)
                // It leans back against the earth.
                + 0.07f * (v / WallTop - 0.5f));
            return Wander(at + outward * off, v);
        }

        static Vector3 EarthPoint(float u, float v) {
            (Vector2 at, Vector2 outward) = Plan(u);
            float hollow = At(8, new Vector2(East, 3.4f));
            float off = Behind + 0.085f * Noise(u * 0.55f, v * 0.6f, 2.2f) + 0.02f * Noise(u * 2.1f, v * 2.3f, 6.4f)
                // Crumbled earth lies against its foot, and it was dug deeper in one place.
                - 0.15f * (1f - Mathf.SmoothStep(0f, 1f, v / 0.4f))
                + 0.16f * Mathf.Exp(-Mathf.Pow((u - hollow) / 0.55f, 2f) - Mathf.Pow((v - 1.1f) / 0.5f, 2f));
            return Wander(at + outward * off, v);
        }

        // ---------------------------------------------------------------- walls

        void Walls(Transform walls) {
            float begin = At(0, new Vector2(East, StoneStartZ)), end = At(6, new Vector2(StoneEndX, North));
            float doorFrom = At(6, new Vector2(DoorX - DoorWidth / 2f, North)), doorTo = At(6, new Vector2(DoorX + DoorWidth / 2f, North));
            // The masonry's height where it starts and where it ends: steps of whole courses.
            (float until, int rows)[] rise = { (0.33f, 4), (0.62f, 6), (1.0f, 10), (1.3f, 16) };
            (float until, int rows)[] fall = { (0.26f, 4), (0.5f, 10) };
            int RowsAt(float u) {
                foreach (var step in rise) if (u - begin < step.until) return step.rows;
                foreach (var step in fall) if (end - u < step.until) return step.rows;
                return Full;
            }
            var breaks = new List<float> { begin, end, doorFrom, doorTo };
            breaks.AddRange(rise.Select(s => begin + s.until));
            breaks.AddRange(fall.Select(s => end - s.until));
            breaks.Sort();
            var us = new List<float>();
            for (int k = 0; k + 1 < breaks.Count; k++) {
                int parts = Mathf.Max(1, Mathf.RoundToInt((breaks[k + 1] - breaks[k]) / 0.11f));
                for (int i = 0; i < parts; i++) us.Add(Mathf.Lerp(breaks[k], breaks[k + 1], i / (float)parts));
            }
            us.Add(end);
            // From just under the floor.
            float[] vs = Enumerable.Range(0, Full + 1).Select(j => j == 0 ? -0.06f : Mathf.Min(j * Row, WallTop)).ToArray();
            var stone = new Shape();
            var points = new Vector3[us.Count, vs.Length];
            var uv = new Vector2[us.Count, vs.Length];
            var cells = new bool[us.Count, vs.Length];
            for (int i = 0; i < us.Count; i++) {
                for (int j = 0; j < vs.Length; j++) {
                    points[i, j] = StonePoint(us[i], vs[j]);
                    uv[i, j] = new Vector2(us[i], vs[j]);
                    if (i + 1 == us.Count || j + 1 == vs.Length) continue;
                    float middle = (us[i] + us[i + 1]) / 2f;
                    bool door = middle > doorFrom && middle < doorTo && vs[j + 1] < DoorHeight + 0.01f;
                    cells[i, j] = !door && j < RowsAt(middle);
                }
            }
            var inside = new Vector3((West + East) / 2f, 1.1f, (South + North) / 2f);
            Vector3 Inward(Vector3 p) {
                // The way to the room's middle line, not to its middle: the walls are long.
                var line = new Vector3(inside.x, p.y, Mathf.Clamp(p.z, South + 1f, North - 1f));
                return line - p;
            }
            stone.Sheet(points, uv, Inward, cells);
            // The tops of the steps, and the ends of the courses above them, back into the earth.
            for (int i = 0; i + 1 < us.Count; i++) {
                float a = us[i], b = us[i + 1], middle = (a + b) / 2f;
                int rows = RowsAt(middle);
                Vector3 Back(float u) {
                    Vector2 outward = Plan(u).outward;
                    return new Vector3(outward.x, 0f, outward.y) * 0.4f;
                }
                if (rows < Full) {
                    Vector3 p = points[i, rows], q = points[i + 1, rows];
                    stone.Face(new[] { p, q, q + Back(b), p + Back(a) }, Enumerable.Repeat(Vector3.up, 4).ToArray(),
                        new[] { new Vector2(a, 0f), new Vector2(b, 0f), new Vector2(b, 0.4f), new Vector2(a, 0.4f) });
                }
                int before = i == 0 ? 0 : RowsAt((us[i - 1] + a) / 2f);
                void End(int column, int low, int high, float towards) {
                    if (high <= low) return;
                    float u = us[column];
                    Vector3 p = points[column, low], q = points[column, high], back = Back(u);
                    Vector2 outward = Plan(u).outward;
                    // Along the way round, from the direction out: it runs clockwise seen from above.
                    Vector3 facing = new Vector3(outward.y, 0f, -outward.x) * towards;
                    stone.Face(new[] { p, q, q + back, p + back }, Enumerable.Repeat(facing, 4).ToArray(),
                        new[] { new Vector2(0f, vs[low]), new Vector2(0f, vs[high]), new Vector2(0.4f, vs[high]), new Vector2(0.4f, vs[low]) });
                }
                End(i, before, rows, -1f);
                End(i, rows, before, 1f);
                if (i + 2 == us.Count) End(i + 1, 0, rows, 1f);
            }
            Uneven(walls, "Stones", "Stones", stone);

            // The earth, from behind the masonry's end round to behind its start.
            float earthBegin = At(6, new Vector2(DoorX + DoorWidth / 2f + 0.12f, North)), earthEnd = Around + At(2, new Vector2(0.6f, South));
            int across = Mathf.RoundToInt((earthEnd - earthBegin) / 0.1f);
            const int Up = 24;
            points = new Vector3[across + 1, Up + 1];
            uv = new Vector2[across + 1, Up + 1];
            for (int i = 0; i <= across; i++) {
                float u = Mathf.Lerp(earthBegin, earthEnd, i / (float)across);
                for (int j = 0; j <= Up; j++) {
                    float v = Mathf.Lerp(-0.06f, WallTop, j / (float)Up);
                    points[i, j] = EarthPoint(u, v);
                    uv[i, j] = new Vector2(u, v);
                }
            }
            var earth = new Shape();
            earth.Sheet(points, uv, Inward);
            Uneven(walls, "Earth", "Earth", earth);

            // Behind it all: nobody who gets through a wall falls out of the world, and no daylight comes in under the ground,
            // which ends a few metres away.
            const float Far = 0.55f, Thick = 0.4f, Bottom = -0.45f, Under = Depth - 0.1f;
            float middleX = (West + East) / 2f, middleZ = (South + North) / 2f, wide = East - West + 2f * Far, deep = North - South + 2f * Far;
            var dark = new Shape();
            void Backing(Vector3 centre, Vector3 size) {
                Collider(walls, centre, size, "Backstop");
                dark.Box(centre, size);
            }
            foreach (int s in new[] { -1, 1 }) {
                Backing(new Vector3(middleX + s * (wide / 2f + Thick / 2f), (Bottom + Under) / 2f, middleZ), new Vector3(Thick, Under - Bottom, deep + 2f * Thick));
                Backing(new Vector3(middleX, (Bottom + Under) / 2f, middleZ + s * (deep / 2f + Thick / 2f)), new Vector3(wide, Under - Bottom, Thick));
            }
            dark.Box(new Vector3(middleX, Bottom + 0.05f, middleZ), new Vector3(wide, 0.1f, deep));
            Part(walls, "Ground Around", "Earth", dark, 1);
        }

        // Walked against as it looks, for its bulges reach into the room.
        void Uneven(Transform parent, string name, string material, Shape shape) {
            GameObject part = Part(parent, name, material, shape);
            part.AddComponent<MeshCollider>().sharedMesh = part.GetComponent<MeshFilter>().sharedMesh;
        }

        void FloorAndCeiling(Transform room) {
            const float X0 = West - 0.35f, X1 = East + 0.45f, Z0 = South - 0.35f, Z1 = North + 0.3f;
            int across = Mathf.RoundToInt((X1 - X0) / 0.12f), along = Mathf.RoundToInt((Z1 - Z0) / 0.12f);
            var points = new Vector3[across + 1, along + 1];
            var uv = new Vector2[across + 1, along + 1];
            for (int i = 0; i <= across; i++) {
                for (int j = 0; j <= along; j++) {
                    float x = Mathf.Lerp(X0, X1, i / (float)across), z = Mathf.Lerp(Z0, Z1, j / (float)along);
                    points[i, j] = new Vector3(x, 0.014f * Noise(x * 0.9f, z * 0.9f, 4.4f) + 0.006f * Noise(x * 3f, z * 3f, 8.8f), z);
                    uv[i, j] = new Vector2(x, z);
                }
            }
            var floor = new Shape();
            floor.Sheet(points, uv, _ => Vector3.up);
            Part(room, "Floor", "Floor", floor);
            Collider(room, new Vector3((X0 + X1) / 2f, -0.2f, (Z0 + Z1) / 2f), new Vector3(X1 - X0, 0.4f, Z1 - Z0), "Floor Collider");

            // Boards laid over the logs, with the hatch's shaft through them.
            Rect hole = CabinBuilder.Hatch;
            float halfX = hole.width / 2f + CabinBuilder.ShaftWall, halfZ = hole.height / 2f + CabinBuilder.ShaftWall;
            var boards = new Shape();
            foreach ((float x0, float x1, float z0, float z1) in new[] {
                (X0, X1, Z0, -halfZ), (X0, -halfX, -halfZ, halfZ), (halfX, X1, -halfZ, halfZ), (X0, X1, halfZ, Z1) }) {
                boards.Quad(new Vector3(x0, Ceiling, z0), new Vector3(x1, Ceiling, z0), new Vector3(x1, Ceiling, z1), new Vector3(x0, Ceiling, z1), Vector3.down);
                Collider(room, new Vector3((x0 + x1) / 2f, Ceiling + 0.05f, (z0 + z1) / 2f), new Vector3(x1 - x0, 0.1f, z1 - z0), "Ceiling Collider");
            }
            Part(room, "Ceiling", "Planks", boards);

            // The logs that carry them, their ends in the walls, with posts under some on the side without masonry, and the
            // frame round the shaft.
            var logs = new Shape();
            var ends = new Shape();
            float[] beams = { -0.84f, 0.84f, 1.85f, 2.85f, 3.85f, 4.85f };
            foreach (float z in beams) {
                float radius = Rand(0.075f, 0.088f), y = Ceiling - radius + 0.012f;
                logs.Log(new Vector3(West - 0.12f, y + Rand(-0.006f, 0.006f), z + Rand(-0.03f, 0.03f)),
                    new Vector3(East + 0.28f, y + Rand(-0.006f, 0.006f), z + Rand(-0.03f, 0.03f)), radius, 12, Vector3.up, ends: ends);
            }
            foreach (float x in new[] { -halfX - 0.05f, halfX + 0.05f }) {
                logs.Log(new Vector3(x, Ceiling - 0.055f, -0.8f), new Vector3(x, Ceiling - 0.055f, 0.8f), 0.055f, 10, Vector3.up, ends: ends);
            }
            foreach (float z in new[] { 0.84f, 2.85f, 4.85f }) {
                float x = Rand(1.24f, 1.32f);
                logs.Log(new Vector3(x + Rand(-0.03f, 0.03f), -0.05f, z), new Vector3(x, Ceiling - 0.13f, z), Rand(0.062f, 0.072f), 12, ends: ends);
                Collider(room, new Vector3(x, 1.05f, z), new Vector3(0.12f, 2.1f, 0.12f), "Post Collider");
            }
            Part(room, "Logs", "Logs", logs);
            Part(room, "Log Ends", "Log Ends", ends, 1);
            // Boards behind two of the posts, to hold the worst of the earth.
            var hold = new Shape();
            foreach ((float y, float z, float tilt) in new[] { (0.45f, 3.86f, 1.2f), (0.72f, 3.8f, -1.6f), (1.5f, 3.9f, 0.8f) }) {
                hold.Box(new Vector3(1.4f, y, z), new Vector3(0.03f, 0.2f, 2.3f), Quaternion.Euler(tilt, 0f, 0f));
            }
            Part(room, "Holding Boards", "Planks", hold);
        }

        // ---------------------------------------------------------------- the far door

        void FarDoor(Transform room) {
            var frame = new Shape();
            const float Post = 0.13f, Front = North - 0.07f, Deep = 0.34f;
            foreach (int s in new[] { -1, 1 }) {
                frame.Box(new Vector3(DoorX + s * (DoorWidth / 2f + Post / 2f - 0.01f), DoorHeight / 2f, Front + Deep / 2f), new Vector3(Post, DoorHeight, Deep));
            }
            frame.Box(new Vector3(DoorX, DoorHeight + 0.06f, Front + Deep / 2f - 0.01f), new Vector3(DoorWidth + 2f * Post + 0.1f, 0.14f, Deep + 0.02f));
            frame.Box(new Vector3(DoorX, 0.005f, Front + Deep / 2f), new Vector3(DoorWidth, 0.05f, Deep));
            Part(room, "Far Door Frame", "Timber", frame);
            // Nothing is dug behind it yet.
            var backing = new Shape();
            backing.Box(new Vector3(DoorX, 1.05f, North + 0.24f), new Vector3(DoorWidth + 0.3f, 2.3f, 0.04f));
            Part(room, "Behind The Far Door", "Earth", backing, 1);
            Collider(room, new Vector3(DoorX, 1.05f, North + 0.3f), new Vector3(DoorWidth + 0.3f, 2.3f, 0.12f), "Behind The Far Door Collider");

            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>("Assets/_Samples/starter-kit/Usage samples/Prefabs/DoorLocked.prefab");
            var door = (GameObject)PrefabUtility.InstantiatePrefab(prefab, room);
            door.name = "Far Door";
            door.transform.localPosition = new Vector3(DoorX - DoorWidth / 2f, 0.03f, North + 0.03f);
            Transform model = door.transform.Find("Model"), keyhole = door.transform.Find("Keyhole");
            model.localPosition = new Vector3(DoorWidth / 2f, (DoorHeight - 0.03f) / 2f, 0f);
            model.localScale = new Vector3(DoorWidth - 0.01f, DoorHeight - 0.035f, 0.08f);
            keyhole.localPosition = new Vector3(keyhole.localPosition.x, 0.93f, 0f);
            foreach (MeshRenderer renderer in door.GetComponentsInChildren<MeshRenderer>(true)) {
                renderer.sharedMaterial = _materials[renderer.transform == model ? "Planks" : "Iron"];
            }
            var battens = new Shape();
            foreach (float y in new[] { 0.28f, 1.62f }) {
                battens.Box(new Vector3(0.44f, y, -0.048f), new Vector3(0.84f, 0.06f, 0.012f));
                for (float x = 0.08f; x < 0.85f; x += 0.15f) battens.Box(new Vector3(x, y, -0.056f), new Vector3(0.022f, 0.022f, 0.012f), Quaternion.Euler(0f, 0f, 45f));
            }
            battens.Box(new Vector3(0.88f, 1.12f, -0.06f), new Vector3(0.025f, 0.16f, 0.03f));
            Part(door.transform, "Irons", "Iron", battens, 0);
            var use = door.GetComponent<ConfigurableInteractable>();
            use.DisplayName = "Low door";
            use.Description = "Locked. A cold draught comes through the keyhole.";
            // No key in the game fits yet: the lock asks for one that is not in the world, as a lock without a key takes any.
            var key = Group(door.transform, "Missing Key");
            key.AddComponent<Key>();
            key.SetActive(false);
            var turns = new SerializedObject(door.GetComponent<Lock>());
            turns.FindProperty("_key").objectReferenceValue = key.GetComponent<Key>();
            turns.ApplyModifiedPropertiesWithoutUndo();
            foreach (Component component in door.GetComponentsInChildren<Component>(true)) PrefabUtility.RecordPrefabInstancePropertyModifications(component);
        }

        // ---------------------------------------------------------------- the ladder

        void MakeLadder(Transform root) {
            // Foot and top of the rails, leaning on the shaft's south side: so steep that who falls past it is not caught between it and the
            // shaft's north side.
            var foot = new Vector3(0f, 0f, -0.08f);
            var top = new Vector3(0f, CabinFloor - 0.15f, -0.49f);
            Vector3 up = (top - foot).normalized;
            Quaternion lean = Quaternion.LookRotation(Vector3.Cross(Vector3.right, up), up);
            float length = Vector3.Distance(foot, top);
            var ladder = Group(root, "Ladder");
            var wood = new Shape();
            foreach (int s in new[] { -1, 1 }) {
                wood.Box((foot + top) / 2f + Vector3.right * (s * 0.24f), new Vector3(0.045f, length, 0.09f), lean);
            }
            const float Rung = 0.28f;
            for (float y = Rung; y < top.y - 0.05f; y += Rung) {
                Vector3 at = Vector3.Lerp(foot, top, y / top.y);
                wood.Box(at, new Vector3(0.46f, 0.032f, 0.1f), Quaternion.Euler(Rand(-1.5f, 1.5f), 0f, Rand(-1f, 1f)));
            }
            Part(ladder.transform, "Model", "Planks", wood, 0);
            var solid = Group(ladder.transform, "Solid");
            solid.transform.localPosition = (foot + top) / 2f;
            solid.transform.localRotation = lean;
            solid.AddComponent<BoxCollider>().size = new Vector3(0.52f, length, 0.1f);
            // Over the hatch, in use while it is open: whoever looks into the hole is offered the ladder.
            BoxCollider opening = Collider(ladder.transform, new Vector3(0f, CabinFloor + 0.05f, 0f), new Vector3(CabinBuilder.Hatch.width - 0.1f, 0.5f, CabinBuilder.Hatch.height), "Opening");
            opening.isTrigger = true;
            opening.enabled = false;

            Transform Pose(string name, Vector3 feet, float yaw, float pitch) {
                Transform pose = Group(ladder.transform, name).transform;
                pose.localPosition = feet;
                pose.localRotation = Quaternion.Euler(pitch, yaw, 0f);
                return pose;
            }
            // The feet on a rung, the body a little out from it.
            Vector3 On(float y) => Vector3.Lerp(foot, top, y / top.y) + Vector3.forward * 0.42f;
            var use = ladder.AddComponent<Interactable>();
            use.DisplayName = "Ladder";
            use.Description = "Steep, but it holds.";
            var climb = ladder.AddComponent<Ladder>();
            var data = new SerializedObject(climb);
            data.FindProperty("_top").objectReferenceValue = Pose("Top", new Vector3(0f, CabinFloor, -1.0f), 180f, 0f);
            data.FindProperty("_bottom").objectReferenceValue = Pose("Bottom", new Vector3(0f, 0f, 0.95f), 10f, 0f);
            data.FindProperty("_climbTop").objectReferenceValue = Pose("Climb Top", On(1.72f), 180f, 20f);
            data.FindProperty("_climbBottom").objectReferenceValue = Pose("Climb Bottom", On(0.2f), 180f, 8f);
            data.FindProperty("_opening").objectReferenceValue = opening;
            data.FindProperty("_rungs").floatValue = Rung;
            data.ApplyModifiedPropertiesWithoutUndo();
        }

        // ---------------------------------------------------------------- what the digger left

        void Work(Transform root) {
            Transform work = Group(root, "Work").transform;
            // Stones that show in the earth. They have texels of their own, as light through the hatch falls in patches.
            var stones = new Shape();
            for (int k = 0; k < 16; k++) {
                float u = At(8, new Vector2(East, Rand(0.9f, 5.2f))), v = Mathf.Lerp(0.12f, 2.05f, Mathf.Pow(Rand(0f, 1f), 1.3f));
                float size = Rand(0.09f, 0.3f);
                Vector2 outward = Plan(u).outward;
                stones.Stone(EarthPoint(u, v) + new Vector3(outward.x, 0f, outward.y) * size * 0.12f, new Vector3(size, size * Rand(0.55f, 0.8f), size * Rand(0.8f, 1.3f)),
                    Quaternion.Euler(Rand(-20f, 20f), Rand(0f, 360f), Rand(-20f, 20f)), k * 3.1f + 1f, new Vector3(-outward.x, 0f, -outward.y));
            }
            Part(work, "Stones In The Earth", "Loose Stones", stones);

            // The heap he builds from, at the masonry's end by the door, and a few on its steps.
            var heap = new Shape();
            var middle = new Vector3(1.12f, 0f, 5.0f);
            for (int layer = 0; layer < 3; layer++) {
                int count = new[] { 9, 5, 2 }[layer];
                for (int k = 0; k < count; k++) {
                    float turn = k * 2f * Mathf.PI / count + layer, reach = new[] { 0.34f, 0.19f, 0.08f }[layer] * Rand(0.75f, 1.15f), size = Rand(0.2f, 0.32f);
                    heap.Stone(middle + new Vector3(Mathf.Cos(turn) * reach * 0.8f, 0.075f + layer * 0.13f, Mathf.Sin(turn) * reach), new Vector3(size, size * 0.62f, size * 0.85f),
                        Quaternion.Euler(Rand(-14f, 14f), Rand(0f, 360f), Rand(-14f, 14f)), 40f + layer * 17f + k * 2.3f);
                }
            }
            foreach ((float x, float y, float z) in new[] { (1.72f, 4 * Row + 0.05f, 0.45f), (1.7f, 6 * Row + 0.05f, 0.12f), (0.98f, 4 * Row + 0.05f, North + 0.08f) }) {
                heap.Stone(new Vector3(x, y, z), new Vector3(0.24f, 0.13f, 0.2f), Quaternion.Euler(0f, Rand(0f, 360f), 0f), x * 9f + z);
            }
            foreach ((float x, float z) in new[] { (0.62f, 4.62f), (1.35f, 1.35f), (1.2f, 1.6f), (0.95f, 4.25f) }) {
                float size = Rand(0.12f, 0.19f);
                heap.Stone(new Vector3(x, size * 0.25f, z), new Vector3(size, size * 0.6f, size * 0.9f), Quaternion.Euler(0f, Rand(0f, 360f), 0f), x * 7f + z);
            }
            Part(work, "Loose Stones", "Loose Stones", heap);
            Collider(work, new Vector3(middle.x, 0.18f, middle.z), new Vector3(0.75f, 0.36f, 0.85f), "Heap Collider");

            // Roots that come through under the ceiling.
            var roots = new Shape();
            for (int k = 0; k < 11; k++) {
                float u = At(8, new Vector2(East, Rand(0.8f, 5.2f))), radius = Rand(0.004f, 0.01f), v = Rand(1.75f, 2.2f);
                Vector2 outward = Plan(u).outward;
                Vector3 at = EarthPoint(u, v) + new Vector3(outward.x, 0f, outward.y) * 0.03f;
                Vector3 way = (new Vector3(-outward.x, -0.5f, -outward.y) + new Vector3(0f, 0f, Rand(-0.5f, 0.5f))).normalized;
                int pieces = 5 + k % 4;
                for (int s = 0; s < pieces; s++) {
                    Vector3 next = at + way * Rand(0.035f, 0.06f);
                    roots.Log(at, next, radius * (1f - s / (float)(pieces + 1)), 5);
                    at = next;
                    way = (way + new Vector3(Rand(-0.2f, 0.2f), -0.45f, Rand(-0.35f, 0.35f))).normalized;
                }
            }
            Loose(work, "Roots", "Roots", roots, new Vector3(1.0f, 1.7f, 3f));

            // His spade against the wall, and the bucket.
            var handles = new Shape();
            var iron = new Shape();
            Tools.Spade(handles, iron, new Vector3(1.12f, 0f, 2.15f), Quaternion.Euler(0f, 90f, 0f) * Quaternion.Euler(13f, 0f, 0f));
            iron.Lathe(new Vector3(0.78f, 0.004f, 4.95f), Quaternion.identity, new[] { new Vector2(0f, 0f), new Vector2(0.095f, 0f), new Vector2(0.095f, 0f),
                new Vector2(0.13f, 0.24f), new Vector2(0.135f, 0.245f), new Vector2(0.126f, 0.24f), new Vector2(0.092f, 0.008f), new Vector2(0f, 0.008f) });
            Loose(work, "Handles", "Handles", handles, new Vector3(0.95f, 0.8f, 2.15f));
            Loose(work, "Iron", "Iron", iron, new Vector3(0.8f, 0.5f, 3.6f));
        }

        // What has no texels of its own takes the light at its anchor, in front of the wall it is in or at.
        void Loose(Transform parent, string name, string material, Shape shape, Vector3 light, int gi = 0) {
            var renderer = Part(parent, name, material, shape, gi).GetComponent<MeshRenderer>();
            renderer.probeAnchor = Group(parent, name + " Probe Anchor").transform;
            renderer.probeAnchor.localPosition = light;
        }

        // ---------------------------------------------------------------- build

        [MenuItem("Demo/Build Cellar Prefab", true)]
        static bool CanBuild() => !EditorApplication.isPlayingOrWillChangePlaymode;

        [MenuItem("Demo/Build Cellar Prefab")]
        static void BuildFromMenu() => Run(() => new CellarBuilder().Build());

        /// <summary>Builds the cellar in a new, empty scene and saves it as the prefab.</summary>
        string Build() {
            Begin();
            Color C(float r, float g, float b) => new Color(r, g, b);
            string Own(string name) => $"{Dir}/{name}.asset";
            // The walls and the floor are curved, so they are laid by their own UVs.
            SurfaceTypes.Make(Own("Uneven Stone"), Types + "Cellar Stone.asset", (StoneGenerator g) => g.OwnUvs = true);
            SurfaceTypes.Make(Own("Uneven Floor"), Types + "Cellar Earth.asset", (EarthGenerator g) => g.OwnUvs = true);
            SurfaceTypes.Make(Own("Loose Stone"), Types + "Granite.asset", (RockGenerator g) => {
                g.OwnUvs = true;
                g.Covered = 1.2f;
                g.Lichens = 0f;
                g.Damp = 0.25f;
                g.Colour = C(0.36f, 0.35f, 0.33f);
                g.Second = C(0.38f, 0.32f, 0.27f);
            });
            AddMaterial("Stones", C(0.38f, 0.35f, 0.31f), Own("Uneven Stone"));
            AddMaterial("Earth", C(0.27f, 0.19f, 0.13f), "Dug Earth");
            AddMaterial("Floor", C(0.28f, 0.21f, 0.15f), Own("Uneven Floor"));
            AddMaterial("Loose Stones", C(0.36f, 0.34f, 0.31f), Own("Loose Stone"));
            AddMaterial("Planks", C(0.30f, 0.23f, 0.17f), "Rough Dark Boards");
            AddMaterial("Timber", C(0.32f, 0.24f, 0.17f), "Rotten Timber");
            AddMaterial("Logs", C(0.40f, 0.34f, 0.27f), "Weathered Log");
            AddMaterial("Log Ends", C(0.38f, 0.30f, 0.22f), "Log End");
            AddMaterial("Handles", C(0.42f, 0.32f, 0.21f), null, 0.3f);
            AddMaterial("Roots", C(0.30f, 0.21f, 0.14f));
            AddMaterial("Iron", C(0.13f, 0.12f, 0.12f), null, 0.4f, 0.8f);

            var cellar = new GameObject(Name);
            Transform root = cellar.transform;
            Transform room = Group(root, "Room").transform;
            Walls(Group(room, "Walls").transform);
            FloorAndCeiling(room);
            FarDoor(room);
            MakeLadder(root);
            Work(root);

            // One box round everything uneven, as the rooms of the bakes are boxes, and under the ground's own underside.
            var low = new Vector3(West - 0.3f, -0.08f, South - 0.3f);
            var high = new Vector3(East + 0.5f, RoomTop, North + 0.36f);
            var stated = room.gameObject.AddComponent<TexelLinkedGiRoom>();
            stated.SetName(Name);
            stated.SetBox((low + high) / 2f, high - low);
            var other = room.gameObject.AddComponent<BakedGiRoom>();
            other.SetBox((low + high) / 2f, high - low);
            var named = new SerializedObject(other);
            named.FindProperty("_roomName").stringValue = Name;
            named.ApplyModifiedPropertiesWithoutUndo();

            // The ladder reaches up into the hatch, and is lit where most of it stands.
            Transform ladder = root.Find("Ladder");
            var rails = ladder.Find("Model").GetComponent<MeshRenderer>();
            rails.probeAnchor = Group(ladder, "Probe Anchor").transform;
            rails.probeAnchor.localPosition = new Vector3(0f, 1.1f, 0.5f);
            return Save(cellar);
        }
    }
}
