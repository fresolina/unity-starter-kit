using System.Collections.Generic;
using Acurati.TexelLinkedGi.Editor;
using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>The bake's ray hierarchy: the nearest hit, its side, and misses.</summary>
    public class TriangleBvhTests {
        // Two 2 x 2 m quads facing -z (clockwise seen from -z), at z = 1 and z = 2, and a hundred small ones off to the
        // side so the hierarchy has inner nodes.
        static TriangleBvh Build() {
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            void Quad(Vector3 centre, float half) {
                int i = vertices.Count;
                vertices.Add(centre + new Vector3(-half, -half, 0f));
                vertices.Add(centre + new Vector3(-half, half, 0f));
                vertices.Add(centre + new Vector3(half, half, 0f));
                vertices.Add(centre + new Vector3(half, -half, 0f));
                indices.AddRange(new[] { i, i + 1, i + 2, i, i + 2, i + 3 });
            }
            Quad(new Vector3(0f, 0f, 1f), 1f);
            Quad(new Vector3(0f, 0f, 2f), 1f);
            for (int k = 0; k < 100; k++) {
                Quad(new Vector3(10f + k % 10, k / 10, 5f), 0.2f);
            }
            return new TriangleBvh(vertices, indices);
        }

        [Test]
        public void ARayHitsTheNearestTriangleFromItsFront() {
            TriangleBvh bvh = Build();
            Vector3 direction = new Vector3(0.1f, 0.2f, 1f).normalized;

            Assert.That(bvh.Trace(Vector3.zero, direction, 0f, 100f, out TriangleBvh.Hit hit), Is.True);
            Assert.That(hit.T, Is.EqualTo(1f / direction.z).Within(1e-4f));
            Assert.That(hit.BackFace, Is.False);
        }

        [Test]
        public void ARayFromBehindHitsTheBackFace() {
            TriangleBvh bvh = Build();

            Assert.That(bvh.Trace(new Vector3(0f, 0f, 3f), Vector3.back, 0f, 100f, out TriangleBvh.Hit hit), Is.True);
            Assert.That(hit.T, Is.EqualTo(1f).Within(1e-4f));
            Assert.That(hit.BackFace, Is.True);
        }

        [Test]
        public void ARayPastEverythingMisses() {
            TriangleBvh bvh = Build();

            Assert.That(bvh.Trace(Vector3.zero, Vector3.left, 0f, 100f, out _), Is.False);
            Assert.That(bvh.Trace(Vector3.zero, Vector3.forward, 0f, 0.5f, out _), Is.False, "a hit beyond the maximum distance");
            Assert.That(bvh.Trace(new Vector3(12.05f, 3.05f, 0f), Vector3.forward, 0f, 100f, out TriangleBvh.Hit small), Is.True, "a small quad");
            Assert.That(small.T, Is.EqualTo(5f).Within(1e-4f));
        }
    }
}
