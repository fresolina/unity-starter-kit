using System;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Acurati.Demo.Editor {
    /// <summary>
    /// Builds the demo from the command line: scripts/build-web.ps1 and scripts/quest-smoke.ps1 run these with
    /// -executeMethod. The output folder is the argument after <c>-demoOutput</c>.
    /// </summary>
    static class DemoBuild {
        public static void Web() => Build(BuildTarget.WebGL, "Builds/Web", BuildOptions.None);

        public static void Quest() => Build(BuildTarget.Android, "Builds/Quest/demo.apk", BuildOptions.Development);

        static void Build(BuildTarget target, string defaultOutput, BuildOptions options) {
            string[] arguments = Environment.GetCommandLineArgs();
            int i = Array.IndexOf(arguments, "-demoOutput");
            string output = i >= 0 && i + 1 < arguments.Length ? arguments[i + 1] : defaultOutput;

            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
                scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray(),
                locationPathName = output,
                target = target,
                options = options,
            });
            BuildSummary summary = report.summary;
            Debug.Log($"[DemoBuild] {target}: {summary.result}, {summary.totalErrors} errors, {summary.totalWarnings} warnings, "
                + $"{summary.totalSize / 1048576} MB, {summary.totalTime.TotalMinutes:F1} min, {output}");
            // Thrown, so that a batch mode Editor exits with a failure.
            if (summary.result != BuildResult.Succeeded) throw new BuildFailedException($"The {target} build failed: {summary.result}.");
        }
    }
}
