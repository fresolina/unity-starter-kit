using System;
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
        // The rooms before and behind the only opening of most scenes here.
        static readonly Vector2Int[] s_rooms = { new Vector2Int(0, 1) };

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
            var doorway = new TexelLinkedGiDoorway(_scene.TwoRooms(s_centre, _scene.Material(0.5f)));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var sites = new TexelLinkedGiSites(data);
            foreach (Vector3 offset in new[] { new Vector3(-1f, 1f, 0f), new Vector3(-1.5f, 0.5f, 0.5f), new Vector3(-0.06f, 1.9f, -0.9f) }) {
                List<TexelLinkedGiSites.Near> near = Near(sites, 0, offset, out float reaches);
                List<TexelLinkedGiSites.Sight> sights = Sights(sites, 0, near, new[] { doorway }, s_rooms, offset, 0f, out List<TexelLinkedGiSites.Seen> seen);
                Assert.That(seen[0].Told, Is.EqualTo(1f).Within(1e-5f), "all that tells of the doorway");
                // The door is half open, and three tenths of the light through it are a part of the room's.
                const float open = 0.5f;
                Vector4 kept = 0.3f * Probe(seen[0].View.Towards, seen[0].View.Share), added = Vector4.zero, bright = Vector4.zero;
                var parts = new List<TexelLinkedGiSites.Part>();
                bool told = sites.AddParts(near, sights, new[] { new TexelLinkedGiSites.Through { Open = open, Kept = kept, Told = seen[0].Told, Left = 1f, Right = 1f } }, 1f, parts,
                    out Vector4 sees, out Vector4 walls);
                Assert.That(told);
                TexelLinkedGiSites.Part[] own = parts.Where(part => part.Probe < data.ProbeCount).ToArray();
                Assert.That(own.Length, Is.InRange(1, 8), "the west room has eight sites");
                Assert.That(own.Sum(part => part.Share), Is.EqualTo(1f).Within(1e-4f), $"at {offset}");
                float fills = 0f;
                foreach (TexelLinkedGiSites.Part part in own) {
                    uint entry = data.ProbeOpeningFirst[part.Probe];
                    TexelLinkedGiSites.Part through = parts.Single(other => other.Probe == data.ProbeCount + entry);
                    Assert.That(through.Share, Is.EqualTo(-part.Share).Within(1e-5f), "all of it apart from the room's light");
                    // The probe of an even light beyond it, with the door as it stands.
                    Vector4 view = View(data, entry), probe = open * Probe(view, view.w);
                    bright += through.Beyond * probe + probe.w * (Vector4)through.Lean;
                    added += probe.w * through.Kept;
                    fills += part.Share * probe.w;
                    Assert.That(through.Side, Is.Zero, "the same to the left and to the right of it");
                }
                Assert.That(parts.Count, Is.EqualTo(2 * own.Length));
                Assert.That((bright - new Vector4(0f, 0f, 0f, 1f)).magnitude, Is.LessThan(2e-3f), $"of an even light behind it: {bright}");
                Assert.That((added - open * kept).magnitude, Is.LessThan(1e-4f), $"as large as the doorway is to the object, and not to them: {added}");
                TexelLinkedGiSites.Part most = own.OrderByDescending(part => part.Share).First();
                float nearest = data.ProbePositions.Where(site => site.w == 0f).Min(site => ((Vector3)site - s_centre - offset).magnitude);
                Assert.That(((Vector3)data.ProbePositions[most.Probe] - s_centre - offset).magnitude, Is.EqualTo(nearest).Within(1e-3f), "the nearest counts most");
                Assert.That(reaches, Is.InRange(0.5f, 1f), "a metre apart, one is always near");
                Assert.That(sees.w, Is.EqualTo(fills).Within(1e-5f), "they see the doorway as far as it is open");
                Assert.That(sees.w, Is.GreaterThan(0.005f));
                Assert.That(sees.x, Is.GreaterThan(0f), "to the east");
                Assert.That(walls.w, Is.EqualTo(fills - open * kept.w).Within(1e-5f), "wall but for what is a part of the room's light");
            }
            Assert.That(Near(sites, data.RoomCount, Vector3.zero, out float none), Is.Empty, "outdoors, where no opening leads");
            Assert.That(none, Is.Zero);
        }

        [Test]
        public void WhereANearSiteStandsBehindAnOpeningTheOneThatSeesMostOfItTells() {
            // Outdoors round the corner between a hut's door and its window. The sites before the window cannot see the door.
            _scene.Hut(s_centre, _scene.Material(0.5f), window: true);
            TexelLinkedGiBaker.Result bake = TexelLinkedGiBaker.Compute(_scene.Volume);
            TexelLinkedGiData data = bake.Data;
            var sites = new TexelLinkedGiSites(data);
            TexelLinkedGiDoorway[] doorways = bake.Layout.Openings.Select(opening => new TexelLinkedGiDoorway(opening)).ToArray();
            Vector2Int[] rooms = bake.Layout.Portals.Select(portal => new Vector2Int(portal.Front, portal.Back)).ToArray();
            int door = Array.FindIndex(bake.Layout.Openings, opening => opening.IsDoor), others = 0;
            for (float x = 1.1f; x <= 1.9f; x += 0.1f) {
                var offset = new Vector3(x, 1f, 1.7f);
                List<TexelLinkedGiSites.Near> near = Near(sites, data.RoomCount, offset, out _);
                List<TexelLinkedGiSites.Sight> sights = Sights(sites, data.RoomCount, near, doorways, rooms, offset, 0f, out List<TexelLinkedGiSites.Seen> seen);
                TexelLinkedGiSites.Sight[] ofDoor = sights.Where(sight => sight.Opening == door && sight.Tells > 0f).ToArray();
                Assert.That(ofDoor.Sum(sight => sight.Tells * View(data, sight.Entry).w), Is.EqualTo(1f).Within(1e-3f), $"at {x}: as much is told of how bright it is beyond it as anywhere");
                Assert.That(seen.Single(one => one.Opening == door).Told, Is.EqualTo(1f).Within(1e-3f));
                foreach (TexelLinkedGiSites.Sight other in ofDoor.Where(sight => sight.Removed == 0f)) {
                    others++;
                    Assert.That(View(data, other.Entry).w, Is.EqualTo(sights.Where(sight => sight.Opening == door).Max(sight => View(data, sight.Entry).w)).Within(1e-4f), "the one that sees most of it");
                }
            }
            Assert.That(others, Is.GreaterThan(3), "for most of the way");
        }

        [Test]
        public void TheLightThroughAnOpeningThatLeadsNowhereIsLeftAsItIs() {
            // As through one between two parts of the same room.
            var doorway = new TexelLinkedGiDoorway(_scene.TwoRooms(s_centre, _scene.Material(0.5f)));
            var sites = new TexelLinkedGiSites(TexelLinkedGiBaker.Compute(_scene.Volume).Data);
            List<TexelLinkedGiSites.Near> near = Near(sites, 0, new Vector3(-1f, 1f, 0f), out _);
            var sights = new List<TexelLinkedGiSites.Sight>();
            Assert.That(sites.AddSights(0, near, 0UL, sites.Unlisted(new[] { doorway }, new[] { Vector2Int.zero }), 1, 0f, new List<TexelLinkedGiSites.Seen>(), sights), Is.Zero);
            Assert.That(sights, Is.Empty);
        }

        [Test]
        public void OfAnOpeningThatASiteSeesTooLittleOfTheRestIsTold() {
            // Far down a hall with a small window, some sites do not list it, as it fills too little of their view. They have the light of what they see of it in their own probes.
            Material grey = _scene.Material(0.5f);
            void Slab(float x, float y, float z, float w, float h, float d) => _scene.Slab(s_centre + new Vector3(x, y, z), new Vector3(w, h, d), grey);
            Slab(0f, -0.05f, 0f, 4.2f, 0.1f, 2.2f);
            Slab(2.05f, 1f, 0f, 0.1f, 2f, 2.2f);
            _scene.Room("Hall", s_centre + new Vector3(0f, 1f, 0f), new Vector3(4f, 2f, 2f));
            var window = new TexelLinkedGiDoorway(_scene.Opening(s_centre + new Vector3(-2.05f, 0.8f, 0f), Vector3.left, new Vector2(0.4f, 0.4f), 0.1f));
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(6f, 4f, 4f));
            TexelLinkedGiData data = TexelLinkedGiBaker.Compute(_scene.Volume).Data;
            var sites = new TexelLinkedGiSites(data);
            var offset = new Vector3(1.5f, 1f, 0f);
            List<TexelLinkedGiSites.Near> near = Near(sites, 0, offset, out _);
            float[] unlisted = sites.Unlisted(new[] { window }, s_rooms);
            const float ray = 1f / 2048f;
            foreach (TexelLinkedGiSites.Near site in near) {
                float share = new TexelLinkedGiOpeningView(data.ProbePositions[site.Site], window, true).Share;
                TestContext.WriteLine($"{site.Weight:P1} at {data.ProbePositions[site.Site] - (Vector4)s_centre}: {share / ray:F1} rays through the window, found {unlisted[site.Site] / ray:F1}");
                Assert.That(unlisted[site.Site], share * 4f > TexelLinkedGiOpeningView.Least ? (NUnit.Framework.Constraints.IResolveConstraint)Is.Zero
                    : Is.InRange(0.99f * ray, share + 2.5f * ray).Or.EqualTo(TexelLinkedGiOpeningView.Least), $"site {site.Site}");
            }
            Assert.That(near.Where(site => unlisted[site.Site] == 0f).Sum(site => site.Weight), Is.LessThan(0.5f), "most of them do not list it");
            // To the object it may be large: then hardly any of its light is in the sites' probes.
            foreach (float larger in new[] { 1f, 10f }) {
                var view = larger * new TexelLinkedGiOpeningView(s_centre + offset, window, true);
                foreach (float openSky in new[] { 0f, 0.6f, 1f }) {
                    var seen = new List<TexelLinkedGiSites.Seen> { new TexelLinkedGiSites.Seen { View = view, Counts = 1f } };
                    var sights = new List<TexelLinkedGiSites.Sight>();
                    sites.AddSights(0, near, 1UL, unlisted, 1, openSky, seen, sights);
                    float held = near.Sum(site => site.Weight * Mathf.Min(unlisted[site.Site] / view.Share, 1f));
                    Assert.That(seen[0].Held, Is.EqualTo((1f - openSky) * held).Within(1e-3f), $"{larger} times as large, {openSky:P0} of the open sky's light");
                    Assert.That(seen[0].Told, Is.EqualTo(1f - seen[0].Held).Within(1e-3f));
                    Assert.That(sights.Sum(sight => sight.Tells * View(data, sight.Entry).w), Is.EqualTo(seen[0].Told).Within(1e-3f));
                }
            }
        }

        static List<TexelLinkedGiSites.Near> Near(TexelLinkedGiSites sites, int room, Vector3 offset, out float reaches) {
            var near = new List<TexelLinkedGiSites.Near>();
            reaches = sites.Weigh(room, s_centre + offset, 0.1f, near);
            return near;
        }

        // What the sites near an object see through the openings of their room, each of which the object stands before counting wholly.
        static List<TexelLinkedGiSites.Sight> Sights(TexelLinkedGiSites sites, int room, List<TexelLinkedGiSites.Near> near, TexelLinkedGiDoorway[] doorways, Vector2Int[] rooms, Vector3 offset,
            float openSky, out List<TexelLinkedGiSites.Seen> seen) {
            seen = new List<TexelLinkedGiSites.Seen>();
            ulong leads = 0UL;
            for (int i = 0; i < doorways.Length; i++) {
                bool inFront = rooms[i].x == room;
                leads |= inFront || rooms[i].y == room ? 1UL << i : 0UL;
                if ((inFront || rooms[i].y == room) && doorways[i].IsOnSide(s_centre + offset, inFront)) {
                    seen.Add(new TexelLinkedGiSites.Seen { Opening = i, View = new TexelLinkedGiOpeningView(s_centre + offset, doorways[i], inFront), Counts = 1f });
                }
            }
            var sights = new List<TexelLinkedGiSites.Sight>();
            sites.AddSights(room, near, leads, sites.Unlisted(doorways, rooms), doorways.Length, openSky, seen, sights);
            return sights;
        }

        // How a site sees an opening, as the bake has it: the directions it lies in added up over all round (xyz), and its share of that (w).
        static Vector4 View(TexelLinkedGiData data, uint entry) {
            float Half(uint word) => Mathf.HalfToFloat((ushort)(word & 0xFFFFu));
            uint low = data.ProbeOpenings[entry * TexelLinkedGiData.ProbeOpeningWords + 2], high = data.ProbeOpenings[entry * TexelLinkedGiData.ProbeOpeningWords + 3];
            return new Vector4(Half(low), Half(low >> 16), Half(high), Half(high >> 16));
        }

        // The probe of an even light from there, as bright as 1.
        static Vector4 Probe(Vector3 towards, float share) => new Vector4(2f * towards.x, 2f * towards.y, 2f * towards.z, share);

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
            var before = new Dictionary<int, float>();
            float largest = 0f;
            for (float x = -2f; x <= -0.1f; x += 0.01f) {
                Dictionary<int, float> now = Near(sites, 0, new Vector3(x, 0.7f, 0.2f), out _).ToDictionary(site => site.Site, site => site.Weight);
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
