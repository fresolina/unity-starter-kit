// Sun light-leak sweep for the Rooms Sky scene. Run it in the open Editor with the scene loaded:
//
//   unity command "script run" --file C:/path/to/scripts/LeakSweep.cs --entry LeakSweep.Run --timeout 900
//   unity command "script run" --file C:/path/to/scripts/LeakSweep.cs --entry LeakSweep.RunOne --args "[\"Room 7 top edges\",5,180]"
//
// For a set of views (wall bases, ceiling edges, corners) and a set of sun directions (elevation x azimuth) it renders each
// view twice, sun on and sun off, and takes the difference: the light the sun adds to each pixel. Every pixel on a cube's face
// that faces the sun is classified with a ray from 3 mm off the surface to the sun against the exact boxes of all the cubes:
//   - not blocked: it should be lit. Its sun light per unit of N.L is the reference for what a lit pixel receives (the
//     90th percentile over a calibration pass with a high sun);
//   - blocked, and still blocked 1 cm to each side along its face: it should be dark. If it receives more than a fifth of the reference
//     per unit of N.L, it is a leak. (A pixel within a centimetre of a shadow's edge is the shadow filter's softness, not counted.)
// It prints the leak pixels per view and sun elevation (summed over the azimuths), the worst cases, and the total: compare the
// total before and after a change to the shadows. It uses a camera of its own, turns the GI volume off while it measures (only
// the direct light is of interest, and the sun's bounce light through a window would read as sun), and restores the scene (the
// sun, the volume, the sky's clock).
//
// Only cube meshes occlude and are classified (a pixel whose nearest surface is another mesh is skipped), and only surfaces
// facing the sun count: one facing away is the geometric gate's (Docs/traced-surface-gi/design.md, Reading the light).
using System.Collections.Generic;
using System.Text;
using UnityEditor;
using UnityEngine;

public static class LeakSweep {
    struct View {
        public string Name;
        public Vector3 Position;
        public float Pitch, Yaw;
        public View(string name, float x, float y, float z, float pitch, float yaw) {
            Name = name;
            Position = new Vector3(x, y, z);
            Pitch = pitch;
            Yaw = yaw;
        }
    }

    struct Surface {
        public Bounds Box;
        public bool IsCube;
    }

    static readonly View[] s_views = {
        new View("Room 5 wall base", -6f, 0.12f, -1.55f, 12f, 180f),
        new View("Room 7 top edges", -9.18f, 1.46f, -3.41f, 348f, 247f),
        new View("West arm NW corner", -10.92f, 2.26f, 0.45f, 47f, 303f),
        new View("West arm corner, other side", -11f, 2f, -1.2f, 40f, 330f),
        new View("West room", -2.6f, 1.5f, 1.4f, 30f, 200f),
        new View("East room", 3.17f, 1.86f, -0.36f, 9f, 291f),
        new View("Room 7 floor", -10.2f, 1.4f, -5.6f, 20f, 0f),
    };
    static readonly float[] s_elevations = { 5f, 7f, 10f, 15f, 30f, 50f, 75f };
    static readonly float[] s_azimuths = { 0f, 45f, 90f, 135f, 180f, 225f, 240f, 270f, 315f };
    const int Width = 640, Height = 360;
    const float MinNdotL = 0.05f;
    const float LeakShare = 0.2f;
    const float EdgeTolerance = 0.01f;

    sealed class Context {
        public Camera Camera;
        public Light Sun;
        public List<Surface> Surfaces;
        public RenderTexture Target;
        public Texture2D Texture;
    }

    public static string Run() {
        return Execute(null, 0f, 0f, 0f);
    }

    // The same sweep with the lit reference given (the one a previous run printed), so that two settings are compared with the same
    // threshold: the reference itself moves a little with the shadows.
    public static string RunWithReference(float reference) {
        return Execute(null, 0f, 0f, reference);
    }

    // One view at one sun direction, with the numbers behind the count.
    public static string RunOne(string viewName, float elevation, float azimuth) {
        return Execute(viewName, elevation, azimuth, 0f);
    }

    static string Execute(string onlyView, float onlyElevation, float onlyAzimuth, float fixedReference) {
        var sky = Object.FindAnyObjectByType<Acurati.DynamicSky.DynamicSky>();
        Camera main = Camera.main;
        if (sky == null || sky.SunLight == null || main == null) {
            return "needs the Rooms Sky scene with a Dynamic Sky and a Main Camera";
        }
        sky.Evaluate(); // the sky applies its settings to its lights when it is evaluated: a changed Shadow Near Plane is not in effect before
        Light sun = sky.SunLight;
        bool useTime = sky.UseTimeOfDay;
        Quaternion sunRotation = sun.transform.rotation;
        bool sunEnabled = sun.enabled;
        sky.UseTimeOfDay = false;
        sun.enabled = true;
        var volume = Object.FindAnyObjectByType<Acurati.TracedGi.TracedGiVolume>();
        bool volumeEnabled = volume != null && volume.enabled;
        if (volume != null) {
            volume.enabled = false;
        }
        // A camera of its own, copied from the Main Camera and placed for each view: the Scene view's camera moves only when the
        // Editor repaints it.
        var cameraObject = new GameObject("Leak sweep camera") { hideFlags = HideFlags.HideAndDontSave };
        Camera camera = cameraObject.AddComponent<Camera>();
        camera.CopyFrom(main);
        camera.tag = "Untagged";
        camera.fieldOfView = 60f; // the Scene view's own settings: the shadow cascades are fitted to the camera's frustum, and a leak at a cascade's edge depends on it
        camera.nearClipPlane = 0.005f;
        camera.farClipPlane = 1000f;

        var surfaces = new List<Surface>();
        foreach (MeshRenderer r in Object.FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None)) {
            var filter = r.GetComponent<MeshFilter>();
            surfaces.Add(new Surface { Box = r.bounds, IsCube = filter != null && filter.sharedMesh != null && filter.sharedMesh.name == "Cube" });
        }
        var context = new Context {
            Camera = camera, Sun = sun, Surfaces = surfaces,
            Target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear),
            Texture = new Texture2D(Width, Height, TextureFormat.RGBAHalf, false),
        };
        camera.targetTexture = context.Target;
        // Frames before measuring: a change to the render pipeline asset or a light is in effect from its next frames, and the shadow
        // maps and caches are warm.
        camera.transform.SetPositionAndRotation(s_views[0].Position, Quaternion.Euler(s_views[0].Pitch, s_views[0].Yaw, 0f));
        for (int i = 0; i < 6; i++) {
            camera.Render();
        }

        var sb = new StringBuilder();
        try {
            if (onlyView != null) {
                int v = System.Array.FindIndex(s_views, view => view.Name == onlyView);
                if (v < 0) {
                    return "no such view: " + onlyView;
                }
                camera.transform.SetPositionAndRotation(s_views[v].Position, Quaternion.Euler(s_views[v].Pitch, s_views[v].Yaw, 0f));
                sun.transform.rotation = Quaternion.Euler(onlyElevation, onlyAzimuth, 0f);
                float reference = fixedReference > 0f ? fixedReference : Calibrate(context);
                camera.transform.SetPositionAndRotation(s_views[v].Position, Quaternion.Euler(s_views[v].Pitch, s_views[v].Yaw, 0f));
                sun.transform.rotation = Quaternion.Euler(onlyElevation, onlyAzimuth, 0f);
                Analyze(context, reference, null, out int leaks, out Counts counts);
                sb.Append(onlyView + ", sun " + onlyElevation + " deg up, azimuth " + onlyAzimuth + "\n");
                sb.Append("pixels on cubes facing the sun: " + counts.Facing + ", of which blocked from the sun: " + counts.Blocked + ", lit and not blocked: " + counts.Lit + "\n");
                sb.Append("reference (90th percentile of lit light per N.L): " + reference.ToString("G4") + ", leak above " + (LeakShare * reference).ToString("G4") + "\n");
                sb.Append("brightest blocked pixel's light per N.L: " + counts.MaxBlockedRatio.ToString("G4") + "\n");
                sb.Append("LEAK PIXELS: " + leaks);
                return sb.ToString();
            }

            float referenceAll = fixedReference > 0f ? fixedReference : Calibrate(context);

            var perViewElevation = new int[s_views.Length, s_elevations.Length];
            var worst = new List<(int count, string text)>();
            long total = 0;
            for (int v = 0; v < s_views.Length; v++) {
                camera.transform.SetPositionAndRotation(s_views[v].Position, Quaternion.Euler(s_views[v].Pitch, s_views[v].Yaw, 0f));
                for (int e = 0; e < s_elevations.Length; e++) {
                    for (int a = 0; a < s_azimuths.Length; a++) {
                        sun.transform.rotation = Quaternion.Euler(s_elevations[e], s_azimuths[a], 0f);
                        Analyze(context, referenceAll, null, out int leaks, out Counts _);
                        perViewElevation[v, e] += leaks;
                        total += leaks;
                        worst.Add((leaks, s_views[v].Name + ", sun " + s_elevations[e] + " deg up, azimuth " + s_azimuths[a] + ": " + leaks));
                    }
                }
            }

            var urp = new SerializedObject(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline);
            sb.Append("Settings: sun Shadow Near Plane " + sun.shadowNearPlane + " m, soft shadow quality " + urp.FindProperty("m_SoftShadowQuality").intValue
                + ", " + urp.FindProperty("m_ShadowCascadeCount").intValue + " cascades, map " + urp.FindProperty("m_MainLightShadowmapResolution").intValue + "\n");
            sb.Append("Leak pixels (640 x 360), per view and sun elevation, summed over " + s_azimuths.Length + " azimuths; reference " + referenceAll.ToString("G4") + "\n");
            sb.Append("view".PadRight(32));
            foreach (float elevation in s_elevations) {
                sb.Append((elevation + " deg").PadLeft(9));
            }
            sb.Append("\n");
            for (int v = 0; v < s_views.Length; v++) {
                sb.Append(s_views[v].Name.PadRight(32));
                for (int e = 0; e < s_elevations.Length; e++) {
                    sb.Append(perViewElevation[v, e].ToString().PadLeft(9));
                }
                sb.Append("\n");
            }
            worst.Sort((x, y) => y.count.CompareTo(x.count));
            sb.Append("Worst cases:\n");
            for (int i = 0; i < Mathf.Min(6, worst.Count); i++) {
                if (worst[i].count > 0) {
                    sb.Append("  " + worst[i].text + "\n");
                }
            }
            sb.Append("TOTAL leak pixels: " + total);
        } finally {
            sun.transform.rotation = sunRotation;
            sun.enabled = sunEnabled;
            sky.UseTimeOfDay = useTime;
            camera.targetTexture = null;
            context.Target.Release();
            Object.DestroyImmediate(context.Texture);
            Object.DestroyImmediate(cameraObject);
            if (volume != null) {
                volume.enabled = volumeEnabled;
            }
            sky.Evaluate();
        }
        return sb.ToString();
    }

    // What a lit pixel receives from the sun per unit of N.L: the 90th percentile over every view with a high sun (30, 50 and 75
    // degrees, four azimuths), where plenty of surfaces are lit. Surfaces of different albedo differ by about 2x; a leak is
    // anything over a fifth of this, so a darker surface's leak is still counted.
    static float Calibrate(Context c) {
        var ratios = new List<float>();
        foreach (View view in s_views) {
            c.Camera.transform.SetPositionAndRotation(view.Position, Quaternion.Euler(view.Pitch, view.Yaw, 0f));
            foreach (float elevation in new[] { 30f, 50f, 75f }) {
                for (float azimuth = 0f; azimuth < 360f; azimuth += 90f) {
                    c.Sun.transform.rotation = Quaternion.Euler(elevation, azimuth, 0f);
                    Analyze(c, 0f, ratios, out int _, out Counts _);
                }
            }
        }
        return Percentile(ratios, 0.9f);
    }

    struct Counts {
        public int Facing, Blocked, Lit;
        public float MaxBlockedRatio;
    }

    // Renders the view with the sun on and off and classifies its pixels. With reference 0 it collects, into ratios, the sun light
    // per N.L of the pixels the sun can reach (a sample of them); with a reference it counts the pixels the sun cannot reach and
    // that receive more than LeakShare of it.
    static void Analyze(Context c, float reference, List<float> ratios, out int leaks, out Counts counts) {
        RenderTexture previousActive = RenderTexture.active;
        float[] on = Read(c);
        c.Sun.enabled = false;
        float[] off = Read(c);
        c.Sun.enabled = true;
        RenderTexture.active = previousActive;

        Vector3 toSun = -c.Sun.transform.forward;
        leaks = 0;
        counts = new Counts();
        for (int y = 0; y < Height; y++) {
            for (int x = 0; x < Width; x++) {
                // Which pixels are worth the ray tests (they are the cost: every box against every pixel): with a reference, only
                // those that receive some sun light (a leak receives at least LeakShare of it per N.L, and N.L is 1 at most); in
                // the calibration, one in eight.
                float sunLight = on[y * Width + x] - off[y * Width + x];
                if (reference > 0f ? sunLight <= LeakShare * reference * MinNdotL : (x + y) % 8 != 0) {
                    continue;
                }
                Ray ray = c.Camera.ScreenPointToRay(new Vector3(x + 0.5f, y + 0.5f, 0f));
                float nearest = float.MaxValue;
                int hit = -1;
                for (int b = 0; b < c.Surfaces.Count; b++) {
                    if (c.Surfaces[b].Box.IntersectRay(ray, out float distance) && distance > 0f && distance < nearest) {
                        nearest = distance;
                        hit = b;
                    }
                }
                if (hit < 0 || !c.Surfaces[hit].IsCube) {
                    continue;
                }
                Bounds box = c.Surfaces[hit].Box;
                Vector3 point = ray.GetPoint(nearest);
                Vector3 normal = FaceNormal(box, point);
                float nDotL = Vector3.Dot(normal, toSun);
                if (nDotL < MinNdotL) {
                    continue; // facing away from the sun, or too grazing to divide by
                }
                counts.Facing++;
                int i = y * Width + x;
                float ratio = Mathf.Max(on[i] - off[i], 0f) / nDotL;
                // Blocked, and still blocked 1 cm to each side along the face: a pixel within a centimetre of the edge of a shadow is the
                // shadow filter's softness, not a leak.
                bool blocked = Blocked(c, point, normal, toSun);
                if (blocked) {
                    Vector3 tangentA = normal.x != 0f ? Vector3.up : Vector3.right;
                    Vector3 tangentB = Vector3.Cross(normal, tangentA);
                    foreach (Vector3 shift in new[] { tangentA, -tangentA, tangentB, -tangentB }) {
                        if (!Blocked(c, point + shift * EdgeTolerance, normal, toSun)) {
                            blocked = false;
                            break;
                        }
                    }
                }
                if (blocked) {
                    counts.Blocked++;
                    counts.MaxBlockedRatio = Mathf.Max(counts.MaxBlockedRatio, ratio);
                    if (reference > 0f && ratio > LeakShare * reference) {
                        leaks++;
                    }
                } else {
                    counts.Lit++;
                    if (ratios != null && ratio > 0f) {
                        ratios.Add(ratio);
                    }
                }
            }
        }
    }

    // Whether a cube lies between a point on a face (taken 3 mm off it) and the sun.
    static bool Blocked(Context c, Vector3 point, Vector3 normal, Vector3 toSun) {
        var toLight = new Ray(point + normal * 0.003f, toSun);
        for (int b = 0; b < c.Surfaces.Count; b++) {
            if (c.Surfaces[b].IsCube && c.Surfaces[b].Box.IntersectRay(toLight, out float distance) && distance > 0.0005f) {
                return true;
            }
        }
        return false;
    }

    static float Percentile(List<float> values, float fraction) {
        if (values.Count == 0) {
            return 0f;
        }
        values.Sort();
        return values[Mathf.Min(values.Count - 1, (int)(fraction * values.Count))];
    }

    static float[] Read(Context c) {
        c.Camera.Render();
        RenderTexture.active = c.Target;
        c.Texture.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
        Color[] pixels = c.Texture.GetPixels();
        var luminance = new float[pixels.Length];
        for (int i = 0; i < pixels.Length; i++) {
            luminance[i] = (pixels[i].r + pixels[i].g + pixels[i].b) / 3f;
        }
        return luminance;
    }

    // The face of an axis-aligned box a point on its surface lies on: the axis along which it is nearest the extent.
    static Vector3 FaceNormal(Bounds box, Vector3 point) {
        Vector3 local = point - box.center;
        Vector3 relative = new Vector3(local.x / Mathf.Max(box.extents.x, 1e-6f), local.y / Mathf.Max(box.extents.y, 1e-6f), local.z / Mathf.Max(box.extents.z, 1e-6f));
        float ax = Mathf.Abs(relative.x), ay = Mathf.Abs(relative.y), az = Mathf.Abs(relative.z);
        if (ax >= ay && ax >= az) {
            return new Vector3(Mathf.Sign(local.x), 0f, 0f);
        }
        return ay >= az ? new Vector3(0f, Mathf.Sign(local.y), 0f) : new Vector3(0f, 0f, Mathf.Sign(local.z));
    }
}
