using System.Collections.Generic;
using System.IO;
using System.Linq;
using Acurati.StarterKit.Editor;
using NUnit.Framework;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Acurati.StarterKit.Tests {
    public sealed class ProjectSetupTests {
        [Test]
        public void EverySetting_HasAnIdOfItsOwn_AndAReason() {
            List<ProjectSetup.Item> items = ProjectSetup.Check();
            CollectionAssert.AllItemsAreUnique(items.Select(i => i.Id));
            foreach (ProjectSetup.Item item in items) Assert.IsNotEmpty(item.Why, item.Id);
        }

        [Test]
        public void EverySetting_IsFoundInThisUnityVersion() {
            string[] missing = ProjectSetup.Check().Where(i => !i.CanChange).Select(i => $"{i.Id}: {i.Current}").ToArray();
            Assert.IsEmpty(missing);
        }

        [Test]
        public void ThePage_HasWhatTheBuildAndTheGameLookFor() {
            string page = File.ReadAllText(Path.Combine(PageFolder, "index.html"));
            StringAssert.Contains("BUILD_VERSION", page, "WebVersionStamp names the build there");
            StringAssert.Contains("window.gameLoading", page, "WebLoadingScreen calls it");
        }

        static string PageFolder =>
            Path.Combine(PackageInfo.FindForAssembly(typeof(ProjectSetup).Assembly).resolvedPath, "Editor/ProjectSetup/WebPage~");
    }
}
