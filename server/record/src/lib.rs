//! Records of what committed files were made from, so that nothing out of date gets into a release.
//!
//! Some files are made from others and committed with them: the libraries that Unity loads, from Rust
//! code, and the levels that a server reads, from Unity's scenes. With such a file goes a record: the
//! hashes of what it was made from and of the file itself. What makes the file writes its record too,
//! and a test holds the record against the files as they are, on every pull request and without Unity:
//! [`Libraries::check`] for libraries, [`changed_files`] for anything else.
//!
//! # The format
//!
//! Text, one thing a line. The kit's C# makes the same hashes (`SourceRecord.cs` in
//! `packages/starter-kit/Editor/Network`): the Editor looks whether a library is up to date, and writes the
//! records of levels. The example in `tests/example` holds both to what is written here.
//!
//! ```text
//! # A comment.
//! from <path> <path> ...   the code of a library: files, and folders with Rust code; no spaces in them
//! code <hash>              of that code
//! kit <hash>               of the starter kit's own code, which goes into a game's library too
//! kit-commit <commit>      the kit's in Cargo.lock, or "none" while it is taken from a folder
//! file <hash> <path>       a file that was made, or that something was made from
//! ```
//!
//! Paths have `/`. In a library's record they start from the cargo workspace's folder.
//!
//! **The hash of a file** is the SHA-256 of its bytes. A text (no NUL byte in it) is hashed without its
//! carriage returns, which Git adds and takes away. A Git LFS pointer, which lies in a file's place where
//! Git LFS is not used, has the hash of that file: the one in its line `oid sha256:`. With two such lines it
//! is what a merge conflict leaves, and a text like any other. (Git LFS hashes all bytes, so a text with
//! carriage returns would have two hashes there.)
//!
//! **The hash of code** is the SHA-256 over `<path>\n<text>\n` of every file, in the order of the paths'
//! bytes: of the files named, and of every `.rs` file in and below the folders named. The text is without
//! carriage returns, and without what makes no other library:
//!
//! - in a `.rs` file its tests: all from the first line `#[cfg(test)]` that has a line starting with `mod `
//!   after it. So the tests come last in a file. Such a module ends at its closing line, `}`; after it there
//!   may be more of them, blank lines and `//` comments, and anything else is code and an error here. (A file
//!   with nothing but tests counts, as only the file that names it says so: it is better off in the crate's
//!   `tests`);
//! - in `Cargo.toml` and `Cargo.lock` the lines with `unity-starter-kit.git`: another commit of the kit may
//!   well have the same code, and `kit` says whether it has.

mod sha256;

use sha256::sha256;
use std::collections::BTreeSet;
use std::fs;
use std::io;
use std::path::{Path, PathBuf};

const LFS_POINTER: &[u8] = b"version https://git-lfs.github.com/spec/v1";
/// The start of a module of tests, at the start of a line.
const TESTS: &str = "#[cfg(test)]\nmod ";
/// What a line of `Cargo.toml` or `Cargo.lock` has in it that says where the starter kit comes from.
const KIT_REPOSITORY: &str = "unity-starter-kit.git";
/// The kit's `server` folder, in the checkout that cargo takes the kit from: this crate lies in it.
const KIT_SERVER: &str = concat!(env!("CARGO_MANIFEST_DIR"), "/..");
/// The kit's code that goes into a game's library, from there.
const KIT_CODE: [&str; 4] = ["net/Cargo.toml", "net/src", "destruction/Cargo.toml", "destruction/src"];

/// What is wrong with a file that cannot be read. (The system's own words are in the language of the system.)
fn unreadable(path: &str, error: &io::Error) -> String {
    match error.kind() {
        io::ErrorKind::NotFound => format!("{path} is missing"),
        _ => format!("{path} cannot be read: {error}"),
    }
}

/// The hash of a file.
pub fn hash_file(path: &Path) -> io::Result<String> {
    let mut bytes = fs::read(path)?;
    if bytes.starts_with(LFS_POINTER) {
        let pointer = String::from_utf8_lossy(&bytes);
        let mut hashes = pointer.lines().filter_map(|line| line.strip_prefix("oid sha256:"));
        if let (Some(hash), None) = (hashes.next(), hashes.next()) {
            return Ok(hash.to_owned());
        }
    }
    if !bytes.contains(&0) {
        bytes.retain(|byte| *byte != b'\r');
    }
    Ok(sha256(&bytes))
}

/// The hash of code: of the files that `from` names, and of the Rust code in the folders that it names.
pub fn hash_code(workspace: &Path, from: &[&str]) -> io::Result<String> {
    let mut files = BTreeSet::new();
    for path in from {
        if workspace.join(path).is_dir() {
            find_code(workspace, path, &mut files)?;
        } else {
            files.insert(path.to_string());
        }
    }
    let mut code = Vec::new();
    for path in files {
        code.extend_from_slice(format!("{path}\n").as_bytes());
        code.extend(read_code(workspace, &path)?);
        code.push(b'\n');
    }
    Ok(sha256(&code))
}

fn find_code(workspace: &Path, folder: &str, files: &mut BTreeSet<String>) -> io::Result<()> {
    for entry in fs::read_dir(workspace.join(folder))? {
        let entry = entry?;
        let path = format!("{folder}/{}", entry.file_name().to_string_lossy());
        if entry.file_type()?.is_dir() {
            find_code(workspace, &path, files)?;
        } else if path.ends_with(".rs") {
            files.insert(path);
        }
    }
    Ok(())
}

/// What counts of a file of code. It need not be a text: code can take in any file.
fn read_code(workspace: &Path, path: &str) -> io::Result<Vec<u8>> {
    let mut bytes =
        fs::read(workspace.join(path)).map_err(|error| io::Error::new(error.kind(), unreadable(path, &error)))?;
    bytes.retain(|byte| *byte != b'\r');
    let is_rust = path.ends_with(".rs");
    if !is_rust && !matches!(path.rsplit('/').next(), Some("Cargo.toml" | "Cargo.lock")) {
        return Ok(bytes);
    }
    let mut text = String::from_utf8(bytes).map_err(|_| io::Error::other(format!("{path} is not UTF-8")))?;
    if is_rust {
        let mut modules = text.match_indices(TESTS).map(|(at, _)| at);
        if let Some(tests) = modules.find(|at| *at == 0 || text[..*at].ends_with('\n')) {
            if let Some(line) = code_after(&text[tests..]) {
                let problem = format!("{path} has code after its tests, where it does not count: {line}");
                return Err(io::Error::other(problem));
            }
            text.truncate(tests);
        }
    } else {
        let lines = text.split_inclusive('\n');
        text = lines.filter(|line| !line.contains(KIT_REPOSITORY)).collect();
    }
    Ok(text.into_bytes())
}

/// The first line of code that is in none of these modules of tests.
fn code_after(tests: &str) -> Option<&str> {
    let mut lines = tests.lines().peekable();
    while let Some(line) = lines.next() {
        // What the line has outside of such a module.
        let rest = match lines.next_if(|next| line == "#[cfg(test)]" && next.starts_with("mod ")) {
            Some(module) => match module.split_once([';', '}']) {
                Some((_, rest)) => rest,
                // It goes on to its closing line; without one there is no telling where it ends.
                None => lines.find(|line| line.starts_with('}')).map_or(module, |end| &end[1..]),
            },
            None => line,
        };
        let rest = rest.trim_start();
        if !rest.is_empty() && !rest.starts_with("//") {
            return Some(rest);
        }
    }
    None
}

/// What is wrong with the files of a record, whose paths start from `root`: a sentence for each file that is
/// not as it was, and for each line that makes no sense. Of a missing file it says what to do: what is made
/// again without it may well come out wrong, and with a new record nobody would hear of it.
pub fn changed_files(root: &Path, record: &str) -> Vec<String> {
    let mut wrong = Vec::new();
    for (number, line) in record.lines().enumerate() {
        let other = ["#", "from ", "code ", "kit ", "kit-commit "];
        if line.is_empty() || other.iter().any(|start| line.starts_with(start)) {
            continue;
        }
        let Some((hash, path)) = line.strip_prefix("file ").and_then(|file| file.split_once(' ')) else {
            wrong.push(format!("line {} of the record makes no sense: {line}", number + 1));
            continue;
        };
        match hash_file(&root.join(path)) {
            Ok(now) if now == hash => {}
            Ok(_) => wrong.push(format!("{path} has changed")),
            Err(error) if error.kind() == io::ErrorKind::NotFound => {
                wrong.push(format!("{path} is missing: put it back, or take out what uses it"));
            }
            Err(error) => wrong.push(unreadable(path, &error)),
        }
    }
    wrong
}

/// The commit of the starter kit that a `Cargo.lock` names. All of the kit's crates must come from it, as the hash of the
/// kit's code is of the checkout that this one lies in.
fn kit_commit(lock: &str) -> Result<String, String> {
    let mut commits = BTreeSet::new();
    for package in lock.split("[[package]]") {
        let value = |key: &str| {
            package
                .lines()
                .find_map(|line| line.strip_prefix(key)?.strip_suffix('"'))
        };
        if value("name = \"").is_some_and(|name| name.starts_with("lsk-")) {
            let source = value("source = \"").and_then(|source| source.rsplit_once('#'));
            commits.insert(source.map_or("none", |(_, commit)| commit));
        }
    }
    match Vec::from_iter(commits)[..] {
        [commit] => Ok(commit.to_owned()),
        [one, other, ..] => Err(format!(
            "takes the starter kit's crates from different places ({one} and {other}): take all from the same, in Cargo.toml or \
             in the [patch] of .cargo/config.toml"
        )),
        [] => Err("names no crate of the starter kit".to_owned()),
    }
}

/// What a record says of the code and the libraries: all but the comment and the kit's commit, which can be others while
/// the libraries are up to date.
fn facts_in(record: &str) -> Vec<&str> {
    let is_fact = |line: &&str| !line.starts_with('#') && !line.starts_with("kit-commit ");
    record.lines().filter(is_fact).collect()
}

/// Libraries that are built from Rust code and committed, and their record.
pub struct Libraries<'a> {
    /// The repository's folder, from the package of the test, where cargo runs it: `../..`. (Not with
    /// `env!("CARGO_MANIFEST_DIR")`, which is the folder that the test was compiled in. That is another checkout's when a
    /// build folder was copied or is shared, and cargo does not compile again for it.)
    pub repository: &'a str,
    /// The folder of the cargo workspace in it, such as `Server`. The other paths start from there, and messages name files
    /// from the repository's folder.
    pub workspace: &'a str,
    /// The record's file, beside the crate that the libraries are built from.
    pub record: &'a str,
    /// The script that builds the libraries and then writes the record, as messages name it. With
    /// `-RecordOnly` it writes the record alone.
    pub script: &'a str,
    /// The code they are built from: files, and folders with Rust code. `Cargo.lock` is one of them, for the
    /// crates from elsewhere. Nobody hears of a change in what is not named here: the kit's `server/README.md` says what is
    /// easily forgotten ("Libraries that are out of date").
    pub from: &'a [&'a str],
    /// Whether the starter kit's code goes into them too, as into every game's.
    pub kit: bool,
    /// The libraries, where they are committed.
    pub files: &'a [&'a str],
}

impl Libraries<'_> {
    /// For a test: fails when the libraries are not what the code gives, and says what to do about it.
    ///
    /// The script has it write the record instead, with `LSK_RECORD` in the environment: `write` once it has
    /// built the libraries, `rewrite` when it has not.
    #[track_caller]
    pub fn check(&self) {
        let result = match std::env::var("LSK_RECORD").as_deref() {
            Ok("write") => self.write(),
            Ok("rewrite") => self.rewrite(),
            _ => self.compare(),
        };
        if let Err(problem) = result {
            panic!("\n{problem}\n");
        }
    }

    /// Writes the record for the code and the libraries as they are now. Only right after building them: at any
    /// other time it would call old libraries new.
    pub fn write(&self) -> Result<(), String> {
        let text = self.describe()?;
        if self.read().is_ok_and(|now| now == text) {
            return Ok(()); // Written with other line ends it would look changed to Git.
        }
        fs::write(self.path(self.record), text)
            .map_err(|error| format!("{} cannot be written: {error}", self.shown(self.record)))
    }

    /// Writes the record when only its comment or the kit's commit is another, and fails as `compare` does when more is: it
    /// would call old libraries new.
    pub fn rewrite(&self) -> Result<(), String> {
        let up_to_date = facts_in(&self.describe()?) == facts_in(&self.read()?);
        if up_to_date { self.write() } else { self.compare() }
    }

    /// Holds the record against the code and the libraries as they are now.
    pub fn compare(&self) -> Result<(), String> {
        let (record, script) = (self.shown(self.record), self.script);
        let (now, then) = (self.describe()?, self.read()?);
        if then == now {
            return Ok(());
        }
        let commit_in = |text: &str| {
            let commit = text.lines().find_map(|line| line.strip_prefix("kit-commit "));
            commit.unwrap_or("none").to_owned()
        };
        let (old, new) = (commit_in(&then), commit_in(&now));
        let (facts, recorded) = (facts_in(&now), facts_in(&then));

        let mut wrong = String::new();
        for fact in facts.iter().filter(|fact| !recorded.contains(fact)) {
            let (key, value) = fact.split_once(' ').unwrap_or_default();
            wrong += &match key {
                "code" => {
                    let from: Vec<String> = self.from.iter().map(|path| self.shown(path)).collect();
                    format!("- The code has changed: something in {}.\n", from.join(", "))
                }
                "kit" => format!("- The starter kit's code has changed: from commit {old} to {new}.\n"),
                "file" => {
                    let path = value.split_once(' ').map_or(value, |(_, path)| path);
                    format!("- {} is not the library that was built.\n", self.shown(path))
                }
                _ => continue,
            };
        }
        if !wrong.is_empty() {
            return Err(format!(
                "The libraries do not belong to this code, as {record} shows:\n{wrong}\
                 Run {script}, and commit the libraries and the record with the code."
            ));
        }
        // It has all that it should, but not that alone: one side's code and the other side's library, say.
        if facts != recorded {
            return Err(format!(
                "{record} is not as the script writes it. After a merge it can have lines of both sides, and then nothing \
                 tells whether the libraries belong to this code.\n\
                 Run {script}, and commit the libraries and the record with the code."
            ));
        }
        let why = if old == new {
            "is not as the script writes it".to_owned()
        } else {
            format!("names commit {old} of the starter kit, and Cargo.lock commit {new}, which has the same code")
        };
        Err(format!(
            "The libraries are up to date, but their record is not: {record} {why}.\n\
             Run {script} -RecordOnly, and commit the record."
        ))
    }

    /// The record as it is.
    fn read(&self) -> Result<String, String> {
        let (record, script) = (self.shown(self.record), self.script);
        fs::read_to_string(self.path(self.record))
            .map(|text| text.replace('\r', ""))
            .map_err(|error| format!("{}.\nRun {script}, which writes it.", unreadable(&record, &error)))
    }

    /// The record as it should be for the code and the libraries as they are now.
    fn describe(&self) -> Result<String, String> {
        let hash = |place: &str, folder: &Path, from: &[&str]| {
            hash_code(folder, from).map_err(|error| format!("In {place}: {error}"))
        };
        let mut text = format!(
            "# What the libraries were built from. {} writes this, and cargo test compares it with the code.\n",
            self.script
        );
        text += &format!("from {}\n", self.from.join(" "));
        text += &format!("code {}\n", hash(self.workspace, &self.path(""), self.from)?);
        if self.kit {
            let path = self.shown("Cargo.lock");
            let lock = fs::read_to_string(self.path("Cargo.lock")).map_err(|error| unreadable(&path, &error))?;
            let commit = kit_commit(&lock).map_err(|error| format!("{path} {error}"))?;
            let kit = hash("the starter kit", Path::new(KIT_SERVER), &KIT_CODE)?;
            text += &format!("kit {kit}\nkit-commit {commit}\n");
        }
        for file in self.files {
            let hash = hash_file(&self.path(file))
                .map_err(|error| format!("{}.\nRun {}.", unreadable(&self.shown(file), &error), self.script))?;
            text += &format!("file {hash} {file}\n");
        }
        Ok(text)
    }

    fn path(&self, path: &str) -> PathBuf {
        Path::new(self.repository).join(self.workspace).join(path)
    }

    /// A path as people read it, from the repository's folder.
    fn shown(&self, path: &str) -> String {
        let mut parts: Vec<&str> = self.workspace.split('/').collect();
        for part in path.split('/') {
            if part == ".." {
                parts.pop();
            } else {
                parts.push(part);
            }
        }
        parts.join("/")
    }
}
