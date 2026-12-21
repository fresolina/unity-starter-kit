using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Builds the demo from the command line: scripts/build-web.ps1 and scripts/quest-smoke.ps1 run these with
    /// -executeMethod. The output folder is the argument after <c>-demoOutput</c>. <see cref="Web"/> builds the active
    /// build profile, given with <c>-activeBuildProfile</c>.
    /// </summary>
    static class DemoBuild {
        public static void Web() {
            BuildProfile profile = BuildProfile.GetActiveBuildProfile();
            // Without one the build would have Unity's default page, and visitors would keep the build they have.
            if (profile == null) throw new BuildFailedException("A web build needs a build profile: pass -activeBuildProfile.");

            string output = Output("Builds/Web");
            Check(BuildTarget.WebGL, output, BuildPipeline.BuildPlayer(new BuildPlayerWithProfileOptions {
                buildProfile = profile,
                locationPathName = output,
            }));
        }

        public static void Quest() {
            string output = Output("Builds/Quest/demo.apk");
            DeleteGradleApks();
            // The splash camera asks URP for a final blit before the Quest tile-only renderer can present.
            bool splash = PlayerSettings.SplashScreen.show;
            try {
                PlayerSettings.SplashScreen.show = false;
                Check(BuildTarget.Android, output, BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                    scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                    locationPathName = output,
                    target = BuildTarget.Android,
                    options = BuildOptions.Development,
                }));
            } finally {
                PlayerSettings.SplashScreen.show = splash;
            }
        }

        // Gradle updates its own copy of the APK in place, and what a build replaces stays in the file as dead space: 1.4 GB for 159 MB of
        // contents once. Without that copy it packs a new one.
        static void DeleteGradleApks() {
            const string folder = "Library/Bee/Android/Prj/IL2CPP/Gradle/launcher/build/outputs/apk";
            if (!Directory.Exists(folder)) return; // No Android build yet.
            foreach (string apk in Directory.GetFiles(folder, "*.apk", SearchOption.AllDirectories)) {
                File.Delete(apk);
                Debug.Log($"[DemoBuild] Deleted Gradle's last APK, {apk}");
            }
        }

        /// <summary>A Windows player, to check in a build what differs from the Editor without a headset.</summary>
        public static void Windows() {
            string output = Output("Builds/Windows/demo.exe");
            Check(BuildTarget.StandaloneWindows64, output, BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = output,
                target = BuildTarget.StandaloneWindows64,
                options = BuildOptions.Development,
            }));
        }

        static string Output(string defaultOutput) {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, "-demoOutput");
            return i >= 0 && i + 1 < arguments.Length ? arguments[i + 1] : defaultOutput;
        }

        static void Check(BuildTarget target, string output, BuildReport report) {
            BuildSummary summary = report.summary;
            Debug.Log($"[DemoBuild] {target}: {summary.result}, {summary.totalErrors} errors, {summary.totalWarnings} warnings, "
                + $"{summary.totalSize / 1048576} MB, {summary.totalTime.TotalMinutes:F1} min, {output}");
            // Thrown, so that a batch mode Editor exits with a failure.
            if (summary.result != BuildResult.Succeeded) throw new BuildFailedException($"The {target} build failed: {summary.result}.");
        }
    }
}
