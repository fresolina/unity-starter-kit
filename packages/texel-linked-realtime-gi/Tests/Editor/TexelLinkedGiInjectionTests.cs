using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Direct light drawn from each light (Docs/texel-linked-realtime-gi/design.md, Direct light: drawn from each light): all of a
    /// light's light lands, whatever the light's place against the texels; nothing passes a wall; and it lights a plane as URP
    /// does.
    /// </summary>
    public class TexelLinkedGiInjectionTests {
        static readonly Vector3 s_centre = new Vector3(-900f, 3f, -200f);

        TestScene _scene;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
        }

        [TearDown]
        public void TearDown() {
            _scene.Dispose();
        }

        [Test]
        public void APointLightInAClosedRoomInjectsAllItsLight() {
            // Every direction from the light meets the room's inside: irradiance times area, summed, is all the light's flux,
            // 4 pi times its intensity.
            ClosedRoom(_scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            const float intensity = 3f;
            Vector3[] direct = Inject(data, TexelLinkedGiLights.Source.Point(s_centre + new Vector3(0.3f, 1.2f, -0.2f), Color.white * intensity, 1000f));
            Assert.That(Flux(data, direct), Is.EqualTo(4f * Mathf.PI * intensity).Within(0.01f * 4f * Mathf.PI * intensity));
        }

        [Test]
        public void ASpotSweptOverAFloorInjectsTheSameEveryFrame() {
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f), _scene.Material(0.5f));
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(10f, 4f, 10f), rays: 64);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            float least = float.MaxValue, most = 0f;
            for (int step = 0; step < 100; step++) {
                // Across several texel edges, a step a little over a centimetre and a half.
                Vector3 position = s_centre + new Vector3(0.0163f * step, 2f, 0.0071f * step);
                float flux = Flux(data, Inject(data, TexelLinkedGiLights.Source.Spot(position, Vector3.down, Color.white, 1000f, 60f, 40f)));
                least = Mathf.Min(least, flux);
                most = Mathf.Max(most, flux);
            }
            Assert.That(least, Is.GreaterThan(0f));
            Assert.That((most - least) / most, Is.LessThan(0.01f), $"from {least} to {most}");
        }

        [Test]
        public void ALightBehindAWallInjectsNothingBeyondIt() {
            // A closed room with a lamp outside it: nothing inside is lit. And a single-sided wall standing on the ground, its
            // back to the lamp, the ground running on under it: it takes no light and hides the ground behind it, and no texel
            // beside its foot passes light to the one across it.
            Material grey = _scene.Material(0.5f);
            ClosedRoom(grey, volume: false);
            _scene.Slab(s_centre + new Vector3(0f, -0.15f, 0f), new Vector3(16f, 0.1f, 16f), grey);
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            Object.DestroyImmediate(quad.GetComponent<Collider>());
            quad.transform.position = s_centre + new Vector3(4f, 0.4f, 0f);
            quad.transform.rotation = Quaternion.Euler(0f, -90f, 0f); // facing +x, away from the lamp
            quad.GetComponent<MeshRenderer>().sharedMaterial = grey;
            GameObjectUtility.SetStaticEditorFlags(quad, StaticEditorFlags.ContributeGI);
            try {
                _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(18f, 5f, 18f), texelSize: 0.25f, rays: 64, exteriorTexelSize: 0.25f);
                TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
                Vector3 lamp = s_centre + new Vector3(3f, 2f, 0f);
                Vector3[] direct = Inject(data, TexelLinkedGiLights.Source.Point(lamp, Color.white, 1000f));
                int shadowed = 0, lit = 0;
                for (int t = 0; t < data.TexelCount; t++) {
                    Vector3 p = (Vector3)data.TexelPositions[t] - s_centre;
                    if (data.TexelRooms[t] < data.RoomCount) {
                        Assert.That(direct[t].x, Is.Zero, $"texel {t} at {p} inside the room");
                    }
                    if (data.TexelNormals[t].y < 0.9f || Mathf.Abs(p.y + 0.1f) > 0.01f) {
                        continue; // not the ground's top
                    }
                    // The lamp 2.1 m over the ground at x = 3, the wall at x = 4 from the ground up 1 m, z from -0.5 to 0.5: its
                    // shadow on the ground runs from x = 4 to 4.9, widening from 1 m to 1.9 m.
                    // Texels from just behind the wall to a texel short of the shadow's end, where the scatter's split of a pixel's
                    // light over the texels around it may reach.
                    if (p.x > 4.1f && p.x < 4.6f && Mathf.Abs(p.z) < 0.2f) {
                        Assert.That(direct[t].x, Is.LessThan(1e-3f), $"texel {t} at {p} behind the wall");
                        shadowed++;
                    } else if (p.x > 4.3f && p.x < 4.7f && Mathf.Abs(p.z) > 1.2f && Mathf.Abs(p.z) < 3f) {
                        Assert.That(direct[t].x, Is.GreaterThan(0.01f), $"texel {t} at {p} beside the wall's shadow");
                        lit++;
                    }
                }
                Assert.That(shadowed, Is.GreaterThan(1));
                Assert.That(lit, Is.GreaterThan(4));
            } finally {
                Object.DestroyImmediate(quad);
            }
        }

        [Test]
        public void NoLightCrossesAThinWallStandingOnATexelEdge() {
            // A thin wall on a floor running on under it, exactly between two rows of texels: the scatter splits a pixel's
            // light over the texels around where it lands, but never to one across the wall.
            TexelLinkedGiBaker.Result result = LampBesideAThinWall(0.125f, out float wall, out float behind, out Vector3[] direct);
            Assert.That(result.SplitTexels, Is.Empty, "the wall stands between texels");
            CheckNothingBehind(result, wall, behind, direct);
        }

        [Test]
        public void NoLightCrossesAThinWallThroughTexels() {
            // The same wall through the middle of a row of texels: each keeps one side, and the light landing on its other
            // side goes to the texels there.
            TexelLinkedGiBaker.Result result = LampBesideAThinWall(0f, out float wall, out float behind, out Vector3[] direct);
            Assert.That(result.SplitTexels, Is.Not.Empty, "the wall splits texels");
            CheckNothingBehind(result, wall, behind, direct);
            Assert.That(Flux(result.Data, direct), Is.GreaterThan(0f));
        }

        // A floor, then a wall 2 cm thick standing on it the given offset from the middle of the texels nearest x = 1, and a
        // lamp a metre before it, on the side the texels it splits do not keep, so that light lands on their other side: the
        // wall's x, the side behind it (+1 or -1 along x) and each texel's direct light.
        TexelLinkedGiBaker.Result LampBesideAThinWall(float offset, out float wall, out float behind, out Vector3[] direct) {
            Material grey = _scene.Material(0.5f);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(10f, 4f, 10f), rays: 64, exteriorTexelSize: 0.25f);
            TexelLinkedGiData floor = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            wall = float.MaxValue;
            for (int t = 0; t < floor.TexelCount; t++) {
                Vector3 p = (Vector3)floor.TexelPositions[t] - s_centre;
                if (floor.TexelNormals[t].y > 0.9f && Mathf.Abs(p.z) < 0.5f && Mathf.Abs(p.x + offset - 1f) < Mathf.Abs(wall - 1f)) {
                    wall = p.x + offset;
                }
            }
            _scene.Slab(s_centre + new Vector3(wall, 0.5f, 0f), new Vector3(0.02f, 1f, 2f), grey);
            TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_scene.Volume);
            behind = 1f;
            for (int t = 0; t < result.Data.TexelCount; t++) {
                // A texel the wall splits: its centre on the wall, the sample points it kept on one side.
                Vector3 p = (Vector3)result.Data.TexelPositions[t] - s_centre;
                Vector3 kept = result.SampleCentres[t] - s_centre;
                if (result.Data.TexelNormals[t].y > 0.9f && Mathf.Abs(p.z) < 0.5f && Mathf.Abs(p.x - wall) < 0.03f && Mathf.Abs(kept.x - wall) > 0.03f) {
                    behind = Mathf.Sign(kept.x - wall);
                }
            }
            direct = Inject(result.Data, TexelLinkedGiLights.Source.Point(s_centre + new Vector3(wall - behind, 1.5f, 0f), Color.white, 1000f));
            return result;
        }

        // The floor's texels behind the wall, by where they gather (their kept sample points), receive nothing; those just
        // before it receive light.
        void CheckNothingBehind(TexelLinkedGiBaker.Result result, float wall, float behind, Vector3[] direct) {
            TexelLinkedGiData data = result.Data;
            int dark = 0, lit = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 p = result.SampleCentres[t] - s_centre;
                if (data.TexelNormals[t].y < 0.9f || Mathf.Abs(p.y) > 0.01f || Mathf.Abs(p.z) > 0.3f) {
                    continue; // not the floor's top near the lamp's plane
                }
                float x = (p.x - wall) * behind;
                if (x > 0f && x < 0.6f) {
                    Assert.That(direct[t].x, Is.LessThan(1e-4f), $"texel {t} gathering at {p} behind the wall at x = {wall}");
                    dark++;
                } else if (x < 0f && x > -0.3f) {
                    Assert.That(direct[t].x, Is.GreaterThan(0.05f), $"texel {t} gathering at {p} before the wall at x = {wall}");
                    lit++;
                }
            }
            Assert.That(dark, Is.GreaterThan(2));
            Assert.That(lit, Is.GreaterThan(0));
        }

        [Test]
        public void AFloorRunningUnderAWallIsReported() {
            // A wall standing on a floor that runs on under it splits the texels at its foot; a floor ending at the wall on
            // each side does not.
            Material grey = _scene.Material(0.5f);
            // A wall 5 cm thick across the middle of a row of texels, x from 0.1 to 0.15.
            _scene.Slab(s_centre + new Vector3(0.125f, 1f, 0f), new Vector3(0.05f, 2f, 4f), grey);
            GameObject floor = _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(4f, 0.1f, 4f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(6f, 4f, 6f), rays: 64, exteriorTexelSize: 0.25f);
            TexelLinkedGiBaker.Result shared = TexelLinkedGiBaker.Compute(_scene.Volume);
            Assert.That(shared.SplitTexels, Is.Not.Empty);
            Object.DestroyImmediate(floor);
            _scene.Slab(s_centre + new Vector3(-0.95f, -0.05f, 0f), new Vector3(2.1f, 0.1f, 4f), grey);
            _scene.Slab(s_centre + new Vector3(1.075f, -0.05f, 0f), new Vector3(1.85f, 0.1f, 4f), grey);
            Assert.That(TexelLinkedGiBaker.Compute(_scene.Volume).SplitTexels, Is.Empty);
        }

        [Test]
        public void InjectionMatchesUrpsLightOnAPlane() {
            // A point light 2 m over a floor: each texel away from the floor's edge receives intensity x cos / d^2 x URP's
            // range fade, as URP lights a surface, at the texel's centre.
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(8f, 0.1f, 8f), _scene.Material(0.5f));
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(10f, 4f, 10f), rays: 64);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            const float range = 6f;
            Vector3 light = s_centre + new Vector3(0.1f, 2f, -0.05f);
            Vector3[] direct = Inject(data, TexelLinkedGiLights.Source.Point(light, Color.white, range));
            int checkedTexels = 0;
            float worst = 0f;
            string worstAt = "";
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 p = data.TexelPositions[t];
                if (data.TexelNormals[t].y < 0.9f || Mathf.Abs(p.x - s_centre.x) > 3f || Mathf.Abs(p.z - s_centre.z) > 3f) {
                    continue;
                }
                Vector3 toLight = light - p;
                float distanceSqr = toLight.sqrMagnitude;
                float factor = distanceSqr / (range * range);
                float smooth = Mathf.Clamp01(1f - factor * factor);
                float expected = toLight.normalized.y / distanceSqr * smooth * smooth;
                float error = Mathf.Abs(direct[t].x - expected) / Mathf.Max(expected, 0.02f);
                if (error > worst) {
                    worst = error;
                    worstAt = $"texel {t} at {p - s_centre}: {direct[t].x} for {expected}";
                }
                checkedTexels++;
            }
            Assert.That(checkedTexels, Is.GreaterThan(400));
            Assert.That(worst, Is.LessThan(0.02f), worstAt);
        }

        [Test]
        public void TheSunThroughAWindowLandsOnTheFloor() {
            // A closed room with a window in its west wall, the sun low in the west: its light on the floor falls where the
            // window's outline projects, and nowhere else inside.
            Material grey = _scene.Material(0.5f);
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 3.05f, 0f), new Vector3(4.2f, 0.1f, 4.2f), grey);
            _scene.Slab(s_centre + new Vector3(2.05f, 1.5f, 0f), new Vector3(0.1f, 3f, 4.2f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, -2.05f), new Vector3(4.2f, 3f, 0.1f), grey);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, 2.05f), new Vector3(4.2f, 3f, 0.1f), grey);
            // The west wall, with a window 1 m square from 1 m up, z from -0.5 to 0.5.
            _scene.Slab(s_centre + new Vector3(-2.05f, 0.5f, 0f), new Vector3(0.1f, 1f, 4f), grey);
            _scene.Slab(s_centre + new Vector3(-2.05f, 2.5f, 0f), new Vector3(0.1f, 1f, 4f), grey);
            _scene.Slab(s_centre + new Vector3(-2.05f, 1.5f, -1.25f), new Vector3(0.1f, 1f, 1.5f), grey);
            _scene.Slab(s_centre + new Vector3(-2.05f, 1.5f, 1.25f), new Vector3(0.1f, 1f, 1.5f), grey);
            _scene.Room("Room", s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(4f, 3f, 4f));
            _scene.Opening(s_centre + new Vector3(-2.05f, 1f, 0f), Vector3.left, new Vector2(1f, 1f), 0.1f);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(6f, 4f, 6f), rays: 64);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            // Down at 45 degrees, towards the east: through the window, 0.1 m deep from x = -2.1 to -2, the light lands on the
            // floor from x = -1 to -0.1.
            Vector3 sun = new Vector3(1f, -1f, 0f).normalized;
            Vector3[] direct = Inject(data, TexelLinkedGiLights.Source.Directional(sun, Color.white));
            int inPatch = 0, outside = 0;
            for (int t = 0; t < data.TexelCount; t++) {
                Vector3 p = (Vector3)data.TexelPositions[t] - s_centre;
                if (data.TexelRooms[t] >= data.RoomCount || data.TexelNormals[t].y < 0.9f || p.y > 0.01f) {
                    continue; // not the floor inside
                }
                float expected = -sun.y;
                if (p.x > -0.75f && p.x < -0.35f && Mathf.Abs(p.z) < 0.3f) {
                    Assert.That(direct[t].x, Is.EqualTo(expected).Within(0.03f * expected), $"texel {t} at {p} in the window's patch");
                    inPatch++;
                } else if (p.x > 0.4f || p.x < -1.4f || Mathf.Abs(p.z) > 0.8f) {
                    Assert.That(direct[t].x, Is.LessThan(1e-3f), $"texel {t} at {p} outside the patch");
                    outside++;
                }
            }
            Assert.That(inPatch, Is.GreaterThan(2));
            Assert.That(outside, Is.GreaterThan(30));
        }

        [Test]
        public void GroundOutsideLeavesTheSunsViewFineEnoughForTheRooms() {
            // Ground of 1 m texels around a room of 25 cm ones: the sun's pixels stay half a room's texel or smaller.
            Material grey = _scene.Material(0.5f);
            ClosedRoom(grey, volume: false);
            _scene.Slab(s_centre + new Vector3(0f, -0.3f, 0f), new Vector3(20f, 0.2f, 20f), grey);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(24f, 5f, 24f), rays: 64);
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            using var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data);
            Assert.That(runtime.SunPixel(new Vector3(1f, -1f, 0.3f)), Is.LessThanOrEqualTo(0.125f));
        }

        // A closed room 3 m inside around the centre, its floor's top at the centre's height.
        void ClosedRoom(Material material, bool volume = true) {
            _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(3.2f, 0.1f, 3.2f), material);
            _scene.Slab(s_centre + new Vector3(0f, 3.05f, 0f), new Vector3(3.2f, 0.1f, 3.2f), material);
            _scene.Slab(s_centre + new Vector3(-1.55f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f), material);
            _scene.Slab(s_centre + new Vector3(1.55f, 1.5f, 0f), new Vector3(0.1f, 3f, 3.2f), material);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, -1.55f), new Vector3(3f, 3f, 0.1f), material);
            _scene.Slab(s_centre + new Vector3(0f, 1.5f, 1.55f), new Vector3(3f, 3f, 0.1f), material);
            _scene.Room("Room", s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(3f, 3f, 3f));
            if (volume) {
                _scene.MakeVolume(s_centre + new Vector3(0f, 1.5f, 0f), new Vector3(5f, 5f, 5f), rays: 64);
            }
        }

        // The direct light per texel the one light draws, in its colour.
        static Vector3[] Inject(TexelLinkedGiData data, TexelLinkedGiLights.Source light) {
            using var runtime = new TexelLinkedGiRuntime(Resources.Load<ComputeShader>(TexelLinkedGiRuntime.ComputeResourcePath), data);
            using var commands = new CommandBuffer();
            runtime.AddLight(light);
            runtime.Record(commands);
            Graphics.ExecuteCommandBuffer(commands);
            return runtime.ReadDirect();
        }

        // Irradiance times area, summed over the texels: the flux they receive.
        static float Flux(TexelLinkedGiData data, Vector3[] direct) {
            double flux = 0.0;
            for (int t = 0; t < data.TexelCount; t++) {
                flux += direct[t].x * data.TexelPositions[t].w;
            }
            return (float)flux;
        }
    }
}
