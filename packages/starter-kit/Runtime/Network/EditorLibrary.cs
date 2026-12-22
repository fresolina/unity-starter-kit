#if UNITY_EDITOR_WIN
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Unity.Scripting.LifecycleManagement;
using UnityEditor;
using UnityEngine;

namespace Acurati.StarterKit {
    /// <summary>
    /// A native library as the Editor uses it: a copy of the file, so that the file itself can be built again while the Editor is open.
    /// <para>
    /// A library that a <c>[DllImport]</c> has bound is locked, and stays the same one, until the Editor closes. So the Editor must not
    /// compile any for such a library: look its functions up here and call them by their addresses. From the main thread only.
    /// </para>
    /// </summary>
    [InitializeOnLoad]
    public static class EditorLibrary {
        /// <summary>From the project's folder. Copies are named after their content, so the same library is the same copy.</summary>
        internal const string Folder = "Library/WorldLibraries";
        const string StateKey = "Acurati.EditorLibrary/";
        const string PlaySessionKey = "Acurati.EditorLibrary.PlaySession";

        /// <summary>What is known of one library. In <c>SessionState</c> as well, so that a script reload goes on with the same copy, also in play mode.</summary>
        [Serializable]
        sealed class State {
            /// <summary>The file given to <see cref="Use"/>; empty for the project's own plugin.</summary>
            public string used = "";
            /// <summary>The file that the copy is of, with its time and size then.</summary>
            public string file = "";
            public long time, size;
            public string copy = "";
            /// <summary>The last play session that used the copy.</summary>
            public int playSession;
            [NonSerialized] public IntPtr Module;
            /// <summary>It is known since <see cref="LookAgain"/> whether the file has changed.</summary>
            [NonSerialized] public bool Looked;
        }

        // Kept: a loaded library is never let go of, as worlds that it made may still call it.
        [NoAutoStaticsCleanup] static readonly Dictionary<string, State> s_states = new();
        // Kept: where the project's own plugins are does not change with play mode.
        [NoAutoStaticsCleanup] static readonly Dictionary<string, string> s_ownPlugins = new();
        // Kept: it counts the play sessions.
        [NoAutoStaticsCleanup] static int s_playSession = SessionState.GetInt(PlaySessionKey, 0);

        static EditorLibrary() {
            EditorApplication.projectChanged += s_ownPlugins.Clear;
            EditorApplication.update += LookAgain;
            EditorApplication.playModeStateChanged += change => {
                if (change == PlayModeStateChange.ExitingEditMode) BeginPlaySession();
            };
        }

        /// <summary>
        /// The address of an exported function. Throws <see cref="DllNotFoundException"/> or <see cref="EntryPointNotFoundException"/>, as a
        /// <c>[DllImport]</c> would. Outside play mode the first call in each update of the Editor looks whether the file has changed, and loads
        /// it anew then (every address is another one from there on). In play mode the library stays the same, as worlds of it are in use.
        /// </summary>
        public static IntPtr Find(string library, string function) => Find(library, function, EditorApplication.isPlaying);

        /// <summary>
        /// From the next <see cref="Find(string, string)"/> on, the library is this file (a quick build, say); null: the project's own plugin
        /// again. Until the Editor closes. A play session that has begun to use the library keeps the one it has.
        /// </summary>
        public static void Use(string library, string file) {
            State state = StateOf(library);
            state.used = file == null ? "" : Path.GetFullPath(file);
            state.Looked = false;
            Keep(library, state);
        }

        /// <summary>
        /// Outside play mode the next <see cref="Find(string, string)"/> looks whether its file has changed. Called once in each update of the Editor, so
        /// that a test, which runs within one, keeps the library that made its worlds.
        /// </summary>
        internal static void LookAgain() {
            foreach (State state in s_states.Values) state.Looked = false;
        }

        internal static IntPtr Find(string library, string function, bool playing) {
            State state = StateOf(library);
            // A play session looks at the file once, when it first needs the library.
            bool looked = playing ? state.playSession == s_playSession : state.Looked;
            if (!looked || state.Module == IntPtr.Zero) Update(library, state, playing);
            IntPtr address = GetProcAddress(state.Module, function);
            return address != IntPtr.Zero ? address : throw new EntryPointNotFoundException($"{state.file} has no function {function}.");
        }

        internal static void BeginPlaySession() => SessionState.SetInt(PlaySessionKey, ++s_playSession);

        /// <summary>Leaves this class as a script reload does, for tests.</summary>
        internal static void ForgetStatics() => s_states.Clear();

        static State StateOf(string library) {
            if (s_states.TryGetValue(library, out State state)) return state;
            state = JsonUtility.FromJson<State>(SessionState.GetString(StateKey + library, "{}"));
            // Scripts were reloaded: the copy is loaded still, and this gives the same addresses again.
            if (state.copy.Length > 0) state.Module = LoadLibrary(state.copy);
            return s_states[library] = state;
        }

        static void Keep(string library, State state) => SessionState.SetString(StateKey + library, JsonUtility.ToJson(state));

        static void Update(string library, State state, bool playing) {
            var file = new FileInfo(state.used.Length > 0 ? state.used : OwnPlugin(library));
            // This looks up its time and size too: before it is read, so that a change meanwhile is seen the next time.
            bool isThere = file.Exists;
            // A file that is gone, after a cargo clean say, is no reason to do without the copy.
            bool upToDate = state.Module != IntPtr.Zero && file.FullName == state.file
                && (!isThere || (file.LastWriteTimeUtc.Ticks == state.time && file.Length == state.size));
            if (!upToDate) Load(library, file, state);
            state.Looked = true;
            if (playing) state.playSession = s_playSession;
            if (!upToDate || playing) Keep(library, state);
        }

        static void Load(string library, FileInfo file, State state) {
            string copy;
            try {
                byte[] content = File.ReadAllBytes(file.FullName);
                using var sha = SHA256.Create();
                string hash = BitConverter.ToString(sha.ComputeHash(content), 0, 8).Replace("-", "").ToLowerInvariant();
                copy = Path.GetFullPath($"{Folder}/{library}-{hash}.dll");
                Directory.CreateDirectory(Folder);
                if (!File.Exists(copy) || !File.ReadAllBytes(copy).AsSpan().SequenceEqual(content)) File.WriteAllBytes(copy, content);
            } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                throw new DllNotFoundException($"{library} cannot be copied to {Folder}: {e.Message}", e);
            }
            IntPtr module = LoadLibrary(copy);
            if (module == IntPtr.Zero) throw new DllNotFoundException($"{file.FullName} cannot be loaded: {new Win32Exception(Marshal.GetLastWin32Error()).Message}");
            (state.file, state.time, state.size, state.copy, state.Module) = (file.FullName, file.LastWriteTimeUtc.Ticks, file.Length, copy, module);
            DeleteOldCopies();
        }

        /// <summary>Deletes the copies of earlier Editor sessions. This one's are all loaded still.</summary>
        static void DeleteOldCopies() {
            foreach (string copy in Directory.GetFiles(Path.GetFullPath(Folder), "*.dll")) {
                if (GetModuleHandle(copy) != IntPtr.Zero) continue;
                try {
                    File.Delete(copy);
                } catch (Exception e) when (e is IOException or UnauthorizedAccessException) {
                    // Another program has it open.
                }
            }
        }

        /// <summary>The native plugin of the project, or of one of its packages, that Unity itself would load for this name.</summary>
        static string OwnPlugin(string library) {
            if (s_ownPlugins.TryGetValue(library, out string file)) return file;
            PluginImporter plugin = PluginImporter.GetAllImporters().FirstOrDefault(p => p.isNativePlugin && p.GetCompatibleWithEditor()
                && string.Equals(Path.GetFileName(p.assetPath), library + ".dll", StringComparison.OrdinalIgnoreCase)
                // There can be another of the same name for another processor.
                && p.GetEditorData("CPU") is "" or "AnyCPU" or "x86_64");
            if (plugin == null) throw new DllNotFoundException($"No native plugin {library}.dll of this project is for the Editor.");
            return s_ownPlugins[library] = Path.GetFullPath(FileUtil.GetPhysicalPath(plugin.assetPath));
        }

        [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string file);
        [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string file);
        [DllImport("kernel32", CharSet = CharSet.Ansi, BestFitMapping = false)] static extern IntPtr GetProcAddress(IntPtr module, string function);
    }
}
#endif
