using System.IO;
using System.Linq;
using Acurati.StarterKit.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Acurati.StarterKit.Tests {
    /// <summary>A scene with a crate, and with a stack: a prefab that holds a rock, which is a model, and a red crate, which is a variant of the crate.</summary>
    public class SourceFilesTests {
        const string Folder = "Assets/Source Files Test";
        const string Crate = Folder + "/Crate.prefab", RedCrate = Folder + "/Red Crate.prefab", Rock = Folder + "/Rock.obj", Stack = Folder + "/Stack.prefab";
        const string Guide = Folder + "/Guide.asset";

        Scene _scene;
        GameObject _crate, _stack;
        SourceFiles _files;

        [SetUp]
        public void SetUp() {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(Rock, "v 0 0 0\nv 1 0 0\nv 0 1 0\nf 1 2 3\n");
            Refresh();
            Save(new GameObject("Crate", typeof(BoxCollider)), Crate);
            Save(Instantiate(Crate), RedCrate);
            var stack = new GameObject("Stack");
            foreach (string path in new[] { RedCrate, Rock }) Instantiate(path).transform.SetParent(stack.transform);
            Save(stack, Stack);

            _scene = EditorSceneManager.NewPreviewScene();
            SceneManager.MoveGameObjectToScene(_crate = Instantiate(Crate), _scene);
            SceneManager.MoveGameObjectToScene(_stack = Instantiate(Stack), _scene);
            _files = new SourceFiles();
        }

        [TearDown]
        public void TearDown() {
            EditorSceneManager.ClosePreviewScene(_scene);
            AssetDatabase.DeleteAsset(Folder);
        }

        static void Refresh() => AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);

        static GameObject Instantiate(string path) => (GameObject)PrefabUtility.InstantiatePrefab(AssetDatabase.LoadAssetAtPath<GameObject>(path));

        static void Save(GameObject made, string path) {
            PrefabUtility.SaveAsPrefabAsset(made, path);
            Object.DestroyImmediate(made);
        }

        void AddScene() {
            foreach (GameObject root in _scene.GetRootGameObjects()) _files.AddParts(root);
        }

        [Test]
        public void AScenesPrefabsComeWithAllThatTheyAreMadeFrom_AndWithTheirMetas() {
            AddScene();
            // Nothing in a model gives it a collider, only its settings do.
            Assert.That(_files.Paths, Is.EqualTo(new[] { Crate, Crate + ".meta", RedCrate, RedCrate + ".meta", Rock + ".meta", Stack, Stack + ".meta" }));
            Assert.That(_files.Lost, Is.Empty);

            _files.AddPart(_stack.GetComponentInChildren<MeshFilter>());
            Assert.That(_files.Paths, Does.Contain(Rock), "it is where the model has it");
        }

        [Test]
        public void WhatIsNotInTheProjectsAssetsHasNoMeta() {
            _files.AddFile("ProjectSettings/TagManager.asset");
            _files.AddAsset(AssetDatabase.LoadMainAssetAtPath("Packages/com.acurati.starter-kit/package.json"));
            _files.AddAsset(Resources.GetBuiltinResource<Mesh>("Cube.fbx"));
            Assert.That(_files.Paths, Is.EqualTo(new[] { "Packages/packages-lock.json", "ProjectSettings/TagManager.asset" }));
        }

        /// <summary>Unity leaves out what it does not find: the stack would be a rock alone.</summary>
        [Test]
        public void ThingsWhosePrefabIsGoneAreLost_AlsoInOtherPrefabs() {
            LogAssert.ignoreFailingMessages = true; // Unity tells about it too.
            AssetDatabase.DeleteAsset(Crate);
            AddScene();
            Assert.That(_files.Lost.Select(lost => lost.what).Distinct(), Is.EqualTo(new[] { "its prefab" }));
            Assert.That(_files.Lost.Select(lost => ((Transform)lost.thing).root.name), Is.EqualTo(new[] { "Crate", "Stack" }));
        }

        [Test]
        public void AThingWhoseScriptIsGoneIsLost() {
            const string Actor = Folder + "/Actor.prefab";
            Save(new GameObject("Actor", typeof(DialogueActor)), Actor);
            string script = AssetDatabase.AssetPathToGUID("Packages/com.acurati.starter-kit/Runtime/Dialogue/DialogueActor.cs");
            File.WriteAllText(Actor, File.ReadAllText(Actor).Replace(script, "0123456789abcdef0123456789abcdef"));
            Refresh();
            var actor = AssetDatabase.LoadAssetAtPath<GameObject>(Actor);
            _files.AddParts(actor);
            Assert.That(_files.Lost, Is.EqualTo(new[] { ((Object)actor.transform, "a script") }));
        }

        [Test]
        public void AFieldWhoseFileIsGoneIsLost_AndAnEmptyOneIsNot() {
            AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<Speaker>(), Guide);
            var actor = _crate.AddComponent<DialogueActor>();
            Speaker Follow() => _files.Follow<Speaker>(new SerializedObject(actor).FindProperty("_speaker"));
            Assert.That(Follow(), Is.Null);
            Assert.That(_files.Paths, Is.Empty);
            Assert.That(_files.Lost, Is.Empty);

            actor.Speaker = AssetDatabase.LoadAssetAtPath<Speaker>(Guide);
            Assert.That(Follow(), Is.EqualTo(actor.Speaker));
            Assert.That(_files.Paths, Is.EqualTo(new[] { Guide, Guide + ".meta" }));

            byte[] asset = File.ReadAllBytes(Guide), meta = File.ReadAllBytes(Guide + ".meta");
            AssetDatabase.DeleteAsset(Guide);
            Assert.That(Follow() == null);
            Assert.That(_files.Lost, Is.EqualTo(new[] { ((Object)actor, "Speaker") }));

            File.WriteAllBytes(Guide, asset);
            File.WriteAllBytes(Guide + ".meta", meta);
            Refresh();
            Assert.That(actor.Speaker == null, "Unity finds it again by itself now: Follow need not");
            Assert.That(Follow(), Is.EqualTo(AssetDatabase.LoadAssetAtPath<Speaker>(Guide)));
        }

        [Test]
        public void FilesWithChangesThatAreNotSavedAreFound() {
            // As much as Unity takes for a scene.
            const string Level = Folder + "/Level.unity";
            File.WriteAllText(Level, "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n");
            Refresh();
            _files.AddFile(Level);
            AddScene();
            Assert.That(_files.FindUnsaved(), Is.Empty);

            Scene open = EditorSceneManager.OpenScene(Level, OpenSceneMode.Additive);
            PrefabStage prefabMode = PrefabStageUtility.OpenPrefab(RedCrate);
            try {
                Assert.That(_files.FindUnsaved(), Is.Empty);
                EditorSceneManager.MarkSceneDirty(open);
                EditorSceneManager.MarkSceneDirty(prefabMode.scene);
                EditorUtility.SetDirty(AssetDatabase.LoadAssetAtPath<GameObject>(Crate));
                Assert.That(_files.FindUnsaved(), Is.EqualTo(new[] { Crate, Level, RedCrate }));
            } finally {
                prefabMode.ClearDirtiness();
                StageUtility.GoToMainStage();
                EditorSceneManager.CloseScene(open, true);
            }
        }
    }
}
