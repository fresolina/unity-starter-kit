using System.Collections.Generic;
using System.Linq;
using Acurati.BakedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace Acurati.BakedGi.Tests.Editor {
    /// <summary>
    /// Light must not leak: two rooms with no opening, bright lights and the sky outside, and every layer of the light must
    /// be exactly black inside, as a player would read it (the light texture at the surfaces' UV, bilinear) and in the
    /// rooms' probes. The walls are 20 cm or 10 cm, the thinnest a wall is meant to be, and the floor stops at them or runs
    /// on outdoors under them. Needs a graphics device.
    /// </summary>
    sealed class BakedGiSealedRoomTests {
        const int Rays = 4096;
        const int ComposeFrames = 24;
        // Between the points a surface is read at, in metres: well under a texel, so that bilinear blends are seen.
        const float Spacing = 0.02f;
        const float Height = 2.5f;

        readonly List<Object> _created = new List<Object>();
        readonly List<Light> _switchedOff = new List<Light>();

        [SetUp]
        public void SwitchOffOtherLights() {
            foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Exclude)) {
                if (light.enabled) {
                    light.enabled = false;
                    _switchedOff.Add(light);
                }
            }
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

        [TestCase(0.2f, false)]
        [TestCase(0.2f, true)]
        [TestCase(0.1f, false)]
        [TestCase(0.1f, true)]
        public void LightOutsideSealedRoomsNeverReachesInside(float wall, bool floorRunsOutdoors) {
            Bounds[] rooms = Rooms(wall, floorRunsOutdoors);
            List<Light> lights = LightsOutside();
            BakedGiVolume volume = Volume(new Vector3(14f, 8f, 10f));
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiData data = built.Data;
            List<(Vector3 position, Vector2 uv)> inside = SurfacePoints(built, p => rooms.Any(r => r.Contains(p)));
            List<(Vector3 position, Vector2 uv)> outside = SurfacePoints(built, p => p.y < 0.05f && p.x > rooms[1].max.x + wall + 0.1f);
            Assert.That(inside.Count, Is.GreaterThan(100000), "points on the rooms' surfaces");
            Assert.That(outside.Count, Is.GreaterThan(1000), "points on the ground outside");

            // Each room's surfaces follow that room's light, also against a wall as thin as one is meant to be.
            var followed = new List<ushort>();
            foreach (Bounds room in rooms) {
                Bounds near = room;
                near.Expand(0.002f);
                var ids = new HashSet<ushort>(Enumerable.Range(0, data.TexelCount).Where(t => data.TexelSampleCount[t] > 0
                    && near.Contains(data.SamplePositions[t * BakedGiData.MaxSamplePoints])).Select(t => data.RoomSurfaceIds[t]));
                Assert.That(ids, Has.Count.EqualTo(1), "one room's surfaces: " + string.Join(",", ids));
                followed.Add(ids.Single());
            }
            Assert.That(followed, Is.Unique.And.All.InRange((ushort)1, (ushort)data.CellNames.Length), "rooms, not the exterior");
            // And what stands outdoors, the outer faces of the walls among it, follows the exterior's.
            int indoors = Enumerable.Range(0, data.TexelCount).Count(t => data.TexelSampleCount[t] > 0
                && data.SamplePositions[t * BakedGiData.MaxSamplePoints].x > rooms[1].max.x + wall - 0.001f
                && data.RoomSurfaceIds[t] != 0 && data.RoomSurfaceIds[t] != BakedGiData.RoomExterior);
            Assert.That(indoors, Is.Zero, "outdoor surfaces that follow a room");

            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            using var runtime = new BakedGiRuntime(compute, data, roomProbes: true) {
                RaysPerTexel = Rays, Budget = 65535, ProbeBudget = int.MaxValue,
            };
            var baked = new BakedGiLights(new HashSet<Light>(lights).Contains, includeInactive: true);
            Converge(runtime, baked);

            var failures = new List<string>();
            var litOutside = new List<string>();
            uint occupied = baked.Occupied | BakedGiLights.SkyMask;
            for (int layer = 1; layer < BakedGiLights.Layers; layer++) {
                if ((occupied & (1u << layer)) == 0u) {
                    continue;
                }
                string name = layer < BakedGiLights.LightLayers ? baked.LightOf(layer).name : $"sky {layer - BakedGiLights.SkyFirst}";
                Compose(runtime, baked, layer, occupied);

                Color[] texture = Read(runtime.LightTexture);
                int width = runtime.LightTexture.width, height = runtime.LightTexture.height;
                if (outside.Max(p => Bilinear(texture, width, height, p.uv)) > 0f) {
                    litOutside.Add(name);
                }
                float worst = 0f;
                Vector3 at = default;
                int lit = 0;
                foreach ((Vector3 position, Vector2 uv) in inside) {
                    float value = Bilinear(texture, width, height, uv);
                    lit += value > 0f ? 1 : 0;
                    if (value > worst) {
                        worst = value;
                        at = position;
                    }
                }
                if (lit > 0) {
                    failures.Add($"{name}: {lit} of {inside.Count} surface points lit, at most {worst:G3} at {at:F3}");
                }

                // The rooms' probes, a row per room, the exterior's last.
                Color[] probes = Read(runtime.RoomLighting);
                for (int row = 0; row < runtime.RoomProbeCount - 1; row++) {
                    float most = Enumerable.Range(row * 3, 3).Max(i => Mathf.Max(Mathf.Abs(probes[i].r), Mathf.Abs(probes[i].g),
                        Mathf.Abs(probes[i].b), Mathf.Abs(probes[i].a)));
                    if (most > 0f) {
                        failures.Add($"{name}: room {row}'s probe holds {most:G3}");
                    }
                }
            }
            runtime.ComposeMultipliers = null;

            // Guards against passing for the wrong reason: no rooms found, or lights that light nothing.
            Assert.That(runtime.RoomProbeCount, Is.GreaterThanOrEqualTo(3), "two rooms and the exterior have probes");
            Assert.That(litOutside, Has.Count.GreaterThanOrEqualTo(lights.Count), "the lights and the sky reach the ground outside");
            Assert.That(failures, Is.Empty, "light inside sealed rooms:\n" + string.Join("\n", failures));
        }

        // A table leg 1.5 cm from a wall: straight out from the face towards the wall, open space is first found beyond it,
        // outdoors. Stated or found, the room is what its surfaces follow.
        [TestCase(false)]
        [TestCase(true)]
        public void ASurfaceCloseToAWallFollowsItsRoom(bool stated) {
            const float height = 1.5f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(2f, 0.1f, 2f));
            Box("Ceiling", new Vector3(0f, height + 0.05f, 0f), new Vector3(2.2f, 0.1f, 2.2f));
            Box("North", new Vector3(0f, height / 2f, 1.05f), new Vector3(2.2f, height + 0.2f, 0.1f));
            Box("South", new Vector3(0f, height / 2f, -1.05f), new Vector3(2.2f, height + 0.2f, 0.1f));
            Box("East", new Vector3(1.05f, height / 2f, 0f), new Vector3(0.1f, height + 0.2f, 2f));
            Box("West", new Vector3(-1.05f, height / 2f, 0f), new Vector3(0.1f, height + 0.2f, 2f));
            Box("Leg", new Vector3(0f, 0.5f, 0.955f), new Vector3(0.06f, 1f, 0.06f));
            if (stated) {
                var go = new GameObject("Stated room");
                _created.Add(go);
                go.AddComponent<BakedGiRoom>().SetBox(new Vector3(0f, height / 2f, 0f), new Vector3(2f, height, 2f));
            }
            // A size that puts a face of the grid's cells 2.5 cm inside the wall, so that they clear its outside.
            BakedGiData data = BakedGiBuilder.Compute(Volume(new Vector3(4.05f, 4f, 4.05f))).Data;

            var room = new Bounds(new Vector3(0f, height / 2f, 0f), new Vector3(2.002f, height + 0.002f, 2.002f));
            var ids = new HashSet<ushort>(Enumerable.Range(0, data.TexelCount).Where(t => data.TexelSampleCount[t] > 0
                && room.Contains(data.SamplePositions[t * BakedGiData.MaxSamplePoints])).Select(t => data.RoomSurfaceIds[t]));

            Assert.That(ids, Is.EquivalentTo(new ushort[] { 1 }), "every surface inside follows the one room: " + string.Join(",", ids));
        }

        // An L-shaped room's box takes in the ground and the walls' outer faces in its notch, which stay outdoors'.
        // Stated as two boxes of one name, the room is exactly its L, and even a spot that sees nothing under a low bench in
        // the notch stays outdoors.
        [TestCase(false)]
        [TestCase(true)]
        public void TheOutdoorsInAnLShapedRoomsBoxStaysOutdoors(bool stated) {
            const float height = 1.5f;
            Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(6f, 0.1f, 6f));
            Box("Ceiling A", new Vector3(-1f, height + 0.05f, 0f), new Vector3(2.2f, 0.1f, 4.2f));
            Box("Ceiling B", new Vector3(1f, height + 0.05f, -1f), new Vector3(2.2f, 0.1f, 2.2f));
            Box("West", new Vector3(-2.05f, height / 2f, 0f), new Vector3(0.1f, height, 4.2f));
            Box("South", new Vector3(0f, height / 2f, -2.05f), new Vector3(4f, height, 0.1f));
            Box("North", new Vector3(-1f, height / 2f, 2.05f), new Vector3(2f, height, 0.1f));
            Box("East", new Vector3(2.05f, height / 2f, -1f), new Vector3(0.1f, height, 2.2f));
            Box("Inner east", new Vector3(0.05f, height / 2f, 1.05f), new Vector3(0.1f, height, 1.9f));
            Box("Inner north", new Vector3(1f, height / 2f, 0.05f), new Vector3(2f, height, 0.1f));
            if (stated) {
                foreach ((Vector3 centre, Vector3 size) in new[] {
                             (new Vector3(-1f, height / 2f, 0f), new Vector3(2f, height, 4f)),
                             (new Vector3(1f, height / 2f, -1f), new Vector3(2f, height, 2f)) }) {
                    var go = new GameObject("L room");
                    _created.Add(go);
                    go.AddComponent<BakedGiRoom>().SetBox(centre, size);
                }
                Box("Bench", new Vector3(1.1f, 0.06f, 1.1f), new Vector3(0.8f, 0.04f, 0.8f));
            }
            BakedGiData data = BakedGiBuilder.Compute(Volume(new Vector3(8f, 5f, 8f))).Data;

            var notch = new Bounds();
            notch.SetMinMax(new Vector3(0.099f, -0.001f, 0.099f), new Vector3(2f, height, 2f));
            var ids = new HashSet<ushort>(Enumerable.Range(0, data.TexelCount).Where(t => data.TexelSampleCount[t] > 0
                && notch.Contains(data.SamplePositions[t * BakedGiData.MaxSamplePoints])).Select(t => data.RoomSurfaceIds[t]));

            Assert.That(data.CellNames, Has.Length.EqualTo(1), "one room");
            Assert.That(ids, Is.EquivalentTo(new[] { BakedGiData.RoomExterior }), "in the notch: " + string.Join(",", ids));
        }

        // Open ground and one wall: nothing encloses a room, so the exterior's probe is the only one.
        // Rooms made by one tool, or copied with their building, share a name: merged, they would share their light.
        [Test]
        public void BoxesOfOneNameAreOneRoomOnlyWhereTheyTouch() {
            void State(string name, Vector3 centre) {
                var go = new GameObject(name);
                _created.Add(go);
                go.AddComponent<BakedGiRoom>().SetBox(centre, new Vector3(2f, 2f, 2f));
            }
            State("Room", new Vector3(0f, 1f, 0f));
            State("Room", new Vector3(2.12f, 1f, 0f)); // beside the first, a wall between them
            State("Room", new Vector3(30f, 1f, 0f));
            State("L room", new Vector3(0f, 1f, 10f));
            State("L room", new Vector3(2f, 1f, 10f));

            List<(Bounds box, string name)> stated = BakedGiRoomFinder.Stated(Volume(new Vector3(8f, 5f, 8f)));

            CollectionAssert.AreEquivalent(new[] { "Room", "Room (2)", "Room (3)", "L room", "L room" },
                stated.Select(s => s.name).ToArray());
        }

        [Test]
        public void AVolumeWithNoRoomsHasTheExteriorsProbeAlone() {
            Box("Ground", new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f));
            Box("Wall", new Vector3(0f, 1f, 0f), new Vector3(0.1f, 2f, 3f));
            BakedGiData data = BakedGiBuilder.Compute(Volume(new Vector3(10f, 6f, 10f))).Data;
            Assert.That(data.CellNames, Is.Empty, "no rooms");

            var compute = Resources.Load<ComputeShader>(BakedGiRuntime.ComputeResourcePath);
            using var runtime = new BakedGiRuntime(compute, data, roomProbes: true);

            Assert.That(runtime.RoomProbeCount, Is.EqualTo(1));
        }

        // A chart's finest pixels are all its pixels: a board thinner than one, standing outdoors, must not refine the whole ground to
        // keep apart its two sides, which are both outdoors.
        [Test]
        public void SomethingThinStandingInOneSpaceDoesNotRefineTheWholeGround() {
            Rooms(0.2f, false);
            Box("Yard", new Vector3(12f, -0.15f, 0f), new Vector3(9f, 0.1f, 8f));
            Box("Board", new Vector3(12.1f, 0.5f, 0.1f), new Vector3(0.01f, 1.2f, 3f));
            Box("Shelf Floor", new Vector3(2.2f, 0.05f, 0f), new Vector3(2.5f, 0.1f, 3f));
            Box("Shelf", new Vector3(2.3f, 0.6f, 0.1f), new Vector3(0.01f, 1f, 2f));
            BakedGiVolume volume = Volume(new Vector3(40f, 8f, 10f));
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);

            foreach (string surface in new[] { "Yard", "Shelf Floor" }) {
                int receiver = System.Array.FindIndex(built.Receivers, r => r.name == surface);
                Assert.That(built.Data.Charts.Where(c => c.Receiver == receiver).Max(c => Mathf.Max(c.ScaleX, c.ScaleY)), Is.EqualTo(4),
                    $"pixels per texel of the {surface}");
            }
        }

        // Names say which object a reason is about, not whether the light would differ.
        [Test]
        public void ObjectsAreMatchedByWhatTheyAreWhereNamesDoNotMatch() {
            Box("Box", new Vector3(-2f, 0.5f, 0f), Vector3.one);
            Box("Box", new Vector3(2f, 0.5f, 0f), Vector3.one);
            GameObject[] boxes = _created.OfType<GameObject>().ToArray();
            BakedGiVolume volume = Volume(new Vector3(10f, 4f, 4f));
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            var asset = new TextAsset("");
            _created.Add(asset);
            volume.SetBuilt(asset, built.Receivers, built.OccluderRenderers);
            List<string> Reasons() => BakedGiBuilder.StaleReasons(volume, built.Data);
            Assert.That(Reasons(), Is.Empty, "nothing changed");
            List<(string, ulong)> before = BakedGiBuilder.Inputs(volume);

            boxes[0].name = "Crate";
            Assert.That(Reasons(), Is.Empty, "renamed");
            Assert.That(BakedGiBuilder.SameInputs(volume, before), "renamed during a bake");
            var parent = new GameObject("Parent");
            _created.Add(parent);
            boxes[0].transform.SetParent(parent.transform);
            Assert.That(Reasons(), Is.Empty, "another parent");
            boxes[0].transform.SetParent(null);
            boxes[0].name = "Box";
            boxes[0].transform.SetAsLastSibling();
            Assert.That(Reasons(), Is.Empty, "in another order");

            boxes[0].transform.SetSiblingIndex(boxes[1].transform.GetSiblingIndex());
            boxes[0].transform.position += Vector3.right;
            Assert.That(Reasons(), Has.Count.EqualTo(1).And.Some.Contains(BakedGiBuilder.PlacementAspect + " changed"), "moved");
            Assert.That(BakedGiBuilder.SameInputs(volume, before), Is.False, "moved during a bake");
            boxes[0].transform.position -= Vector3.right;

            GameObject copy = Object.Instantiate(boxes[0]);
            _created.Add(copy);
            Assert.That(Reasons(), Has.Count.EqualTo(1).And.Some.Contains("is new"), "a copy in the same place");
            boxes[0].SetActive(false);
            Assert.That(Reasons(), Has.Count.EqualTo(1).And.Some.Contains("replaced"), "the copy instead of the one lit");
            copy.SetActive(false);
            Assert.That(Reasons(), Has.Count.EqualTo(1).And.Some.Contains("no longer"), "one gone");
        }

        // Two called Box are told apart as Box and Box (2), which is also what Unity calls a copy.
        [Test]
        public void ObjectsNamedAsACopyIsNumberedAreToldApart() {
            Box("Box", new Vector3(-2f, 0.5f, 0f), Vector3.one);
            Box("Box", new Vector3(0f, 0.5f, 0f), Vector3.one);
            Box("Box (2)", new Vector3(2f, 0.5f, 0f), Vector3.one);
            BakedGiVolume volume = Volume(new Vector3(8f, 4f, 4f));
            BakedGiData data = BakedGiBuilder.Compute(volume).Data;

            Assert.That(data.InputNames, Is.Unique);
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Is.Empty, "nothing changed");
            _created.OfType<GameObject>().First(o => o.name == "Box (2)").transform.position += Vector3.right * 0.1f;
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Has.Count.EqualTo(1), "one moved");
        }

        // The materials on the renderers are those of the lighting that is on: they tell nothing of a volume that is off.
        [Test]
        public void AVolumeThatIsOffDoesNotJudgeItsBuildByTheMaterialsShown() {
            Rooms(0.2f, false);
            BakedGiVolume volume = Volume(new Vector3(14f, 8f, 10f));
            GameObject floor = _created.OfType<GameObject>().First(o => o.name == "Floor");
            Material material = floor.GetComponent<MeshRenderer>().sharedMaterial;
            material.SetColor("_BaseColor", new Color(0.5f, 0.5f, 0.5f));
            BakedGiData data = BakedGiBuilder.Compute(volume).Data;
            material.SetColor("_BaseColor", new Color(0.6f, 0.5f, 0.5f));

            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Is.Empty, "while it is off");
            volume.gameObject.SetActive(true);
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Has.Count.EqualTo(1).And.Some.Contains(BakedGiBuilder.ColourAspect), "while it is on");
            // A texture's mean colour is this much another on another build target.
            material.SetColor("_BaseColor", new Color(0.502f, 0.502f, 0.502f));
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Is.Empty, "a colour that differs by less than shows");
            material.EnableKeyword("_EMISSION");
            material.SetColor("_EmissionColor", Color.white * 1000f);
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Has.Count.EqualTo(1).And.Some.Contains(BakedGiBuilder.GlowAspect), "a glow past what a half holds");
            material.DisableKeyword("_EMISSION");
            data.InputNames = data.InputNames.Select(n => n.Replace(BakedGiBuilder.ColourAspect, "x").Replace(BakedGiBuilder.GlowAspect, "y")).ToArray();
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Has.Some.Contains("older version"), "a build without colours");
            volume.gameObject.SetActive(false);
            floor.transform.position += Vector3.right * 0.1f;
            Assert.That(BakedGiBuilder.StaleReasons(volume, data), Is.Not.Empty, "geometry counts either way");
        }

        // Two sealed rooms side by side, their floor at y = 0, sharing a wall off the texel grid, with ground to the east.
        // Returns each room's empty space.
        Bounds[] Rooms(float wall, bool floorRunsOutdoors) {
            const float half = 4f, depth = 2f, middle = 0.37f;
            float outer = half + wall;
            if (floorRunsOutdoors) {
                // One slab: its top is the rooms' floor and the ground outside, in one chart, with the walls standing on it.
                Box("Floor", new Vector3(1f, -0.05f, 0f), new Vector3(12f, 0.1f, 8f));
            } else {
                Box("Floor", new Vector3(0f, -0.05f, 0f), new Vector3(2f * half, 0.1f, 2f * depth));
                Box("Ground", new Vector3(1f, -0.15f, 0f), new Vector3(12f, 0.1f, 8f));
            }
            float bottom = floorRunsOutdoors ? 0f : -0.1f, tall = Height - bottom, y = bottom + tall / 2f;
            Box("Ceiling", new Vector3(0f, Height + wall / 2f, 0f), new Vector3(2f * outer, wall, 2f * (depth + wall)));
            Box("North", new Vector3(0f, y, depth + wall / 2f), new Vector3(2f * outer, tall, wall));
            Box("South", new Vector3(0f, y, -depth - wall / 2f), new Vector3(2f * outer, tall, wall));
            Box("West", new Vector3(-half - wall / 2f, y, 0f), new Vector3(wall, tall, 2f * depth));
            Box("East", new Vector3(half + wall / 2f, y, 0f), new Vector3(wall, tall, 2f * depth));
            Box("Middle", new Vector3(middle, Height / 2f, 0f), new Vector3(wall, Height, 2f * depth));

            Bounds Room(float from, float to) {
                var room = new Bounds();
                room.SetMinMax(new Vector3(from, 0f, -depth), new Vector3(to, Height, depth));
                return room;
            }
            return new[] { Room(-half, middle - wall / 2f), Room(middle + wall / 2f, half) };
        }

        void Box(string name, Vector3 centre, Vector3 size) {
            GameObject box = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _created.Add(box);
            box.name = name;
            box.transform.position = centre;
            box.transform.localScale = size;
            Object.DestroyImmediate(box.GetComponent<Collider>());
            GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI);
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            _created.Add(material);
            material.SetColor("_BaseColor", Color.white);
            box.GetComponent<MeshRenderer>().sharedMaterial = material;
        }

        // A high and a low sun, and bright lamps close to the outer walls and above the roof.
        List<Light> LightsOutside() {
            Light Make(string name, LightType type, Vector3 position, Vector3 euler) {
                var go = new GameObject(name);
                _created.Add(go);
                go.transform.SetPositionAndRotation(position, Quaternion.Euler(euler));
                var light = go.AddComponent<Light>();
                light.type = type;
                light.range = 15f;
                light.intensity = 100f;
                light.bounceIntensity = 1f;
                light.lightmapBakeType = LightmapBakeType.Mixed;
                return light;
            }
            return new List<Light> {
                Make("High sun", LightType.Directional, Vector3.zero, new Vector3(60f, 30f, 0f)),
                Make("Low sun", LightType.Directional, Vector3.zero, new Vector3(7f, -90f, 0f)),
                Make("West lamp", LightType.Point, new Vector3(-4.5f, 0.1f, 0.3f), Vector3.zero),
                Make("East lamp", LightType.Point, new Vector3(4.5f, 2.4f, -0.4f), Vector3.zero),
                Make("North lamp", LightType.Point, new Vector3(0.37f, 1.2f, 2.5f), Vector3.zero),
                Make("Roof lamp", LightType.Point, new Vector3(1.5f, 3.2f, 0f), Vector3.zero),
            };
        }

        BakedGiVolume Volume(Vector3 size) {
            var go = new GameObject("Baked GI Volume");
            _created.Add(go);
            go.SetActive(false);
            var volume = go.AddComponent<BakedGiVolume>();
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = size;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return volume;
        }

        // Points spread over the receivers' triangles that look into the space wanted, with the UV they read the light at.
        static List<(Vector3, Vector2)> SurfacePoints(BakedGiBuilder.Result built, System.Func<Vector3, bool> wanted) {
            var points = new List<(Vector3, Vector2)>();
            for (int r = 0; r < built.Receivers.Length; r++) {
                MeshRenderer renderer = built.Receivers[r];
                Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
                Vector3[] vertices = mesh.vertices.Select(renderer.transform.TransformPoint).ToArray();
                int[] triangles = mesh.triangles;
                Vector2[] uv = built.Data.ReceiverUv[r];
                for (int t = 0; t < triangles.Length; t += 3) {
                    int a = triangles[t], b = triangles[t + 1], c = triangles[t + 2];
                    Vector3 ab = vertices[b] - vertices[a], ac = vertices[c] - vertices[a];
                    Vector3 normal = Vector3.Cross(ab, ac).normalized;
                    int along = Mathf.CeilToInt(ab.magnitude / Spacing), across = Mathf.CeilToInt(ac.magnitude / Spacing);
                    for (int i = 0; i < along; i++) {
                        for (int j = 0; j < across; j++) {
                            float u = (i + 0.5f) / along, v = (j + 0.5f) / across;
                            if (u + v > 1f) {
                                continue;
                            }
                            Vector3 position = vertices[a] + ab * u + ac * v;
                            // Just off the surface: a point under a wall lands in the wall, which is no room's space.
                            if (wanted(position + normal * 0.001f)) {
                                points.Add((position, uv[a] + (uv[b] - uv[a]) * u + (uv[c] - uv[a]) * v));
                            }
                        }
                    }
                }
            }
            return points;
        }

        static void Record(BakedGiRuntime runtime, BakedGiLights lights, uint occupied, uint moved, uint fresh,
            Vector4[] multipliers, bool changed) {
            var commands = new CommandBuffer();
            runtime.Record(commands, BakedGiView.Off, 0, occupied, moved, fresh, lights.Data, multipliers, default, changed);
            Graphics.ExecuteCommandBuffer(commands);
            commands.Release();
        }

        // As BakedGiBaker: frames until nothing is scheduled.
        static void Converge(BakedGiRuntime runtime, BakedGiLights lights) {
            for (int frame = 0; frame < 6000; frame++) {
                uint moved = lights.Update(out bool changed, out uint fresh);
                Record(runtime, lights, lights.Occupied, moved, fresh, lights.Multipliers, changed);
                AsyncGPUReadback.WaitAllRequests();
                if (frame > 0 && runtime.Settled) {
                    return;
                }
            }
            Assert.Fail("the light did not converge");
        }

        // One layer alone at unit strength, as BakedGiBaker harvests it.
        static void Compose(BakedGiRuntime runtime, BakedGiLights lights, int layer, uint occupied) {
            var multipliers = new Vector4[BakedGiLights.Layers];
            multipliers[layer] = new Vector4(1f, 1f, 1f, 0f);
            runtime.ComposeMultipliers = multipliers;
            for (int i = 0; i < ComposeFrames; i++) {
                Record(runtime, lights, occupied, 0u, 0u, multipliers, true);
            }
        }

        static Color[] Read(RenderTexture texture) {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, GraphicsFormat.R32G32B32A32_SFloat);
            request.WaitForCompletion();
            return request.GetData<Color>().ToArray();
        }

        // The brightest channel of what a bilinear, clamped fetch reads.
        static float Bilinear(Color[] texture, int width, int height, Vector2 uv) {
            float x = uv.x * width - 0.5f, y = uv.y * height - 0.5f;
            int x0 = Mathf.FloorToInt(x), y0 = Mathf.FloorToInt(y);
            float fx = x - x0, fy = y - y0;
            Color At(int px, int py) => texture[Mathf.Clamp(py, 0, height - 1) * width + Mathf.Clamp(px, 0, width - 1)];
            Color colour = Color.Lerp(Color.Lerp(At(x0, y0), At(x0 + 1, y0), fx), Color.Lerp(At(x0, y0 + 1), At(x0 + 1, y0 + 1), fx), fy);
            return Mathf.Max(colour.r, colour.g, colour.b);
        }
    }
}
