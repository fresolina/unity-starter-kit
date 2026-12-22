using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using Unity.Scripting.LifecycleManagement;

namespace Acurati.StarterKit.Editor {
    /// <summary>
    /// The hashes in a record of what a committed file was made from, such as a library from its Rust code. The crate
    /// <c>lsk-record</c> (<c>server/record</c>) makes the same ones and says what counts; both are held to its example.
    /// </summary>
    public static class SourceRecord {
        /// <summary>One character per byte, so that nothing is lost, whatever the bytes mean.</summary>
        [NoAutoStaticsCleanup] // Never changes.
        static readonly Encoding s_bytes = Encoding.GetEncoding("iso-8859-1");

        /// <summary>The hash of a file: a text's does not depend on its line ends, and a Git LFS pointer has that of its file.</summary>
        public static string HashFile(string path) {
            byte[] content = File.ReadAllBytes(path);
            if (Array.IndexOf(content, (byte)0) >= 0) return Hash(content);
            string text = ReadText(content);
            if (text.StartsWith("version https://git-lfs.github.com/spec/v1", StringComparison.Ordinal)) {
                MatchCollection hashes = Regex.Matches(text, @"^oid sha256:(.*)", RegexOptions.Multiline);
                // A merge conflict leaves two.
                if (hashes.Count == 1) return hashes[0].Groups[1].Value;
            }
            return Hash(s_bytes.GetBytes(text));
        }

        /// <summary>The hash of code: of the files that <paramref name="from"/> names, and of the Rust code in the folders that it names, without its tests.</summary>
        /// <param name="workspace">The folder that the paths start from.</param>
        /// <exception cref="FileNotFoundException">It names something that is not there.</exception>
        /// <exception cref="InvalidDataException">A file has code after its tests, where it would not count.</exception>
        public static string HashCode(string workspace, IEnumerable<string> from) {
            // Each file once, by its path from the workspace.
            var files = new Dictionary<string, string>();
            foreach (string path in from) {
                string place = Path.Combine(workspace, path);
                if (File.Exists(place)) {
                    files[path] = place;
                } else if (Directory.Exists(place)) {
                    foreach (string file in Directory.GetFiles(place, "*.rs", SearchOption.AllDirectories)) {
                        files[path + file.Substring(place.Length).Replace('\\', '/')] = file;
                    }
                } else {
                    throw new FileNotFoundException($"{path} is not in {workspace}.", place);
                }
            }
            using var code = new MemoryStream();
            // In the order of the bytes: of text in hexadecimal that is the order of the text.
            foreach ((string path, string file) in files.OrderBy(f => BitConverter.ToString(Encoding.UTF8.GetBytes(f.Key)), StringComparer.Ordinal)) {
                code.Write(Encoding.UTF8.GetBytes(path + "\n"));
                code.Write(s_bytes.GetBytes(WhatCounts(path, ReadText(File.ReadAllBytes(file))) + "\n"));
            }
            return Hash(code.ToArray());
        }

        static string WhatCounts(string path, string text) {
            if (path.EndsWith(".rs", StringComparison.Ordinal)) {
                Match tests = Regex.Match(text, @"^#\[cfg\(test\)\]\nmod ", RegexOptions.Multiline);
                if (!tests.Success) return text;
                // Modules of tests, each up to its closing line, blank lines and comments may follow each other. What comes after them is code.
                Match code = Regex.Match(Regex.Replace(text.Substring(tests.Index),
                    @"\A((#\[cfg\(test\)\]\nmod [^;}\n]*([;}]|\n((?!\}).*\n)*\}))?[ \t]*(//.*)?(\n|\z))*", ""), ".+");
                if (code.Success) throw new InvalidDataException($"{path} has code after its tests, where a change to it goes unnoticed; put it before them: {code.Value}");
                return text.Substring(0, tests.Index);
            }
            // Which commit of the starter kit a game takes says nothing about the kit's code.
            return Path.GetFileName(path) is "Cargo.toml" or "Cargo.lock" ? Regex.Replace(text, @"^.*unity-starter-kit\.git.*\n?", "", RegexOptions.Multiline) : text;
        }

        static string ReadText(byte[] content) => s_bytes.GetString(content).Replace("\r", "");

        static string Hash(byte[] content) {
            using var sha = SHA256.Create();
            return BitConverter.ToString(sha.ComputeHash(content)).Replace("-", "").ToLowerInvariant();
        }
    }
}
