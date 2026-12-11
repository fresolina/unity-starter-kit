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
    sealed class BakedGiRoomStorageTests {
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
            camera.targetTexture = null;
        }

        // A red sun and a blue moon from opposite sides, shining at once, neither casting shadows in Unity: a roofed room with a
        // doorway to an open yard. URP lights with one as its main light and the other as an additional one.
        [Test]
        public void SunMasksShadowTheSunsUnderRoofsAndBehindShutDoors() {
            BakedGiSwitch[] switches = Corridor(2, 1);
            Object.DestroyImmediate(_created.OfType<GameObject>().First(g => g != null && g.name == "Ceiling"));
            Box("Roof", new Vector3(0f, Height + 0.1f, 0f), new Vector3(Pitch + Wall, 0.2f, Pitch + Wall));
            Light Sun(string name, Color colour, float yaw) {
                var sun = new GameObject(name);
                _created.Add(sun);
                sun.transform.rotation = Quaternion.Euler(65f, yaw, 0f);
                var light = sun.AddComponent<Light>();
                light.type = LightType.Directional;
                light.color = colour;
                light.intensity = 1f;
                light.lightmapBakeType = LightmapBakeType.Mixed;
                return light;
            }
            // The day sun shines towards -x, into the room through the doorway; the moon towards +x.
            Light day = Sun("A day", Color.red, -90f), moon = Sun("B moon", Color.blue, 90f);
            // The moon the dimmer, so that the day sun is URP's main light.
            moon.intensity = 0.75f;

            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            foreach (MeshRenderer box in _created.OfType<GameObject>().Where(g => g != null).Select(g => g.GetComponent<MeshRenderer>()).Where(r => r != null)) {
                box.sharedMaterial = material;
            }
            BakedGiVolume volume = Volume(2, switches);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            Assert.That(bake.MaskBlocks.Any(m => m.Suns && m.Switches.Length > 0), "some sun mask follows the door");
            Assert.That(bake.MaskBlocks.All(m => m.Suns), "there are no lamps");
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, BakedGiBaker.StaticLights());
            // Only the direct light: next to no bounce, and no sky.
            day.bounceIntensity = moon.bounceIntensity = 1e-6f;
            SphericalHarmonicsL2 sky = RenderSettings.ambientProbe;
            RenderSettings.ambientProbe = default;

            var go = new GameObject("Mask test camera");
            _created.Add(go);
            go.transform.rotation = Quaternion.Euler(90f, 0f, 0f);
            var camera = go.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = Room / 2f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            var target = new RenderTexture(200, 200, 24, RenderTextureFormat.ARGBFloat);
            _created.Add(target);
            camera.targetTexture = target;
            Color At(float x, float z, float roomX, bool masks) {
                volume.ShadowMasks = masks;
                typeof(BakedGiVolume).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(volume, null);
                go.transform.position = new Vector3(roomX, 1.9f, 0f);
                camera.Render();
                return Read(target)[Mathf.RoundToInt((z + 1f) * 100f) * 200 + Mathf.RoundToInt((x - roomX + 1f) * 100f)];
            }

            try {
                // In the room: through the doorway the day sun, and no moon under the roof.
                Color inLine = At(0.5f, 0f, 0f, true), unmasked = At(0.5f, 0f, 0f, false);
                Assert.That(unmasked.b, Is.GreaterThan(0.1f), "without masks the moon shines through the roof");
                Assert.That(inLine.b, Is.EqualTo(0f).Within(0.002f), "with masks it does not");
                Assert.That(inLine.r, Is.EqualTo(unmasked.r).Within(0.01f), "the day sun is seen through the open doorway");
                Assert.That(inLine.r, Is.GreaterThan(0.1f));
                Color beside = At(0.8f, 0.8f, 0f, true);
                Assert.That(Mathf.Max(beside.r, beside.b), Is.EqualTo(0f).Within(0.002f), "beside the doorway neither sun is seen");
                // In the yard: beside the dividing wall the day sun and not the moon, beside the end wall the other way round.
                Color west = At(Pitch - 0.4f, 0.5f, Pitch, true), east = At(Pitch + 0.3f, 0.5f, Pitch, true);
                Assert.That(west.r, Is.GreaterThan(0.1f));
                Assert.That(west.b, Is.EqualTo(0f).Within(0.002f));
                Assert.That(east.b, Is.GreaterThan(0.1f));
                Assert.That(east.r, Is.EqualTo(0f).Within(0.002f));

                switches[0].Open = 0f;
                Assert.That(At(0.5f, 0f, 0f, true).r, Is.EqualTo(0f).Within(0.002f), "and not through the shut door");

                // A sun turned since the bake keeps its baked shadows, and they still follow the door.
                day.transform.rotation = Quaternion.Euler(50f, -60f, 0f);
                Assert.That(At(0.8f, 0.8f, 0f, true).r, Is.EqualTo(0f).Within(0.002f), "the shadow stays where it was baked");
                Assert.That(At(0.5f, 0f, 0f, true).r, Is.EqualTo(0f).Within(0.002f));
                switches[0].Open = 1f;
                Assert.That(At(0.5f, 0f, 0f, true).r, Is.GreaterThan(0.1f));
            } finally {
                RenderSettings.ambientProbe = sky;
                camera.targetTexture = null;
            }
        }

        // A wall in the bake and a box that is not, on an open floor, under a sun that is turned round after the bake. With a
        // Moving Shadow Layer only the box casts into the sun's shadow map: the wall keeps its baked shadow and gets no second.
        [Test]
        public void MovingShadowLayerLeavesBakedGeometryOutOfBakedLightsShadowMaps() {
            Box("Floor", new Vector3(0f, -0.1f, 0f), new Vector3(8f, 0.2f, 4f));
            Box("Fence", new Vector3(0f, 0.5f, 0f), new Vector3(0.2f, 1f, 3f));
            GameObject moving = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _created.Add(moving);
            moving.transform.position = new Vector3(2f, 0.5f, 0f);
            Object.DestroyImmediate(moving.GetComponent<Collider>());
            var material = new Material(Shader.Find("Baked GI/Lit"));
            _created.Add(material);
            foreach (GameObject box in _created.OfType<GameObject>()) {
                box.GetComponent<MeshRenderer>().sharedMaterial = material;
            }
            var sunObject = new GameObject("Sun");
            _created.Add(sunObject);
            // Baked towards +x: the fence shades x 0.1 to 1.1.
            sunObject.transform.rotation = Quaternion.Euler(45f, 90f, 0f);
            var sun = sunObject.AddComponent<Light>();
            sun.type = LightType.Directional;
            sun.lightmapBakeType = LightmapBakeType.Mixed;
            sun.shadows = LightShadows.Hard;
            BakedGiVolume volume = Volume(1, new BakedGiSwitch[0]);
            var serialized = new SerializedObject(volume);
            serialized.FindProperty("_size").vector3Value = new Vector3(10f, 5f, 6f);
            serialized.ApplyModifiedPropertiesWithoutUndo();
            volume.transform.position = new Vector3(0f, 1.2f, 0f);
            BakedGiBuilder.Result built = BakedGiBuilder.Compute(volume);
            BakedGiBake bake = BakedGiBake.FromBytes(BakedGiBaker.BakeNow(volume, built.Data).ToBytes());
            volume.gameObject.SetActive(true);
            volume.ShowUnsaved(bake, built.Receivers, BakedGiBaker.StaticLights());
            sun.bounceIntensity = 1e-6f;
            SphericalHarmonicsL2 sky = RenderSettings.ambientProbe;
            RenderSettings.ambientProbe = default;
            var pipeline = new SerializedObject(UniversalRenderPipeline.asset);
            bool layers = pipeline.FindProperty("m_SupportsLightLayers").boolValue;

            var go = new GameObject("Mask test camera");
            _created.Add(go);
            go.transform.SetPositionAndRotation(new Vector3(0f, 5f, 0f), Quaternion.Euler(90f, 0f, 0f));
            var camera = go.AddComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 2f;
            camera.allowHDR = true;
            camera.allowMSAA = false;
            var target = new RenderTexture(400, 200, 24, RenderTextureFormat.ARGBFloat);
            _created.Add(target);
            camera.targetTexture = target;
            float[] Floor(params float[] xs) {
                typeof(BakedGiVolume).GetMethod("Update", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(volume, null);
                camera.Render();
                Color[] pixels = Read(target);
                return xs.Select(x => pixels[100 * 400 + Mathf.RoundToInt((x + 4f) * 50f)].r).ToArray();
            }
            void LightLayers(bool on) {
                pipeline.FindProperty("m_SupportsLightLayers").boolValue = on;
                pipeline.ApplyModifiedPropertiesWithoutUndo();
            }

            try {
                // Turned round, the sun comes from +x: a full shadow map would shade the other side of the fence too, and the
                // box shades x 0.5 to 1.5.
                sun.transform.rotation = Quaternion.Euler(45f, -90f, 0f);
                LightLayers(true);
                float[] all = Floor(-0.5f, 0.3f, -2.5f);
                Assert.That(all[0], Is.LessThan(0.02f), "with every caster the fence casts a second shadow");
                volume.MovingShadowLayer = 1u << 1;
                // -0.5 the fence's second shadow, 0.3 its baked one, 1.2 the box's, -2.5 open ground.
                float[] sorted = Floor(-0.5f, 0.3f, 1.2f, -2.5f);
                Assert.That(sorted[3], Is.GreaterThan(0.1f));
                Assert.That(sorted[0], Is.EqualTo(sorted[3]).Within(0.01f), "no second shadow");
                Assert.That(sorted[1], Is.LessThan(0.02f), "the baked shadow stays");
                Assert.That(sorted[2], Is.LessThan(0.02f), "the box still casts one");
                volume.MovingShadowLayer = 0u;
                Assert.That(Floor(-0.5f)[0], Is.LessThan(0.02f), "off again, every caster");
            } finally {
                LightLayers(layers);
                RenderSettings.ambientProbe = sky;
                camera.targetTexture = null;
            }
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
