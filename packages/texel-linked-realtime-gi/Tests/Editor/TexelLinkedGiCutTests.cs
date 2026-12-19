using System.Collections.Generic;
using System.Linq;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>Cut At Rooms: where it cuts, that the surface stays what it was, and that it can be taken back.</summary>
    public class TexelLinkedGiCutTests {
        static readonly Vector3 s_centre = new Vector3(-400f, 3f, 900f);
        // The ground the house stands on, along x and z.
        const float Length = 18f, Width = 14f;
        TestScene _scene;
        Material _grey;

        [SetUp]
        public void SetUp() {
            _scene = new TestScene();
            _grey = _scene.Material(0.5f);
        }

        [TearDown]
        public void TearDown() => _scene.Dispose();

        // Two rooms, west and east of a wall 20 cm thick with a doorway 1 m wide, standing on ground that runs on outdoors.
        MeshRenderer House() {
            MeshRenderer floor = _scene.Slab(s_centre + new Vector3(0f, -0.05f, 0f), new Vector3(Length, 0.1f, Width), _grey).GetComponent<MeshRenderer>();
            _scene.Slab(s_centre + new Vector3(0f, 1f, -1.25f), new Vector3(0.2f, 2f, 1.5f), _grey);
            _scene.Slab(s_centre + new Vector3(0f, 1f, 1.25f), new Vector3(0.2f, 2f, 1.5f), _grey);
            foreach (float side in new[] { -1f, 1f }) {
                _scene.Slab(s_centre + new Vector3(side * 3.2f, 1f, 0f), new Vector3(0.2f, 2f, 4.4f), _grey);
                _scene.Slab(s_centre + new Vector3(0f, 1f, side * 2.1f), new Vector3(6.6f, 2f, 0.2f), _grey);
                _scene.Room(side < 0f ? "West" : "East", s_centre + new Vector3(side * 1.6f, 1f, 0f), new Vector3(3f, 2f, 4f));
            }
            _scene.Opening(s_centre, Vector3.right, new Vector2(1f, 2f), 0.2f);
            _scene.MakeVolume(s_centre + new Vector3(0f, 1f, 0f), new Vector3(Length + 2f, 5f, Width + 2f));
            return floor;
        }

        static MeshRenderer[] Pieces(MeshRenderer original) =>
            original.GetComponentInChildren<TexelLinkedGiCut>().GetComponentsInChildren<MeshRenderer>();

        static MeshRenderer Piece(MeshRenderer original, string name) => Pieces(original).Single(p => p.name == name);

        // A renderer's triangles in the world, relative to the centre.
        static List<Vector3[]> Triangles(MeshRenderer renderer) {
            Mesh mesh = renderer.GetComponent<MeshFilter>().sharedMesh;
            Matrix4x4 toCentre = Matrix4x4.Translate(-s_centre) * renderer.transform.localToWorldMatrix;
            Vector3[] vertices = mesh.vertices.Select(toCentre.MultiplyPoint3x4).ToArray();
            int[] t = mesh.triangles;
            return Enumerable.Range(0, t.Length / 3).Select(i => new[] { vertices[t[i * 3]], vertices[t[i * 3 + 1]], vertices[t[i * 3 + 2]] }).ToList();
        }

        static Vector3 Cross(Vector3[] t) => Vector3.Cross(t[1] - t[0], t[2] - t[0]) / 2f;

        static float Area(MeshRenderer renderer) => Triangles(renderer).Sum(t => Cross(t).magnitude);

        static Dictionary<Vector3Int, float> AreaByDirection(IEnumerable<Vector3[]> triangles) =>
            triangles.GroupBy(t => Vector3Int.RoundToInt(Cross(t).normalized * 10f)).ToDictionary(g => g.Key, g => g.Sum(t => Cross(t).magnitude));

        static void CheckSameSurface(MeshRenderer original) {
            Dictionary<Vector3Int, float> before = AreaByDirection(Triangles(original));
            List<Vector3[]> pieces = Pieces(original).SelectMany(Triangles).ToList();
            Dictionary<Vector3Int, float> after = AreaByDirection(pieces);
            Assert.That(after.Keys, Is.EquivalentTo(before.Keys));
            foreach (Vector3Int direction in before.Keys) {
                Assert.That(after[direction], Is.EqualTo(before[direction]).Within(0.1f).Percent, $"facing {direction}");
            }
            // No corner in the middle of another triangle's edge.
            Vector3[] corners = pieces.SelectMany(t => t).Distinct().ToArray();
            foreach (Vector3[] t in pieces) {
                for (int e = 0; e < 3; e++) {
                    Vector3 a = t[e], edge = t[(e + 1) % 3] - a;
                    foreach (Vector3 corner in corners) {
                        float along = Vector3.Dot(corner - a, edge.normalized);
                        bool within = along > 0.002f && along < edge.magnitude - 0.002f;
                        Assert.That(within && (corner - a - edge.normalized * along).magnitude < 0.0005f, Is.False, $"{corner} on the edge from {a} along {edge}");
                    }
                }
            }
        }

        [Test]
        public void ACutFloorLeaksNothingAndSavesItsOutdoorTexels() {
            MeshRenderer floor = House();
            TexelLinkedGiGeometryReport before = TexelLinkedGiBaker.CheckGeometry(_scene.Volume);
            Assert.That(before.Findings.Single(f => f.Renderer == floor).ThroughWalls, Is.GreaterThan(10));
            Assert.That(TexelLinkedGiCutter.Cut(new[] { floor }), Does.Contain("cut into 3"));
            Assert.That(Pieces(floor).Select(p => p.name), Is.EquivalentTo(new[] { "West", "East", "Outside" }));
            Assert.That(floor.enabled, Is.False);
            TexelLinkedGiGeometryReport after = TexelLinkedGiBaker.CheckGeometry(_scene.Volume);
            Assert.That(after.Findings.Where(f => Pieces(floor).Contains(f.Renderer) && f.IsWarning).Select(f => f.Renderer.name + ": " + f.Describe()), Is.Empty);
            Assert.That(after.Texels, Is.LessThan(before.Texels - 6000));
        }

        [Test]
        public void AWallsOutsideKeepsItsTexelSize() {
            House();
            // The east wall, 20 cm thick: its ends and top are narrower than the exterior's texels.
            MeshRenderer wall = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)
                .Single(r => Mathf.Abs(r.bounds.center.x - s_centre.x - 3.2f) < 0.01f && r.bounds.size.z > 4f);
            int Texels(MeshRenderer of) {
                TexelLinkedGiBaker.Result result = TexelLinkedGiBaker.Compute(_scene.Volume, rays: 16);
                return Enumerable.Range(0, result.Data.TexelCount).Count(t => of.bounds.Contains((Vector3)result.Data.TexelPositions[t])
                    && result.Data.TexelNormals[t].x > 0.9f);
            }
            int before = Texels(wall);
            TexelLinkedGiCutter.Cut(new[] { wall });
            Assert.That(Pieces(wall).Select(p => p.name), Is.EquivalentTo(new[] { "East", "Outside" }));
            // Its outer face, 4.4 x 2 m.
            Assert.That(before, Is.GreaterThan(100));
            Assert.That(Texels(Piece(wall, "Outside")), Is.EqualTo(before).Within(25).Percent);
        }

        [Test]
        public void TheCutKeepsTheSurface() {
            MeshRenderer floor = House();
            TexelLinkedGiCutter.Cut(new[] { floor });
            CheckSameSurface(floor);
        }

        [Test]
        public void ThePiecesHaveFewAndWellShapedTriangles() {
            MeshRenderer floor = House();
            TexelLinkedGiCutter.Cut(new[] { floor });
            // A room's floor: a rectangle with its half of the doorway, 8 corners, so 6 triangles at the least.
            Assert.That(Triangles(Piece(floor, "West")).Count, Is.LessThanOrEqualTo(8));
            Assert.That(Triangles(Piece(floor, "East")).Count, Is.LessThanOrEqualTo(8));
            // The rest: the top round both rooms, whose doorway touches, the underside and four sides.
            Assert.That(Triangles(Piece(floor, "Outside")).Count, Is.LessThanOrEqualTo(40));
            // None thinner than the surface itself makes them: its sides are 10 cm by 18 m, 0.3 degrees.
            foreach (Vector3[] t in Pieces(floor).SelectMany(Triangles)) {
                float thinnest = Enumerable.Range(0, 3).Min(i => Vector3.Angle(t[(i + 1) % 3] - t[i], t[(i + 2) % 3] - t[i]));
                Assert.That(thinnest, Is.GreaterThan(0.25f), string.Join(" ", t));
            }
        }

        [Test]
        public void ARoundedLogThroughAWallKeepsItsSurface() {
            House();
            // A log along x through both rooms and out on both sides, of 24 sides with smooth normals.
            GameObject log = _scene.Slab(s_centre + new Vector3(0f, 1.2f, 0.9f), Vector3.one, _grey);
            Mesh mesh = log.GetComponent<MeshFilter>().sharedMesh;
            const int Sides = 24;
            var vertices = new List<Vector3>();
            var normals = new List<Vector3>();
            var uvs = new List<Vector2>();
            var triangles = new List<int>();
            for (int i = 0; i <= Sides; i++) {
                float angle = i * 2f * Mathf.PI / Sides;
                var normal = new Vector3(0f, Mathf.Cos(angle), Mathf.Sin(angle));
                foreach (float x in new[] { -4f, 4f }) {
                    vertices.Add(normal * 0.2f + Vector3.right * x);
                    normals.Add(normal);
                    uvs.Add(new Vector2(x, i));
                }
                if (i < Sides) {
                    triangles.AddRange(new[] { i * 2, i * 2 + 2, i * 2 + 1, i * 2 + 1, i * 2 + 2, i * 2 + 3 });
                }
            }
            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetNormals(normals);
            mesh.SetUVs(0, uvs);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            var renderer = log.GetComponent<MeshRenderer>();
            Assert.That(TexelLinkedGiCutter.Cut(new[] { renderer }), Does.Contain("cut into 3"));
            CheckSameSurface(renderer);
            foreach (MeshRenderer piece in Pieces(renderer)) {
                Mesh cut = piece.GetComponent<MeshFilter>().sharedMesh;
                Vector3[] at = cut.vertices, facing = cut.normals;
                Vector2[] uv = cut.uv;
                for (int i = 0; i < at.Length; i++) {
                    Assert.That(uv[i].x, Is.EqualTo(at[i].x).Within(0.001f));
                    Assert.That(Vector3.Angle(facing[i], new Vector3(0f, at[i].y, at[i].z)), Is.LessThan(1f), "still smooth");
                }
            }
        }

        [Test]
        public void TheCutFollowsTheWallsAndEndsAtTheOpeningsPlane() {
            MeshRenderer floor = House();
            TexelLinkedGiCutter.Cut(new[] { floor });
            // To the wall's side at x = -0.1, and in the doorway on to its plane at 0.
            Assert.That(Area(Piece(floor, "West")), Is.EqualTo(3f * 4f + 0.1f * 1f).Within(0.01f));
            List<Vector3[]> west = Triangles(Piece(floor, "West"));
            Vector3[] corners = west.SelectMany(t => t).ToArray();
            Assert.That(corners.Max(p => p.x), Is.EqualTo(0f).Within(0.001f));
            Assert.That(corners.Where(p => Mathf.Abs(p.z) > 0.51f).Max(p => p.x), Is.EqualTo(-0.1f).Within(0.001f));
            Assert.That(west.All(t => Cross(t).normalized.y > 0.999f), "the floor's top only");
        }

        [Test]
        public void ATurnedStretchedAndMirroredFloorIsCutAtTheWalls() {
            MeshRenderer floor = House();
            // The same slab as a unit cube, mirrored, stretched and turned a quarter: a point (x, y, z) of the cube is at (Length z, 0.1 y, Width x).
            Mesh slab = floor.GetComponent<MeshFilter>().sharedMesh;
            slab.SetVertices(slab.vertices.Select(v => new Vector3(v.z / Width, v.y / 0.1f, v.x / Length)).ToArray());
            slab.SetNormals(slab.normals.Select(n => new Vector3(n.z, n.y, n.x)).ToArray());
            // Unity turns a mirrored object's triangles round again.
            slab.triangles = slab.triangles.Reverse().ToArray();
            slab.RecalculateBounds();
            floor.transform.rotation = Quaternion.Euler(0f, 90f, 0f);
            floor.transform.localScale = new Vector3(-Width, 0.1f, Length);
            TexelLinkedGiCutter.Cut(new[] { floor });
            Assert.That(Area(Piece(floor, "West")), Is.EqualTo(12.1f).Within(0.02f));
            Bounds east = Piece(floor, "East").bounds;
            Assert.That(east.max.x - s_centre.x, Is.EqualTo(3.1f).Within(0.001f));
            Assert.That(east.size.y, Is.LessThan(0.001f), "the floor's top only");
            Assert.That(east.center.y - s_centre.y, Is.EqualTo(0f).Within(0.001f), "the top, not the underside");
            CheckSameSurface(floor);
        }

        [Test]
        public void WhatTheVerticesHoldIsCarriedOver() {
            MeshRenderer floor = House();
            Mesh mesh = floor.GetComponent<MeshFilter>().sharedMesh;
            // UV0 and colour by place, so that each new corner's can be told.
            mesh.uv = mesh.vertices.Select(v => new Vector2(v.x * 0.5f, v.z * 0.25f)).ToArray();
            mesh.colors = mesh.vertices.Select(v => new Color(v.x / Length + 0.5f, 0f, 1f)).ToArray();
            TexelLinkedGiCutter.Cut(new[] { floor });
            foreach (MeshRenderer piece in Pieces(floor)) {
                Mesh cut = piece.GetComponent<MeshFilter>().sharedMesh;
                Vector3[] at = cut.vertices;
                Vector2[] uvs = cut.uv;
                Color[] colours = cut.colors;
                for (int i = 0; i < at.Length; i++) {
                    Assert.That((uvs[i] - new Vector2(at[i].x * 0.5f, at[i].z * 0.25f)).magnitude, Is.LessThan(0.001f));
                    Assert.That(colours[i].r, Is.EqualTo(at[i].x / Length + 0.5f).Within(0.01f));
                }
                Assert.That(cut.normals.All(n => Mathf.Abs(n.magnitude - 1f) < 0.001f));
                Assert.That(cut.uv2.Length, Is.EqualTo(at.Length));
                Assert.That(piece.sharedMaterial, Is.SameAs(_grey));
                Assert.That(GameObjectUtility.AnyStaticEditorFlagsSet(piece.gameObject, StaticEditorFlags.ContributeGI));
            }
        }

        [Test]
        public void RestoreAndUndoLeaveTheSurfaceAsItWas() {
            MeshRenderer floor = House();
            Mesh mesh = floor.GetComponent<MeshFilter>().sharedMesh;
            void CheckWhole() {
                Assert.That(floor.enabled);
                Assert.That(floor.transform.childCount, Is.Zero);
                Assert.That(floor.GetComponent<MeshFilter>().sharedMesh, Is.SameAs(mesh));
            }
            TexelLinkedGiCutter.Cut(new[] { floor });
            Undo.PerformUndo();
            CheckWhole();
            Undo.PerformRedo();
            Assert.That(floor.enabled, Is.False);
            Assert.That(Pieces(floor).All(p => p.GetComponent<MeshFilter>().sharedMesh != null), "redo brings the meshes back");
            TexelLinkedGiCutter.Restore(floor.GetComponentInChildren<TexelLinkedGiCut>());
            CheckWhole();
            Undo.PerformUndo();
            Assert.That(Pieces(floor).Length, Is.EqualTo(3));
            Assert.That(floor.enabled, Is.False);
        }

        [Test]
        public void CuttingAgainFollowsAMovedWallAndKeepsThePiecesMaterials() {
            MeshRenderer floor = House();
            TexelLinkedGiCutter.Cut(new[] { floor });
            Material tiles = _scene.Material(0.8f);
            Piece(floor, "East").sharedMaterial = tiles;
            Object.FindObjectsByType<TexelLinkedGiRoom>(FindObjectsInactive.Exclude).Single(r => r.name == "East")
                .SetBox(Vector3.zero, new Vector3(3f, 2f, 3f));
            // Asked for on a piece: the whole surface is cut anew.
            TexelLinkedGiCutter.Cut(new[] { Piece(floor, "East") });
            Assert.That(floor.GetComponentsInChildren<TexelLinkedGiCut>().Length, Is.EqualTo(1));
            Assert.That(Area(Piece(floor, "East")), Is.EqualTo(9.1f).Within(0.01f));
            Assert.That(Piece(floor, "East").sharedMaterial, Is.SameAs(tiles));
            Assert.That(Piece(floor, "West").sharedMaterial, Is.SameAs(_grey));
        }

        [Test]
        public void WhatCannotOrNeedNotBeCutIsLeftAlone() {
            MeshRenderer floor = House();
            MeshRenderer crate = _scene.Slab(s_centre + new Vector3(-1.5f, 0.3f, 0f), new Vector3(0.5f, 0.5f, 0.5f), _grey).GetComponent<MeshRenderer>();
            Assert.That(TexelLinkedGiCutter.Cut(new[] { crate }), Does.Contain("all of it belongs to one room"));
            GameObjectUtility.SetStaticEditorFlags(floor.gameObject, 0);
            Assert.That(TexelLinkedGiCutter.Cut(new[] { floor }), Does.Contain("does not contribute"));
            GameObjectUtility.SetStaticEditorFlags(floor.gameObject, StaticEditorFlags.ContributeGI);
            _grey.hideFlags = HideFlags.DontSave;
            Assert.That(TexelLinkedGiCutter.Cut(new[] { floor }), Does.Contain("not saved with the scene"));
            Assert.That(floor.enabled);
            Assert.That(floor.transform.childCount + crate.transform.childCount, Is.Zero);
        }
    }
}
