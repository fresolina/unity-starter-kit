using System.Linq;
using Acurati.StarterKit.Editor;
using NUnit.Framework;

namespace Acurati.Demo.Tests {
    /// <summary>
    /// Holds the demo to the settings the starter kit gives to games. Settings made better here would otherwise stay here.
    /// </summary>
    public sealed class DemoSettingsTests {
        [Test]
        public void TheDemo_HasTheSettingsTheKitRecommends() {
            string[] different = ProjectSetup.Check().Where(i => i.Differs && !i.Kept)
                .Select(i => $"{i.Id}: {i.Current}, the kit recommends {i.Recommended}").ToArray();
            Assert.IsEmpty(different, "Change ProjectSetup.cs or WebPage~ in the package as well, so that games get it, or add the setting and why to " +
                ProjectSetup.KeptFile + ".");
        }

        [TestCase("Web - Desktop - Release")]
        [TestCase("Web - Mobile - Release")]
        [TestCase("Web - Gallery - Release")]
        public void AWebBuildProfile_WithPlayerSettingsOfItsOwn_IsCheckedToo(string profile) {
            string id = $"Assets/Settings/Build Profiles/{profile}.asset.webGLTemplate";
            ProjectSetup.Item page = ProjectSetup.Check().SingleOrDefault(i => i.Id == id);
            Assert.IsNotNull(page, "the build uses the profile's settings, not the project's");
            Assert.AreEqual(ProjectSetup.WebTemplate, page.Current);
        }
    }
}
