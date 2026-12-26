using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Acurati.Demo.Tests {
    /// <summary>What a scene with a GI Selector shows in the Editor.</summary>
    public sealed class GiSelectorTests {
        const string Playground = "Assets/Playground/Playground.unity";

        [TearDown]
        public void CloseScene() => EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

        // As the Test Runner does after a run, which raises no sceneOpened. With their original materials left on, the scene's bake
        // looked out of date, and one made then was wrong.
        [Test]
        public void AScenePutBackShowsItsSolutionsMaterials() {
            EditorSceneManager.RestoreSceneManagerSetup(new[] { new SceneSetup { path = Playground, isActive = true, isLoaded = true } });

            var selector = Object.FindAnyObjectByType<GiSelector>();
            string[] shaders = Object.FindObjectsByType<MeshRenderer>(FindObjectsInactive.Include)
                .SelectMany(r => r.sharedMaterials).Where(m => m != null).Select(m => m.shader.name).Distinct().ToArray();
            Assert.That(shaders, Has.Member(GiMaterials.LitShader(selector.Selected)));
            foreach (GiSelector.Solution other in System.Enum.GetValues(typeof(GiSelector.Solution))) {
                if (other != selector.Selected) Assert.That(shaders, Has.No.Member(GiMaterials.LitShader(other)));
            }
        }
    }
}
