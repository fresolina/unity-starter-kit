using NUnit.Framework;
using UnityEngine;

namespace Acurati.TexelLinkedGi.Tests {
    /// <summary>The visibility map's directions: the mapping and its inverse agree, and cells hold their own centres.</summary>
    public class HemiOctTests {
        static readonly Vector3[] s_normals = {
            Vector3.up, Vector3.down, Vector3.right, Vector3.forward, new Vector3(0.3f, -0.5f, 0.81f).normalized, new Vector3(0.01f, 0.9999f, 0f).normalized,
        };

        [Test]
        public void DecodeUndoesEncodeOverTheHemisphere() {
            var random = new System.Random(5);
            foreach (Vector3 normal in s_normals) {
                for (int i = 0; i < 200; i++) {
                    var direction = new Vector3((float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f, (float)random.NextDouble() * 2f - 1f).normalized;
                    if (Vector3.Dot(direction, normal) < 0f) {
                        direction = -direction;
                    }
                    Vector3 back = HemiOct.Decode(HemiOct.Encode(direction, normal), normal);
                    Assert.That((back - direction).magnitude, Is.LessThan(1e-4f), $"normal {normal}, direction {direction}");
                }
            }
        }

        [Test]
        public void EveryCellCentreFallsInItsOwnCell() {
            foreach (Vector3 normal in s_normals) {
                for (int cell = 0; cell < TexelLinkedGiData.CellsPerTexel; cell++) {
                    Vector3 centre = HemiOct.CellCentre(cell, normal, TexelLinkedGiData.VisibilityCells);
                    Assert.That(HemiOct.Cell(centre, normal, TexelLinkedGiData.VisibilityCells), Is.EqualTo(cell), $"normal {normal}");
                }
            }
        }

        [Test]
        public void DistancesEncodeNoFartherThanTheyAre() {
            foreach (float metres in new[] { 0f, 0.01f, 0.5f, 1f, 3.7f, 25f, 1000f }) {
                float decoded = TexelLinkedGiData.DecodeDistance(TexelLinkedGiData.EncodeDistance(metres));
                Assert.That(decoded, Is.LessThanOrEqualTo(metres + 1e-5f));
                Assert.That(decoded, Is.GreaterThanOrEqualTo(metres / 1.05f - 0.05f));
            }
            Assert.That(TexelLinkedGiData.EncodeDistance(float.PositiveInfinity), Is.EqualTo(255));
            Assert.That(float.IsPositiveInfinity(TexelLinkedGiData.DecodeDistance(255)));
        }
    }
}
