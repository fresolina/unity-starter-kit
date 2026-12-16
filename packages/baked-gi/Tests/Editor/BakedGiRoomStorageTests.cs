using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

namespace Acurati.BakedGi.Tests.Editor {
    /// <summary>
    /// The light a volume composes from what it stores per source and room must be the light the engine itself makes with
    /// the same doors: with more lights than the engine holds at once, and with more doors and rooms than a bit mask of one
    /// would hold. Needs a graphics device.
    /// </summary>
    sealed partial class BakedGiRoomStorageTests {
        const int Rays = 1024;
        const int ComposeFrames = 24;
        const float Room = 2f, Wall = 0.2f, Pitch = Room + Wall, Height = 2.4f;

        readonly List<Object> _created = new List<Object>();
        readonly List<Light> _switchedOff = new List<Light>();

        [SetUp]
        public void SwitchOffOtherLights() {
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include)) {
                if (light.enabled) {
                    light.enabled = false;
                    _switchedOff.Add(light);
                }
            }
        }

        [Test]
        public void BakeInputsRejectChangesBeforePublication() {
            var (volume, lamps) = TwoLitRooms();
            var build = AssetDatabase.LoadAssetAtPath<TextAsset>("Packages/com.acurati.baked-gi/Runtime/BakedGiVolume.cs");
            var other = AssetDatabase.LoadAssetAtPath<TextAsset>("Packages/com.acurati.baked-gi/Runtime/BakedGiSwitch.cs");
            Assert.NotNull(build);
            Assert.NotNull(other);
            void Use(TextAsset asset) => volume.SetBuilt(asset, System.Array.Empty<MeshRenderer>(), System.Array.Empty<MeshRenderer>());
            Use(build);
            var inputs = new BakedGiBaker.BakeInputs(volume, build.bytes);
            inputs.Validate(true);
            var original = lamps[0].transform.position;
            lamps[0].transform.position += Vector3.right;
            Assert.Throws<System.InvalidOperationException>(() => inputs.Validate(false));
            lamps[0].transform.position = original;
            var door = volume.Switches[0].transform;
            var doorPosition = door.position;
            door.position += Vector3.right;
            Assert.Throws<System.InvalidOperationException>(() => inputs.Validate(true));
            door.position = doorPosition;
            var settings = new SerializedObject(volume);
            int rays = volume.BakeRaysPerTexel;
            void SetRays(int value) {
                settings.FindProperty("_bakeRaysPerTexel").intValue = value;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }
            SetRays(rays * 2);
            Assert.Throws<System.InvalidOperationException>(() => inputs.Validate(false));
            SetRays(rays);
            inputs.Validate(true);
            Use(other);
            Assert.Throws<System.InvalidOperationException>(() => inputs.Validate(true));
        }

        [TearDown]
        public void DestroyCreated() {
            foreach (Object created in _created) {
                if (created != null) {
                    Object.DestroyImmediate(created);
                }
            }
            _created.Clear();
            foreach (Light light in _switchedOff) {
                if (light != null) {
                    light.enabled = true;
                }
            }
            _switchedOff.Clear();
        }

        BakedGiRoom ExplicitRoom(float x) {
            var go = new GameObject("Duplicate name");
            _created.Add(go);
            go.transform.position = new Vector3(x, 0, 0);
            var room = go.AddComponent<BakedGiRoom>();
            room.SetBox(Vector3.up * (Height * 0.5f), new Vector3(Room, Height, Room));
            return room;
        }

        static void SetLayout(BakedGiVolume volume, BakedGiRoom[] rooms, params BakedGiVolume.Portal[] portals) {
            var serialized = new SerializedObject(volume);
            var list = serialized.FindProperty("_explicitRooms");
            list.arraySize = rooms.Length;
            for (int i = 0; i < rooms.Length; i++) list.GetArrayElementAtIndex(i).objectReferenceValue = rooms[i];
            serialized.FindProperty("_portals").arraySize = portals.Length;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            portals.CopyTo(volume.Portals, 0);
        }

        [Test]
        public void CutWarningCountsOnlyAffectedReceivers() {
            var data = new BakedGiData { ReceiverUv = new[] { new Vector2[100], new Vector2[12] } };
            Assert.IsNull(BakedGiBuilder.CutWarning(data));
            data.RenderMeshes = new[] { new BakedGiRenderMesh { Receiver = 1, SourceCount = 4 } };
            var warning = BakedGiBuilder.CutWarning(data);
            StringAssert.Contains("1 of 2 receivers", warning);
            StringAssert.Contains("4 source vertices and 12 generated vertices", warning);
        }

        [Test]
        public void ExplicitRoomReferencesSurviveBuildBakeAndRename() {
            var door = Corridor(2, 1)[0];
            Lamp(0);
            var volume = Volume(2, new BakedGiSwitch[0]);
            var left = ExplicitRoom(0);
            var right = ExplicitRoom(Pitch);
            SetLayout(volume, new[] { right, left }, new BakedGiVolume.Portal { From = left, To = right, Door = door });
            var built = BakedGiBuilder.Compute(volume);
            var data = BakedGiData.FromBytes(built.Data.ToBytes());
            Assert.AreEqual(2, data.CellNames.Length);
            Assert.AreEqual(1, data.Doorways.Single().Cell);
            Assert.AreEqual(0, data.Doorways.Single().OtherCell);
            Assert.AreEqual(0, new BakedGiInspection(data).MixedPixels);
            Assert.AreEqual(0, new BakedGiInspection(data).SharedCount);
            CheckChartPadding(data);
            Assert.AreEqual(0, new BakedGiInspection(data).UnresolvedCount);
            var counts = new int[2];
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 p = data.SamplePositions[t * BakedGiData.MaxSamplePoints];
                if (Mathf.Abs(p.y) > 0.001f || Mathf.Abs(p.z) > 0.9f || Mathf.Abs(p.x - Pitch / 2) < 0.2f) continue;
                int slot = p.x < Pitch / 2 ? 1 : 0;
                if (Mathf.Abs(p.x - (1 - slot) * Pitch) > 0.9f) continue;
                Assert.AreEqual(slot + 1, data.RoomSurfaceIds[t]);
                counts[slot]++;
            }
            Assert.That(counts, Is.All.GreaterThan(0));
            var bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, data).ToBytes());
            Assert.IsTrue(bake.HasSceneMeshes);
            Assert.AreEqual(data.RenderMeshes.Length, bake.ReceiverUv.Count(uv => uv.Length == 0));
            int floor = System.Array.FindIndex(built.Receivers, r => r.name == "Floor");
            Assert.That(data.RenderMeshes.Any(m => m.Receiver == floor), Is.True);
            var originals = built.Receivers.Select(r => r.GetComponent<MeshFilter>().sharedMesh).ToArray();
            volume.SetBuilt(null, built.Receivers, built.OccluderRenderers);
            BakedGiSceneMeshes.Install(volume, bake, data);
            foreach (var cut in data.RenderMeshes) {
                var mesh = built.Receivers[cut.Receiver].GetComponent<MeshFilter>().sharedMesh;
                Assert.AreNotSame(originals[cut.Receiver], mesh);
                _created.Add(mesh);
                Assert.IsEmpty(bake.ReceiverUv[cut.Receiver]);
                Assert.AreEqual(HideFlags.None, mesh.hideFlags);
                Assert.AreEqual(data.ReceiverUv[cut.Receiver].Length, mesh.vertexCount);
                Assert.AreEqual(mesh.vertexCount, mesh.normals.Length);
                Assert.AreEqual(mesh.vertexCount, mesh.tangents.Length);
                Assert.AreEqual(mesh.vertexCount, mesh.uv.Length);
                Assert.AreEqual(data.ReceiverUv[cut.Receiver], mesh.uv2);
                built.Receivers[cut.Receiver].GetComponent<MeshFilter>().sharedMesh = originals[cut.Receiver];
                if (cut.Receiver == floor) CheckFloor(data, mesh, built.Receivers[floor]);
            }
            left.name = "Renamed";
            Assert.IsEmpty(BakedGiBuilder.StaleReasons(data, BakedGiBuilder.Inputs(volume)));
            Assert.AreEqual(1, bake.RoomAt(Vector3.up));
            Assert.AreEqual(0, bake.RoomAt(Vector3.up + Vector3.right * Pitch));
            Assert.AreEqual(2, bake.RoomAt(Vector3.left * 10));
            Assert.AreEqual(1, bake.Layout.Portals[0].From);
            Assert.AreEqual(0, bake.Layout.Portals[0].To);
            Assert.That(bake.Parts.Any(p => p.Switches.Contains(0)), Is.True);
            Assert.That(bake.MaskBlocks.Any(m => m.Switches.Contains(0)), Is.True);
        }

        // Check the actual triangles consumed by the renderer, independently of the stored texel IDs.
        // The shared floor's original top is just two triangles, both crossing the wall and doorway.
        static void CheckFloor(BakedGiData data, Mesh mesh, MeshRenderer renderer) {
            Mesh source = renderer.GetComponent<MeshFilter>().sharedMesh;
            Assert.Greater(mesh.vertexCount, source.vertexCount);
            var points = mesh.vertices.Select(renderer.transform.TransformPoint).ToArray();
            var uv = mesh.uv2;
            var indices = mesh.triangles;
            var rooms = new HashSet<int>();
            float area = 0;
            for (int i = 0; i < indices.Length; i += 3) {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                Vector3 centre = (points[a] + points[b] + points[c]) / 3;
                if (Mathf.Abs(centre.y) > 0.0001f) continue;
                int room = data.Layout.RoomAt(centre + Vector3.up * 0.001f);
                rooms.Add(room);
                area += Vector3.Cross(points[b] - points[a], points[c] - points[a]).y / 2;
                int chart = ChartAt(uv[a]);
                Assert.AreEqual(chart, ChartAt(uv[b]));
                Assert.AreEqual(chart, ChartAt(uv[c]));
                Assert.AreEqual(room, data.ChartRooms[chart]);
                for (int k = 0; k < 3; k++) {
                    Vector3 inside = Vector3.Lerp(points[indices[i + k]], centre, 0.01f);
                    Assert.AreEqual(room, data.Layout.RoomAt(inside + Vector3.up * 0.001f));
                }
            }
            CollectionAssert.AreEquivalent(new[] { 0, 1, data.Layout.Exterior }, rooms);
            Assert.AreEqual((2 * Pitch + Wall) * (Pitch + Wall), area, 0.0001f);

            int ChartAt(Vector2 p) {
                float x = p.x * data.AtlasWidth, y = p.y * data.AtlasHeight;
                return System.Array.FindIndex(data.Charts, chart =>
                    x >= chart.AtlasX - 0.01f && x <= chart.AtlasX + chart.Width * chart.ScaleX + 0.01f &&
                    y >= chart.AtlasY - 0.01f && y <= chart.AtlasY + chart.Height * chart.ScaleY + 0.01f);
            }
        }

        static void CheckChartPadding(BakedGiData data) {
            Assert.AreEqual(data.Charts.Length, data.ChartRooms.Length);
            var owners = Enumerable.Repeat(-1, data.AtlasWidth * data.AtlasHeight).ToArray();
            const int g = BakedGiData.Gutter;
            for (int i = 0; i < data.Charts.Length; i++) {
                var chart = data.Charts[i];
                for (int y = -g; y < chart.Height * chart.ScaleY + g; y++) {
                    for (int x = -g; x < chart.Width * chart.ScaleX + g; x++) {
                        int at = (chart.AtlasY + y) * data.AtlasWidth + chart.AtlasX + x;
                        if (owners[at] >= 0) Assert.Fail($"Overlapping chart gutters at {at}");
                        owners[at] = data.ChartRooms[i];
                    }
                }
            }
            void Check(uint pixel, uint donor) {
                int at = (int)(pixel >> 16) * data.AtlasWidth + (int)(pixel & 65535);
                if (owners[at] != data.ChartRooms[data.RecordChart[donor]])
                    Assert.Fail($"Pixel {at} samples another room through texel {donor}");
            }
            Assert.IsNotEmpty(data.Padding);
            for (int i = 0; i < data.Padding.Length; i += 2) Check(data.Padding[i], data.Padding[i + 1]);
            for (int i = 0; i < data.Refined.Length; i += BakedGiData.RefinedStride)
                for (int k = 0; k < 4; k++)
                    if (((data.Refined[i + 5] >> (8 * k)) & 255) != 0) Check(data.Refined[i], data.Refined[i + 1 + k]);
        }

        // Clipping a shared floor there leaves sides with no area, which once stopped the build.
        [Test]
        public void ExplicitRoomsAreBuiltFarFromTheOrigin() {
            var door = Corridor(2, 1)[0];
            var volume = Volume(2, new BakedGiSwitch[0]);
            var left = ExplicitRoom(0);
            var right = ExplicitRoom(Pitch);
            SetLayout(volume, new[] { left, right }, new BakedGiVolume.Portal { From = left, To = right, Door = door });
            // Built at every step out, some 500 m apart. From about 6 km some of them used to fail.
            for (int step = 0; step < 12; step++) {
                foreach (var go in _created.OfType<GameObject>())
                    if (go.transform.parent == null) go.transform.position += Vector3.right * 517.3f;
                BakedGiBuilder.Compute(volume);
            }
            var data = BakedGiBuilder.Compute(volume).Data;
            Assert.IsNotEmpty(data.RenderMeshes);
            CheckChartPadding(data);
        }

        [Test]
        public void ABakeIsTimedByStageAndByPass() {
            var door = Corridor(2, 1)[0];
            Lamp(0);
            var volume = Volume(2, new[] { door });
            BakedGiBaker.BakeNow(volume, BakedGiBuilder.Compute(volume).Data);
            var times = BakedGiBaker.LastTimes;
            foreach (string stage in new[] { "plan", "engine setup", "trace submit", "compose", "readback wait", "packing", "mask plan" }) {
                Assert.That(times.Stages.ContainsKey(stage), Is.True, stage);
            }
            // Each second counts to one stage.
            Assert.That(times.Stages.Values.Sum(), Is.LessThanOrEqualTo(times.Total));
            Assert.That(times.Passes.Count, Is.GreaterThan(1), "the doors open and shut");
            Assert.That(times.Passes.Any(p => p.Closed.Length == 1), Is.True);
            Assert.That(times.Passes.All(p => p.Stages.ContainsKey("trace submit")), Is.True);
            Assert.Greater(times.ReadBytes, 0);
        }

        // Buffers left as the GPU handed them out and a ray budget that followed frame times once made each bake its own. A
        // guard only: a scene this small rarely picks up stray memory.
        [Test]
        public void TwoBakesOfOneSceneAreByteForByteTheSame() {
            var door = Corridor(2, 1)[0];
            Lamp(0);
            Lamp(1);
            var volume = Volume(2, new[] { door });
            var data = BakedGiBuilder.Compute(volume).Data;
            byte[] first = BakedGiBaker.BakeNow(volume, data).ToBytes();
            CollectionAssert.AreEqual(first, BakedGiBaker.BakeNow(volume, data).ToBytes());
        }

        [Test]
        public void LampsOfOneNameAreTakenInTheOrderOfWhereTheyStand() {
            var lamps = new[] { Lamp(0), Lamp(0), Lamp(0) };
            lamps[0].transform.position = new Vector3(2f, 1f, 0f);
            lamps[1].transform.position = new Vector3(-1f, 1f, 0f);
            lamps[2].transform.position = new Vector3(2f, 0.5f, 0f);
            CollectionAssert.AreEqual(new[] { lamps[1], lamps[2], lamps[0] }, BakedGiBaker.StaticLights());
        }

        // Stopped early and late in the light, and in the shadow masks.
        [Test]
        public void ABakeStoppedPartWayLeavesNothingThatChangesTheNext() {
            var door = Corridor(2, 1)[0];
            Lamp(0);
            var volume = Volume(2, new[] { door });
            var data = BakedGiBuilder.Compute(volume).Data;
            int steps = 0;
            byte[] whole = BakedGiBaker.BakeNow(volume, data, () => steps++).ToBytes();
            foreach (int stopAt in new[] { 1, steps / 2, steps }) {
                int step = 0;
                Assert.Throws<System.OperationCanceledException>(() => BakedGiBaker.BakeNow(volume, data, () => {
                    if (++step == stopAt) throw new System.OperationCanceledException();
                }));
                Assert.IsFalse(BakedGiBaker.Baking);
                CollectionAssert.AreEqual(whole, BakedGiBaker.BakeNow(volume, data).ToBytes(), $"after stopping at step {stopAt}");
            }
        }

        [Test]
        public void ABakeThatCannotBeWrittenKeepsTheOldFile() {
            string folder = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "baked-gi-" + System.Guid.NewGuid().ToString("N"));
            System.IO.Directory.CreateDirectory(folder);
            string path = System.IO.Path.Combine(folder, "Bake.bakedgi.bytes");
            try {
                BakedGiBaker.Replace(path, new byte[] { 1 });
                BakedGiBaker.Replace(path, new byte[] { 2, 3 });
                CollectionAssert.AreEqual(new byte[] { 2, 3 }, System.IO.File.ReadAllBytes(path));
                // Held open by another, the file cannot be replaced.
                using (System.IO.File.Open(path, System.IO.FileMode.Open, System.IO.FileAccess.Read, System.IO.FileShare.None)) {
                    Assert.Catch<System.IO.IOException>(() => BakedGiBaker.Replace(path, new byte[] { 4 }));
                }
                CollectionAssert.AreEqual(new byte[] { 2, 3 }, System.IO.File.ReadAllBytes(path));
                CollectionAssert.AreEqual(new[] { path }, System.IO.Directory.GetFiles(folder));
            } finally {
                System.IO.Directory.Delete(folder, true);
            }
        }

        [Test]
        public void SourceTimesAreOfTheirPassesAndOnlyOfTheirBake() {
            var times = new BakedGiBakeTimes();
            times.BeginPass(new int[0], new[] { 0, 1 });
            using (times.Measure("trace")) System.Threading.Thread.Sleep(5);
            times.BeginPass(new[] { 0 }, new[] { 1 });
            using (times.Measure("trace")) System.Threading.Thread.Sleep(5);
            times.EndPasses();
            times.Stop();
            var record = BakedGiBakeCosts.Of(times, 7ul, 3);
            Assert.AreEqual(1, record.Sources[0].Passes);
            Assert.AreEqual(2, record.Sources[1].Passes);
            Assert.AreEqual(times.Stages["trace"], record.Sources[1].Seconds, 1e-9);
            Assert.AreEqual(record.Sources[0].Seconds / 2, record.Sources[0].Share, 1e-9);
            StringAssert.Contains("shared by up to 2", BakedGiBakeCosts.Describe(record, 7ul, 1));
            StringAssert.Contains("not recorded", BakedGiBakeCosts.Describe(record, 7ul, 2));
            StringAssert.Contains("stale", BakedGiBakeCosts.Describe(record, 8ul, 1));
            StringAssert.Contains("unavailable", BakedGiBakeCosts.Describe(null, 7ul, 1));
        }

        // Two lit rooms and a door between them; baked once into a cache that the later bakes start from.
        (BakedGiVolume volume, Light[] lamps) TwoLitRooms() {
            var door = Corridor(2, 1)[0];
            var lamps = new[] { Lamp(0), Lamp(1) };
            return (Volume(2, new[] { door }), lamps);
        }

        // Bakes from what the cache holds, and in full: the two must be the same bytes. Returns the first bake's counts.
        static BakedGiBakeTimes SameAsFull(BakedGiVolume volume, BakedGiData data, ref BakedGiBakeCache cache) {
            var next = BakedGiBakeCache.FromBytes(cache.ToBytes(), cache.Global);
            byte[] changed = BakedGiBaker.BakeNow(volume, data, null, next).ToBytes();
            BakedGiBakeTimes times = BakedGiBaker.LastTimes;
            cache = next;
            CollectionAssert.AreEqual(BakedGiBaker.BakeNow(volume, data).ToBytes(), changed, "against a full bake");
            return times;
        }

        static BakedGiBakeCache Baked(BakedGiVolume volume, BakedGiData data) {
            var cache = new BakedGiBakeCache(1ul);
            BakedGiBaker.BakeNow(volume, data, null, cache);
            return cache;
        }

        [Test]
        public void BakeChangesWithNothingChangedTracesNothing() {
            var (volume, _) = TwoLitRooms();
            var data = BakedGiBuilder.Compute(volume).Data;
            var cache = Baked(volume, data);
            StringAssert.Contains("Traces no light", BakedGiBaker.Preview(volume, data, cache));
            var times = SameAsFull(volume, data, ref cache);
            Assert.AreEqual(0, times.Traced);
            Assert.AreEqual(0, times.TilesTraced);
            Assert.Greater(times.Reused, 0);
            // What it kept serves the next one too.
            Assert.AreEqual(0, SameAsFull(volume, data, ref cache).Traced);
        }

        [Test]
        public void BakeChangesKeepsTheLightOfALampThatOnlyChangedItsColour() {
            var (volume, lamps) = TwoLitRooms();
            var data = BakedGiBuilder.Compute(volume).Data;
            var cache = Baked(volume, data);
            lamps[0].color = Color.red;
            lamps[0].intensity = 3f;
            var times = SameAsFull(volume, data, ref cache);
            Assert.AreEqual(0, times.Traced);
        }

        Light AddedLamp() {
            var added = Lamp(0);
            added.name = "Storage test lamp added";
            added.transform.position += new Vector3(-0.5f, -0.2f, 0.4f);
            return added;
        }

        [Test]
        public void BakeChangesTracesAMovedLampAlone() {
            var (volume, lamps) = TwoLitRooms();
            var data = BakedGiBuilder.Compute(volume).Data;
            var cache = Baked(volume, data);
            lamps[1].transform.position += new Vector3(0.4f, -0.3f, 0.2f);
            StringAssert.Contains(lamps[1].name, BakedGiBaker.Preview(volume, data, cache));
            StringAssert.DoesNotContain(lamps[0].name, BakedGiBaker.Preview(volume, data, cache));
            var moved = SameAsFull(volume, data, ref cache);
            Assert.Greater(moved.Traced, 0);
            Assert.Greater(moved.Reused, moved.Traced);
        }

        [TestCase(true)]
        [TestCase(false)]
        public void BakeChangesAddsOrDeletesALamp(bool add) {
            var (volume, _) = TwoLitRooms();
            var data = BakedGiBuilder.Compute(volume).Data;
            var extra = add ? null : AddedLamp();
            var cache = Baked(volume, data);
            if (add) AddedLamp();
            else Object.DestroyImmediate(extra.gameObject);
            var result = SameAsFull(volume, data, ref cache);
            Assert.Greater(result.Reused, 0);
            if (add) Assert.Greater(result.Traced, 0);
            else Assert.AreEqual(0, result.Traced, "what was kept of the others still serves");
        }

        [Test]
        public void BakeChangesKeepsAMovedLampAcrossAdditionAndDeletion() {
            // One room without door variants keeps the successive disk-cache round trips inexpensive.
            var volume = Volume(1, Corridor(1, 0));
            var lamp = Lamp(0);
            var data = BakedGiBuilder.Compute(volume).Data;
            var cache = Baked(volume, data);
            lamp.transform.position += new Vector3(0.4f, -0.3f, 0.2f);
            BakedGiBakeTimes Update() {
                cache = BakedGiBakeCache.FromBytes(cache.ToBytes(), cache.Global);
                BakedGiBaker.BakeNow(volume, data, null, cache);
                return BakedGiBaker.LastTimes;
            }
            Assert.Greater(Update().Traced, 0);
            var added = AddedLamp();
            Assert.Greater(Update().Traced, 0);
            Object.DestroyImmediate(added.gameObject);
            Assert.AreEqual(0, SameAsFull(volume, data, ref cache).Traced);
        }

        [Test]
        public void BakeChangesTracesAMovedDoorsPasses() {
            var (volume, _) = TwoLitRooms();
            var data = BakedGiBuilder.Compute(volume).Data;
            var cache = Baked(volume, data);
            volume.Switches[0].transform.position += new Vector3(0f, 0f, 0.15f);
            var times = SameAsFull(volume, data, ref cache);
            Assert.Greater(times.Traced, 0);
            Assert.Greater(times.Reused, 0, "the light with all doors open does not depend on where a door shuts");
        }

        [Test]
        public void BakeChangesTracesAgainAfterAStopAndAfterDamageOrAnotherBuild() {
            var (volume, lamps) = TwoLitRooms();
            var data = BakedGiBuilder.Compute(volume).Data;
            var cache = Baked(volume, data);
            byte[] kept = cache.ToBytes();
            lamps[0].transform.position += new Vector3(0.3f, 0f, 0.3f);
            // Stopped part way: the cache is only written from a finished bake, so the retry starts from the old one.
            int step = 0;
            Assert.Throws<System.OperationCanceledException>(() => BakedGiBaker.BakeNow(volume, data, () => {
                if (++step == 3) throw new System.OperationCanceledException();
            }, BakedGiBakeCache.FromBytes(kept, 1ul)));
            Assert.Greater(SameAsFull(volume, data, ref cache).Traced, 0);

            kept[kept.Length / 2] ^= 1;
            Assert.IsNull(BakedGiBakeCache.FromBytes(kept, 1ul).Engine, "damaged");
            Assert.IsNull(BakedGiBakeCache.FromBytes(cache.ToBytes(), 2ul).Engine, "of another build, ray count or package");
            StringAssert.StartsWith("Everything", BakedGiBaker.Preview(volume, data, new BakedGiBakeCache(1ul)));
        }

        [Test]
        public void RoomChunksKeepTheirIdsAndLightWhenTheRoomsAreListedInAnotherOrder() {
            var doors = Corridor(3, 2);
            for (int i = 0; i < 3; i++) Lamp(i);
            var volume = Volume(3, new BakedGiSwitch[0]);
            var rooms = new[] { ExplicitRoom(0), ExplicitRoom(Pitch), ExplicitRoom(2 * Pitch) };
            var portals = new[] {
                new BakedGiVolume.Portal { From = rooms[0], To = rooms[1], Door = doors[0] },
                new BakedGiVolume.Portal { From = rooms[1], To = rooms[2], Door = doors[1] } };

            (BakedGiBake bake, BakedGiChunks chunks) Chunked(params BakedGiRoom[] listed) {
                SetLayout(volume, listed, portals);
                var data = BakedGiBuilder.Compute(volume).Data;
                var bake = BakedGiBaker.BakeNow(volume, data);
                return (bake, BakedGiChunks.Split(bake, BakedGiChunkCharts.Of(data)));
            }

            var (bake, chunks) = Chunked(rooms);
            var (otherBake, other) = Chunked(rooms[2], rooms[0], rooms[1]);

            // Every chunk joined is the bake again.
            CollectionAssert.AreEqual(bake.ToBytes(), chunks.Join(chunks.RoomIds).ToBytes());
            var one = chunks.Join(new[] { chunks.RoomIds[0] });
            Assert.That(one.Parts, Is.Not.Empty);
            Assert.That(one.Parts.Select(p => p.Room), Is.All.EqualTo(0));
            Assert.Less(one.MaskBlocks.Length, bake.MaskBlocks.Length);

            CollectionAssert.AreEqual(new[] { chunks.RoomIds[2], chunks.RoomIds[0], chunks.RoomIds[1], chunks.RoomIds[3] }, other.RoomIds);
            CollectionAssert.AreEqual(chunks.Chunks.Keys, other.Chunks.Keys);
            CollectionAssert.AreEquivalent(chunks.BlockIds, other.BlockIds);
            foreach (ulong id in chunks.Chunks.Keys) {
                var before = chunks.Join(new[] { id });
                var after = other.Join(new[] { id });
                Assert.AreEqual(chunks.Chunks[id].Length, other.Chunks[id].Length);
                Assert.AreEqual(before.Parts.Length, after.Parts.Length);
                for (int p = 0; p < before.Parts.Length; p++) {
                    CollectionAssert.AreEqual(before.Parts[p].Blocks, after.Parts[p].Blocks);
                    for (int v = 0; v < before.Parts[p].VariantCount; v++) {
                        // To a step of the stored format: sums taken in another order of rooms round differently.
                        uint[] x = before.Parts[p].Pixels[v], y = after.Parts[p].Pixels[v];
                        for (int i = 0; i < x.Length; i++) {
                            Vector3 a = BakedGiPacking.Unpack(x[i]), b = BakedGiPacking.Unpack(y[i]);
                            Assert.LessOrEqual((a - b).magnitude, 0.04f * a.magnitude, "pixel");
                        }
                        for (int i = 0; i < 3; i++) {
                            Assert.LessOrEqual((before.Parts[p].SH[v][i] - after.Parts[p].SH[v][i]).magnitude, 1e-5f, "probe");
                        }
                    }
                }
                CollectionAssert.AreEqual(before.MaskBlocks.Select(m => m.Constant), after.MaskBlocks.Select(m => m.Constant));
                CollectionAssert.AreEqual(before.MaskBlocks.SelectMany(m => m.Tiles).SelectMany(t => t),
                    after.MaskBlocks.SelectMany(m => m.Tiles).SelectMany(t => t));
                CollectionAssert.AreEqual(before.MaskRooms.SelectMany(m => m.Values), after.MaskRooms.SelectMany(m => m.Values));
            }
            Debug.Log($"Room chunks: bake {bake.ToBytes().Length} B, index {chunks.Index.Length} B, chunks "
                + string.Join(" ", chunks.Chunks.Select(c => $"{(chunks.Shared.ContainsKey(c.Key) ? "shared " : "")}{c.Value.Length}"))
                + $" B, {chunks.Chunks.Count(c => c.Value.SequenceEqual(other.Chunks[c.Key]))}/{chunks.Chunks.Count} byte-identical after the reorder.");
        }

        // The mask atlas as the bake's tiles give it, worked out here: each tile's variants by how far its doors are open.
        static void CheckMaskTiles(BakedGiVolume volume, BakedGiBake bake, float[] open, string when) {
            BakedGiBake.MaskBlock[] tiled = bake.MaskBlocks.Where(m => m.Tiles.Length > 0).ToArray();
            int side = BakedGiBake.MaskTileSide, wide = Mathf.CeilToInt(Mathf.Sqrt(tiled.Length));
            Color[] atlas = Read(volume.MaskTexture);
            int width = volume.MaskTexture.width, off = 0;
            for (int t = 0; t < tiled.Length; t++) {
                BakedGiBake.MaskBlock mask = tiled[t];
                for (int i = 0; i < side * side; i++) {
                    Color at = atlas[(t / wide * side + i / side) * width + t % wide * side + i % side];
                    for (int c = 0; c < BakedGiBake.MaskChannels; c++) {
                        float sum = 0f;
                        for (int v = 0; v < mask.Tiles.Length; v++) {
                            float weight = 1f;
                            for (int bit = 0; bit < mask.Switches.Length; bit++) {
                                weight *= ((v >> bit) & 1) == 1 ? open[mask.Switches[bit]] : 1f - open[mask.Switches[bit]];
                            }
                            sum += weight * mask.Tiles[v][i * BakedGiBake.MaskChannels + c];
                        }
                        if (Mathf.Abs(at[c] * 255f - Mathf.Min(sum, 255f)) > 1f) off++;
                    }
                }
            }
            Assert.AreEqual(0, off, $"mask texels off, {when}");
        }

        [Test]
        public void MasksAndLightSurviveDroppedUploadsALateSwitchOnAndALostTexture() {
            BakedGiSwitch[] switches = Corridor(3, 2);
            var lamps = new[] { Lamp(0), Lamp(1), Lamp(2) };
            var volume = Volume(3, switches);
            var built = BakedGiBuilder.Compute(volume);
            var bake = BakedGiBaker.BakeNow(volume, built.Data);
            Assert.That(bake.MaskBlocks.Count(m => m.Tiles.Length > 0 && m.Switches.Length == 0), Is.GreaterThan(0), "fixed tiles");
            Assert.That(bake.MaskBlocks.Count(m => m.Switches.Length > 0), Is.GreaterThan(0), "tiles a door changes");
            var reference = BakedGiBake.FromBytes(bake.ToBytes());
            var shown = BakedGiBake.FromBytes(bake.ToBytes());
            ShowWithSceneMeshes(volume, shown, built, lamps);

            var open = new float[2];
            void Set(float first, float second) {
                switches[0].Open = open[0] = first;
                switches[1].Open = open[1] = second;
                volume.Compose();
            }
            var states = new[] { (0f, 0f), (0.5f, 1f), (1f, 0.5f), (1f, 1f), (0f, 1f) };
            var light = new List<Color[]>();
            foreach (var (first, second) in states) {
                Set(first, second);
                CheckMaskTiles(volume, reference, open, $"open {first} {second}");
                light.Add(Read(volume.LightTexture));
            }

            // What a player drops after uploading: composing goes on without it.
            BakedGiVolume.ReleaseUploads(shown);
            BakedGiVolume.ReleaseMaskUploads(shown);
            Assert.IsNull(shown.Parts[0].Pixels[0]);
            for (int s = 0; s < states.Length; s++) {
                Set(states[s].Item1, states[s].Item2);
                CheckMaskTiles(volume, reference, open, "after the arrays were dropped");
                CollectionAssert.AreEqual(light[s], Read(volume.LightTexture));
            }

            // Off when shown: no mask memory until they are switched on.
            volume.ShadowMasks = false;
            volume.ShowUnsaved(BakedGiBake.FromBytes(bake.ToBytes()), built.Receivers, lamps);
            Assert.IsNull(volume.MaskTexture);
            Set(0.5f, 0f);
            volume.ShadowMasks = true;
            CheckMaskTiles(volume, reference, open, "switched on late");

            // A device that drops the textures' content.
            volume.MaskTexture.Release();
            volume.LightTexture.Release();
            Set(1f, 0.5f);
            typeof(BakedGiVolume).GetMethod("Update", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .Invoke(volume, null);
            Assert.IsTrue(volume.LightTexture.IsCreated());
            CheckMaskTiles(volume, reference, open, "after the textures were lost");
            CollectionAssert.AreEqual(light[2], Read(volume.LightTexture));
        }

        [Test]
        public void PagedOcclusionReadsAsTheDenseTextureDoes() {
            // 3 x 2 blocks of light pixels, with occlusion in the corners, on both sides of block edges and in one middle.
            const int width = 24, height = 16, side = BakedGiBake.AoSide, page = BakedGiBake.BlockSide * side + 2;
            var places = new (int x, int y)[] { (0, 0), (23, 15), (7, 3), (8, 3), (16, 8), (12, 4) };
            var random = new System.Random(1);
            var pixels = places.Select(p => (uint)(p.x | p.y << 16)).ToArray();
            var blocks = Enumerable.Range(0, places.Length * side * side).Select(_ => (byte)random.Next(200)).ToArray();
            var dense = Enumerable.Repeat((byte)255, width * side * height * side).ToArray();
            for (int i = 0; i < places.Length; i++)
                for (int j = 0; j < side * side; j++)
                    dense[(places[i].y * side + j / side) * width * side + places[i].x * side + j % side] = blocks[i * side * side + j];

            Texture2D texture = BakedGiVolume.OcclusionPagesOf(pixels, blocks, width, height, true, out uint[] pages);
            _created.Add(texture);
            byte[] paged = texture.GetPixelData<byte>(0).ToArray();
            int wide = texture.width / page;
            Assert.That(pages.Count(p => p != 0), Is.LessThan(pages.Length), "a block without occlusion near it has no page");

            static float Sample(byte[] texels, int width, float x, float y) {
                int height = texels.Length / width;
                float u = x - 0.5f, v = y - 0.5f;
                int x0 = Mathf.FloorToInt(u), y0 = Mathf.FloorToInt(v);
                float At(int i, int j) => texels[Mathf.Clamp(j, 0, height - 1) * width + Mathf.Clamp(i, 0, width - 1)];
                return Mathf.Lerp(Mathf.Lerp(At(x0, y0), At(x0 + 1, y0), u - x0), Mathf.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), u - x0), v - y0);
            }
            // As BakedGiAo in BakedGiLit.hlsl, at places an eighth of an occlusion texel apart over the whole texture.
            for (float y = 0f; y <= height; y += 1f / 32f) {
                for (float x = 0f; x <= width; x += 1f / 32f) {
                    int bx = (int)(Mathf.Min(x, width - 0.5f) / 8f), by = (int)(Mathf.Min(y, height - 0.5f) / 8f);
                    uint at = pages[by * 3 + bx];
                    float value = 255f;
                    if (at != 0) {
                        int p = (int)at - 1;
                        value = Sample(paged, texture.width, p % wide * page + 1 + (x - bx * 8) * side, p / wide * page + 1 + (y - by * 8) * side);
                    }
                    float expected = Sample(dense, width * side, x * side, y * side);
                    if (Mathf.Abs(expected - value) > 0.01f) Assert.Fail($"at light pixel {x}, {y}: {value} for {expected}");
                }
            }
        }

        [Test]
        public void ReadersAndMasksFollowWhatMovesBetweenSearches() {
            BakedGiSwitch[] switches = Corridor(2, 1);
            var lamps = new[] { Lamp(0), Lamp(1) };
            var volume = Volume(2, switches);
            var built = BakedGiBuilder.Compute(volume);
            var bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _created.Add(ball);
            ball.transform.position = new Vector3(0f, 1f, 0f);
            ball.transform.localScale = Vector3.one * 0.05f;
            var reader = ball.GetComponent<MeshRenderer>();
            reader.sharedMaterial = material;
            ShowWithSceneMeshes(volume, bake, built, lamps);
            var find = (System.Action)System.Delegate.CreateDelegate(typeof(System.Action), volume,
                typeof(BakedGiVolume).GetMethod("FindReaders", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic));

            find();
            uint first = reader.GetShaderUserValue();
            Assert.That(first, Is.GreaterThan(1u), "read a room");
            // Moved into the other room, before the next search: followed at once.
            ball.transform.position = new Vector3(Pitch, 1f, 0f);
            find();
            uint second = reader.GetShaderUserValue();
            Assert.AreNotEqual(first, second);
            // Nothing moved: nothing is written again.
            reader.SetShaderUserValue(0u);
            find();
            Assert.AreEqual(0u, reader.GetShaderUserValue());
            // A door moving works them all out again.
            switches[0].Open = 0.5f;
            find();
            Assert.AreEqual(second, reader.GetShaderUserValue());
            // Gone from the box, and back, over two searches.
            reader.enabled = false;
            for (int i = 0; i < 30; i++) find();
            Assert.AreEqual(0u, reader.GetShaderUserValue());
            reader.enabled = true;
            for (int i = 0; i < 30; i++) find();
            Assert.AreEqual(second, reader.GetShaderUserValue());

            int Count(string field) => ((System.Collections.IDictionary)typeof(BakedGiVolume)
                .GetField(field, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(volume)).Count;
            int rooms = Count("_readerRooms"), places = Count("_readerPlaces");
            for (int cycle = 0; cycle < 3; cycle++) {
                var spawned = Object.Instantiate(ball);
                _created.Add(spawned);
                for (int i = 0; i < 30; i++) find();
                Assert.AreEqual(rooms + 1, Count("_readerRooms"));
                Assert.AreEqual(places + 1, Count("_readerPlaces"));
                Object.DestroyImmediate(spawned);
                for (int i = 0; i < 30; i++) find();
                Assert.AreEqual(rooms, Count("_readerRooms"));
                Assert.AreEqual(places, Count("_readerPlaces"));
            }

            // The mask tiles are looked at only when a door has moved.
            volume.Compose();
            var masks = typeof(BakedGiVolume).GetField("_masks", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(volume);
            long Visits() => (long)masks.GetType().GetProperty("TileVisits", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                .GetValue(masks);
            long before = Visits(), composes = volume.Counts.Composes;
            lamps[0].enabled = false;
            volume.Compose();
            Assert.Greater(volume.Counts.Composes, composes, "the lamp changed the light");
            Assert.AreEqual(before, Visits());
            switches[0].Open = 0f;
            volume.Compose();
            Assert.AreEqual(before + volume.MaskTileCount, Visits());
        }

        [Test]
        public void ExplicitPassageIsBoundedAndAddsNoSwitch() {
            var volume = Volume(2, new BakedGiSwitch[0]);
            var left = ExplicitRoom(0);
            var right = ExplicitRoom(Pitch);
            var go = new GameObject("Passage");
            _created.Add(go);
            go.transform.position = Vector3.right * (Pitch / 2);
            go.transform.forward = Vector3.right;
            var link = new BakedGiVolume.Portal { From = left, To = right, Passage = go.transform,
                PassageSize = new Vector2(0.8f, 2), PassageDepth = Wall };
            SetLayout(volume, new[] { left, right }, link);
            var layout = BakedGiAuthoring.Capture(volume);
            Assert.IsEmpty(BakedGiBaker.SwitchesOf(volume));
            Vector3 centre = go.transform.position + Vector3.up;
            Assert.AreEqual(0, layout.RoomAt(centre - Vector3.right * 0.05f));
            Assert.AreEqual(1, layout.RoomAt(centre + Vector3.right * 0.05f));
            Assert.AreEqual(2, layout.RoomAt(centre + Vector3.forward * 0.8f));
            link.To = null;
            link.ToExterior = true;
            SetLayout(volume, new[] { left }, link);
            Assert.AreEqual(1, BakedGiAuthoring.Capture(volume).RoomAt(centre + Vector3.right * 0.05f));
            go.transform.forward = Vector3.left;
            Assert.Throws<System.InvalidOperationException>(() => BakedGiAuthoring.Capture(volume));
        }

        [Test]
        public void ExplicitExtensionsFollowOneRoomThroughQuarterTurns() {
            var volume = Volume(2, new BakedGiSwitch[0]);
            var room = ExplicitRoom(0);
            room.transform.rotation = Quaternion.Euler(0, 90, 0);
            SetLayout(volume, new[] { room });
            var serialized = new SerializedObject(room);
            var pieces = serialized.FindProperty("_extensions");
            pieces.arraySize = 1;
            var box = pieces.GetArrayElementAtIndex(0);
            box.boundsValue = new Bounds(new Vector3(0, 1, Room / 2 + 0.5f), Vector3.one);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            var layout = BakedGiAuthoring.Capture(volume);
            Assert.AreEqual(0, layout.RoomAt(new Vector3(Room / 2 + 0.5f, 1, 0)));
            Assert.AreEqual(layout.Exterior, layout.RoomAt(new Vector3(Room / 2 + 0.5f, 1, 0.8f)));
            box.boundsValue = new Bounds(new Vector3(0, 1, Room / 2 + 1), Vector3.one);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            Assert.Throws<System.InvalidOperationException>(() => BakedGiAuthoring.Capture(volume));
        }

        [Test]
        public void ExplicitLayoutRejectsOverlapsAndMissingOrRepeatedRooms() {
            var volume = Volume(2, new BakedGiSwitch[0]);
            var room = ExplicitRoom(0);
            foreach (var other in new[] { ExplicitRoom(0.5f), room, null }) {
                SetLayout(volume, new[] { room, other });
                Assert.Throws<System.InvalidOperationException>(() => BakedGiAuthoring.Capture(volume));
            }
        }

        // A row of rooms, a doorway with a switch between each pair of the first six, and a lamp in each of the first ten.
        [Test]
        public void ComposedLightIsTheEnginesWithTheSameDoors() {
            const int rooms = 10, doors = 5;
            BakedGiSwitch[] switches = Corridor(rooms, doors);
            List<Light> lamps = Enumerable.Range(0, rooms).Select(Lamp).ToList();
            BakedGiVolume volume = Volume(rooms, switches);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);

            BakedGiBake bake = BakedGiBaker.BakeNow(volume, built.Data);
            bake = BakedGiBake.FromBytes(bake.ToBytes());
            Light[] baked = BakedGiBaker.StaticLights();
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, baked);

            Assert.That(baked.Length, Is.EqualTo(rooms), "more lights than the engine holds at once are baked");
            Assert.That(bake.RoomCount, Is.EqualTo(rooms + 1), "a room each, and the exterior");
            Assert.That(bake.Parts.Max(p => p.Switches.Length), Is.GreaterThan(0), "light follows the doors");
            // Light through four shut doorways is not stored: the first lamp reaches a few rooms, not all.
            int first = System.Array.FindIndex(bake.Layers, l => l.Source == BakedGiBake.Source.Light && baked[l.Index] == lamps[0]);
            Assert.That(bake.Parts.Count(p => p.Layer == first), Is.InRange(1, rooms - 1), "a lamp is stored only where it reaches");

            // All doors open; one shut; two neighbouring ones shut, which no pass with one door shut has seen.
            foreach (int[] shut in new[] { new int[0], new[] { 1 }, new[] { 0, 1 } }) {
                for (int s = 0; s < switches.Length; s++) {
                    switches[s].Open = shut.Contains(s) ? 0f : 1f;
                }
                volume.Compose();
                Color[] composed = Read(volume.LightTexture);
                Color[] reference = Reference(built.Data, baked, shut.Select(s => switches[s].ClosedSlab()).ToArray(),
                    composed.Length, out float[] probes, out int[] pixelRooms);
                float peak = reference.Max(Brightness);
                Assert.That(peak, Is.GreaterThan(0f));
                // Per room, so that an error in a dim room is not lost in the bright ones.
                for (int room = 0; room < rooms; room++) {
                    double difference = 0, total = 0;
                    for (int i = 0; i < composed.Length; i++) {
                        if (pixelRooms[i] != room) {
                            continue;
                        }
                        difference += Mathf.Abs(composed[i].r - reference[i].r) + Mathf.Abs(composed[i].g - reference[i].g)
                            + Mathf.Abs(composed[i].b - reference[i].b);
                        total += reference[i].r + reference[i].g + reference[i].b;
                    }
                    Assert.That(difference, Is.LessThan(0.08 * total + 0.001 * peak),
                        $"room {room} with doors [{string.Join(",", shut)}] shut: differs by {difference / total:P1}");
                }
            }
        }

        // A moon by day: its component is off when the bake runs, and it must light the room when it comes on.
        [Test]
        public void ALampThatIsOffIsBakedAndLightsWhenItComesOn() {
            Corridor(1, 0);
            Light lamp = Lamp(0);
            lamp.enabled = false;
            BakedGiVolume volume = Volume(1, new BakedGiSwitch[0]);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            Light[] baked = BakedGiBaker.StaticLights();
            Assert.That(baked, Is.EquivalentTo(new[] { lamp }));
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, baked);

            // The sum over the texture: the brightest pixel may be sky light outside the room, which stays.
            volume.Compose();
            float off = Read(volume.LightTexture).Sum(Brightness);
            lamp.enabled = true;
            volume.Compose();
            Assert.That(Read(volume.LightTexture).Sum(Brightness), Is.GreaterThan(off * 1.05f + 1f));
        }

        // A baked light is on at the strength it was baked with, or off: a sun that clouds dim or a lamp that is dimmed or
        // recoloured does not compose the rooms, and switching it off and on does.
        [TestCase(LightType.Point)]
        [TestCase(LightType.Directional)]
        public void ALightIsComposedOnlyWhenItIsSwitchedOnOrOff(LightType type) {
            Corridor(1, 0);
            Light lamp = Lamp(0);
            lamp.type = type;
            lamp.transform.rotation = Quaternion.Euler(60f, 30f, 0f);
            BakedGiVolume volume = Volume(1, new BakedGiSwitch[0]);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, BakedGiBaker.StaticLights());
            volume.Compose();
            int changes = volume.LightChanges[0];
            float intensity = lamp.intensity;

            lamp.intensity = intensity * 0.2f;
            lamp.color = Color.red;
            volume.Compose();
            Assert.That(volume.LightChanges[0], Is.EqualTo(changes), "strength is the baked one");
            lamp.enabled = false;
            volume.Compose();
            Assert.That(volume.LightChanges[0], Is.EqualTo(changes + 1), "off");
            lamp.enabled = true;
            volume.Compose();
            Assert.That(volume.LightChanges[0], Is.EqualTo(changes + 2), "on again");
        }
        // One hall with nothing in the middle, which the finder takes for one room, stated as two.
        [Test]
        public void StatedRoomsStayApartWhereTheFinderSeesOne() {
            Box("Floor", new Vector3(0f, -0.1f, 0f), new Vector3(6.4f, 0.2f, 3.4f));
            Box("Ceiling", new Vector3(0f, 2.7f, 0f), new Vector3(6.4f, 0.2f, 3.4f));
            Box("North", new Vector3(0f, 1.3f, 1.6f), new Vector3(6.4f, 2.6f, 0.2f));
            Box("South", new Vector3(0f, 1.3f, -1.6f), new Vector3(6.4f, 2.6f, 0.2f));
            Box("West", new Vector3(-3.1f, 1.3f, 0f), new Vector3(0.2f, 2.6f, 3f));
            Box("East", new Vector3(3.1f, 1.3f, 0f), new Vector3(0.2f, 2.6f, 3f));
            BakedGiVolume volume = Volume(1, new BakedGiSwitch[0]);
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(8f, 5f, 5f);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            volume.transform.position = new Vector3(0f, 1.3f, 0f);
            Assert.That(BakedGiRoomFinder.FindNow(volume).Rooms.Count(r => !r.Exterior && !r.Hidden), Is.EqualTo(1));
            Assert.That(BakedGiBuilder.StaleReasons(BakedGiBuilder.Compute(volume).Data, BakedGiBuilder.Inputs(volume)), Is.Empty);
            BakedGiData before = BakedGiBuilder.Compute(volume).Data;

            foreach ((string name, float x) in new[] { ("Hall west", -1.5f), ("Hall east", 1.5f) }) {
                var go = new GameObject(name);
                _created.Add(go);
                go.transform.position = new Vector3(x, 0f, 0f);
                go.AddComponent<BakedGiRoom>().SetBox(new Vector3(0f, 1.3f, 0f), new Vector3(3f, 2.6f, 3f));
            }

            BakedGiRoomFinder.Result found = BakedGiRoomFinder.FindNow(volume);
            Assert.That(found.Rooms.Where(r => !r.Exterior && !r.Hidden).Select(r => r.Name),
                Is.EquivalentTo(new[] { "Hall west", "Hall east" }));
            Assert.That(found.Openings.Count(o => !found.Rooms[o.A].Exterior && !found.Rooms[o.B].Exterior), Is.EqualTo(1));
            Assert.That(BakedGiBuilder.Compute(volume).Data.CellNames, Is.EquivalentTo(new[] { "Hall west", "Hall east" }));
            Assert.That(BakedGiBuilder.StaleReasons(before, BakedGiBuilder.Inputs(volume)), Is.Not.Empty, "stating rooms asks for a build");
        }

        // Under a low shelf and beside a rail by a wall no empty voxel is in sight, and in a doorway two rooms meet: every
        // surface inside must still follow the room on its side of the doorway, never the exterior, whose light no door dims.
        [Test]
        public void EverySurfaceInsideFollowsTheRoomOnItsSideOfTheDoorway() {
            BakedGiSwitch[] switches = Corridor(2, 1);
            Box("Shelf", new Vector3(-0.6f, 0.06f, 0f), new Vector3(0.8f, 0.04f, Room));
            Box("Rail", new Vector3(Pitch + 0.88f, 0.045f, 0f), new Vector3(0.1f, 0.09f, Room));
            BakedGiData data = BakedGiBuilder.Compute(Volume(2, switches)).Data;

            var inside = new Bounds();
            inside.SetMinMax(new Vector3(-Room / 2f, 0f, -Room / 2f), new Vector3(Pitch + Room / 2f, Height, Room / 2f));
            inside.Expand(0.002f);
            var ids = new[] { new HashSet<ushort>(), new HashSet<ushort>() };
            int underShelf = 0;
            for (int texel = 0; texel < data.TexelCount; texel++) {
                if (data.TexelSampleCount[texel] == 0) continue;
                Vector3 p = data.SamplePositions[texel * BakedGiData.MaxSamplePoints];
                if (!inside.Contains(p) || Mathf.Abs(p.x - Pitch / 2f) < 0.001f) continue;
                ids[p.x < Pitch / 2f ? 0 : 1].Add(data.RoomSurfaceIds[texel]);
                underShelf += p.x < -0.2f && p.y < 0.03f ? 1 : 0;
            }

            Assert.That(underShelf, Is.GreaterThan(0), "surfaces under the shelf");
            Assert.That(ids[0], Has.Count.EqualTo(1), "one room west of the doorway: " + string.Join(",", ids[0]));
            Assert.That(ids[1], Has.Count.EqualTo(1), "one room east of the doorway: " + string.Join(",", ids[1]));
            Assert.That(ids[0].Concat(ids[1]), Is.All.InRange((ushort)1, (ushort)data.CellNames.Length), "rooms, not the exterior");
            Assert.That(ids[0].Single(), Is.Not.EqualTo(ids[1].Single()));
        }

        // A light that was not baked bounces in its own room only, and about as much as the bake finds that the same lamp
        // does.
        [Test]
        public void ABounceLightFillsItsOwnRoomAsMuchAsTheBakeFinds() {
            Corridor(2, 0);
            Light lamp = Lamp(0);
            BakedGiVolume volume = Volume(2, new BakedGiSwitch[0]);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, new[] { lamp });
            int room = bake.RoomAt(lamp.transform.position);
            Assert.That(bake.RoomArea[room], Is.GreaterThan(Room * Room * 2f));
            Assert.That(bake.RoomArea[bake.RoomCount - 1], Is.Zero);

            // The mean of what the bake holds from the lamp for the room's surfaces, as the lamp now shines.
            BakedGiBake.Part part = bake.Parts.First(p => p.Room == room && bake.Layers[p.Layer].Source == BakedGiBake.Source.Light);
            float sum = 0f;
            int count = 0;
            foreach (uint word in part.Pixels[0]) {
                if (word != 0u) {
                    sum += BakedGiPacking.Unpack(word).x;
                    count++;
                }
            }
            float baked = sum / count * BakedGiPlacement.Multiplier(lamp).x;
            float filled = BakedGiFill.Bounce(lamp, bake.RoomArea[room], bake.RoomAlbedo[room]).x;
            Debug.Log($"Bounce {filled:G3} against the bake's {baked:G3}: area {bake.RoomArea[room]:G3} m2, albedo {bake.RoomAlbedo[room].x:G3}.");
            Assert.That(filled, Is.InRange(baked / 1.5f, baked * 1.5f));

            // Every pixel of the light texture that holds the room's light is known as the room's.
            for (int b = 0; b < part.Blocks.Length; b++) {
                for (int i = 0; i < BakedGiBake.BlockPixels; i++) {
                    if (part.Pixels[0][b * BakedGiBake.BlockPixels + i] != 0u) {
                        int entry = bake.BlockRooms[part.Blocks[b]];
                        Assert.That(entry >= 0 ? entry : bake.MixedRooms[(-1 - entry) * BakedGiBake.BlockPixels + i], Is.EqualTo(room));
                    }
                }
            }
        }

        // The baked room grid is coarse and knows no room close to a wall: an object there must not turn into an outdoor one,
        // which would give it the sky's light indoors.
        [Test]
        public void AnObjectCloseToAWallStaysInItsRoom() {
            Corridor(2, 0);
            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            MeshRenderer Ball(Vector3 position) {
                GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
                _created.Add(ball);
                ball.transform.position = position;
                ball.transform.localScale = Vector3.one * 0.05f;
                ball.GetComponent<MeshRenderer>().sharedMaterial = material;
                return ball.GetComponent<MeshRenderer>();
            }
            var go = new GameObject("Second");
            _created.Add(go);
            go.transform.position = new Vector3(Pitch, 0f, 0f);
            go.AddComponent<BakedGiRoom>().SetBox(new Vector3(0f, Height / 2f, 0f), new Vector3(Room, Height, Room));
            BakedGiVolume volume = Volume(2, new BakedGiSwitch[0]);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            MeshRenderer walker = Ball(new Vector3(0f, 1f, 0f));
            // Against the stated room's wall from the start.
            var againstWall = new Vector3(Pitch + Room / 2f - 0.05f, 1f, 0f);
            MeshRenderer resting = Ball(againstWall);
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, new Light[0]);
            void Frames(int count) {
                for (int i = 0; i < count; i++) {
                    typeof(BakedGiVolume).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                        .Invoke(volume, null);
                }
            }
            Frames(1);
            uint first = walker.GetShaderUserValue();
            uint exterior = 2u + (uint)bake.RoomCount - 1u;
            Assert.That(first, Is.Not.EqualTo(exterior));
            Assert.That(resting.GetShaderUserValue(), Is.EqualTo(2u + (uint)System.Array.IndexOf(bake.RoomNames, "Second")));
            // Into the first room's end wall, where the grid knows no room, and long enough for the objects to be looked for again.
            walker.transform.position = new Vector3(-Pitch / 2f, 1f, 0f);
            Frames(100);
            Assert.That(walker.GetShaderUserValue(), Is.EqualTo(first));
        }

        [Test]
        public void EveryRoomOfManyHasAProbeOfItsOwn() {
            const int rooms = 36;
            Corridor(rooms, 0);
            BakedGiData data = BakedGiBuilder.Compute(Volume(rooms, new BakedGiSwitch[0])).Data;
            Assert.That(data.CellNames, Has.Length.EqualTo(rooms));

            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            using var runtime = new BakedGiRuntime(compute, data, roomProbes: true);

            Assert.That(runtime.RoomProbeCount, Is.EqualTo(rooms + 1), "the rooms and the exterior");
            // The room at each end and in the middle of the row is found where it stands.
            int[] found = { 0, rooms / 2, rooms - 1 };
            Assert.That(found.Select(r => runtime.CoarseRoomAt(new Vector3(r * Pitch, 1f, 0f))), Is.Unique.And.All.GreaterThanOrEqualTo(0));
        }

        // A red lamp in one room and a blue one in the next, neither casting shadows in Unity, with a doorway between: the
        // floor of the second room, seen from above, must be lit by its own lamp, and by the other only through the doorway.
        [Test]
        public void ShadowMasksKeepALampsLightBehindWallsAndShutDoors() {
            BakedGiSwitch[] switches = Corridor(2, 1);
            Light red = Lamp(0), blue = Lamp(1);
            red.color = Color.red;
            blue.color = Color.blue;
            red.range = blue.range = 6f;
            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            foreach (MeshRenderer box in _created.OfType<GameObject>().Select(g => g.GetComponent<MeshRenderer>()).Where(r => r != null)) {
                box.sharedMaterial = material;
            }
            // An object with no texels of its own, which is lit by its room.
            GameObject ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            _created.Add(ball);
            ball.transform.position = new Vector3(Pitch + 0.5f, 0.5f, -0.5f);
            ball.transform.localScale = Vector3.one * 0.4f;
            Object.DestroyImmediate(ball.GetComponent<Collider>());
            ball.GetComponent<MeshRenderer>().sharedMaterial = material;

            BakedGiVolume volume = Volume(2, switches);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            Assert.That(bake.MaskLamps, Has.Length.EqualTo(2));
            Assert.That(bake.MaskBlocks.Any(m => m.Switches.Length > 0), "some mask follows the door");
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, BakedGiBaker.StaticLights());

            var go = new GameObject("Mask test camera");
            _created.Add(go);
            go.transform.SetPositionAndRotation(new Vector3(Pitch, 1.9f, 0f), Quaternion.Euler(90f, 0f, 0f));
            var camera = go.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = Room / 2f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            var target = new RenderTexture(200, 200, 24, RenderTextureFormat.ARGBFloat);
            _created.Add(target);
            camera.targetTexture = target;

            // The floor, 1 cm a pixel: in line with the doorway from the red lamp, behind the wall beside it, and the ball's top.
            var through = new Vector2(Pitch - 0.6f, 0f);
            var behind = new Vector2(Pitch - 0.8f, 0.8f);
            var onBall = new Vector2(Pitch + 0.45f, -0.5f);
            Color At(Color[] image, Vector2 p) => image[Mathf.RoundToInt((p.y + 1f) * 100f) * 200 + Mathf.RoundToInt((p.x - Pitch + 1f) * 100f)];

            Color[] Render(bool masks, bool direct) {
                volume.ShadowMasks = masks;
                // A lamp with no range lights nothing directly, while its baked bounce stays: what is left is the indirect light.
                red.range = blue.range = direct ? 6f : 0.01f;
                typeof(BakedGiVolume).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(volume, null);
                camera.Render();
                return Read(target);
            }

            Color[] indirect = Render(true, false);
            Color[] open = Render(true, true);
            Color[] unmasked = Render(false, true);
            switches[0].Open = 0f;
            Color[] indirectShut = Render(true, false);
            Color[] shut = Render(true, true);

            float Direct(Color[] image, Color[] without, Vector2 p, int channel) => At(image, p)[channel] - At(without, p)[channel];
            Assert.That(Direct(unmasked, indirect, behind, 0), Is.GreaterThan(0.02f), "without masks the red lamp shines through the wall");
            Assert.That(Direct(open, indirect, behind, 0), Is.EqualTo(0f).Within(0.002f), "with masks it does not");
            Assert.That(Direct(open, indirect, behind, 2), Is.EqualTo(Direct(unmasked, indirect, behind, 2)).Within(0.01f),
                "the room's own lamp is seen in full");
            Assert.That(Direct(open, indirect, behind, 2), Is.GreaterThan(0.02f));
            Assert.That(Direct(open, indirect, through, 0), Is.GreaterThan(0.02f), "the red lamp is seen through the open doorway");
            Assert.That(Direct(shut, indirectShut, through, 0), Is.EqualTo(0f).Within(0.002f), "and not through the shut door");
            Assert.That(Direct(shut, indirectShut, through, 2), Is.GreaterThan(0.02f));
            Assert.That(Direct(unmasked, indirect, onBall, 0), Is.GreaterThan(0.02f));
            Assert.That(Direct(shut, indirectShut, onBall, 0), Is.EqualTo(0f).Within(0.002f), "an object behind the shut door");
            Assert.That(Direct(shut, indirectShut, onBall, 2), Is.GreaterThan(0.02f), "an object under its own room's lamp");
            // An Anchor Override in the first room: the ball is lit as if it stood there.
            var anchor = new GameObject("Anchor");
            _created.Add(anchor);
            anchor.transform.position = new Vector3(0f, 1f, 0f);
            ball.GetComponent<MeshRenderer>().probeAnchor = anchor.transform;
            Color[] anchored = Render(true, true);
            Assert.That(At(anchored, onBall).r, Is.GreaterThan(At(shut, onBall).r + 0.02f));
            Assert.That(At(anchored, onBall).b, Is.LessThan(At(shut, onBall).b - 0.02f));
            camera.targetTexture = null;
        }

        // A fence in the bake and a box that is not, on an open floor, under a lamp that is moved across the fence after the
        // bake. With a Moving Shadow Layer only the box casts into the lamp's shadow map: the fence keeps its baked shadow and
        // gets no second one. A sun has no mask, and keeps drawing everything.
        [Test]
        public void MovingShadowLayerLeavesBakedGeometryOutOfBakedLampsShadowMaps() {
            Box("Floor", new Vector3(0f, -0.1f, 0f), new Vector3(10f, 0.2f, 4f));
            Box("Fence", new Vector3(0f, 0.5f, 0f), new Vector3(0.2f, 1f, 3f));
            GameObject moving = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _created.Add(moving);
            moving.transform.position = new Vector3(2.5f, 0.5f, 0f);
            Object.DestroyImmediate(moving.GetComponent<Collider>());
            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            foreach (GameObject box in _created.OfType<GameObject>()) {
                box.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
            Light Add(string name, LightType type) {
                var go = new GameObject(name);
                _created.Add(go);
                var light = go.AddComponent<Light>();
                light.type = type;
                light.lightmapBakeType = LightmapBakeType.Mixed;
                light.shadows = LightShadows.Hard;
                return light;
            }
            // Baked at x = -1.5: the fence shades x 0.1 to 1.7.
            Light lamp = Add("A lamp", LightType.Point);
            lamp.transform.position = new Vector3(-1.5f, 2f, 0f);
            lamp.range = 12f;
            lamp.intensity = 4f;
            Light sun = Add("B sun", LightType.Directional);
            sun.intensity = 0f;
            // Only the direct light is measured: the bake keeps the lamp's bounce at the strength it has now.
            lamp.bounceIntensity = 1e-6f;
            BakedGiVolume volume = Volume(1, new BakedGiSwitch[0]);
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(12f, 5f, 6f);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            volume.transform.position = new Vector3(0f, 1.2f, 0f);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            Assert.That(bake.MaskLamps, Has.Length.EqualTo(1), "the lamp has a mask and the sun none");
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, BakedGiBaker.StaticLights());
            SphericalHarmonicsL2 sky = RenderSettings.ambientProbe;
            RenderSettings.ambientProbe = default;
            var pipeline = new SerializedObject(UniversalRenderPipeline.asset);
            bool layers = pipeline.FindProperty("m_SupportsLightLayers").boolValue;

            var cameraObject = new GameObject("Mask test camera");
            _created.Add(cameraObject);
            cameraObject.transform.SetPositionAndRotation(new Vector3(0f, 5f, 0f), Quaternion.Euler(90f, 0f, 0f));
            var camera = cameraObject.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 2.5f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            var target = new RenderTexture(500, 250, 24, RenderTextureFormat.ARGBFloat);
            _created.Add(target);
            camera.targetTexture = target;
            float[] Floor(params float[] xs) {
                typeof(BakedGiVolume).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(volume, null);
                camera.Render();
                Color[] pixels = Read(target);
                return xs.Select(x => pixels[125 * 500 + Mathf.RoundToInt((x + 5f) * 50f)].r).ToArray();
            }
            void LightLayers(bool on) {
                pipeline.FindProperty("m_SupportsLightLayers").boolValue = on;
                pipeline.ApplyModifiedPropertiesWithoutUndo();
            }

            try {
                // Moved to x = 1.5, a full shadow map would shade the fence's other side too, and the box shades x 3 to 4.5.
                lamp.transform.position = new Vector3(1.5f, 2f, 0f);
                LightLayers(true);
                // -0.7 the fence's second shadow, 0.8 its baked one, 3.5 the box's.
                lamp.shadows = LightShadows.None;
                float open = Floor(-0.7f)[0];
                Assert.That(open, Is.GreaterThan(0.1f));
                lamp.shadows = LightShadows.Hard;
                Assert.That(Floor(-0.7f)[0], Is.LessThan(0.02f), "with every caster the fence casts a second shadow");
                volume.MovingShadowLayer = 1u << 1;
                Assert.That(Floor(-0.7f)[0], Is.LessThan(0.02f), "in Edit mode the scene is left as it is");
                volume.SortsInEditMode = true;
                float[] sorted = Floor(-0.7f, 0.8f, 3.5f);
                Assert.That(sorted[0], Is.EqualTo(open).Within(0.01f), "no second shadow");
                Assert.That(sorted[1], Is.LessThan(0.02f), "the baked shadow stays");
                Assert.That(sorted[2], Is.LessThan(0.02f), "the box still casts one");
                Assert.That(sun.GetUniversalAdditionalLightData().customShadowLayers, Is.False, "the sun draws everything");
                volume.MovingShadowLayer = 0u;
                Assert.That(Floor(-0.7f)[0], Is.LessThan(0.02f), "off again, every caster");
            } finally {
                LightLayers(layers);
                RenderSettings.ambientProbe = sky;
                camera.targetTexture = null;
            }
        }

        // Two copies of the same pair of rooms, a door and a lamp, the second turned a quarter turn, with the same room
        // names and switches of their own. A switch changes nothing in the other copy: not who owns its surfaces, not
        // its light and not its shadow masks.
        [Test]
        public void ARotatedCopyKeepsItsRoomsLightAndMasksWhenTheOtherCopysDoorMoves() {
            const float away = 10f;
            var rooms = new List<BakedGiRoom>();
            var portals = new List<BakedGiVolume.Portal>();
            var doors = new List<BakedGiSwitch>();
            for (int copy = 0; copy < 2; copy++) {
                int first = _created.Count;
                BakedGiSwitch door = Corridor(2, 1)[0];
                Lamp(0).name = $"Copy {copy} lamp";
                BakedGiRoom left = ExplicitRoom(0), right = ExplicitRoom(Pitch);
                if (copy == 1) {
                    var root = new GameObject("Turned copy");
                    foreach (GameObject part in _created.Skip(first).OfType<GameObject>()) {
                        part.transform.SetParent(root.transform, true);
                    }
                    root.transform.SetPositionAndRotation(new Vector3(away, 0f, 0f), Quaternion.Euler(0f, 90f, 0f));
                    _created.Add(root);
                }
                rooms.Add(left);
                rooms.Add(right);
                doors.Add(door);
                portals.Add(new BakedGiVolume.Portal { From = left, To = right, Door = door });
            }
            BakedGiVolume volume = Volume(2, new BakedGiSwitch[0]);
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(2f * away + 8f, 5f, 2f * away);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            SetLayout(volume, rooms.ToArray(), portals.ToArray());

            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiData data = built.Data;
            Assert.That(new BakedGiInspection(data).MixedPixels, Is.Zero);
            CheckChartPadding(data);
            // A surface's copy, by where it stands.
            int CopyOf(Vector3 p) => p.x > away / 2f ? 1 : 0;
            int texels = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                int room = data.RoomSurfaceIds[t] - 1;
                if (data.TexelSampleCount[t] == 0 || room < 0 || room >= rooms.Count) {
                    continue;
                }
                Assert.That(room / 2, Is.EqualTo(CopyOf(data.SamplePositions[t * BakedGiData.MaxSamplePoints])),
                    "a surface follows a room of its own copy");
                texels++;
            }
            Assert.That(texels, Is.GreaterThan(0));

            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, data).ToBytes());
            Assert.That(bake.SwitchNames, Has.Length.EqualTo(2));
            foreach (BakedGiBake.Part part in bake.Parts.Where(p => p.Room < rooms.Count)) {
                Assert.That(part.Switches, Is.All.EqualTo(part.Room / 2), $"light of room {part.Room} follows its own door only");
            }
            Assert.That(bake.Parts.Any(p => p.Switches.Length > 0 && p.Room / 2 == 0), "light follows the first door");
            Assert.That(bake.Parts.Any(p => p.Switches.Length > 0 && p.Room / 2 == 1), "light follows the second door");

            // A block of the light texture may hold pixels of both copies, so masks are compared pixel by pixel: the texels
            // of a pixel in one copy are the same whichever way the other copy's door stands.
            var followed = new HashSet<int>();
            foreach (BakedGiBake.MaskBlock mask in bake.MaskBlocks) {
                for (int k = 0; k < mask.Switches.Length; k++) {
                    int owner = mask.Switches[k];
                    for (int pixel = 0; pixel < BakedGiBake.BlockPixels; pixel++) {
                        int entry = bake.BlockRooms[mask.Block];
                        int room = entry >= 0 ? entry : bake.MixedRooms[(-1 - entry) * BakedGiBake.BlockPixels + pixel];
                        if (room < rooms.Count && Enumerable.Range(0, mask.Tiles.Length)
                                .Any(v => !SameTexels(mask.Tiles[v], mask.Tiles[v ^ (1 << k)], pixel))) {
                            Assert.That(owner, Is.EqualTo(room / 2), $"mask of a surface in room {room} follows its own door only");
                            followed.Add(owner);
                        }
                    }
                }
            }
            Assert.That(followed, Is.EquivalentTo(new[] { 0, 1 }), "a mask follows each door");
            static bool SameTexels(byte[] first, byte[] second, int pixel) {
                const int scale = BakedGiBake.MaskScale, side = BakedGiBake.MaskTileSide, channels = BakedGiBake.MaskChannels;
                // A tile has one texel around the block's own.
                int x0 = 1 + pixel % BakedGiBake.BlockSide * scale, y0 = 1 + pixel / BakedGiBake.BlockSide * scale;
                for (int y = y0; y < y0 + scale; y++) {
                    for (int i = (y * side + x0) * channels; i < (y * side + x0 + scale) * channels; i++) {
                        if (first[i] != second[i]) {
                            return false;
                        }
                    }
                }
                return true;
            }
            foreach (BakedGiBake.MaskRoom mask in bake.MaskRooms.Where(m => m.Room < rooms.Count)) {
                Assert.That(mask.Switches, Is.All.EqualTo(mask.Room / 2), $"mask of room {mask.Room}'s objects");
            }

            // And the composed light: the first door shut changes the first copy and leaves the second as it was.
            ShowWithSceneMeshes(volume, bake, built, BakedGiBaker.StaticLights());
            var pixels = new List<int>[] { new List<int>(), new List<int>() };
            for (int i = 0; i < bake.Width * bake.Height; i++) {
                int x = i % bake.Width, y = i / bake.Width;
                int block = y / BakedGiBake.BlockSide * bake.BlocksWide + x / BakedGiBake.BlockSide;
                int entry = bake.BlockRooms[block];
                int room = entry >= 0 ? entry : bake.MixedRooms[(-1 - entry) * BakedGiBake.BlockPixels
                    + y % BakedGiBake.BlockSide * BakedGiBake.BlockSide + x % BakedGiBake.BlockSide];
                if (room < rooms.Count) {
                    pixels[room / 2].Add(i);
                }
            }
            Color[] Composed(float first) {
                doors[0].Open = first;
                doors[1].Open = 1f;
                volume.Compose();
                return Read(volume.LightTexture);
            }
            Color[] open = Composed(1f), shut = Composed(0f);
            Assert.That(pixels[0].Any(i => open[i] != shut[i]), "the first copy's light follows its door");
            Assert.That(pixels[1].Count(i => open[i] != shut[i]), Is.Zero, "the second copy's light stays");
        }

        // A door with a handle, hinged 10 cm from a thin wall with a third room beyond it, which the handle reaches into
        // as the door swings. Through the swing, both ways, both sides of the door and of the handle read only the two
        // rooms the doorway joins.
        [TestCase(false)]
        [TestCase(true)]
        public void ASwingingDoorsAttachmentsNeverReadTheRoomBeyondAThinWall(bool explicitLayout) {
            const float height = 2.4f, thin = 0.1f;
            // Rooms A (west) and B (east) with a doorway at x = 0 from z = 0.1 to 0.9, and C north of a thin wall at z = 1.
            Box("Floor", new Vector3(0f, -0.1f, 1f), new Vector3(4.4f, 0.2f, 4.4f));
            Box("Ceiling", new Vector3(0f, height + 0.1f, 1f), new Vector3(4.4f, 0.2f, 4.4f));
            Box("West", new Vector3(-2.1f, height / 2f, 1f), new Vector3(0.2f, height, 4.4f));
            Box("East", new Vector3(2.1f, height / 2f, 1f), new Vector3(0.2f, height, 4.4f));
            Box("South", new Vector3(0f, height / 2f, -1.1f), new Vector3(4f, height, 0.2f));
            Box("North", new Vector3(0f, height / 2f, 3.1f), new Vector3(4f, height, 0.2f));
            Box("Thin wall", new Vector3(0f, height / 2f, 1f + thin / 2f), new Vector3(4f, height, thin));
            Box("Jamb south", new Vector3(0f, height / 2f, -0.45f), new Vector3(thin, height, 1.1f));
            Box("Jamb north", new Vector3(0f, height / 2f, 0.95f), new Vector3(thin, height, 0.1f));
            Box("Lintel", new Vector3(0f, (2f + height) / 2f, 0.5f), new Vector3(thin, height - 2f, 0.8f));

            var switchObject = new GameObject("Swing test door");
            _created.Add(switchObject);
            switchObject.transform.position = new Vector3(0f, 0f, 0.5f);
            var door = switchObject.AddComponent<BakedGiSwitch>();
            var serialized = new SerializedObject(door);
            serialized.FindProperty("_outward").vector3Value = Vector3.right;
            serialized.FindProperty("_inside").vector3Value = new Vector3(-1f, 1f, 0f);
            serialized.FindProperty("_size").vector2Value = new Vector2(0.8f, 2f);
            serialized.FindProperty("_thickness").floatValue = thin;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            // The hinge on the north jamb, the panel south of it, and a handle out of both its faces near the far edge.
            var hinge = new GameObject("Hinge");
            _created.Add(hinge);
            hinge.transform.position = new Vector3(0f, 0f, 0.9f);
            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            MeshRenderer Part(string name, Transform parent, Vector3 position, Vector3 size) {
                GameObject part = GameObject.CreatePrimitive(PrimitiveType.Cube);
                _created.Add(part);
                part.name = name;
                Object.DestroyImmediate(part.GetComponent<Collider>());
                part.transform.position = position;
                part.transform.localScale = size;
                part.transform.SetParent(parent, true);
                var renderer = part.GetComponent<MeshRenderer>();
                renderer.sharedMaterial = material;
                return renderer;
            }
            MeshRenderer panel = Part("Panel", hinge.transform, new Vector3(0f, 1f, 0.5f), new Vector3(0.04f, 2f, 0.8f));
            MeshRenderer handle = Part("Handle", panel.transform, new Vector3(0f, 1f, 0.2f), new Vector3(0.3f, 0.04f, 0.12f));

            BakedGiVolume volume = Volume(1, new[] { door });
            var settings = new SerializedObject(volume);
            settings.FindProperty("_size").vector3Value = new Vector3(6f, 4f, 6f);
            settings.ApplyModifiedPropertiesWithoutUndo();
            volume.transform.position = new Vector3(0f, height / 2f, 1f);
            var rooms = new List<BakedGiRoom>();
            foreach ((string name, Vector3 centre, Vector3 size) in new[] {
                         ("A", new Vector3(-1.025f, 0f, -0.0f), new Vector3(1.95f, height, 2f)),
                         ("B", new Vector3(1.025f, 0f, -0.0f), new Vector3(1.95f, height, 2f)),
                         ("C", new Vector3(0f, 0f, 2.05f), new Vector3(4f, height, 1.9f)) }) {
                var go = new GameObject($"Swing room {name}");
                _created.Add(go);
                go.transform.position = centre;
                var room = go.AddComponent<BakedGiRoom>();
                room.SetBox(Vector3.up * (height * 0.5f), size);
                rooms.Add(room);
            }
            if (explicitLayout) {
                SetLayout(volume, rooms.ToArray(), new BakedGiVolume.Portal { From = rooms[0], To = rooms[1], Door = door });
            }

            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            ShowWithSceneMeshes(volume, bake, built, new Light[0]);
            int a = bake.RoomAt(new Vector3(-1f, 1f, 0f)), b = bake.RoomAt(new Vector3(1f, 1f, 0f));
            int c = bake.RoomAt(new Vector3(0f, 1f, 2f));
            Assert.That(new[] { a, b, c }, Is.Unique, "three rooms");
            var update = typeof(BakedGiVolume).GetMethod("Update",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

            bool reached = false;
            foreach (float way in new[] { -1f, 1f }) {
                for (int degrees = 0; degrees <= 100; degrees += 5) {
                    hinge.transform.rotation = Quaternion.Euler(0f, way * degrees, 0f);
                    door.Open = degrees / 100f;
                    update.Invoke(volume, null);
                    reached |= handle.bounds.max.z > 1f + thin / 2f;
                    foreach (MeshRenderer reader in new[] { panel, handle }) {
                        uint value = reader.GetShaderUserValue();
                        Assert.That(value, Is.GreaterThan(1u), $"{reader.name} reads a room");
                        int front = (int)(value & 0xFFu) - 2, back = (int)((value >> 8) & 0xFFu) - 1;
                        string at = $"{reader.name} at {way * degrees} degrees";
                        Assert.That(front, Is.EqualTo(a).Or.EqualTo(b), $"{at}: front");
                        if (back >= 0) {
                            Assert.That(back, Is.EqualTo(a).Or.EqualTo(b), $"{at}: back");
                        }
                    }
                }
            }
            Assert.That(reached, "the handle reaches past the thin wall");
        }

        // Shows a bake that is not saved, whose cut receivers need their meshes from the player build's step: a preview
        // makes them only from a built data asset.
        void ShowWithSceneMeshes(BakedGiVolume volume, BakedGiBake bake, BakedGiBuilder.Result built, Light[] lights) {
            volume.SetSwitches(BakedGiBaker.SwitchesOf(volume));
            volume.SetBuilt(null, built.Receivers, built.OccluderRenderers);
            if (bake.HasSceneMeshes) {
                BakedGiSceneMeshes.Install(volume, bake, built.Data);
                foreach (BakedGiRenderMesh cut in built.Data.RenderMeshes) {
                    _created.Add(built.Receivers[cut.Receiver].GetComponent<MeshFilter>().sharedMesh);
                    bake.ReceiverUv[cut.Receiver] = built.Data.ReceiverUv[cut.Receiver];
                }
            }
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, lights);
            Assert.That(volume.LightTexture, Is.Not.Null, "the bake is shown");
        }

        // Lamps are named so that their order by name is the rooms'.
        Light Lamp(int room) {
            var go = new GameObject($"Storage test lamp {room:D2}");
            _created.Add(go);
            go.transform.position = new Vector3(room * Pitch, Height - 0.3f, 0f);
            var light = go.AddComponent<Light>();
            light.type = LightType.Point;
            light.range = 12f;
            light.intensity = 2f;
            light.bounceIntensity = 1f;
            light.lightmapBakeType = LightmapBakeType.Mixed;
            return light;
        }

        BakedGiSwitch[] Corridor(int rooms, int doors) {
            float length = rooms * Pitch + Wall, centre = (rooms - 1) * Pitch / 2f;
            Box("Floor", new Vector3(centre, -0.1f, 0f), new Vector3(length, 0.2f, Pitch + Wall));
            Box("Ceiling", new Vector3(centre, Height + 0.1f, 0f), new Vector3(length, 0.2f, Pitch + Wall));
            Box("North", new Vector3(centre, Height / 2f, Pitch / 2f), new Vector3(length, Height, Wall));
            Box("South", new Vector3(centre, Height / 2f, -Pitch / 2f), new Vector3(length, Height, Wall));
            var switches = new List<BakedGiSwitch>();
            for (int i = 0; i <= rooms; i++) {
                float x = (i - 0.5f) * Pitch;
                if (i == 0 || i == rooms || i > doors) {
                    Box("Wall", new Vector3(x, Height / 2f, 0f), new Vector3(Wall, Height, Room));
                    continue;
                }
                // A 0.8 x 2 m doorway in the middle.
                Box("Left", new Vector3(x, Height / 2f, 0.7f), new Vector3(Wall, Height, 0.6f));
                Box("Right", new Vector3(x, Height / 2f, -0.7f), new Vector3(Wall, Height, 0.6f));
                Box("Lintel", new Vector3(x, (2f + Height) / 2f, 0f), new Vector3(Wall, Height - 2f, 0.8f));
                var go = new GameObject($"Storage test door {i}");
                _created.Add(go);
                go.transform.position = new Vector3(x, 0f, 0f);
                var door = go.AddComponent<BakedGiSwitch>();
                var serialized = new SerializedObject(door);
                serialized.FindProperty("_outward").vector3Value = Vector3.right;
                serialized.FindProperty("_inside").vector3Value = new Vector3(-1f, 1f, 0f);
                serialized.FindProperty("_size").vector2Value = new Vector2(0.8f, 2f);
                serialized.FindProperty("_thickness").floatValue = Wall;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                switches.Add(door);
            }
            return switches.ToArray();
        }

        void Box(string name, Vector3 centre, Vector3 size) {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _created.Add(box);
            box.name = name;
            box.transform.position = centre;
            box.transform.localScale = size;
            Object.DestroyImmediate(box.GetComponent<Collider>());
            GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI);
        }

        BakedGiVolume Volume(int rooms, BakedGiSwitch[] switches) {
            var go = new GameObject("Baked GI Volume");
            _created.Add(go);
            go.SetActive(false);
            go.transform.position = new Vector3((rooms - 1) * Pitch / 2f, Height / 2f, 0f);
            var volume = go.AddComponent<BakedGiVolume>();
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(rooms * Pitch + 2f, 5f, Pitch + 2f);
            serialized.FindProperty("_bakeRaysPerTexel").intValue = Rays;
            SerializedProperty list = serialized.FindProperty("_switches");
            list.arraySize = switches.Length;
            for (int s = 0; s < switches.Length; s++) {
                list.GetArrayElementAtIndex(s).objectReferenceValue = switches[s];
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return volume;
        }

        // The engine's own light with these doors shut, every light at its colour and the sky: a run per group of lights,
        // summed, as the bake groups them.
        static Color[] Reference(BakedGiData data, Light[] baked, Bounds[] shut, int pixels, out float[] probes, out int[] pixelRooms) {
            var sum = new Color[pixels];
            probes = null;
            pixelRooms = null;
            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            var sky = new Vector3[4];
            BakedGiVolume.SkyMultipliers(new SHCoefficients(RenderSettings.ambientProbe), sky);
            for (int first = 0; first < baked.Length; first += BakedGiLights.MaxLights) {
                using var runtime = new BakedGiRuntime(compute, data, roomProbes: true) {
                    RaysPerTexel = Rays, Budget = 65535, ProbeBudget = int.MaxValue,
                };
                runtime.SetSlabs(shut);
                var lights = new BakedGiLights(new HashSet<Light>(baked.Skip(first).Take(BakedGiLights.MaxLights)).Contains,
                    includeInactive: true);
                for (int frame = 0; frame < 6000; frame++) {
                    uint moved = lights.Update(out bool changed, out uint fresh);
                    Record(runtime, lights, lights.Occupied, moved, fresh, lights.Multipliers, changed);
                    AsyncGPUReadback.WaitAllRequests();
                    if (frame > 0 && runtime.Settled) {
                        break;
                    }
                }
                var multipliers = (Vector4[])lights.Multipliers.Clone();
                if (first == 0) {
                    for (int p = 0; p < 4; p++) {
                        multipliers[BakedGiLights.SkyFirst + p] = sky[p];
                    }
                } else {
                    multipliers[0] = Vector4.zero;
                }
                runtime.ComposeMultipliers = multipliers;
                for (int i = 0; i < ComposeFrames; i++) {
                    Record(runtime, lights, lights.Occupied | BakedGiLights.SkyMask, 0u, 0u, multipliers, true);
                }
                Color[] texture = Read(runtime.LightTexture);
                for (int i = 0; i < pixels; i++) {
                    sum[i] += texture[i];
                }
                pixelRooms = runtime.PixelRooms();
            }
            return sum;
        }

        static void Record(BakedGiRuntime runtime, BakedGiLights lights, uint occupied, uint moved, uint fresh,
            Vector4[] multipliers, bool changed) {
            var commands = new CommandBuffer();
            runtime.Record(commands, BakedGiView.Off, 0, occupied, moved, fresh, lights.Data, multipliers, default, changed);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
        }

        static float Brightness(Color c) => Mathf.Max(c.r, Mathf.Max(c.g, c.b));

        static Color[] Read(RenderTexture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            return request.GetData<Color>().ToArray();
        }
    }
}
