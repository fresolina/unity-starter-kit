using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace Acurati.SimpleGi.Editor {
    /// <summary>
    /// Renders a scene from fixed views under several sun angles, to a PNG per sun and view and a contact sheet of them
    /// all, as the Game view shows it: into an HDR target encoded to sRGB, with Simple GI settled after each turn of the
    /// sun and the auto exposure snapped for each image. The camera and the sun are put back afterwards. Driven by a
    /// <see cref="VisualCheckSet"/>, from its inspector or the command line:
    /// <c>Acurati.SimpleGi.Editor.VisualChecks.Render("Assets/.../Visual Checks.asset")</c>.
    /// </summary>
    public static class VisualChecks {
        /// <summary>The name the images under the scene's own sun get.</summary>
        public const string SceneSunName = "Scene sun";

        public const string ContactSheetName = "Contact sheet.png";

        // Frames rendered per image: the first exposes to its own measurement (after Snap), the rest let temporal
        // effects such as TAA settle.
        const int FramesPerImage = 3;
        const int ThumbnailWidth = 320;
        const int SheetGap = 4;

        /// <summary>Renders the Visual Check Set at an asset path, for the command line. Returns the contact sheet's path.</summary>
        public static string Render(string setPath) {
            var set = AssetDatabase.LoadAssetAtPath<VisualCheckSet>(setPath);
            if (set == null) {
                throw new ArgumentException($"No Visual Check Set at '{setPath}'.", nameof(setPath));
            }
            return Render(set);
        }

        /// <summary>
        /// Renders a set with its scene's main camera, turning the sun Simple GI uses (else Lighting > Sun Source, else the
        /// brightest directional light). Returns the contact sheet's path.
        /// </summary>
        public static string Render(VisualCheckSet set) {
            // Read everything from the set before opening its scene: opening a scene unloads the assets it doesn't use,
            // and a set held only by this method is one of them.
            var views = new List<VisualCheckSet.View>(set.Views);
            var suns = new List<VisualCheckSet.SunAngle>(set.Suns);
            bool includeSceneSun = set.IncludeSceneSun;
            string folder = FolderOf(set);
            int width = set.Width;
            int height = set.Height;
            OpenSceneOf(set);
            Camera camera = Camera.main != null ? Camera.main : Object.FindAnyObjectByType<Camera>();
            if (camera == null) {
                throw new InvalidOperationException("The scene has no camera to render with.");
            }
            var system = Object.FindAnyObjectByType<SimpleGiSystem>();
            Light sun = system != null && system.Sun != null ? system.Sun
                : RenderSettings.sun != null ? RenderSettings.sun : BrightestDirectionalLight();
            return Render(camera, sun, system, views, suns, includeSceneSun, folder, width, height);
        }

        /// <summary>The folder a set's images go to: its Output Folder in the project folder, then the set's name.</summary>
        public static string FolderOf(VisualCheckSet set) {
            string project = Path.GetDirectoryName(Application.dataPath);
            return Path.GetFullPath(Path.Combine(project, set.OutputFolder, FileName(set.name)));
        }

        /// <summary>
        /// Renders each view with <paramref name="camera"/> under the sun as it is (when <paramref name="includeSceneSun"/>)
        /// and under each of <paramref name="suns"/>, into <paramref name="folder"/>, whose PNGs are removed first.
        /// <paramref name="system"/>, when given and enabled, is settled after each turn of the sun. Returns the contact
        /// sheet's path: a row per sun, top down, and a column per view.
        /// </summary>
        public static string Render(Camera camera, Light sun, SimpleGiSystem system, IReadOnlyList<VisualCheckSet.View> views,
            IReadOnlyList<VisualCheckSet.SunAngle> suns, bool includeSceneSun, string folder, int width, int height) {
            if (views.Count == 0) {
                throw new ArgumentException("There are no views to render.", nameof(views));
            }
            if (sun == null && suns.Count > 0) {
                throw new InvalidOperationException("The scene has no directional light to turn for the sun angles.");
            }
            var names = new List<string>();
            var rotations = new List<Quaternion?>();
            if (includeSceneSun) {
                names.Add(SceneSunName);
                rotations.Add(null);
            }
            for (int i = 0; i < suns.Count; i++) {
                names.Add(string.IsNullOrWhiteSpace(suns[i].Name) ? $"Sun {i + 1}" : suns[i].Name);
                rotations.Add(Quaternion.Euler(suns[i].Elevation, suns[i].Azimuth, 0f));
            }
            if (names.Count == 0) {
                throw new ArgumentException("There is no sun to render under: include the scene's sun or add a sun angle.", nameof(suns));
            }

            Directory.CreateDirectory(folder);
            foreach (string old in Directory.GetFiles(folder, "*.png")) {
                File.Delete(old);
            }

            int scale = Mathf.Max(1, Mathf.RoundToInt((float)width / ThumbnailWidth));
            int thumbWidth = width / scale;
            int thumbHeight = height / scale;
            int sheetWidth = views.Count * thumbWidth + (views.Count - 1) * SheetGap;
            int sheetHeight = names.Count * thumbHeight + (names.Count - 1) * SheetGap;
            var sheet = new Color32[sheetWidth * sheetHeight];

            Transform cameraTransform = camera.transform;
            Vector3 cameraPosition = cameraTransform.position;
            Quaternion cameraRotation = cameraTransform.rotation;
            RenderTexture cameraTarget = camera.targetTexture;
            Quaternion sunRotation = sun != null ? sun.transform.rotation : Quaternion.identity;
            // An HDR target: URP renders a camera whose target is an 8-bit texture in 8 bits throughout, clipping the
            // light before exposure and tonemapping. With the project's MSAA, as the Game view has it.
            var target = new RenderTexture(width, height, 24, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear) {
                name = "Visual check",
                antiAliasing = Mathf.Max(1, QualitySettings.antiAliasing),
            };
            var readback = new Texture2D(width, height, TextureFormat.RGBAHalf, false, true);
            var encoded = new Texture2D(width, height, TextureFormat.RGB24, false);
            var pixels = new Color32[width * height];
            int done = 0;
            try {
                camera.targetTexture = target;
                for (int row = 0; row < names.Count; row++) {
                    if (sun != null) {
                        sun.transform.rotation = rotations[row] ?? sunRotation;
                    }
                    DynamicGI.UpdateEnvironment(); // a procedural sky follows the sun, and so does its ambient light
                    if (system != null && system.isActiveAndEnabled) {
                        system.Settle();
                    }
                    for (int column = 0; column < views.Count; column++) {
                        VisualCheckSet.View view = views[column];
                        string viewName = string.IsNullOrWhiteSpace(view.Name) ? $"View {column + 1}" : view.Name;
                        if (EditorUtility.DisplayCancelableProgressBar("Visual checks", $"{names[row]}: {viewName}",
                                (float)done / (names.Count * views.Count))) {
                            throw new OperationCanceledException("The visual checks were cancelled.");
                        }
                        cameraTransform.SetPositionAndRotation(view.Position, Quaternion.Euler(view.Rotation));
                        SimpleAutoExposureFeature.Snap();
                        for (int frame = 0; frame < FramesPerImage; frame++) {
                            camera.Render();
                        }
                        RenderTexture active = RenderTexture.active;
                        RenderTexture.active = target;
                        readback.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                        readback.Apply(false);
                        RenderTexture.active = active;

                        Color[] linear = readback.GetPixels();
                        for (int i = 0; i < linear.Length; i++) {
                            pixels[i] = Encode(linear[i]);
                        }
                        encoded.SetPixels32(pixels);
                        encoded.Apply(false);
                        string file = $"{FileName(names[row])} - {column + 1:00} {FileName(viewName)}.png";
                        File.WriteAllBytes(Path.Combine(folder, file), encoded.EncodeToPNG());
                        AddThumbnail(linear, width, scale, sheet, sheetWidth, column * (thumbWidth + SheetGap),
                            (names.Count - 1 - row) * (thumbHeight + SheetGap), thumbWidth, thumbHeight);
                        done++;
                    }
                }
            } finally {
                EditorUtility.ClearProgressBar();
                camera.targetTexture = cameraTarget;
                cameraTransform.SetPositionAndRotation(cameraPosition, cameraRotation);
                if (sun != null) {
                    sun.transform.rotation = sunRotation;
                }
                DynamicGI.UpdateEnvironment();
                Object.DestroyImmediate(readback);
                Object.DestroyImmediate(encoded);
                target.Release();
                Object.DestroyImmediate(target);
            }

            var sheetTexture = new Texture2D(sheetWidth, sheetHeight, TextureFormat.RGB24, false);
            try {
                sheetTexture.SetPixels32(sheet);
                sheetTexture.Apply(false);
                string path = Path.Combine(folder, ContactSheetName);
                File.WriteAllBytes(path, sheetTexture.EncodeToPNG());
                Debug.Log($"Visual checks: {done} images and a contact sheet in {folder}. The sheet has a row per sun " +
                    $"({string.Join(", ", names)}) and a column per view.");
                return path;
            } finally {
                Object.DestroyImmediate(sheetTexture);
            }
        }

        /// <summary>A linear HDR colour as the display shows it after post-processing: clamped and sRGB-encoded.</summary>
        static Color32 Encode(Color linear) {
            return new Color(Mathf.Clamp01(linear.r), Mathf.Clamp01(linear.g), Mathf.Clamp01(linear.b), 1f).gamma;
        }

        /// <summary>Writes an image shrunk by an integer scale (each pixel the average of a square) into the sheet.</summary>
        static void AddThumbnail(Color[] linear, int width, int scale, Color32[] sheet, int sheetWidth, int x0, int y0,
            int thumbWidth, int thumbHeight) {
            float weight = 1f / (scale * scale);
            for (int y = 0; y < thumbHeight; y++) {
                for (int x = 0; x < thumbWidth; x++) {
                    Color sum = Color.clear;
                    for (int dy = 0; dy < scale; dy++) {
                        int rowStart = (y * scale + dy) * width + x * scale;
                        for (int dx = 0; dx < scale; dx++) {
                            sum += linear[rowStart + dx];
                        }
                    }
                    sheet[(y0 + y) * sheetWidth + x0 + x] = Encode(sum * weight);
                }
            }
        }

        static void OpenSceneOf(VisualCheckSet set) {
            if (set.Scene == null) {
                return;
            }
            string path = AssetDatabase.GetAssetPath(set.Scene);
            if (SceneManager.GetActiveScene().path == path) {
                return;
            }
            for (int i = 0; i < SceneManager.sceneCount; i++) {
                Scene scene = SceneManager.GetSceneAt(i);
                if (scene.isDirty) {
                    throw new InvalidOperationException(
                        $"'{scene.name}' has unsaved changes: save or discard them before rendering '{path}'.");
                }
            }
            EditorSceneManager.OpenScene(path, OpenSceneMode.Single);
        }

        static Light BrightestDirectionalLight() {
            Light brightest = null;
            foreach (Light light in Object.FindObjectsByType<Light>()) {
                if (light.type == LightType.Directional && (brightest == null || light.intensity > brightest.intensity)) {
                    brightest = light;
                }
            }
            return brightest;
        }

        static string FileName(string name) {
            foreach (char invalid in Path.GetInvalidFileNameChars()) {
                name = name.Replace(invalid, '_');
            }
            return name.Trim();
        }
    }
}
