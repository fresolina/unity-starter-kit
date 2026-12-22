#if UNITY_EDITOR_WIN
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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
        const string Library = "tiny_net", Package = "tiny-net", Memory = "Library/WorldLibraries/" + Library + ".txt";
        /// <summary>Two commits of the starter kit.</summary>
        const string Commit = "c3825848c466b8a9570bfca2487a88f4bb8eae06", Other = "4ccd7b5b8a9570bfca2487a88f4bb8eae06c3825";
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
            File.Delete(Memory);
            // That this works shows that nothing holds what cargo made, either.
            Directory.Delete(_workspace, true);
        }

        void Write(string path, string text) {
            string file = Path.Combine(_workspace, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
        }

        void WriteNumber(string number, string more = "") => Write("plugin/src/lib.rs", "#[unsafe(no_mangle)]\npub extern \"C\" fn number() -> u32 {\n    " + number + "\n}\n" + more);

        /// <summary>Makes the code as it is now that of the committed libraries, and these files the libraries.</summary>
        void Record(params string[] libraries) => Write("plugin/libraries.txt", $"# A comment.\nfrom {string.Join(" ", s_code)}\ncode {SourceRecord.HashCode(_workspace, s_code)}\n"
            + string.Concat(libraries.Select(library => $"file {SourceRecord.HashFile(Path.Combine(_workspace, library))} {library}\n")));

        /// <summary>The record of a game, whose libraries have the starter kit's code in them too.</summary>
        void RecordKit(string commit) {
            Record();
            File.AppendAllText(Path.Combine(_workspace, "plugin/libraries.txt"), $"kit 0\nkit-commit {commit}\n");
        }

        /// <summary>A Cargo.lock with these crates of the starter kit: name, and commit or null for one from a folder.</summary>
        void Lock(params (string name, string commit)[] crates) => Write("Cargo.lock", "version = 4\n\n" + string.Concat(crates.Select(crate => $"[[package]]\nname = \"{crate.name}\"\nversion = \"0.1.0\"\n"
            + (crate.commit == null ? "" : $"source = \"git+https://github.com/fresolina/unity-starter-kit.git?rev={crate.commit}#{crate.commit}\"\n") + "\n")));

        static Number Find(string function = "number") => Marshal.GetDelegateForFunctionPointer<Number>(EditorLibrary.Find(Library, function));

        static void ExpectBuilt() => LogAssert.Expect(LogType.Log, new Regex($"{Library} was built from its Rust code in [0-9.,]+ s"));

        /// <summary>
        /// Presses Play in a game whose own handler comes first. Says whether play mode would start, and does not let it: a test has no use for it.
        /// </summary>
        bool PressPlay(Action game = null) {
            bool starts = false;
            void Game(PlayModeStateChange change) {
                if (change == PlayModeStateChange.ExitingEditMode) game?.Invoke();
            }
            void Refuse(PlayModeStateChange change) {
                if (change != PlayModeStateChange.ExitingEditMode) return;
                starts = EditorApplication.isPlayingOrWillChangePlaymode;
                EditorApplication.isPlaying = false;
            }
            Action<PlayModeStateChange>[] handlers = { Game, _build.OnPlayModeStateChanged, Refuse };
            _build.EndsBatchMode = false;
            foreach (var handler in handlers) EditorApplication.playModeStateChanged += handler;
            // It calls them at once.
            EditorApplication.EnterPlaymode();
            foreach (var handler in handlers) EditorApplication.playModeStateChanged -= handler;
            return starts;
        }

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
        public void CodeThatIsSavedWhileCargoWorksDoesNotCountAsBuilt() {
            // cargo runs this before it compiles the library: it waits until the code has been saved again.
            Write("plugin/build.rs", "fn main() {\n    while !std::path::Path::new(\"../saved\").exists() {\n        std::thread::sleep(std::time::Duration::from_millis(5));\n    }\n}\n");
            _build.ShowProgress = (_, _, _) => {
                if (!File.Exists(Path.Combine(_workspace, "saved"))) {
                    WriteNumber("3");
                    Write("saved", "");
                }
                return false;
            };
            WriteNumber("2");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.That(Find()(), Is.EqualTo(3), "what was built is used all the same");

            WriteNumber("2");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.That(Find()(), Is.EqualTo(2), "the change was taken back");
        }

        [Test]
        public void WhatCannotBeWrittenDownIsUsedAndCargoIsAskedAgain() {
            WriteNumber("2");
            Directory.CreateDirectory(Path.GetDirectoryName(Memory));
            using (File.Open(Memory, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
                ExpectBuilt();
                Assert.That(_build.Prepare(out _), Is.True);
                Assert.That(Find()(), Is.EqualTo(2));
            }
            int asked = 0;
            _build.FindCargo = () => {
                asked++;
                return WorldLibraryBuild.FindCargoHere();
            };
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.That(asked, Is.EqualTo(1));
            Assert.That(Find()(), Is.EqualTo(2));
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
            File.Delete(Memory);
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

        /// <summary>The number is another one with other code, and with another commit of the starter kit.</summary>
        [Test]
        public void TheBuildKnowsANumberOfItsCode() {
            RecordKit(Commit);
            Lock(("lsk-net", Commit));
            WriteNumber("u32::from_str_radix(option_env!(\"LSK_TRIAL\").unwrap_or(\"\"), 16).unwrap_or(0)");
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            string code = $"{SourceRecord.HashCode(_workspace, s_code)} {Commit}";
            Assert.That(Find()().ToString("x8"), Is.EqualTo(SourceRecord.Hash(Encoding.UTF8.GetBytes(code)).Substring(0, 8)));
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
            LogAssert.Expect(LogType.Warning, new Regex("tiny_net is not of the Rust code as it is, and cannot be built here"));
            Assert.That(_build.Prepare(out string built) && built == null);
        }

        [Test]
        public void WithoutAUsableRecordTheLibraryIsUsedAsCommitted() {
            Write("plugin/libraries.txt", "from Cargo.toml race/src\ncode 0\n");
            Expect(@"race/src is not in .*");
            Write("plugin/libraries.txt", "from Cargo.toml <<<|>>>\ncode 0\n");
            Expect(@"<<<\|>>> is not in .*");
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
            using (File.Open(Path.Combine(_workspace, "plugin/src/lib.rs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                Assert.That(() => _build.CheckForBuild(), Throws.TypeOf<BuildFailedException>().With.Message.Contains("lib.rs"));
            }
            File.Delete(Path.Combine(_workspace, "plugin/libraries.txt"));
            Assert.Throws<BuildFailedException>(_build.CheckForBuild, "nothing tells");
        }

        [Test]
        public void AnotherLibraryThanTheRecordedOneIsAChange() {
            const string Dll = "plugins/tiny_net.dll", Web = "plugins/libtiny_net.a";
            Write(Dll, "The Editor's.");
            Write(Web, "The browser's.");
            Record(Dll, Web);
            Assert.That(_build.HasChanged, Is.False);
            Assert.DoesNotThrow(_build.CheckForBuild);

            Write(Web, "Of other code.");
            Assert.That(_build.HasChanged, Is.False, "the Editor does not use it");
            Assert.That(() => _build.CheckForBuild(), Throws.TypeOf<BuildFailedException>().With.Message.Contains(@"plugins\libtiny_net.a"));

            Record(Dll, Web);
            Write(Dll, "Of other code.");
            Assert.That(_build.HasChanged, Is.True);
            Assert.That(() => _build.CheckForBuild(), Throws.TypeOf<BuildFailedException>().With.Message.Contains(@"plugins\tiny_net.dll"));
            ExpectBuilt();
            Assert.That(_build.Prepare(out _), Is.True);
            Assert.That(Find()(), Is.EqualTo(1), "built from the code as it is");
            File.Delete(Path.Combine(_workspace, Dll));
            Assert.That(_build.HasChanged, Is.True, "it is gone");
            Assert.Throws<BuildFailedException>(_build.CheckForBuild);
        }

        [Test]
        public void AnotherCommitOfTheKitIsAChange() {
            RecordKit(Commit);
            Lock(("lsk-destruction", Commit), ("lsk-net", Commit), ("tiny-net", null));
            Assert.That(_build.HasChanged, Is.False);
            Lock(("lsk-destruction", Other), ("lsk-net", Other), ("tiny-net", null));
            Assert.That(_build.HasChanged, Is.True, "another commit");
            Assert.Throws<BuildFailedException>(_build.CheckForBuild);
            Lock(("lsk-destruction", Commit), ("lsk-net", null), ("tiny-net", null));
            Assert.That(_build.HasChanged, Is.True, "one crate from a folder");

            RecordKit("none");
            Lock(("lsk-destruction", null), ("lsk-net", null), ("tiny-net", null));
            Assert.That(_build.HasChanged, Is.True, "from a folder then and now, but only cargo knows whether it is the same");
            Assert.DoesNotThrow(_build.CheckForBuild, "so this lets it pass");
            WriteNumber("2");
            Assert.Throws<BuildFailedException>(_build.CheckForBuild, "but not the game's own code");
        }

        /// <summary>Until cargo runs, Cargo.lock does not have another commit or a folder that it is to take the kit from.</summary>
        [Test]
        public void AKitThatIsOnlyAskedForIsAChange() {
            string toml = File.ReadAllText(Path.Combine(_workspace, "plugin/Cargo.toml"));
            void Ask(string what) => Write("plugin/Cargo.toml", $"{toml}\n[dependencies]\nlsk-net = {{ git = \"https://github.com/fresolina/unity-starter-kit.git\", {what} }}\n");

            Ask($"rev = \"{Commit}\"");
            RecordKit(Commit);
            Lock(("lsk-net", Commit));
            Assert.That(_build.HasChanged, Is.False);
            Ask($"rev = \"{Other}\"");
            Assert.That(_build.HasChanged, Is.True);
            Assert.Throws<BuildFailedException>(_build.CheckForBuild);

            Ask("branch = \"feat/wheels\"");
            Assert.That(_build.HasChanged, Is.True);
            Write("Cargo.lock", File.ReadAllText(Path.Combine(_workspace, "Cargo.lock")).Replace($"?rev={Commit}#", "?branch=feat%2Fwheels#"));
            Assert.That(_build.HasChanged, Is.False, "as cargo writes it");
            File.AppendAllText(Path.Combine(_workspace, "plugin/Cargo.toml"), $"# lsk-net = {{ git = \"https://github.com/fresolina/unity-starter-kit.git\", rev = \"{Other}\" }}\n");
            Assert.That(_build.HasChanged, Is.False, "a comment");

            const string Patch = "[patch.\"https://github.com/fresolina/unity-starter-kit.git\"]\nlsk-net = { path = \"../kit/server/net\" }\n";
            Write(".cargo/config.toml", Patch);
            Assert.That(_build.HasChanged, Is.True, "a folder");
            Write(".cargo/config.toml", "# " + Patch);
            Assert.That(_build.HasChanged, Is.False, "a comment");
        }

        /// <summary>A game asks for its server at a press of Play, before Play itself brings the library up to date.</summary>
        [UnityTest]
        public IEnumerator AGameAndPlayGetTheSameAnswer() {
            WriteNumber("2");
            ExpectBuilt();
            bool starts = PressPlay(() => {
                _build.Prepare(out _, "tiny-server");
                WriteNumber("3");
            });
            Assert.That(starts, Is.True);
            Assert.That(Find()(), Is.EqualTo(2), "the server's code, though it has been saved again");
            ExpectBuilt();
            Assert.That(PressPlay(), Is.True);
            Assert.That(Find()(), Is.EqualTo(3), "the next press of Play");

            WriteNumber("nothing");
            LogAssert.Expect(LogType.Error, new Regex(@"\Aerror\[E0425\]: cannot find value `nothing`"));
            LogAssert.Expect(LogType.Error, new Regex("Play mode does not start"));
            Assert.That(PressPlay(() => _build.Prepare(out _, "tiny-server")), Is.False, "and the errors are told once");

            WriteNumber("3");
            Assert.That(_build.Prepare(out _), Is.True);
            yield return null;
            WriteNumber("4");
            ExpectBuilt();
            Assert.That(PressPlay(), Is.True);
            Assert.That(Find()(), Is.EqualTo(4), "that was asked at another time");
        }

        [Test]
        public void PlayModeDoesNotStartWhileAFileOfTheCodeCannotBeRead() {
            WriteNumber("2");
            LogAssert.Expect(LogType.Error, new Regex(@"tiny_net: System\.IO\.IOException: .*lib\.rs"));
            LogAssert.Expect(LogType.Error, new Regex("Play mode does not start"));
            using (File.Open(Path.Combine(_workspace, "plugin/src/lib.rs"), FileMode.Open, FileAccess.ReadWrite, FileShare.None)) {
                Assert.That(PressPlay(), Is.False);
            }
        }

        [Test]
        public void WhatIsSaidOnTheWayIntoPlayModeIsToldAfterwards() {
            var told = new List<string>();
            void Listen(string text, string stackTrace, LogType type) => told.Add(text);
            Application.logMessageReceived += Listen;
            try {
                bool wasTold = true;
                PressPlay(() => {
                    WorldLibraryBuild.LogOnPlay(LogType.Warning, "There is no server.");
                    wasTold = told.Contains("There is no server.");
                });
                Assert.That(wasTold, Is.False, "Clear on Play would wipe it");
                Assert.That(told, Does.Contain("There is no server."));
                WorldLibraryBuild.LogOnPlay(LogType.Warning, "At any other time.");
                Assert.That(told, Does.Contain("At any other time."));
            } finally {
                Application.logMessageReceived -= Listen;
            }
        }

        [Test]
        public void OnlyAnEditorThatWaitsForPlayModeEndsWithoutIt() {
            Assert.That(WorldLibraryBuild.WaitsForPlayMode(new[] { "Unity.exe", "-batchmode", "-runTests", "-testPlatform", "PlayMode" }), Is.True);
            Assert.That(WorldLibraryBuild.WaitsForPlayMode(new[] { "Unity.exe", "-batchmode", "-executeMethod", "Game.Film" }), Is.True);
            Assert.That(WorldLibraryBuild.WaitsForPlayMode(new[] { "Unity.exe", "-batchMode", "-executemethod", "Game.Film" }), Is.True, "Unity takes it like that too");
            Assert.That(WorldLibraryBuild.WaitsForPlayMode(new[] { "Unity.exe", "-batchmode", "-projectPath", "Game" }), Is.False, "another program drives it");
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
