#if UNITY_EDITOR_WIN
using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Acurati.StarterKit.Tests {
    /// <summary>Two libraries of the package take turns as versions of one.</summary>
    public class EditorLibraryTests {
        const string Library = "editor_library_test";
        /// <summary>What only the first version has, and only the second.</summary>
        const string First = "lsk_world_abi", Second = "lskt_world_abi";

        static string Package => PackageInfo.FindForAssembly(typeof(EditorLibrary).Assembly).resolvedPath;
        static string FirstVersion => Path.Combine(Package, "Runtime/Network/Plugins/x86_64/lsk_plugin.dll");
        static string SecondVersion => Path.Combine(Package, "Tests/Editor/Plugins/x86_64/lsk_test.dll");

        string _file;

        [SetUp]
        public void SetUp() {
            _file = Path.GetFullPath(FileUtil.GetUniqueTempPathInProject()) + ".dll";
            Become(FirstVersion);
            EditorLibrary.Use(Library, _file);
        }

        [TearDown]
        public void TearDown() {
            EditorLibrary.Use(Library, null);
            File.Delete(_file);
        }

        /// <summary>Overwrites the file as a build does, which fails when anything holds it.</summary>
        void Become(string version) => File.WriteAllBytes(_file, File.ReadAllBytes(version));

        static string FileOf(IntPtr function) => Process.GetCurrentProcess().Modules.Cast<ProcessModule>()
            .Single(module => (long)function >= (long)module.BaseAddress && (long)function < (long)module.BaseAddress + module.ModuleMemorySize).FileName;

        [Test]
        public void TheProjectsOwnPluginIsUsedThroughACopy() {
            string file = FileOf(EditorLibrary.Find("lsk_plugin", First));
            Assert.That(file, Does.StartWith(Path.GetFullPath(EditorLibrary.Folder)).And.Contain("lsk_plugin-"));
            Assert.That(File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(FirstVersion)));
        }

        [Test]
        public void AChangedFileIsLoadedAnew() {
            IntPtr first = EditorLibrary.Find(Library, First);
            Assert.That(EditorLibrary.Find(Library, First), Is.EqualTo(first));
            Become(SecondVersion);
            Assert.That(EditorLibrary.Find(Library, Second), Is.Not.EqualTo(IntPtr.Zero));
            Assert.Throws<EntryPointNotFoundException>(() => EditorLibrary.Find(Library, First));
            Become(FirstVersion);
            Assert.That(EditorLibrary.Find(Library, First), Is.EqualTo(first), "the same content is the same copy");
        }

        [Test]
        public void APlaySessionKeepsTheLibraryItBeganWith() {
            EditorLibrary.Find(Library, First);
            Become(SecondVersion);
            EditorLibrary.BeginPlaySession();
            IntPtr second = EditorLibrary.Find(Library, Second, playing: true);
            Become(FirstVersion);
            Assert.That(EditorLibrary.Find(Library, Second, playing: true), Is.EqualTo(second), "the file has changed");
            EditorLibrary.Use(Library, FirstVersion);
            Assert.That(EditorLibrary.Find(Library, Second, playing: true), Is.EqualTo(second), "it is to be another file");
            EditorLibrary.ForgetStatics();
            Assert.That(EditorLibrary.Find(Library, Second, playing: true), Is.EqualTo(second), "scripts were reloaded");

            Assert.That(EditorLibrary.Find(Library, First, playing: false), Is.Not.EqualTo(IntPtr.Zero), "in edit mode again");
            Become(SecondVersion);
            EditorLibrary.Use(Library, _file);
            EditorLibrary.BeginPlaySession();
            Assert.That(EditorLibrary.Find(Library, Second, playing: true), Is.EqualTo(second), "the next session");
        }

        [Test]
        public void WhatIsNotThereThrowsAsWithDllImport() {
            Assert.Throws<EntryPointNotFoundException>(() => EditorLibrary.Find(Library, "no_such_function"));
            Assert.Throws<DllNotFoundException>(() => EditorLibrary.Find("no_such_library", First));
            string text = _file + ".txt";
            EditorLibrary.Use(Library, text);
            Assert.That(Assert.Throws<DllNotFoundException>(() => EditorLibrary.Find(Library, First)).Message, Does.Contain(text), "no such file");
            File.WriteAllText(text, "not a library");
            Assert.That(Assert.Throws<DllNotFoundException>(() => EditorLibrary.Find(Library, First)).Message, Does.Contain(text), "no library");
            File.Delete(text);
        }

        [Test]
        public void CopiesThatNothingHoldsAreDeleted() {
            string first = FileOf(EditorLibrary.Find(Library, First)), old = Path.Combine(EditorLibrary.Folder, Library + "-of-an-earlier-editor.dll");
            File.WriteAllText(old, "");
            Become(SecondVersion);
            EditorLibrary.Find(Library, Second);
            Assert.That(File.Exists(old), Is.False);
            Assert.That(File.Exists(first), "worlds may still call it");
        }

        [Test]
        public void ALibraryWhoseFileIsGoneStillWorks() {
            IntPtr first = EditorLibrary.Find(Library, First);
            File.Delete(_file);
            Assert.That(EditorLibrary.Find(Library, First), Is.EqualTo(first));
        }
    }
}
#endif
