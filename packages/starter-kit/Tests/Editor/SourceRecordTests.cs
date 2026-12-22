using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Acurati.StarterKit.Editor;
using NUnit.Framework;
using UnityEditor;
using PackageInfo = UnityEditor.PackageManager.PackageInfo;

namespace Acurati.StarterKit.Tests {
    public class SourceRecordTests {
        string _folder;

        [SetUp]
        public void SetUp() => Directory.CreateDirectory(_folder = Path.GetFullPath(FileUtil.GetUniqueTempPathInProject()));

        [TearDown]
        public void TearDown() => Directory.Delete(_folder, true);

        string Write(string path, string text) {
            string file = Path.Combine(_folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            File.WriteAllText(file, text);
            return file;
        }

        static string Sha256(string text) {
            using var sha = SHA256.Create();
            return string.Concat(sha.ComputeHash(Encoding.UTF8.GetBytes(text)).Select(b => b.ToString("x2")));
        }

        /// <summary>The example that the Rust side, server/record, is held to as well.</summary>
        [Test]
        public void TheHashesAreThoseOfTheRustCrate() {
            string example = Path.Combine(PackageInfo.FindForAssembly(typeof(SourceRecord).Assembly).resolvedPath, "../../server/record/tests/example");
            string record = Path.Combine(example, "plugin/libraries.txt");
            if (!File.Exists(record)) Assert.Ignore($"There is no {Path.GetFullPath(record)}: it comes with the starter kit's repository, not with its package.");

            string[] lines = File.ReadAllLines(record);
            string ValueOf(string key) => lines.Single(line => line.StartsWith(key)).Substring(key.Length);
            Assert.That(SourceRecord.HashCode(example, ValueOf("from ").Split(' ')), Is.EqualTo(ValueOf("code ")));
            string[] files = lines.Where(line => line.StartsWith("file ")).ToArray();
            Assert.That(files, Is.Not.Empty);
            foreach (string[] parts in files.Select(line => line.Split(' '))) {
                Assert.That(SourceRecord.HashFile(Path.Combine(example, parts[2])), Is.EqualTo(parts[1]), parts[2]);
            }
        }

        [Test]
        public void CodeIsHashedWithoutItsTestsAndTheKitsCommit() {
            Write("Cargo.toml", "[workspace]\r\nlsk-net = { git = \"https://x/unity-starter-kit.git\", rev = \"1\" }\r\nserde = \"1\"\r\n");
            Write("race/src/kart.rs", "fn drive() {}\n\n#[cfg(test)]\nuse std::fmt;\n\n#[cfg(test)]\nmod tests {\n    fn drives() {}\n}\n");
            Write("race/src/Zone.rs", "fn zone() {}");
            Write("race/src/kart/wheel.rs", "fn roll() {}\n");
            Write("race/src/notes.txt", "Not code.");
            string expected = Sha256("Cargo.toml\n[workspace]\nserde = \"1\"\n\n"
                + "race/src/Zone.rs\nfn zone() {}\n"
                + "race/src/kart.rs\nfn drive() {}\n\n#[cfg(test)]\nuse std::fmt;\n\n\n"
                + "race/src/kart/wheel.rs\nfn roll() {}\n\n");
            string[] from = { "race/src", "Cargo.toml", "race/src/Zone.rs" };
            Assert.That(SourceRecord.HashCode(_folder, from), Is.EqualTo(expected));

            Write("Cargo.toml", "[workspace]\nlsk-net = { git = \"https://x/unity-starter-kit.git\", rev = \"2\" }\nserde = \"1\"\n");
            Write("race/src/kart.rs", "fn drive() {}\n\n#[cfg(test)]\nuse std::fmt;\n\n#[cfg(test)]\nmod tests {}\n");
            Assert.That(SourceRecord.HashCode(_folder, from), Is.EqualTo(expected), "another commit, and other tests");
            Write("race/src/kart/wheel.rs", "fn roll() { }\n");
            Assert.That(SourceRecord.HashCode(_folder, from), Is.Not.EqualTo(expected), "other code");
        }

        [Test]
        public void CodeAfterTheTestsIsRefused() {
            const string Tests = "fn drive() {}\n\n#[cfg(test)]\nmod trace;\n\n#[cfg(test)]\nmod tests {\n    fn drives() {}\n}\n";
            Write("race/kart.rs", Tests);
            SourceRecord.HashCode(_folder, new[] { "race" });
            Write("race/kart.rs", Tests + "\n/// More.\npub fn brake() {}\n");
            var refused = Assert.Throws<InvalidDataException>(() => SourceRecord.HashCode(_folder, new[] { "race" }));
            Assert.That(refused.Message, Does.StartWith("race/kart.rs has code after its tests ('pub fn brake() {}')"));
        }

        /// <summary>Where it is easily overlooked: farther in, or with something else on its line.</summary>
        [TestCase("    pub fn brake() {}")]
        [TestCase("#[inline] pub fn brake() {}")]
        [TestCase("/* Hard. */ pub fn brake() {}")]
        [TestCase("#[cfg(test)]\nmod trace; pub fn brake() {}")]
        [TestCase("#[cfg(test)]\nmod more {} pub fn brake() {}")]
        [TestCase("#[cfg(test)]\nmod more {\n} pub fn brake() {}")]
        [TestCase("#[cfg(test)]\nmod more {\n    }\npub const GEARS: u32 = 5;")]
        public void HiddenCodeAfterTheTestsIsRefusedToo(string code) {
            Write("race/kart.rs", $"#[cfg(test)]\nmod tests {{\n}}\n\n{code}\n");
            Assert.Throws<InvalidDataException>(() => SourceRecord.HashCode(_folder, new[] { "race" }));
        }

        [Test]
        public void ANamedFileThatIsNotThereIsNamed() {
            var missing = Assert.Throws<FileNotFoundException>(() => SourceRecord.HashCode(_folder, new[] { "race/src" }));
            Assert.That(missing.Message, Does.Contain("race/src is not in").And.Contain(_folder));
        }

        [Test]
        public void AFileHasTheSameHashWithAnyLineEndsAndAsAPointer() {
            string hash = Sha256("one\ntwo\n");
            Assert.That(SourceRecord.HashFile(Write("unix.txt", "one\ntwo\n")), Is.EqualTo(hash));
            Assert.That(SourceRecord.HashFile(Write("windows.txt", "one\r\ntwo\r\n")), Is.EqualTo(hash));
            Assert.That(SourceRecord.HashFile(Write("library.dll", "MZ\0\r\n")), Is.EqualTo(Sha256("MZ\0\r\n")), "not a text");
            Assert.That(SourceRecord.HashFile(Write("pointer.dll", $"version https://git-lfs.github.com/spec/v1\r\noid sha256:{hash}\r\nsize 8\r\n")), Is.EqualTo(hash));
        }

        [Test]
        public void ARecordOfFilesTellsWhichAreNotAsTheyWere() {
            string level = Write("Level one.json", "{}\n");
            string scene = Write("Level one.unity", "walls\n");
            string prefab = Write("Wall.prefab", "wall\n");
            string record = Write("Level one.txt", SourceRecord.Make("What the level was made from.", new[] { level, scene, prefab }));
            Assert.That(File.ReadLines(record).First(), Is.EqualTo("# What the level was made from."));
            Assert.That(SourceRecord.Check(record), Is.Empty);

            // As Git may write it on Windows, and leave it after a merge.
            File.WriteAllText(record, File.ReadAllText(record).Replace("\n", "\r\n") + "<<<<<<< HEAD\r\n");
            File.WriteAllText(scene, "other walls\n");
            File.Delete(prefab);
            Assert.That(SourceRecord.Check(record), Is.EqualTo(new[] {
                $"{scene} has changed",
                $"{prefab} is missing: put it back, or take out what uses it",
                $"line 5 of {record} makes no sense: <<<<<<< HEAD",
            }));
            File.Delete(record);
            Assert.That(SourceRecord.Check(record), Is.EqualTo(new[] { $"there is no {record}" }));
        }
    }
}
