using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Writes version.json into a web build made with the AcuratiPwa template: a new name for the build and the files
    /// it consists of. The page compares the name with the build it has and offers to download these files. The name is
    /// also written into index.html, which tells the page of this build from an earlier one's.
    /// </summary>
    class WebVersionStamp : IPostprocessBuildWithReport {
        const string Template = ProjectSetup.WebTemplate;
        const string FileName = "version.json";

        public int callbackOrder => 0;

        public void OnPostprocessBuild(BuildReport report) {
            if (report.summary.platform != BuildTarget.WebGL || PlayerSettings.WebGL.template != Template) return;

            string root = Path.GetFullPath(report.summary.outputPath);
            string version = Guid.NewGuid().ToString("N");
            string pagePath = Path.Combine(root, "index.html");
            string page = File.ReadAllText(pagePath).Replace("BUILD_VERSION", version);
            File.WriteAllText(pagePath, page);

            var manifest = new Manifest {
                version = version,
                files = Directory.GetFiles(root, "*", SearchOption.AllDirectories)
                    .Select(file => new Entry {
                        path = file.Substring(root.Length + 1).Replace('\\', '/'),
                        size = new FileInfo(file).Length,
                    })
                    // The service worker is the browser's own to fetch. Build/ can still hold an earlier build's files.
                    .Where(file => file.path != FileName && file.path != "ServiceWorker.js")
                    .Where(file => !file.path.StartsWith("Build/") || page.Contains(Path.GetFileName(file.path)))
                    .ToArray(),
            };
            File.WriteAllText(Path.Combine(root, FileName), JsonUtility.ToJson(manifest, true));
        }

        [Serializable]
        class Manifest {
            public string version;
            public Entry[] files;
        }

        [Serializable]
        struct Entry {
            public string path;
            public long size;
        }
    }
}
