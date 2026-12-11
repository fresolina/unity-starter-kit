using System.Collections;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using Acurati.BakedGi;
using Acurati.BakedGi.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;

// How Baked GI's costs grow with the number of rooms: a generated house of 4 x 4 m rooms on one floor, in one volume.
// Every size has a sun, a lamp per room and two doors that change the light. Options limits the lamps that are on (seven
// is what a bake held before it took them all) or gives more doors a switch. Measure 8 to 32 rooms: larger houses bake long
// and are not like a real one. In the open Editor:
//   ... --entry HouseCost.Options --args "[7, 2]"     before Start; "[-1, 2]" for every lamp
//   unity command "script run" --file C:/path/to/scripts/HouseCost.cs --entry HouseCost.Start --args "[8]" --timeout 1800
//   ... --entry HouseCost.Baking            until it says "done"
//   ... --entry HouseCost.Measure --args "[8]"
// Start replaces the open scene (it refuses while that one has unsaved changes) and writes Assets/_PerfHouse (not committed).
public static class HouseCost {
    const string Folder = "Assets/_PerfHouse";
    const float Room = 4f, Wall = 0.2f, Pitch = Room + Wall, Bottom = -0.2f, Ceiling = 2.8f, Top = 3f;
    const int Rays = 4096;

    static Material s_surface;

    static string ScenePath(int rooms) => $"{Folder}/House {rooms}/House {rooms}.unity";

    public static string Start(int rooms) {
        var open = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (open.isDirty) {
            return "refused: unsaved changes in " + open.path;
        }
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        if (!AssetDatabase.IsValidFolder(Folder)) {
            AssetDatabase.CreateFolder("Assets", "_PerfHouse");
        }
        if (!AssetDatabase.IsValidFolder($"{Folder}/House {rooms}")) {
            AssetDatabase.CreateFolder(Folder, $"House {rooms}");
        }
        s_surface = AssetDatabase.LoadAssetAtPath<Material>(Folder + "/Surface.mat");
        if (s_surface == null) {
            s_surface = new Material(Shader.Find("Baked GI/Lit"));
            AssetDatabase.CreateAsset(s_surface, Folder + "/Surface.mat");
        }
        BakedGiVolume volume = Generate(rooms);
        EditorSceneManager.SaveScene(scene, ScenePath(rooms));
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string built = BakedGiBuilder.Build(volume);
        SessionState.SetFloat($"HouseCost.Build{rooms}", (float)watch.Elapsed.TotalSeconds);
        EditorSceneManager.SaveScene(scene);
        BakedGiBaker.Start(volume);
        return built;
    }

    /// <summary>For the next <see cref="Start"/> or <see cref="Rebake"/>: how many lamps are on (-1 all), and how many doorways have a switch.</summary>
    public static string Options(int lamps, int doors) {
        SessionState.SetInt("HouseCost.Lamps", lamps);
        SessionState.SetInt("HouseCost.Doors", doors);
        return $"lamps {lamps}, doors {doors}";
    }

    public static string Baking() {
        if (BakedGiBaker.Baking) {
            return $"baking {BakedGiBaker.Progress:P0}";
        }
        EditorSceneManager.SaveOpenScenes();
        return "done";
    }

    // Colours a room could have. Unity's default is white, which gives back all the light that reaches it: far brighter
    // than any real room.
    static void Paint() {
        Material Coloured(string name, Color colour) {
            string path = $"{Folder}/{name}.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null) {
                material = new Material(Shader.Find("Baked GI/Lit"));
                AssetDatabase.CreateAsset(material, path);
            }
            material.SetColor("_BaseColor", colour);
            material.SetFloat("_Smoothness", 0.2f);
            EditorUtility.SetDirty(material);
            return material;
        }
        Material wall = Coloured("Surface", new Color(0.72f, 0.7f, 0.66f));
        Material floor = Coloured("Floor", new Color(0.45f, 0.34f, 0.24f));
        Material furniture = Coloured("Furniture", new Color(0.32f, 0.42f, 0.52f));
        foreach (MeshRenderer renderer in Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Exclude)) {
            renderer.sharedMaterial = renderer.name == "Floor" ? floor
                : renderer.name == "Cabinet" || renderer.name.StartsWith("Table") ? furniture : wall;
        }
        AssetDatabase.SaveAssets();
    }

    /// <summary>Paints a house already generated, then builds and bakes it again; wait with <see cref="Baking"/>.</summary>
    public static string Rebake(int rooms) {
        string refused = Look(rooms);
        if (refused.StartsWith("refused")) {
            return refused;
        }
        Paint();
        var volume = Object.FindAnyObjectByType<BakedGiVolume>();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        string built = BakedGiBuilder.Build(volume);
        SessionState.SetFloat($"HouseCost.Build{rooms}", (float)watch.Elapsed.TotalSeconds);
        EditorSceneManager.SaveOpenScenes();
        BakedGiBaker.Start(volume);
        return built;
    }

    /// <summary>Applies the picture's settings to a house already generated, without building or baking it again.</summary>
    public static string Look(int rooms) {
        var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
        if (scene.path != ScenePath(rooms)) {
            if (scene.isDirty) {
                return "refused: unsaved changes in " + scene.path;
            }
            scene = EditorSceneManager.OpenScene(ScenePath(rooms), OpenSceneMode.Single);
        }
        SetUpPicture();
        EditorSceneManager.MarkSceneDirty(scene);
        EditorSceneManager.SaveScene(scene);
        return $"{rooms} rooms: set up";
    }

    // What the picture needs and the measurements do not. Shadows for every light, which would otherwise shine through
    // the walls (the pipeline gives as many as its shadow atlas holds); tonemapping at a fixed exposure. The lamps past
    // the number Options asks for are off, and so not baked.
    static void SetUpPicture() {
        int lamps = SessionState.GetInt("HouseCost.Lamps", -1);
        foreach (Light light in Object.FindObjectsByType<Light>(FindObjectsInactive.Include)) {
            light.enabled = lamps < 0 || !light.name.StartsWith("Lamp") || int.Parse(light.name.Substring(5)) < lamps;
            light.shadows = LightShadows.Soft;
        }
        string path = Folder + "/Picture.asset";
        var profile = AssetDatabase.LoadAssetAtPath<VolumeProfile>(path);
        if (profile == null) {
            profile = ScriptableObject.CreateInstance<VolumeProfile>();
            AssetDatabase.CreateAsset(profile, path);
            var tonemapping = profile.Add<Tonemapping>(true);
            tonemapping.mode.value = TonemappingMode.Neutral;
            var colour = profile.Add<ColorAdjustments>();
            colour.postExposure.Override(0f);
            AssetDatabase.AddObjectToAsset(tonemapping, profile);
            AssetDatabase.AddObjectToAsset(colour, profile);
            AssetDatabase.SaveAssets();
        }
        var volume = Object.FindAnyObjectByType<Volume>();
        if (volume == null) {
            volume = new GameObject("Post processing").AddComponent<Volume>();
        }
        volume.isGlobal = true;
        volume.sharedProfile = profile;
        Object.FindAnyObjectByType<Camera>().GetUniversalAdditionalCameraData().renderPostProcessing = true;
    }

    /// <summary>Renders the open scene's camera to a PNG, from a position and a pitch and yaw in degrees.</summary>
    public static string Shot(string path, float x, float y, float z, float pitch, float yaw) {
        var camera = Object.FindAnyObjectByType<Camera>();
        Vector3 position = camera.transform.position;
        Quaternion rotation = camera.transform.rotation;
        camera.transform.SetPositionAndRotation(new Vector3(x, y, z), Quaternion.Euler(pitch, yaw, 0f));
        var target = new RenderTexture(1280, 720, 24, RenderTextureFormat.DefaultHDR);
        var output = new RenderTexture(1280, 720, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB);
        camera.targetTexture = target;
        camera.Render();
        camera.Render();
        Graphics.Blit(target, output);
        RenderTexture.active = output;
        var image = new Texture2D(1280, 720, TextureFormat.RGB24, false);
        image.ReadPixels(new Rect(0, 0, 1280, 720), 0, 0);
        File.WriteAllBytes(path, image.EncodeToPNG());
        RenderTexture.active = null;
        camera.targetTexture = null;
        camera.transform.SetPositionAndRotation(position, rotation);
        Object.DestroyImmediate(image);
        Object.DestroyImmediate(target);
        Object.DestroyImmediate(output);
        return path;
    }

    // Columns and rows as near square as the count allows: 4 x 2, 4 x 4, 8 x 4, 8 x 8.
    static (int columns, int rows) Layout(int rooms) {
        int columns = Mathf.CeilToInt(Mathf.Sqrt(rooms));
        columns = Mathf.NextPowerOfTwo(columns);
        return (columns, Mathf.CeilToInt(rooms / (float)columns));
    }

    static BakedGiVolume Generate(int rooms) {
        (int columns, int rows) = Layout(rooms);
        var house = new GameObject("House").transform;
        // The wall lines' middles are at x = i * Pitch and z = j * Pitch; a room's empty space lies between two of them.
        for (int i = 0; i <= columns; i++) {
            for (int j = 0; j <= rows; j++) {
                Box(house, "Post", new Vector3(i * Pitch, (Bottom + Top) / 2f, j * Pitch), new Vector3(Wall, Top - Bottom, Wall));
            }
        }
        var switches = new System.Collections.Generic.List<BakedGiSwitch>();
        int doors = SessionState.GetInt("HouseCost.Doors", 2);
        // Walls between columns (running along z): inner ones have a doorway, outer ones a window.
        for (int i = 0; i <= columns; i++) {
            for (int j = 0; j < rows; j++) {
                var middle = new Vector3(i * Pitch, 0f, (j + 0.5f) * Pitch);
                bool outer = i == 0 || i == columns;
                WallSegment(house, middle, Vector3.forward, outer ? Opening.Window : Opening.Door);
                if (!outer && (doors > 2 || j == 0) && switches.Count < doors) {
                    switches.Add(Door(middle));
                }
            }
        }
        // Walls between rows (running along x): the first column's inner ones have a doorway, so every room is reachable.
        for (int j = 0; j <= rows; j++) {
            for (int i = 0; i < columns; i++) {
                var middle = new Vector3((i + 0.5f) * Pitch, 0f, j * Pitch);
                bool outer = j == 0 || j == rows;
                WallSegment(house, middle, Vector3.right, outer ? Opening.Window : i == 0 ? Opening.Door : Opening.None);
            }
        }
        Shader lit = Shader.Find("Baked GI/Lit");
        for (int n = 0; n < rooms; n++) {
            Vector3 centre = Centre(n, columns);
            Box(house, "Floor", centre + new Vector3(0f, Bottom / 2f, 0f), new Vector3(Room, -Bottom, Room));
            Box(house, "Ceiling", centre + new Vector3(0f, (Ceiling + Top) / 2f, 0f), new Vector3(Room, Top - Ceiling, Room));
            Box(house, "Table top", centre + new Vector3(0.9f, 0.75f, 0.9f), new Vector3(1.2f, 0.06f, 0.8f));
            Box(house, "Table foot", centre + new Vector3(0.9f, 0.36f, 0.9f), new Vector3(0.2f, 0.72f, 0.2f));
            Box(house, "Cabinet", centre + new Vector3(-1.5f, 0.9f, -1.7f), new Vector3(0.8f, 1.8f, 0.4f));
            Light lamp = NewLight($"Lamp {n:D2}", LightType.Point, centre + new Vector3(0f, 2.4f, 0f));
            lamp.range = 6f;
            lamp.intensity = 3f;
            // A moving object: not static, so it reads its room's probe.
            var ball = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ball.name = $"Ball {n:D2}";
            ball.transform.position = centre + new Vector3(0f, 1f, 0f);
            ball.transform.localScale = Vector3.one * 0.3f;
            ball.GetComponent<MeshRenderer>().sharedMaterial = s_surface;
        }
        NewLight("A Sun", LightType.Directional, Vector3.zero).transform.rotation = Quaternion.Euler(45f, 30f, 0f);
        var camera = new GameObject("Camera").AddComponent<Camera>();
        camera.transform.SetPositionAndRotation(new Vector3(0.6f, 1.6f, 0.6f), Quaternion.Euler(5f, 60f, 0f));
        SetUpPicture();
        Paint();

        var volume = new GameObject("Baked GI Volume").AddComponent<BakedGiVolume>();
        volume.transform.position = new Vector3(columns * Pitch / 2f, 1.4f, rows * Pitch / 2f);
        var serialized = new SerializedObject(volume);
        serialized.FindProperty("_size").vector3Value = new Vector3(columns * Pitch + 3f, 5f, rows * Pitch + 3f);
        serialized.FindProperty("_bakeRaysPerTexel").intValue = Rays;
        SerializedProperty list = serialized.FindProperty("_switches");
        list.arraySize = switches.Count;
        for (int s = 0; s < switches.Count; s++) {
            list.GetArrayElementAtIndex(s).objectReferenceValue = switches[s];
        }
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return volume;
    }

    static Vector3 Centre(int room, int columns) => new Vector3((room % columns + 0.5f) * Pitch, 0f, (room / columns + 0.5f) * Pitch);

    enum Opening { None, Door, Window }

    // A wall between two posts: whole, with a 1 x 2 m doorway and its threshold, or with a 1.2 x 1 m window.
    static void WallSegment(Transform parent, Vector3 middle, Vector3 along, Opening opening) {
        void Piece(float from, float to, float bottom, float top) {
            Vector3 size = along * (to - from) + Vector3.Cross(Vector3.up, along).Abs() * Wall + Vector3.up * (top - bottom);
            Box(parent, "Wall", middle + along * ((from + to) / 2f) + Vector3.up * ((bottom + top) / 2f), size);
        }
        float half = Room / 2f;
        if (opening == Opening.None) {
            Piece(-half, half, Bottom, Top);
            return;
        }
        float width = opening == Opening.Door ? 0.5f : 0.6f;
        float sill = opening == Opening.Door ? 0f : 1f;
        Piece(-half, -width, Bottom, Top);
        Piece(width, half, Bottom, Top);
        Piece(-width, width, Bottom, sill);
        Piece(-width, width, 2f, Top);
    }

    static Vector3 Abs(this Vector3 v) => new Vector3(Mathf.Abs(v.x), Mathf.Abs(v.y), Mathf.Abs(v.z));

    static BakedGiSwitch Door(Vector3 position) {
        var door = new GameObject("Door").AddComponent<BakedGiSwitch>();
        door.transform.position = position;
        var serialized = new SerializedObject(door);
        serialized.FindProperty("_outward").vector3Value = Vector3.right;
        serialized.FindProperty("_inside").vector3Value = new Vector3(-1f, 1f, 0f);
        serialized.FindProperty("_size").vector2Value = new Vector2(1f, 2f);
        serialized.FindProperty("_thickness").floatValue = Wall;
        serialized.ApplyModifiedPropertiesWithoutUndo();
        return door;
    }

    static void Box(Transform parent, string name, Vector3 centre, Vector3 size) {
        var box = GameObject.CreatePrimitive(PrimitiveType.Cube);
        box.name = name;
        box.transform.SetParent(parent);
        box.transform.position = centre;
        box.transform.localScale = size;
        Object.DestroyImmediate(box.GetComponent<Collider>());
        GameObjectUtility.SetStaticEditorFlags(box, StaticEditorFlags.ContributeGI);
        box.GetComponent<MeshRenderer>().sharedMaterial = s_surface;
    }

    static Light NewLight(string name, LightType type, Vector3 position) {
        var light = new GameObject(name).AddComponent<Light>();
        light.transform.position = position;
        light.type = type;
        light.bounceIntensity = 1f;
        light.lightmapBakeType = LightmapBakeType.Mixed;
        return light;
    }

    /// <summary>The sizes and times of a built and baked house, on one line.</summary>
    public static string Measure(int rooms) {
        EditorSceneManager.OpenScene(ScenePath(rooms), OpenSceneMode.Single);
        var volume = Object.FindAnyObjectByType<BakedGiVolume>();
        volume.enabled = false;
        volume.enabled = true;
        if (!volume.IsLoaded) {
            return $"{rooms} rooms: not loaded: {volume.Status}";
        }
        const BindingFlags f = BindingFlags.NonPublic | BindingFlags.Instance;
        object Field(string name) => typeof(BakedGiVolume).GetField(name, f).GetValue(volume);
        MethodInfo update = typeof(BakedGiVolume).GetMethod("Update", f);
        void Update() => update.Invoke(volume, null);
        var light = volume.LightTexture;
        void Wait() => AsyncGPUReadback.Request(light, 0, 0, 1, 0, 1, 0, 1).WaitForCompletion();

        // A frame in which nothing changes: the volume's CPU work, the search for moving objects every 30th included.
        for (int i = 0; i < 60; i++) {
            Update();
        }
        var watch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 600; i++) {
            Update();
        }
        double still = watch.Elapsed.TotalMilliseconds / 600;

        // A door that moves every frame: the CPU's part, then the same with the GPU's compose waited for at the end.
        var door = (BakedGiSwitch)((IList)volume.Switches)[0];
        for (int i = 0; i < 10; i++) {
            door.Open = i % 2 == 0 ? 0.3f : 0.7f;
            Update();
        }
        Wait();
        watch.Restart();
        for (int i = 0; i < 200; i++) {
            door.Open = i % 2 == 0 ? 0.3f : 0.7f;
            Update();
        }
        double changeCpu = watch.Elapsed.TotalMilliseconds / 200;
        Wait();
        double change = watch.Elapsed.TotalMilliseconds / 200;
        door.Open = 1f;
        Update();

        // A lamp that changes every frame, as a flickering one does.
        Light lamp = volume.BakedLights.First(l => l.name == "Lamp 00");
        float intensity = lamp.intensity;
        Wait();
        watch.Restart();
        for (int i = 0; i < 200; i++) {
            lamp.intensity = i % 2 == 0 ? intensity : intensity * 0.5f;
            Update();
        }
        Wait();
        double flicker = watch.Elapsed.TotalMilliseconds / 200;
        lamp.intensity = intensity;
        Update();

        object data = Field("_data");
        MethodInfo roomAt = data.GetType().GetMethod("RoomAt");
        int columns = Layout(rooms).columns;
        int without = Enumerable.Range(0, rooms).Count(n => (int)roomAt.Invoke(data, new object[] { Centre(n, columns) + Vector3.up }) < 0);
        long pixels = (long)light.width * light.height;
        // The stored blocks and their terms, the light texture and the contact occlusion (16 bytes a pixel).
        double gpu = (volume.StoredBlockCount * (64 * 4 + 8) + pixels * 4 + pixels * 16) / 1048576.0;
        double asset = new FileInfo(AssetDatabase.GetAssetPath(volume.Bake)).Length / 1048576.0;
        return string.Format(CultureInfo.InvariantCulture,
            "{0} rooms: found {1}, {2} without a room of their own; atlas {3} x {4}; {5} sources, {6} parts, {7} blocks; " +
            "bake asset {8:F1} MB; GPU memory {9:F0} MB; still frame {10:F3} ms CPU; door moving {11:F3} ms CPU, {12:F3} ms with the GPU; " +
            "lamp changing {13:F3} ms with the GPU; build {14:F0} s",
            rooms, volume.RoomCount - 1, without, light.width, light.height, volume.LayerCount, volume.PartCount,
            volume.StoredBlockCount, asset, gpu, still, changeCpu, change, flicker, SessionState.GetFloat($"HouseCost.Build{rooms}", -1f));
    }

    public static string Reopen(string path) {
        EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
        return path;
    }
}
