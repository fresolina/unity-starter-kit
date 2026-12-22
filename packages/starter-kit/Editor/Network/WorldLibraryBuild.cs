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
    /// session, as changed C# is. A build of the game stops instead while the committed libraries are of other code. A game registers its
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
        [NoAutoStaticsCleanup] // Kept: it counts the updates of the Editor.
        static int s_update;

        readonly string _library, _package, _record;
        /// <summary>
        /// What <see cref="Prepare"/> said last, and in which update. At a press of Play a game may ask for a server before Play itself asks, and that
        /// answer is for both: errors are told once, and the library is of the server's code, also when that has been saved again meanwhile.
        /// </summary>
        (bool works, int update)? _answer;

        /// <param name="library">Its name, "racetastic_net".</param>
        /// <param name="package">The cargo package that makes it, "racetastic-net".</param>
        /// <param name="record">
        /// The record of the committed libraries (<see cref="SourceRecord"/>), in the folder of the crate that makes them; from the project's
        /// folder: "Server/plugin/libraries.txt".
        /// </param>
        public WorldLibraryBuild(string library, string package, string record) => (_library, _package, _record) = (library, package, record);

        // Tests have others in the place of these.
        internal Func<string> FindCargo { get; set; } = FindCargoHere;
        /// <summary>Shows a title, what is going on and how much of it is done; true: the user cancels it.</summary>
        internal Func<string, string, float, bool> ShowProgress { get; set; } = (title, doing, done) =>
            !Application.isBatchMode && EditorUtility.DisplayCancelableProgressBar(title, doing, done);
        internal bool EndsBatchMode { get; set; } = Application.isBatchMode && WaitsForPlayMode(Environment.GetCommandLineArgs());

        /// <summary>From now on Play brings this library up to date first, and a build of the game stops while the committed ones are of other code.</summary>
        public void Register() {
            if (s_registered.Contains(this)) return;
            s_registered.Add(this);
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
        }

        /// <summary>
        /// For the Console, from a game's own handler on the way into play mode (<see cref="PlayModeStateChange.ExitingEditMode"/>): told once play mode is
        /// on, or was refused, as Clear on Play would wipe it. At any other time it is told at once.
        /// </summary>
        public static void LogOnPlay(LogType type, string text) => MessagesOnPlay.Log(type, text);

        [InitializeOnLoadMethod]
        static void CountUpdates() => EditorApplication.update += () => s_update++;

        internal void OnPlayModeStateChanged(PlayModeStateChange change) {
            bool? answer = _answer?.update == s_update ? _answer.Value.works : null;
            // It is for one press of Play. The updates alone would not tell: they are not counted while another's callback throws in each of them.
            _answer = null;
            // Another may have refused play mode already.
            if (change != PlayModeStateChange.ExitingEditMode || !EditorApplication.isPlayingOrWillChangePlaymode) return;
            if (answer ?? Prepare(out _)) return;
            // At this point it keeps the Editor in edit mode.
            EditorApplication.isPlaying = false;
            Log(LogType.Error, $"Play mode does not start, as {_library} could not be brought up to date with its Rust code.");
            if (EndsBatchMode) EditorApplication.Exit(1);
        }

        /// <summary>
        /// Whether an Editor started like this waits for play mode, and would for ever when it is refused: in a test run, or in a method that asks for
        /// it. Any other stays open, as with C# that does not compile.
        /// </summary>
        internal static bool WaitsForPlayMode(string[] commandLine) => commandLine.Any(argument => argument.ToLowerInvariant() is "-runtests" or "-executemethod");

        /// <summary>
        /// Whether the Rust code, or the library that the Editor uses, is not the one in the record, so that <see cref="Prepare"/> builds it. False as
        /// well when that cannot be told, and <see cref="Prepare"/> says why.
        /// </summary>
        public bool HasChanged {
            get {
                try {
                    return ReadCode().HasChanged;
                } catch (Exception) {
                    return false;
                }
            }
        }

        /// <summary>
        /// Brings the library up to date with the code: the committed one while nothing has changed, else a quick build (cargo's dev profile). False,
        /// with the reason in the Console, when the code does not compile, the user cancelled or something else went wrong.
        /// </summary>
        /// <param name="built">Where cargo put things (…/target/debug); null when the library is used as committed.</param>
        /// <param name="programs">
        /// Further cargo packages with a program to build from the same code, such as a server. One can have options for cargo behind it. Those that choose
        /// what is built count for the library too, so <c>--lib</c> has to be among them: "game-server --lib --bins --examples".
        /// </param>
        public bool Prepare(out string built, params string[] programs) {
            built = null;
            bool works = false;
            try {
                works = BringUpToDate(ref built, programs);
            } catch (Exception e) {
                // Not thrown on: from a game's handler it would keep Unity from calling the one above, and play mode would start.
                Log(LogType.Error, $"{_library}: {e}");
            }
            _answer = (works, s_update);
            return works;
        }

        bool BringUpToDate(ref string built, string[] programs) {
            Code code;
            try {
                code = ReadCode();
            } catch (NoRecordException e) {
                Log(LogType.Warning, $"{e.Message} So nothing tells whether the Rust code of {_library} has changed, and the library is used as committed.");
                Use(null);
                return true;
            }
            if (!code.HasChanged) {
                Use(null);
                return true;
            }

            string programCode = programs.Length > 0 ? StampPrograms(code.Workspace, programs) : "";
            string[] files = LastBuild(code.Id, programCode);
            bool asksCargo = files == null || code.HasKitInFolder;
            if (asksCargo) {
                string cargo = FindCargo();
                if (cargo == null) {
                    Log(LogType.Warning, $"{_library} is not of the Rust code as it is, and cannot be built here: that takes the Editor for Windows and cargo (https://rustup.rs). The library is used as committed.");
                    Use(null);
                    return true;
                }
                files = Build(cargo, code, programs);
                if (files == null) return false;
            }
            Use(files[0]);
            built = Path.GetDirectoryName(files[0]);
            if (asksCargo) Remember(code, programCode, files);
            return true;
        }

        /// <summary>Stops a build of the game whose players would not have the rules that the code shows, and that a server built from it has.</summary>
        sealed class BuildCheck : IPreprocessBuildWithReport {
            public int callbackOrder => 0;

            public void OnPreprocessBuild(BuildReport report) => s_registered.ForEach(library => library.CheckForBuild());
        }

        internal void CheckForBuild() {
            string problem = null;
            try {
                Code code = ReadCode();
                string others = string.Join(" and ", FindOthers(code.Workspace, code.Libraries));
                // Whether a starter kit in a folder has changed, this never knows. Only somebody who works on both has that, never a release.
                if (code.IsOther) problem = $"The committed libraries of {_library} are not of the Rust code as it is. Run the script that builds them ({_record} names it).";
                else if (others.Length > 0) problem = $"Not what {_record} was written for: {others}. Commit the libraries together with their record, or run the script that builds both (the record names it).";
            } catch (Exception e) {
                // Unity would log any other exception than the one below, and go on with the build.
                problem = e.Message;
            }
            if (problem != null) throw new BuildFailedException(problem);
        }

        void Use(string file) {
#if UNITY_EDITOR_WIN
            EditorLibrary.Use(_library, file);
#endif
        }

        static void Log(LogType type, string text) => LogOnPlay(type, "[World Library] " + text);

        // What has changed

        /// <summary>The Rust code as it is now.</summary>
        sealed class Code {
            /// <summary>The cargo workspace's folder. The paths in the record start there.</summary>
            public string Workspace;
            /// <summary>What counts as the code: files, and folders with Rust code.</summary>
            public string[] From;
            /// <summary>See <see cref="StampCode"/>. From before the files were read.</summary>
            public string Stamp;
            public string Hash;
            /// <summary>The commit of the starter kit's crates; empty for a library whose record has none, the kit's own.</summary>
            public string Kit;
            /// <summary>The committed libraries as the record has them, each as "hash path".</summary>
            public string[] Libraries;
            /// <summary>It is not the code of the record.</summary>
            public bool IsOther;
            /// <summary>It is not, or may not be, or the library that the Editor uses is not the recorded one.</summary>
            public bool HasChanged;
            public bool HasKitInFolder => Kit.Contains(NoCommit);
            public string Id => $"{Hash} {Kit}";
        }

        /// <summary>Nothing says what the committed libraries were built from.</summary>
        sealed class NoRecordException : Exception {
            public NoRecordException(string message) : base(message) { }
        }

        Code ReadCode() {
            string record = Path.GetFullPath(_record);
            if (!File.Exists(record)) throw new NoRecordException($"There is no {record}, the record that the library's build script writes.");
            ILookup<string, string> lines = File.ReadLines(record).Select(line => line.Split(new[] { ' ' }, 2)).Where(parts => parts.Length == 2)
                .ToLookup(parts => parts[0], parts => parts[1].Trim());
            string hash = lines["code"].FirstOrDefault(), kit = lines["kit-commit"].FirstOrDefault();
            string[] from = lines["from"].SelectMany(paths => paths.Split(' ')).ToArray();
            if (hash == null || from.Length == 0) throw new NoRecordException($"{record} does not say what code it is the record of.");

            // The record lies in the folder of the library's crate, so below the workspace's.
            string workspace = Path.GetDirectoryName(record);
            do workspace = Path.GetDirectoryName(workspace); while (workspace != null && !File.Exists(Path.Combine(workspace, "Cargo.toml")));
            if (workspace == null) throw new NoRecordException($"No folder above {record} has a Cargo.toml.");
            // Not by Path.Combine, which throws at odd characters.
            string missing = from.FirstOrDefault(path => !File.Exists($"{workspace}/{path}") && !Directory.Exists($"{workspace}/{path}"));
            if (missing != null) throw new NoRecordException($"{record} is not the record of this code: {missing} is not in {workspace}.");

            var code = new Code {
                Workspace = workspace,
                From = from,
                Stamp = StampCode(workspace, from),
                Hash = SourceRecord.HashCode(workspace, from),
                Kit = kit == null ? "" : KitCommit(workspace, from),
                Libraries = lines["file"].ToArray(),
            };
            code.IsOther = code.Hash != hash || (kit != null && code.Kit != kit && !code.HasKitInFolder);
            code.HasChanged = code.IsOther || code.HasKitInFolder
                || FindOthers(workspace, code.Libraries.Where(line => line.EndsWith($"/{_library}.dll", StringComparison.Ordinal))).Any();
            return code;
        }

        /// <summary>
        /// Where the starter kit's crates come from: one commit, unless some come from elsewhere. Until cargo runs, Cargo.lock does not have what has been
        /// asked for since, so that is added: another commit in a Cargo.toml ("rev=…"), or a folder in .cargo/config.toml.
        /// </summary>
        static string KitCommit(string workspace, string[] from) {
            string Read(string path) => File.ReadAllText(Path.Combine(workspace, path));
            // Names of branches are escaped in it.
            string lockFile = Uri.UnescapeDataString(Read("Cargo.lock"));
            string[] packages = lockFile.Split(new[] { "[[package]]" }, StringSplitOptions.None);
            IEnumerable<string> commits = packages.Where(package => package.Contains("\nname = \"lsk-")).Select(package => {
                Match source = Regex.Match(package, "^source = \".*#(.*)\"", RegexOptions.Multiline);
                return source.Success ? source.Groups[1].Value : NoCommit;
            });
            // The start of a line that has the kit's address, and not in a comment.
            const string Kit = @"^(?=[^#\n]*unity-starter-kit\.git)";
            IEnumerable<string> asked = from.Where(path => Path.GetFileName(path) == "Cargo.toml")
                .SelectMany(path => Regex.Matches(Read(path), Kit + @".*\b(rev|tag|branch)\s*=\s*""(.+?)""", RegexOptions.Multiline).Cast<Match>())
                .Select(line => $"{line.Groups[1].Value}={line.Groups[2].Value}").Where(commit => !lockFile.Contains($"unity-starter-kit.git?{commit}#"));
            // A [patch] there takes the crates from a folder.
            const string Config = ".cargo/config.toml";
            if (File.Exists(Path.Combine(workspace, Config)) && Regex.IsMatch(Read(Config), Kit, RegexOptions.Multiline)) commits = commits.Append(NoCommit);
            return string.Join(" ", commits.Concat(asked).Distinct().DefaultIfEmpty(NoCommit));
        }

        /// <summary>The files that are not the ones of these lines of the record ("hash path"), or missing. Reads them whole.</summary>
        static IEnumerable<string> FindOthers(string workspace, IEnumerable<string> lines) {
            foreach (string line in lines) {
                string path = line.Substring(line.IndexOf(' ') + 1), file = Path.GetFullPath(Path.Combine(workspace, path));
                if (!File.Exists(file) || line != $"{SourceRecord.HashFile(file)} {path}") yield return file;
            }
        }

        // What is remembered of the last quick build that worked

        /// <summary>In the project's Library folder. A line for the code (<see cref="Code.Id"/>), one for the programs, and one for each file, the library first.</summary>
        string MemoryFile => $"Library/WorldLibraries/{_library}.txt";

        void Remember(Code code, string programCode, string[] files) {
            try {
                // Code that was saved while cargo worked may be in these files or not.
                if (StampCode(code.Workspace, code.From) != code.Stamp) return;
                Directory.CreateDirectory(Path.GetDirectoryName(MemoryFile));
                File.WriteAllLines(MemoryFile, files.Select(Stamp).Prepend(programCode).Prepend(code.Id));
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // Then cargo is asked again.
            }
        }

        /// <summary>The files that the last quick build made. Null when it was of other code, or not of these programs, or they are not as it left them.</summary>
        string[] LastBuild(string code, string programCode) {
            string[] lines;
            try {
                lines = File.ReadAllLines(MemoryFile);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                // There is none yet, or another program has it open.
                return null;
            }
            if (lines.Length < 3 || lines[0] != code || (programCode.Length > 0 && lines[1] != programCode)) return null;
            string[] files = lines.Skip(2).Select(line => line.Split('|')[0]).ToArray();
            return files.All(File.Exists) && files.Select(Stamp).SequenceEqual(lines.Skip(2)) ? files : null;
        }

        static string Stamp(string path) {
            var file = new FileInfo(path);
            return file.Exists ? $"{path}|{file.Length} bytes|{file.LastWriteTimeUtc:O}" : path;
        }

        /// <summary>Another text after any write to a file of the code, also one that was taken back.</summary>
        static string StampCode(string workspace, string[] from) => string.Join("\n", from.Select(path => Path.Combine(workspace, path))
            .SelectMany(path => Directory.Exists(path) ? Directory.GetFiles(path, "*.rs", SearchOption.AllDirectories) : new[] { path }).Select(Stamp));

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
            start.EnvironmentVariables["LSK_TRIAL"] = SourceRecord.Hash(Encoding.UTF8.GetBytes(code.Id)).Substring(0, 8);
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
            if (isNew) Log(LogType.Log, $"{_library} was built from its Rust code in {watch.Elapsed.TotalSeconds:0.0} s.");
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
