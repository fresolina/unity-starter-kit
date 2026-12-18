using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>Check Geometry: which surfaces it warns of, and that it only looks. On rooms built in code, without tracing.</summary>
    public class TexelLinkedGiGeometryTests {
        static readonly Vector3 s_centre = new Vector3(300f, 2f, -700f);
        TestScene _scene;
        Material _grey;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
            _grey = _scene.Material(0.5f);
        }

        [TearDown]
        public void TearDown() => _scene.Dispose();

        TexelLinkedGiGeometryReport.Finding Of(GameObject go) =>
            TexelLinkedGiBaker.CheckGeometry(_scene.Volume).Findings.FirstOrDefault(f => f.Renderer.gameObject == go);

        // Two rooms along x, z from -2 to 2, with a wall of the given thickness between them, past their ends, or with a doorway in its middle.
        void Walls(float thickness, float doorway = 0f) {
            float half = (4f - doorway) / 2f;
            if (doorway > 0f) {
                _scene.Slab(s_centre + new Vector3(0f, 1f, -2f + half / 2f), new Vector3(thickness, 2f, half), _grey);
                _scene.Slab(s_centre + new Vector3(0f, 1f, 2f - half / 2f), new Vector3(thickness, 2f, half), _grey);
            } else {
                _scene.Slab(s_centre + new Vector3(0f, 1f, 0f), new Vector3(thickness, 2f, 4.4f), _grey);
            }
            float width = 2f - thickness / 2f;
            foreach (float side in new[] { -1f, 1f }) {
                _scene.Room(side < 0f ? "West" : "East", s_centre + new Vector3(side * (2f + thickness / 2f) / 2f, 1f, 0f), new Vector3(width, 2f, 4f));
            }
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(8f, 5f, 8f));
        }

        GameObject Floor(float fromX, float toX) => _scene.Slab(s_centre + new Vector3((fromX + toX) / 2f, -0.05f, 0f), new Vector3(toX - fromX, 0.1f, 4f), _grey);

        // A floor's top, 4 x 4 m in 16 x 16 texels of 25 cm, whose rows are moved along x by the given distance: 0 has the
        // edge between two rows in the middle of the wall.
        GameObject Rows(float moved) {
            GameObject go = _scene.Slab(s_centre + new Vector3(moved, 0f, 0f), Vector3.one, _grey);
            Mesh mesh = go.GetComponent<MeshFilter>().sharedMesh;
            mesh.Clear();
            mesh.vertices = new[] { new Vector3(-2f, 0f, -2f), new Vector3(-2f, 0f, 2f), new Vector3(2f, 0f, 2f), new Vector3(2f, 0f, -2f) };
            mesh.normals = Enumerable.Repeat(Vector3.up, 4).ToArray();
            mesh.uv2 = new[] { new Vector2(0f, 0f), new Vector2(0f, 1f), new Vector2(1f, 1f), new Vector2(1f, 0f) };
            mesh.triangles = new[] { 0, 1, 2, 0, 2, 3 };
            mesh.RecalculateBounds();
            return go;
        }

        [Test]
        public void AWallWhoseSidesStopShortOfTheTexelsMiddlesIsNotWarnedOf() {
            // 30 cm over the edge between two rows: 10 cm of each row's 25 shows, and the filter starts blending at 12.5.
            GameObject floor = Rows(0f);
            Walls(0.3f);
            // But for the floor's outer corners beside the wall, where the rect's border copies the texel diagonally across it.
            Vector3[] places = Of(floor)?.Places ?? new Vector3[0];
            Assert.That(places.Where(p => Mathf.Abs(p.z - s_centre.z) < 1.8f), Is.Empty);
        }

        [TestCase(0.05f, 0.1f)]
        [TestCase(0.2f, 0.06f)]
        [TestCase(0.3f, 0.1f, Description = "a row wholly under the wall, which copies a side")]
        public void AFloorUnderAThinWallIsWarnedOf(float thickness, float moved) {
            GameObject floor = Rows(moved);
            Walls(thickness);
            TexelLinkedGiGeometryReport.Finding finding = Of(floor);
            Assert.That(finding, Is.Not.Null);
            Assert.That(finding.IsWarning);
            // A row along the 4 m of wall, 16 texels long, on one side of it at least and at most both.
            Assert.That(finding.ThroughWalls, Is.InRange(12, 40));
            Assert.That(finding.Describe(), Does.Contain("own surface"));
            Assert.That(finding.Places.All(p => Mathf.Abs(p.x - s_centre.x) < 0.5f), "marked at the wall's foot");
        }

        [Test]
        public void AFloorUnderAThickWallIsNot() {
            GameObject floor = Floor(-2f, 2f);
            Walls(0.9f);
            Assert.That(Of(floor)?.ThroughWalls ?? 0, Is.Zero);
        }

        [Test]
        public void AFloorPerRoomIsNot() {
            GameObject west = Floor(-2f, -0.1f), east = Floor(0.1f, 2f);
            Walls(0.2f);
            Assert.That(Of(west)?.ThroughWalls ?? 0, Is.Zero);
            Assert.That(Of(east)?.ThroughWalls ?? 0, Is.Zero);
        }

        [Test]
        public void AFloorThroughADoorwayIsWarnedOfAtTheWallsOnly() {
            GameObject floor = Rows(0.06f);
            Walls(0.2f, doorway: 1.5f);
            _scene.Opening(s_centre, Vector3.right, new Vector2(1.5f, 2f), 0.2f);
            TexelLinkedGiGeometryReport.Finding finding = Of(floor);
            Assert.That(finding.ThroughWalls, Is.GreaterThan(6));
            Assert.That(finding.Places.All(p => Mathf.Abs(p.z - s_centre.z) > 0.5f), "none in the doorway, where light does pass");
        }

        [Test]
        public void FacesOfTwoRoomsTooCloseInTheUvsAreWarnedOf() {
            Floor(-2f, -0.1f);
            Floor(0.1f, 2f);
            Walls(0.2f);
            // Two panels, one in each room, in one mesh: their charts touch, or stand apart.
            GameObject Panels(float gap) {
                GameObject go = _scene.Slab(s_centre + new Vector3(0f, 0.5f, 0f), Vector3.one, _grey);
                float v = 0.5f - gap / 2f;
                Mesh mesh = go.GetComponent<MeshFilter>().sharedMesh;
                mesh.Clear();
                mesh.vertices = new[] {
                    new Vector3(-1.5f, 0.2f, -1f), new Vector3(-1.5f, 0.2f, 1f), new Vector3(-0.5f, 0.2f, 1f), new Vector3(-0.5f, 0.2f, -1f),
                    new Vector3(0.5f, 0.2f, -1f), new Vector3(0.5f, 0.2f, 1f), new Vector3(1.5f, 0.2f, 1f), new Vector3(1.5f, 0.2f, -1f),
                };
                mesh.normals = Enumerable.Repeat(Vector3.up, 8).ToArray();
                mesh.uv2 = new[] {
                    new Vector2(0f, 0f), new Vector2(1f, 0f), new Vector2(1f, v), new Vector2(0f, v),
                    new Vector2(0f, 1f - v), new Vector2(1f, 1f - v), new Vector2(1f, 1f), new Vector2(0f, 1f),
                };
                mesh.triangles = new[] { 0, 1, 2, 0, 2, 3, 4, 5, 6, 4, 6, 7 };
                mesh.RecalculateBounds();
                return go;
            }
            GameObject touching = Panels(0f);
            TexelLinkedGiGeometryReport.Finding finding = Of(touching);
            Assert.That(finding.FromCharts, Is.GreaterThan(6));
            Assert.That(finding.Describe(), Does.Contain("UV charts"));
            Object.DestroyImmediate(touching);
            Assert.That(Of(Panels(0.5f))?.FromCharts ?? 0, Is.Zero);
        }

        [Test]
        public void GroundRunningIntoARoomIsWarnedOfForItsTexels() {
            GameObject ground = _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(12f, 0.1f, 12f), _grey);
            _scene.Room("Hut", s_centre + new Vector3(0f, 1f, 0f), new Vector3(2f, 2f, 2f));
            _scene.MakeVolume(s_centre, new Vector3(16f, 6f, 16f));
            TexelLinkedGiGeometryReport.Finding finding = Of(ground);
            // Top and bottom, 288 m2 less the 4 in the hut, at 16 texels a square metre; 1 m texels take a sixteenth.
            Assert.That(finding.Wasted, Is.InRange(3000, 5500));
            Assert.That(finding.Describe(), Does.Contain("would save"));
        }

        [Test]
        public void FurnitureInOneRoomIsNotedNotWarnedOf() {
            GameObject floor = Floor(-2f, 2f);
            _scene.Room("Room", s_centre + new Vector3(0f, 1f, 0f), new Vector3(4f, 2f, 4f));
            for (int i = 0; i < 5; i++) {
                _scene.Slab(s_centre + new Vector3(-1.5f + i * 0.71f, 0.4f, 0f), new Vector3(0.03f, 0.8f, 2f), _grey);
            }
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(8f, 5f, 8f));
            TexelLinkedGiGeometryReport report = TexelLinkedGiBaker.CheckGeometry(_scene.Volume);
            Assert.That(report.Findings.Single(f => f.Renderer.gameObject == floor).Split, Is.GreaterThan(0));
            Assert.That(report.Warnings, Is.Empty);
            Assert.That(report.Summary(), Is.Null);
        }

        [Test]
        public void SomethingStandingInOneRoomIsNotWarnedOf() {
            // Its underside, flush with the floor, lies just below the room's box and so outdoors, and its faces share a small UV space.
            Floor(-2f, -0.1f);
            Walls(0.2f);
            GameObject box = _scene.Slab(s_centre + new Vector3(-1f, 0.49f, 0f), new Vector3(1f, 1.02f, 1f), _grey);
            Assert.That(Of(box)?.IsWarning ?? false, Is.False);
        }

        [Test]
        public void ABakeFindsTheSameAndTheCheckChangesNothing() {
            GameObject floor = Rows(0.06f);
            Walls(0.2f);
            string before = EditorJsonUtility.ToJson(_scene.Volume) + EditorJsonUtility.ToJson(floor.GetComponent<MeshRenderer>());
            Mesh mesh = floor.GetComponent<MeshFilter>().sharedMesh;
            TexelLinkedGiGeometryReport check = TexelLinkedGiBaker.CheckGeometry(_scene.Volume);
            Assert.That(EditorJsonUtility.ToJson(_scene.Volume) + EditorJsonUtility.ToJson(floor.GetComponent<MeshRenderer>()), Is.EqualTo(before));
            Assert.That(floor.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
            TexelLinkedGiGeometryReport bake = TexelLinkedGiBaker.Compute(_scene.Volume).Geometry;
            Assert.That(bake.Findings.Select(f => (f.Renderer, f.ThroughWalls, f.FromCharts, f.Wasted, f.Split)),
                Is.EqualTo(check.Findings.Select(f => (f.Renderer, f.ThroughWalls, f.FromCharts, f.Wasted, f.Split))));
            Assert.That(check.Summary(), Does.Contain("Check Geometry"));
        }
    }
}
