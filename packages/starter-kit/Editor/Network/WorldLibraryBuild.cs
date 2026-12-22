using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using Debug = UnityEngine.Debug;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// Keeps a game's world library up to date with the game's own Rust code while the Editor is open: changed code is in the next play
    /// session, as changed C# is. A build of the game stops instead while the committed library is of other code. A game registers its
    /// library in a class of its own:
    /// <code>
    /// [InitializeOnLoad]
    /// static class GameWorldLibrary {
    ///     static GameWorldLibrary() => new WorldLibraryBuild("game_net", "game-net", "Server/plugin/libraries.txt").Register();
    /// }
    /// </code>
    /// </summary>
    public sealed class WorldLibraryBuild {
        /// <summary>The commit of a crate of the starter kit that comes from a folder. Whether that has changed, only cargo finds out.</summary>
        const string NoCommit = "none";

        [NoAutoStaticsCleanup] // Kept: games register when scripts are loaded, not on Play.
        static readonly List<WorldLibraryBuild> s_registered = new();

        readonly string _library, _package, _record;
        /// <summary>The code that did not compile, or whose build was cancelled, at this press of Play.</summary>
        string _refused;

        /// <param name="library">Its name, "racetastic_net".</param>
        /// <param name="package">The cargo package that makes it, "racetastic-net".</param>
        /// <param name="record">The record beside the committed libraries (<see cref="SourceRecord"/>), from the project's folder: "Server/plugin/libraries.txt".</param>
        public WorldLibraryBuild(string library, string package, string record) => (_library, _package, _record) = (library, package, record);

        // Tests have others in the place of these.
        internal Func<string> FindCargo { get; set; } = FindCargoHere;
        /// <summary>Shows a title, what is going on and how much of it is done; true: the user cancels it.</summary>
        internal Func<string, string, float, bool> ShowProgress { get; set; } = (title, doing, done) =>
            !Application.isBatchMode && EditorUtility.DisplayCancelableProgressBar(title, doing, done);
        internal bool EndsBatchMode { get; set; } = true;

        /// <summary>From now on Play brings this library up to date first, and a build of the game stops while the committed one is of other code.</summary>
        public void Register() {
            if (s_registered.Contains(this)) return;
            s_registered.Add(this);
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        internal void OnPlayModeStateChanged(PlayModeStateChange change) {
            // Another may have refused play mode already.
            if (change != PlayModeStateChange.ExitingEditMode || !EditorApplication.isPlayingOrWillChangePlaymode || Prepare(out _)) return;
            // At this point it keeps the Editor in edit mode.
            EditorApplication.isPlaying = false;
            Log(LogType.Error, $"Play mode does not start, as {_library} could not be built from its changed Rust code.");
            // As with C# that does not compile: what asked for play mode, a test run say, would wait for it for ever.
            if (Application.isBatchMode && EndsBatchMode) EditorApplication.Exit(1);
        }

        /// <summary>
        /// Whether the Rust code differs from what the committed libraries were built from. False as well when that cannot be told, and
        /// <see cref="Prepare"/> says why.
        /// </summary>
        public bool HasChanged {
            get {
                try {
                    return ReadCode().HasChanged;
                } catch (Exception e) when (IsUnreadable(e)) {
                    return false;
                }
            }
        }

        /// <summary>
        /// Brings the library up to date with the code: the committed one while nothing has changed, else a quick build (cargo's dev profile).
        /// <paramref name="programs"/> are further cargo packages with a program to build from the same code, such as a server;
        /// <paramref name="built"/> is where cargo put things (…/target/debug), or null while nothing has changed. False, with the compiler's
        /// errors in the Console, when the code does not compile or the user cancelled.
        /// </summary>
        public bool Prepare(out string built, params string[] programs) {
            built = null;
            Code code;
            string programCode;
            try {
                code = ReadCode();
                programCode = programs.Length > 0 ? StampPrograms(code.Workspace, programs) : "";
            } catch (Exception e) when (IsUnreadable(e)) {
                Log(LogType.Warning, $"{e.Message} So nothing tells whether the Rust code of {_library} has changed, and the library is used as committed.");
                Use(null);
                return true;
            }
            if (!code.HasChanged) {
                Use(null);
                return true;
            }
            // A game may ask as well at the same press of Play, and needs no second try with the same errors.
            if (code.Id == _refused) return false;

            string[] files = LastBuild(code.Id, programCode);
            if (files == null || code.Kit.Contains(NoCommit)) {
                string cargo = FindCargo();
                if (cargo == null) {
                    Log(LogType.Warning, $"The Rust code of {_library} has changed, but it cannot be built here: that takes the Editor for Windows and cargo (https://rustup.rs). The library is used as committed, without the changes.");
                    Use(null);
                    return true;
                }
                files = Build(cargo, code, programs);
                if (files == null) {
                    _refused = code.Id;
                    EditorApplication.delayCall += () => _refused = null;
                    return false;
                }
                Directory.CreateDirectory(Path.GetDirectoryName(MemoryFile));
                File.WriteAllLines(MemoryFile, files.Select(Stamp).Prepend(programCode).Prepend(code.Id));
            }
            Use(files[0]);
            built = Path.GetDirectoryName(files[0]);
            return true;
        }

        /// <summary>Stops a build of the game whose players would not have the rules that the code shows, and that a server built from it has.</summary>
        sealed class BuildCheck : IPreprocessBuildWithReport {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report) => s_registered.ForEach(library => library.CheckForBuild());
        }

        internal void CheckForBuild() {
            Code code;
            try {
                code = ReadCode();
            } catch (Exception e) when (IsUnreadable(e)) {
                throw new BuildFailedException(e.Message);
            }
            // With a starter kit in a folder this never knows. Only somebody who works on both has that, never a release.
            if (code.HasChanged && !code.Kit.Contains(NoCommit)) {
                throw new BuildFailedException($"The committed libraries of {_library} are not of the Rust code as it is. Run the script that builds them ({_record} names it).");
            }
        }

        void Use(string file) {
#if UNITY_EDITOR_WIN
            EditorLibrary.Use(_library, file);
#endif
        }

        static void Log(LogType type, string text) => MessagesOnPlay.Log(type, "[World Library] " + text);

        // What has changed

        /// <summary>The Rust code as it is now.</summary>
        sealed class Code {
            /// <summary>The cargo workspace's folder.</summary>
            public string Workspace;
            public string Hash;
            /// <summary>The commit of the starter kit's crates; empty for a library whose record has none, the kit's own.</summary>
            public string Kit;
            public bool HasChanged;
            public string Id => $"{Hash} {Kit}";
        }

        Code ReadCode() {
            string record = Path.GetFullPath(_record);
            if (!File.Exists(record)) throw new FileNotFoundException($"There is no {record}, the record that the library's build script writes.");
            ILookup<string, string> lines = File.ReadLines(record).Select(line => line.Split(new[] { ' ' }, 2)).Where(parts => parts.Length == 2)
                .ToLookup(parts => parts[0], parts => parts[1].Trim());
            string hash = lines["code"].FirstOrDefault(), kit = lines["kit-commit"].FirstOrDefault();
            string[] from = lines["from"].SelectMany(paths => paths.Split(' ')).ToArray();
            if (hash == null || from.Length == 0) throw new InvalidDataException($"{record} does not say what code it is the record of.");

            // The record lies beside the library's crate, so below the workspace's folder.
            string workspace = Path.GetDirectoryName(record);
            do workspace = Path.GetDirectoryName(workspace); while (workspace != null && !File.Exists(Path.Combine(workspace, "Cargo.toml")));
            if (workspace == null) throw new FileNotFoundException($"No folder above {record} has a Cargo.toml.");

            var code = new Code { Workspace = workspace, Kit = kit == null ? "" : KitCommit(workspace) };
            try {
                code.Hash = SourceRecord.HashCode(workspace, from);
            } catch (FileNotFoundException e) {
                throw new FileNotFoundException($"{record} is not the record of this code: {e.Message}", e);
            }
            code.HasChanged = code.Hash != hash || (kit != null && (code.Kit != kit || code.Kit.Contains(NoCommit)));
            return code;
        }

        static bool IsUnreadable(Exception e) => e is IOException or InvalidDataException or UnauthorizedAccessException;

        /// <summary>Where Cargo.lock has the starter kit's crates from: one commit, unless some come from elsewhere.</summary>
        static string KitCommit(string workspace) {
            string[] packages = File.ReadAllText(Path.Combine(workspace, "Cargo.lock")).Split(new[] { "[[package]]" }, StringSplitOptions.None);
            IEnumerable<string> commits = packages.Where(package => package.Contains("\nname = \"lsk-")).Select(package => {
                Match source = Regex.Match(package, "^source = \".*#(.*)\"", RegexOptions.Multiline);
                return source.Success ? source.Groups[1].Value : NoCommit;
            });
            return string.Join(" ", commits.Distinct().DefaultIfEmpty(NoCommit));
        }

        // What is remembered of the last quick build that worked

        /// <summary>In the project's Library folder. A line for the code (<see cref="Code.Id"/>), one for the programs, and one for each file, the library first.</summary>
        string MemoryFile => $"Library/WorldLibraries/{_library}.txt";

        /// <summary>The files that the last quick build made. Null when it was of other code, or not of these programs, or they are not as it left them.</summary>
        string[] LastBuild(string code, string programCode) {
            string[] lines = File.Exists(MemoryFile) ? File.ReadAllLines(MemoryFile) : Array.Empty<string>();
            if (lines.Length < 3 || lines[0] != code || (programCode.Length > 0 && lines[1] != programCode)) return null;
            string[] files = lines.Skip(2).Select(line => line.Split('|')[0]).ToArray();
            return files.All(File.Exists) && files.Select(Stamp).SequenceEqual(lines.Skip(2)) ? files : null;
        }

        static string Stamp(string path) {
            var file = new FileInfo(path);
            return $"{path}|{file.Length} bytes|{file.LastWriteTimeUtc:O}";
        }

        /// <summary>Programs have code of their own, which the record does not name: this is another text after a change to any file of the workspace.</summary>
        static string StampPrograms(string workspace, string[] programs) {
            const int Most = 5000;
            FileInfo[] files = new DirectoryInfo(workspace).EnumerateDirectories().Where(folder => folder.Name != "target")
                .SelectMany(folder => folder.EnumerateFiles("*", SearchOption.AllDirectories)).Take(Most + 1).ToArray();
            // More than cargo takes to look for itself, as where the workspace is all of the repository: never the same text.
            if (files.Length > Most) return Guid.NewGuid().ToString();
            return $"{string.Join(" ", programs)}|{files.Length} files of {files.Sum(file => file.Length)} bytes|{files.Max(file => file.LastWriteTimeUtc):O}";
        }

        // cargo

        /// <summary>A line of what cargo writes. It has more to say, but nothing of use here.</summary>
        [Serializable]
        sealed class CargoMessage {
            public Diagnostic message = new();
            /// <summary>What a crate was compiled into, and which of these is a program.</summary>
            public string[] filenames = Array.Empty<string>();
            public string executable = "";
            /// <summary>It did not have to be compiled.</summary>
            public bool fresh;
        }

        [Serializable]
        sealed class Diagnostic {
            public string level = "";
            /// <summary>All of it, as in a terminal.</summary>
            public string rendered = "";
        }

        /// <summary>Runs cargo and shows its warnings and errors. Returns what it made, the library first; null when the code does not compile or the user cancelled.</summary>
        string[] Build(string cargo, Code code, string[] programs) {
            var watch = Stopwatch.StartNew();
            var start = new ProcessStartInfo(cargo, $"build -p {string.Join(" -p ", programs.Prepend(_package))} --message-format=json") {
                WorkingDirectory = code.Workspace,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8,
                StandardErrorEncoding = Encoding.UTF8,
            };
            // A game mixes it into its fingerprint, so that servers with other rules turn this build away.
            start.EnvironmentVariables["LSK_TRIAL"] = code.Hash.Substring(0, 8);
            // How far it is, which cargo tells only a terminal by itself.
            start.EnvironmentVariables["CARGO_TERM_PROGRESS_WHEN"] = "always";
            start.EnvironmentVariables["CARGO_TERM_PROGRESS_WIDTH"] = "160";
            start.EnvironmentVariables["CARGO_TERM_COLOR"] = "never";

            using var process = new Process { StartInfo = start };
            // Read while cargo runs: it would stop at a full pipe.
            var output = new ConcurrentQueue<string>();
            var status = new ConcurrentQueue<string>();
            var ends = new CountdownEvent(2);
            process.OutputDataReceived += (_, e) => Take(e.Data, output);
            process.ErrorDataReceived += (_, e) => Take(e.Data, status);
            void Take(string line, ConcurrentQueue<string> lines) {
                if (line == null) ends.Signal();
                else lines.Enqueue(line);
            }
            try {
                process.Start();
            } catch (Win32Exception e) {
                Log(LogType.Error, $"{cargo} does not start: {e.Message}");
                return null;
            }
            process.StandardInput.Close();
            process.BeginOutputReadLine();
            process.BeginErrorReadLine();
            try {
                while (!process.WaitForExit(100)) {
                    (string doing, float done) = ReadStatus(status.LastOrDefault() ?? "Starting cargo");
                    if (!ShowProgress($"Building {_library} from its Rust code", $"{doing}. The first time takes minutes.", done)) continue;
                    try {
                        // What it has started ends with it: on Windows cargo sees to that.
                        process.Kill();
                    } catch (Exception e) when (e is InvalidOperationException or Win32Exception) {
                        // It has just ended by itself.
                    }
                    process.WaitForExit(5000);
                    Log(LogType.Warning, $"The build of {_library} was cancelled.");
                    return null;
                }
            } finally {
                EditorUtility.ClearProgressBar();
            }
            // Not for long: a program that a linker leaves running can hold the output open.
            ends.Wait(2000);

            List<CargoMessage> messages = output.Where(line => line.StartsWith("{\"reason\":", StringComparison.Ordinal)).Select(JsonUtility.FromJson<CargoMessage>).ToList();
            bool works = process.ExitCode == 0;
            // When nothing had to be compiled, cargo repeats the last warnings.
            bool isNew = messages.Any(message => message.filenames.Length > 0 && !message.fresh);
            if (isNew || !works) {
                foreach (string warning in Diagnostics(messages, "warning")) MessagesOnPlay.Log(LogType.Warning, warning);
            }
            if (!works) {
                List<string> errors = Diagnostics(messages, "error");
                // What is not the compiler's, such as a mistake in a Cargo.toml, cargo tells in words of its own.
                if (errors.Count == 0) errors.Add(string.Join("\n", status.SkipWhile(line => !line.StartsWith("error", StringComparison.Ordinal)).DefaultIfEmpty($"cargo ended with {process.ExitCode}.")));
                foreach (string error in errors) MessagesOnPlay.Log(LogType.Error, error);
                return null;
            }

            string library = messages.SelectMany(message => message.filenames).FirstOrDefault(file => Path.GetFileName(file) == _library + ".dll");
            if (library == null) {
                Log(LogType.Error, $"The cargo package {_package} makes no {_library}.dll.");
                return null;
            }
            if (isNew) Log(LogType.Log, $"{_library} was built from its changed Rust code in {watch.Elapsed.TotalSeconds:0.0} s.");
            return messages.Select(message => message.executable).Where(file => !string.IsNullOrEmpty(file)).Prepend(library).ToArray();
        }

        /// <summary>The compiler's warnings or errors, each once and whole.</summary>
        static List<string> Diagnostics(List<CargoMessage> messages, string level) => messages.Select(message => message.message)
            .Where(message => message.level.StartsWith(level, StringComparison.Ordinal)).Select(message => message.rendered.TrimEnd()).Distinct().ToList();

        /// <summary>Reads how far cargo is from the last line it wrote, such as "    Building [====>    ] 97/211: parry3d, rapier3d".</summary>
        static (string doing, float done) ReadStatus(string line) {
            Match building = Regex.Match(line, @"^\s*Building \[.*\] (\d+)/(\d+)(?:: (.*?))?\s*$");
            if (!building.Success) return (line.Trim(), 0f);
            string done = building.Groups[1].Value, all = building.Groups[2].Value;
            return ($"Compiling {building.Groups[3].Value} ({done} of {all})", float.Parse(done) / float.Parse(all));
        }

        internal static string FindCargoHere() {
            string home = Environment.GetEnvironmentVariable("CARGO_HOME");
            if (string.IsNullOrEmpty(home)) home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".cargo");
            return (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator).Append(Path.Combine(home, "bin"))
                .Where(folder => folder.IndexOfAny(Path.GetInvalidPathChars()) < 0 && Path.IsPathRooted(folder))
                .Select(folder => Path.Combine(folder, "cargo.exe")).FirstOrDefault(File.Exists);
        }
    }

    /// <summary>
    /// Console messages without a stack trace. With its Clear on Play the Console forgets what it was told on the way into play mode, so
    /// that is told once play mode is on.
    /// </summary>
    [Serializable]
    sealed class MessagesOnPlay {
        /// <summary>In <c>SessionState</c>, as scripts may be reloaded on the way.</summary>
        const string Key = "Acurati.WorldLibraryBuild.MessagesOnPlay";

        public List<LogType> types = new();
        public List<string> texts = new();

        public static void Log(LogType type, string text) {
            if (EditorApplication.isPlaying || !EditorApplication.isPlayingOrWillChangePlaymode) {
                Tell(type, text);
                return;
            }
            MessagesOnPlay messages = Waiting;
            messages.types.Add(type);
            messages.texts.Add(text);
            SessionState.SetString(Key, JsonUtility.ToJson(messages));
        }

        static void Tell(LogType type, string text) => Debug.LogFormat(type, LogOption.NoStacktrace, null, "{0}", text);

        static MessagesOnPlay Waiting => JsonUtility.FromJson<MessagesOnPlay>(SessionState.GetString(Key, "{}"));

        [InitializeOnLoadMethod]
        static void TellThemLater() => EditorApplication.playModeStateChanged += change => {
            // Unity raises ExitingPlayMode when play mode is refused on the way.
            if (change == PlayModeStateChange.ExitingEditMode) return;
            MessagesOnPlay messages = Waiting;
            SessionState.EraseString(Key);
            for (int i = 0; i < messages.texts.Count; i++) Tell(messages.types[i], messages.texts[i]);
        };
    }
}
