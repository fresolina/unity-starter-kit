using System.Collections.Generic;
using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>
    /// Which probe sites an object takes its light from (Docs/texel-linked-realtime-gi/design.md, Moving objects): a few of its own room, the nearest most, those behind a
    /// wall hardly, and none that comes or goes with a step.
    /// </summary>
    public class TexelLinkedGiSitesTests {
        static readonly Vector3 s_centre = new Vector3(-400f, 7f, 260f);
        // The only opening of the scenes here, whose light counts by where it is seen.
        static readonly TexelLinkedGiSites.Through[] s_doorway = { new TexelLinkedGiSites.Through { Open = 1f, Left = 1f, Right = 1f } };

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
        public void AnObjectTakesTheSitesOfItsRoomThatAreNear() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var sites = new TexelLinkedGiSites(data);
            // Its door is half open, and a hundredth of all round the object is of the light through it that is a part of its room's.
            const float open = 0.5f, ofIt = 0.01f;
            TexelLinkedGiSites.Through[] doorway = { new TexelLinkedGiSites.Through { Open = open, Kept = ofIt, Left = 1f, Right = 1f } };
            foreach (Vector3 offset in new[] { new Vector3(-1f, 1f, 0f), new Vector3(-1.5f, 0.5f, 0.5f), new Vector3(-0.06f, 1.9f, -0.9f) }) {
                var parts = new List<TexelLinkedGiSites.Part>();
                float reaches = Take(sites, 0, s_centre + offset, 0.1f, doorway, parts, out Vector4 sees, out Vector4 walls), kept = 0f, fills = 0f;
                TexelLinkedGiSites.Part[] own = parts.Where(part => part.Probe < data.ProbeCount).ToArray();
                Assert.That(own.Length, Is.InRange(1, 8), "the west room has eight sites");
                Assert.That(own.Sum(part => part.Share), Is.EqualTo(1f).Within(1e-4f), $"at {offset}");
                Assert.That(own.Select(part => data.ProbePositions[part.Probe].w), Is.All.Zero, "none of the east room");
                Assert.That(own.Select(part => part.Beyond), Is.All.Zero);
                // Each with what comes to it through the doorway: left out by as much as is asked for, and as bright as it is there, whichever way that is.
                Vector4 bright = Vector4.zero;
                foreach (TexelLinkedGiSites.Part part in own) {
                    uint entry = data.ProbeOpeningFirst[part.Probe], at = entry * TexelLinkedGiData.ProbeOpeningWords;
                    TexelLinkedGiSites.Part through = parts.Single(other => other.Probe == data.ProbeCount + entry);
                    Assert.That(through.Share, Is.EqualTo(-part.Share).Within(1e-5f), "all of it apart from the room's light");
                    float Half(uint word) => Mathf.HalfToFloat((ushort)(word & 0xFFFFu));
                    uint low = data.ProbeOpenings[at + 2], high = data.ProbeOpenings[at + 3];
                    // The probe of an even light behind it, with the door as it stands.
                    Vector4 probe = open * new Vector4(2f * Half(low), 2f * Half(low >> 16), 2f * Half(high), Half(high >> 16));
                    bright += through.Beyond * probe + probe.w * (Vector4)through.Lean;
                    kept += through.Kept * probe.w;
                    fills += part.Share * probe.w;
                    Assert.That(through.Side, Is.Zero, "the same to the left and to the right of it");
                }
                Assert.That(parts.Count, Is.EqualTo(2 * own.Length));
                Assert.That((bright - new Vector4(0f, 0f, 0f, 1f)).magnitude, Is.LessThan(2e-3f), $"of an even light behind it: {bright}");
                TexelLinkedGiSites.Part most = own.OrderByDescending(part => part.Share).First();
                float nearest = data.ProbePositions.Where(site => site.w == 0f).Min(site => ((Vector3)site - s_centre - offset).magnitude);
                Assert.That(((Vector3)data.ProbePositions[most.Probe] - s_centre - offset).magnitude, Is.EqualTo(nearest).Within(1e-3f), "the nearest counts most");
                Assert.That(reaches, Is.InRange(0.5f, 1f), "a metre apart, one is always near");
                Assert.That(kept, Is.EqualTo(open * ofIt).Within(1e-5f), "by how large the doorway is to the object, and not to them");
                Assert.That(sees.w, Is.EqualTo(fills).Within(1e-5f), "they see the doorway as far as it is open");
                Assert.That(sees.w, Is.GreaterThan(0.005f));
                Assert.That(sees.x, Is.GreaterThan(0f), "to the east");
                Assert.That(walls.w, Is.EqualTo(fills - kept).Within(1e-5f), "wall but for what is a part of the room's light");
            }
            var none = new List<TexelLinkedGiSites.Part>();
            Assert.That(Take(sites, data.RoomCount, s_centre, 0.1f, s_doorway, none, out _, out _), Is.Zero, "outdoors, where no opening leads, there are none");
            Assert.That(none, Is.Empty);
        }

        [Test]
        public void TheLightThroughAShutDoorIsLeftAsItIs() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var parts = new List<TexelLinkedGiSites.Part>();
            Take(new TexelLinkedGiSites(data), 0, s_centre + new Vector3(-1f, 1f, 0f), 0.1f, new TexelLinkedGiSites.Through[1], parts, out Vector4 sees, out Vector4 walls);
            Assert.That(parts, Is.Not.Empty);
            Assert.That(parts.All(part => part.Probe < data.ProbeCount), "only the sites' own");
            Assert.That(sees, Is.EqualTo(Vector4.zero));
            Assert.That(walls, Is.EqualTo(Vector4.zero));
        }

        // What an object at a place takes from the sites of a room, and how far their light reaches it.
        static float Take(TexelLinkedGiSites sites, int room, Vector3 point, float reach, TexelLinkedGiSites.Through[] openings, List<TexelLinkedGiSites.Part> parts, out Vector4 sees, out Vector4 walls) {
            var near = new List<TexelLinkedGiSites.Near>();
            float reaches = sites.Weigh(room, point, reach, near);
            sites.AddParts(near, openings, 1f, parts, out sees, out walls);
            return reaches;
        }

        [Test]
        public void OutdoorsSitesReachAsFarAsTheySee() {
            // Before the hut's door their light is all there is to an object. Round its corner, on its roof and farther out none reaches it, and nowhere does that end with a step.
            _scene.Hut(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var sites = new TexelLinkedGiSites(data);
            float Reaches(Vector3 at) => sites.Weigh(data.RoomCount, s_centre + at, 0.1f, new List<TexelLinkedGiSites.Near>());
            Assert.That(Reaches(new Vector3(1.2f, 1f, 0f)), Is.EqualTo(1f).Within(1e-3f), "at the door");
            Assert.That(Reaches(new Vector3(2.5f, 0.2f, 0.8f)), Is.EqualTo(1f).Within(1e-3f), "on the ground before it");
            Assert.That(Reaches(new Vector3(3.6f, 1f, 0f)), Is.EqualTo(1f).Within(1e-3f), "2.5 m from the wall");
            Assert.That(Reaches(new Vector3(5.8f, 1f, 0f)), Is.Zero, "2 m farther out");
            Assert.That(Reaches(new Vector3(0f, 1f, 1.2f)), Is.LessThan(0.1f), "round the corner");
            Assert.That(Reaches(new Vector3(0.6f, 2.4f, 0f)), Is.LessThan(0.1f), "on the roof");
            foreach ((Vector3 from, Vector3 to) in new[] { (new Vector3(1.3f, 1f, 1.3f), new Vector3(-0.5f, 1f, 1.3f)), (new Vector3(1.3f, 1f, 0f), new Vector3(1.3f, 3.5f, 0f)), (new Vector3(1.3f, 2.4f, 0f), new Vector3(-0.5f, 2.4f, 0f)) }) {
                float before = Reaches(from), largest = 0f;
                for (int step = 1; step <= Mathf.RoundToInt((to - from).magnitude / 0.02f); step++) {
                    float now = Reaches(from + (to - from).normalized * (0.02f * step));
                    largest = Mathf.Max(largest, Mathf.Abs(now - before));
                    before = now;
                }
                TestContext.WriteLine($"from {from} to {to}: by {largest:F3} within 2 cm");
                Assert.That(largest, Is.LessThan(0.15f), $"from {from} to {to}");
            }
        }

        [Test]
        public void ASiteBehindAWallHardlyCounts() {
            // One room of 4 m with a partition through its middle, from wall to wall: of the sites near the object the second nearest, 80 cm away, is behind it.
            Material grey = _scene.Material(0.5f);
            void Slab(float x, float y, float z, float w, float h, float d) => _scene.Slab(s_centre + new Vector3(x, y, z), new Vector3(w, h, d), grey);
            Slab(0f, -0.05f, 0f, 4.2f, 0.1f, 2.2f);
            Slab(0f, 2.05f, 0f, 4.2f, 0.1f, 2.2f);
            Slab(-2.05f, 1f, 0f, 0.1f, 2f, 2.2f);
            Slab(2.05f, 1f, 0f, 0.1f, 2f, 2.2f);
            Slab(0f, 1f, -1.05f, 4.2f, 2f, 0.1f);
            Slab(0f, 1f, 1.05f, 4.2f, 2f, 0.1f);
            Slab(0f, 1f, 0f, 0.1f, 2f, 2f);
            _scene.Room("Hall", s_centre + new Vector3(0f, 1f, 0f), new Vector3(4f, 2f, 2f));
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(6f, 4f, 4f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var near = new List<TexelLinkedGiSites.Near>();
            new TexelLinkedGiSites(data).Weigh(0, s_centre + new Vector3(0.3f, 0.5f, 0.5f), 0f, near);
            float behind = near.Where(site => data.ProbePositions[site.Site].x < s_centre.x).Sum(site => site.Weight);
            TestContext.WriteLine($"{near.Count} sites, {behind:P2} of its light from behind the partition");
            Assert.That(data.ProbePositions.Count(site => site.x < s_centre.x), Is.GreaterThan(0), "there are sites behind it");
            Assert.That(behind, Is.LessThan(0.01f));
        }

        [Test]
        public void NoSiteComesOrGoesWithAStep() {
            _scene.TwoRooms(s_centre, _scene.Material(0.5f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var sites = new TexelLinkedGiSites(data);
            var before = new Dictionary<uint, float>();
            float largest = 0f;
            for (float x = -2f; x <= -0.1f; x += 0.01f) {
                var parts = new List<TexelLinkedGiSites.Part>();
                Take(sites, 0, s_centre + new Vector3(x, 0.7f, 0.2f), 0.1f, s_doorway, parts, out _, out _);
                Dictionary<uint, float> now = parts.ToDictionary(part => part.Probe, part => part.Share);
                if (before.Count > 0) {
                    largest = Mathf.Max(largest, now.Keys.Union(before.Keys).Max(probe => Mathf.Abs(now.GetValueOrDefault(probe) - before.GetValueOrDefault(probe))));
                }
                before = now;
            }
            TestContext.WriteLine($"a site's share changes by at most {largest:P1} within a centimetre");
            // Half way between two rows of sites a metre apart, the four of one give way to the four of the other.
            Assert.That(largest, Is.LessThan(0.03f));
        }
    }
}
