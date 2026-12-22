#if UNITY_EDITOR_WIN
using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using Acurati.StarterKit.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.TestTools;

namespace Acurati.StarterKit.Tests {
    /// <summary>
    /// A library of a few lines of Rust that changes while the Editor is open, as a game's does, built by the real cargo. It gives a
    /// number. A build takes about a second.
    /// </summary>
    public class WorldLibraryBuildTests {
        const string Library = "tiny_net", Package = "tiny-net";
        static readonly string[] s_code = { "Cargo.toml", "plugin/Cargo.toml", "plugin/src" };

        [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate uint Number();

        string _workspace;
        WorldLibraryBuild _build;

        [SetUp]
        public void SetUp() {
            if (WorldLibraryBuild.FindCargoHere() == null) Assert.Ignore("There is no cargo on this computer: https://rustup.rs");
            _workspace = Path.GetFullPath(FileUtil.GetUniqueTempPathInProject());
            Write("Cargo.toml", "[workspace]\nresolver = \"2\"\nmembers = [\"plugin\", \"server\"]\n");
            Write("plugin/Cargo.toml", $"[package]\nname = \"{Package}\"\nedition = \"2024\"\n\n[lib]\ncrate-type = [\"cdylib\"]\n");
            Write("server/Cargo.toml", "[package]\nname = \"tiny-server\"\nedition = \"2024\"\n");
            Write("server/src/main.rs", "fn main() {}\n");
            WriteNumber("1");
            Record();
            _build = new WorldLibraryBuild(Library, Package, Path.Combine(_workspace, "plugin/libraries.txt"));
        }

        [TearDown]
        public void TearDown() {
            if (_build == null) return;
            EditorApplication.playModeStateChanged -= _build.OnPlayModeStateChanged;
            EditorLibrary.Use(Library, null);
            File.Delete($"Library/WorldLibraries/{Library}.txt");
            // That this works shows that nothing holds what cargo made, either.
            Directory.Delete(_workspace, true);
        }

        void Write(string path, string text) {
            string file = Path.Combine(_workspace, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
        }

        void WriteNumber(string number, string more = "") => Write("plugin/src/lib.rs", "#[unsafe(no_mangle)]\npub extern \"C\" fn number() -> u32 {\n    " + number + "\n}\n" + more);

        /// <summary>Makes the code as it is now that of the committed library.</summary>
        void Record() => Write("plugin/libraries.txt", $"# A comment.\nfrom {string.Join(" ", s_code)}\ncode {SourceRecord.HashCode(_workspace, s_code)}\n");

        static Number Find(string function = "number") => Marshal.GetDelegateForFunctionPointer<Number>(EditorLibrary.Find(Library, function));

        static void ExpectBuilt() => LogAssert.Expect(LogType.Log, new Regex($"{Library} was built from its changed Rust code in [0-9.,]+ s"));

        [Test]
        public void ChangedCodeArrivesInTheSameEditor() {
            Assert.That(_build.HasChanged, Is.False);
            Assert.That(_build.Prepare(out string built) && built == null, "nothing to do");

            WriteNumber("2");
            Assert.That(_build.HasChanged, Is.True);
            ExpectBuilt();
            Assert.That(_build.Prepare(out built), Is.True);
            Assert.That(built, Is.EqualTo(Path.Combine(_workspace, "target", "debug")));
            Number two = Find();
            Assert.That(two(), Is.EqualTo(2));

            WriteNumber("3");
            ExpectBuilt();
            Assert.That(_build.Prepare(out built), Is.True);
            Assert.That(Find()(), Is.EqualTo(3));
            Assert.That(two(), Is.EqualTo(2), "a world of the last play session can still call it");
            using (File.Open(Path.Combine(built, Library + ".dll"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }

            WriteNumber("1");
            Assert.That(_build.Prepare(out built) && built == null, "it is the committed library's code again");
            Assert.Throws<DllNotFoundException>(() => Find(), "the project's own is used, which this library has none of");
        }

        [Test]
        public void TheSameCodeIsBuiltOnce() {
            WriteNumber("2");
            ExpectBuilt();
            Assert.That(_build.Prepare(out string built), Is.True);

            // Another object, as after a script reload or in the next Editor.
            Func<string> cargo = _build.FindCargo;
            _build = new WorldLibraryBuild(Library, Package, Path.Combine(_workspace, "plugin/libraries.txt")) { FindCargo = () => throw new AssertionException("cargo was asked for") };
            Assert.That(_build.Prepare(out string again), Is.True);
            Assert.That(again, Is.EqualTo(built));
            Assert.That(Find()(), Is.EqualTo(2));

            File.Delete(Path.Combine(built, Library + ".dll"));
            _build.FindCargo = cargo;
            Assert.That(_build.Prepare(out built), Is.True);
            Assert.That(File.Exists(Path.Combine(built, Library + ".dll")), "what is gone is made again");
        }

        [Test]
        public void CodeThatDoesNotCompileIsToldAndTheOldLibraryStays() {
            WriteNumber("2");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);

            WriteNumber("\"three\"");
            LogAssert.Expect(LogType.Error, new Regex(@"\Aerror\[E0308\]: mismatched types\n --> plugin\\src\\lib\.rs:3:5\n[\s\S]*\n3 \|     ""three""\n.* expected `u32`, found `&str`\z"));
            Assert.That(_build.Prepare(out string built), Is.False);
            Assert.That(built, Is.Null);
            Assert.That(Find()(), Is.EqualTo(2));
            Assert.That(_build.Prepare(out _), Is.False, "asked again at the same press of Play: no, but the errors are told once");
            LogAssert.NoUnexpectedReceived();

            WriteNumber("3");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True, "mended");
            Assert.That(Find()(), Is.EqualTo(3));
        }

        [Test]
        public void AMistakeInACargoTomlIsTold() {
            Write("plugin/Cargo.toml", "[package\n");
            LogAssert.Expect(LogType.Error, new Regex(@"\Aerror: .*\n --> plugin\\Cargo\.toml:1:9\n[\s\S]*\[package\n"));
            Assert.That(_build.Prepare(out _), Is.False);
        }

        [Test]
        public void WarningsAreShownOncePerBuild() {
            WriteNumber("2", "fn spare() {}\n");
            LogAssert.Expect(LogType.Warning, new Regex(@"\Awarning: function `spare` is never used\n --> plugin\\src\\lib\.rs:5:4\n"));
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            LogAssert.NoUnexpectedReceived();

            // cargo is asked again, but finds nothing to compile. It repeats its warnings then.
            File.Delete($"Library/WorldLibraries/{Library}.txt");
            Assert.That(_build.Prepare(out _), Is.True);
            LogAssert.NoUnexpectedReceived();
        }

        [Test]
        public void AProgramIsBuiltWithTheLibrary() {
            WriteNumber("2");
            ExpectBuilt();
            Assert.That(_build.Prepare(out string built, "tiny-server"), Is.True);
            string server = Path.Combine(built, "tiny-server.exe");
            Assert.That(File.Exists(server));

            Func<string> cargo = _build.FindCargo;
            _build.FindCargo = () => throw new AssertionException("cargo was asked for");
            Assert.That(_build.Prepare(out _, "tiny-server"), Is.True);
            Assert.That(_build.Prepare(out _), Is.True, "without the server, as the Play button asks after a game's own script did");

            _build.FindCargo = cargo;
            DateTime before = File.GetLastWriteTimeUtc(server);
            Write("server/src/main.rs", "fn main() { println!(\"changed\"); }\n");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _, "tiny-server"), Is.True);
            Assert.That(File.GetLastWriteTimeUtc(server), Is.GreaterThan(before), "its own code has changed, of which the record knows nothing");
        }

        [Test]
        public void TheBuildKnowsItsCodesHash() {
            WriteNumber("u32::from_str_radix(option_env!(\"LSK_TRIAL\").unwrap_or(\"\"), 16).unwrap_or(0)");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.That(Find()().ToString("x8"), Is.EqualTo(SourceRecord.HashCode(_workspace, s_code).Substring(0, 8)));
        }

        [Test]
        public void ACancelledBuildEndsWithAllItHasStarted() {
            WriteNumber("2");
            // Something slow: cargo runs a crate's build script and waits for it.
            string started = Path.Combine(_workspace, "started.txt");
            Write("plugin/build.rs", "fn main() {\n    std::fs::write(\"../started.txt\", std::process::id().to_string()).unwrap();\n    std::thread::sleep(std::time::Duration::from_secs(60));\n}\n");
            _build.ShowProgress = (_, _, _) => File.Exists(started) && new FileInfo(started).Length > 0;
            LogAssert.Expect(LogType.Warning, new Regex("The build of tiny_net was cancelled"));
            Assert.That(_build.Prepare(out string built), Is.False);
            Assert.That(built, Is.Null);

            int script = int.Parse(File.ReadAllText(started));
            var patience = Stopwatch.StartNew();
            while (Process.GetProcesses().Any(process => process.Id == script) && patience.Elapsed.TotalSeconds < 5) Thread.Sleep(20);
            Assert.That(Process.GetProcesses().Any(process => process.Id == script), Is.False, "the build script still runs");
        }

        [Test]
        public void WithoutCargoTheLibraryIsUsedAsCommitted() {
            WriteNumber("2");
            _build.FindCargo = () => null;
            LogAssert.Expect(LogType.Warning, new Regex("The Rust code of tiny_net has changed, but it cannot be built here"));
            Assert.That(_build.Prepare(out string built) && built == null);
        }

        [Test]
        public void WithoutAUsableRecordTheLibraryIsUsedAsCommitted() {
            Write("plugin/libraries.txt", "from Cargo.toml race/src\ncode 0\n");
            Expect(@"race/src is not in .*");
            Write("plugin/libraries.txt", "# Nothing in it.\n");
            Expect("does not say what code it is the record of");
            File.Delete(Path.Combine(_workspace, "plugin/libraries.txt"));
            Expect(@"There is no .*plugin\\libraries\.txt");

            void Expect(string problem) {
                LogAssert.Expect(LogType.Warning, new Regex(problem + ".*, and the library is used as committed"));
                Assert.That(_build.HasChanged, Is.False);
                Assert.That(_build.Prepare(out string built) && built == null);
            }
        }

        [Test]
        public void ABuildOfTheGameStopsWhileTheLibraryIsOfOtherCode() {
            Assert.DoesNotThrow(_build.CheckForBuild);
            WriteNumber("2");
            Assert.That(() => _build.CheckForBuild(), Throws.TypeOf<BuildFailedException>().With.Message.Contains("tiny_net are not of the Rust code as it is"));
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.Throws<BuildFailedException>(_build.CheckForBuild, "a quick build is for this Editor alone");
            Record();
            Assert.DoesNotThrow(_build.CheckForBuild);
            File.Delete(Path.Combine(_workspace, "plugin/libraries.txt"));
            Assert.Throws<BuildFailedException>(_build.CheckForBuild, "nothing tells");
        }

        [Test]
        public void AnotherCommitOfTheKitIsAChange() {
            string record = File.ReadAllText(Path.Combine(_workspace, "plugin/libraries.txt"));
            const string Commit = "c3825848c466b8a9570bfca2487a88f4bb8eae06", Other = "4ccd7b5b8a9570bfca2487a88f4bb8eae06c3825";
            static string Crate(string name, string commit) => $"[[package]]\nname = \"{name}\"\nversion = \"0.1.0\"\n"
                + (commit == null ? "" : $"source = \"git+https://github.com/fresolina/unity-starter-kit.git?rev={commit}#{commit}\"\n") + "\n";

            Write("plugin/libraries.txt", record + $"kit 0\nkit-commit {Commit}\n");
            Write("Cargo.lock", "version = 4\n\n" + Crate("lsk-destruction", Commit) + Crate("lsk-net", Commit) + Crate("tiny-net", null));
            Assert.That(_build.HasChanged, Is.False);
            Write("Cargo.lock", "version = 4\n\n" + Crate("lsk-destruction", Other) + Crate("lsk-net", Other) + Crate("tiny-net", null));
            Assert.That(_build.HasChanged, Is.True, "another commit");
            Write("Cargo.lock", "version = 4\n\n" + Crate("lsk-destruction", Commit) + Crate("lsk-net", null) + Crate("tiny-net", null));
            Assert.That(_build.HasChanged, Is.True, "one crate from a folder");
            Write("Cargo.lock", "version = 4\n\n" + Crate("lsk-destruction", null) + Crate("lsk-net", null) + Crate("tiny-net", null));
            Write("plugin/libraries.txt", record + "kit 0\nkit-commit none\n");
            Assert.That(_build.HasChanged, Is.True, "from a folder then and now, but only cargo knows whether it is the same");
        }

        /// <summary>As Unity does with C# that does not compile, also when a script asks for play mode.</summary>
        [UnityTest]
        public IEnumerator PlayModeDoesNotStartWithCodeThatDoesNotCompile() {
            WriteNumber("nothing");
            _build.EndsBatchMode = false;
            EditorApplication.playModeStateChanged += _build.OnPlayModeStateChanged;
            LogAssert.Expect(LogType.Error, new Regex(@"\Aerror\[E0425\]: cannot find value `nothing`"));
            LogAssert.Expect(LogType.Error, new Regex("Play mode does not start"));
            EditorApplication.EnterPlaymode();
            for (int i = 0; i < 20; i++) {
                yield return null;
                Assert.That(EditorApplication.isPlaying, Is.False);
            }
            Assert.That(EditorApplication.isPlayingOrWillChangePlaymode, Is.False);
        }
    }
}
#endif
