using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// Markers at the end of XRI's rays, built in code with the kit's line material so the package
    /// needs no assets: the teleport landing marker (XRI's line visual shows it on a valid landing)
    /// and the pointer cursor (<see cref="XrPointerCursor"/> places it).
    /// </summary>
    static class Reticle {
        const int Segments = 48;

        /// <summary>
        /// Where a teleport lands: a ring with a faint filled centre, lying flat on the surface. XRI
        /// turns a teleport reticle so its up follows the surface, so it is built in the XZ plane.
        /// </summary>
        public static GameObject CreateTeleport(string name, Transform parent, Color color, float radius) =>
            Create(name, parent, CreateMesh(color, radius, fillAlpha: 0.25f, ringInner: 0.82f, flat: true), KitMaterials.Line);

        /// <summary>
        /// Where a pointer ray meets a menu or a grabbable item, like the Quest's cursor: a bright dot
        /// in a soft ring, radius 1 (scale it to size). It faces back along the surface normal when
        /// its forward points into the surface, so it is built in the XY plane.
        /// </summary>
        public static GameObject CreatePointer(string name, Transform parent, Color color) =>
            Create(name, parent, CreateMesh(color, 1f, fillAlpha: 1f, ringInner: 0.55f, flat: false), KitMaterials.Cursor);

        static GameObject Create(string name, Transform parent, Mesh mesh, Material material) {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = go.AddComponent<MeshRenderer>();
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            renderer.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
            go.SetActive(false);
            return go;
        }

        /// <summary>
        /// A disc of <paramref name="radius"/>: a centre filled at <paramref name="fillAlpha"/> of the
        /// colour out to <paramref name="ringInner"/> of the radius, then a ring fading to nothing at
        /// the edge. Lifted off the surface so it does not flicker against it: a centimetre along Y
        /// when <paramref name="flat"/>, otherwise toward the viewer (-Z, since XRI points the
        /// reticle's forward into the surface).
        /// </summary>
        static Mesh CreateMesh(Color color, float radius, float fillAlpha, float ringInner, bool flat) {
            float inner = radius * ringInner;
            Vector3 lift = flat ? new Vector3(0f, 0.01f, 0f) : new Vector3(0f, 0f, -0.3f * radius);
            Color fill = new(color.r, color.g, color.b, color.a * fillAlpha);
            Color edge = new(color.r, color.g, color.b, 0f);

            // Per segment: fill edge, ring inner, ring outer; vertex 0 is the centre.
            var vertices = new Vector3[1 + Segments * 3];
            var colors = new Color[vertices.Length];
            var triangles = new int[Segments * 9];
            vertices[0] = lift;
            colors[0] = flat ? new Color(fill.r, fill.g, fill.b, fill.a * 0.4f) : fill;
            for (int i = 0; i < Segments; i++) {
                float angle = i * Mathf.PI * 2f / Segments;
                Vector3 direction = flat
                    ? new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle))
                    : new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f);
                int v = 1 + i * 3;
                vertices[v] = direction * inner + lift;
                vertices[v + 1] = direction * inner + lift;
                vertices[v + 2] = direction * radius + lift;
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

            var mesh = new Mesh { name = "Reticle", hideFlags = HideFlags.DontSave };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
