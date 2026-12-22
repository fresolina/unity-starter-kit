using System.IO;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Leaves the library of the kit's own demo world (<c>lsk_plugin</c>) out of the builds of games, which have a world of their own or none.
    /// Two such libraries do not even link into one web player, as both bring Rust's own functions along. A project that builds the
    /// kit's network demo has the scripting define <c>STARTERKIT_DEMO_WORLD</c>, as <see cref="LskWorldApi"/> says.
    /// </summary>
    sealed class DemoWorldInBuilds : IPreprocessBuildWithReport {
        const bool Wanted =
#if STARTERKIT_DEMO_WORLD
            true;
#else
            false;
#endif

        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report) {
            foreach (PluginImporter plugin in PluginImporter.GetImporters(report.summary.platform)) {
                if (Path.GetFileNameWithoutExtension(plugin.assetPath) is "lsk_plugin" or "liblsk_plugin") plugin.SetIncludeInBuildDelegate(_ => Wanted);
            }
        }
    }
}
