using UnityEngine;

namespace Lotec.StarterKit {
    /// <summary>
    /// The marker where a teleport lands: a ring with a faint filled centre, lying flat on the
    /// surface. Built in code with the kit's line material, so it needs no assets. XRI's line visual
    /// shows it at the hit point while the teleport target is valid, with its up along the surface.
    /// </summary>
    static class TeleportReticle {
        const int Segments = 48;

        public static GameObject Create(string name, Transform parent, Color color, float radius) {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = CreateMesh(color, radius);
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = UiTheme.LineMaterial;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            go.SetActive(false);
            return go;
        }

        /// <summary>A disc in the XZ plane, lifted a centimetre so it does not flicker against the floor.</summary>
        static Mesh CreateMesh(Color color, float radius) {
            float ringInner = radius * 0.82f;
            float lift = 0.01f;
            Color fill = new(color.r, color.g, color.b, color.a * 0.25f);
            Color edge = new(color.r, color.g, color.b, 0f);

            // Per segment: centre, fill edge, ring inner, ring outer.
            var vertices = new Vector3[1 + Segments * 3];
            var colors = new Color[vertices.Length];
            var triangles = new int[Segments * 9];
            vertices[0] = new Vector3(0f, lift, 0f);
            colors[0] = new Color(fill.r, fill.g, fill.b, fill.a * 0.4f);
            for (int i = 0; i < Segments; i++) {
                float angle = i * Mathf.PI * 2f / Segments;
                var direction = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                int v = 1 + i * 3;
                vertices[v] = direction * ringInner + Vector3.up * lift;
                vertices[v + 1] = direction * ringInner + Vector3.up * lift;
                vertices[v + 2] = direction * radius + Vector3.up * lift;
                colors[v] = fill;
                colors[v + 1] = color;
                colors[v + 2] = edge;

                int next = 1 + (i + 1) % Segments * 3;
                int t = i * 9;
                // Filled centre.
                triangles[t] = 0;
                triangles[t + 1] = next;
                triangles[t + 2] = v;
                // Ring, fading out towards its outer edge.
                triangles[t + 3] = v + 1;
                triangles[t + 4] = next + 1;
                triangles[t + 5] = v + 2;
                triangles[t + 6] = next + 1;
                triangles[t + 7] = next + 2;
                triangles[t + 8] = v + 2;
            }

            var mesh = new Mesh { name = "Teleport Reticle", hideFlags = HideFlags.DontSave };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
