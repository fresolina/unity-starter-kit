using System;
using System.Reflection;
using System.Text;
using UnityEngine;
using Acurati.BakedGi;

// Prints the baked light of every layer at the atlas pixels around a world point on a receiver: which layer is bright where
// a leak shows, and how the neighbours compare.
public static class TexelProbe {
    public static string Run(float x, float y, float z, int radius) {
        var v = UnityEngine.Object.FindAnyObjectByType<BakedGiVolume>();
        Type bake = typeof(BakedGiVolume).Assembly.GetType("Acurati.BakedGi.BakedGiBake");
        object data = bake.GetMethod("FromBytes").Invoke(null, new object[] { v.Bake.bytes });
        int w = (int)bake.GetField("Width").GetValue(data), h = (int)bake.GetField("Height").GetValue(data);
        var uvs = (Vector2[][])bake.GetField("ReceiverUv").GetValue(data);
        var layers = (Array)bake.GetField("Layers").GetValue(data);
        Type pack = typeof(BakedGiVolume).Assembly.GetType("Acurati.BakedGi.BakedGiPacking");
        var unpack = pack.GetMethod("Unpack");
        var p = new Vector3(x, y, z);
        var sb = new StringBuilder();
        for (int r = 0; r < v.Receivers.Count; r++) {
            var rend = v.Receivers[r];
            if (rend == null || !rend.bounds.Contains(p) && rend.bounds.SqrDistance(p) > 1e-4f) continue;
            var mesh = rend.GetComponent<MeshFilter>().sharedMesh;
            var verts = mesh.vertices; var tris = mesh.triangles;
            for (int t = 0; t < tris.Length; t += 3) {
                Vector3 a = rend.transform.TransformPoint(verts[tris[t]]), b = rend.transform.TransformPoint(verts[tris[t + 1]]), c = rend.transform.TransformPoint(verts[tris[t + 2]]);
                Vector3 n = Vector3.Cross(b - a, c - a).normalized;
                if (Mathf.Abs(Vector3.Dot(p - a, n)) > 0.02f) continue;
                Vector3 e0 = b - a, e1 = c - a, e2 = p - a;
                float d00 = Vector3.Dot(e0, e0), d01 = Vector3.Dot(e0, e1), d11 = Vector3.Dot(e1, e1), d20 = Vector3.Dot(e2, e0), d21 = Vector3.Dot(e2, e1);
                float den = d00 * d11 - d01 * d01; if (den == 0) continue;
                float bv = (d11 * d20 - d01 * d21) / den, bw = (d00 * d21 - d01 * d20) / den, bu = 1 - bv - bw;
                if (bu < -0.05f || bv < -0.05f || bw < -0.05f) continue;
                Vector2 uv = uvs[r][tris[t]] * bu + uvs[r][tris[t + 1]] * bv + uvs[r][tris[t + 2]] * bw;
                int px = Mathf.FloorToInt(uv.x * w), py = Mathf.FloorToInt(uv.y * h);
                sb.AppendLine($"receiver {rend.name} tri {t / 3} uv {uv} pixel ({px},{py}) of {w}x{h}");
                for (int l = 0; l < layers.Length; l++) {
                    object layer = layers.GetValue(l);
                    var images = (uint[][])layer.GetType().GetField("Images").GetValue(layer);
                    var src = layer.GetType().GetField("Source").GetValue(layer); var index = layer.GetType().GetField("Index").GetValue(layer);
                    for (int im = 0; im < images.Length; im++) {
                        sb.Append($"  layer {l} {src} {index} variant {im}:");
                        for (int dy = -radius; dy <= radius; dy++) {
                            for (int dx = -radius; dx <= radius; dx++) {
                                int qx = Mathf.Clamp(px + dx, 0, w - 1), qy = Mathf.Clamp(py + dy, 0, h - 1);
                                var rgb = (Vector3)unpack.Invoke(null, new object[] { images[im][qy * w + qx] });
                                sb.Append($" {(rgb.x + rgb.y + rgb.z) / 3f:F3}");
                            }
                            sb.Append(" |");
                        }
                        sb.AppendLine();
                    }
                }
                return sb.ToString();
            }
        }
        return sb.Length == 0 ? "no receiver triangle at the point" : sb.ToString();
    }
}
