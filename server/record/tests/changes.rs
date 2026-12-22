//! What a record notices, and what it tells people to do: tried on a small game in a folder of its own.

use lsk_record::{Libraries, changed_files};
use std::fs;
use std::path::Path;

const COMMIT: &str = "1111111111111111111111111111111111111111";
const OTHER_COMMIT: &str = "2222222222222222222222222222222222222222";
const MANIFEST: &str = "[workspace.dependencies]
lsk-net = { git = \"https://github.com/fresolina/unity-starter-kit.git\", rev = \"1111111111111111111111111111111111111111\" }
libm = \"0.2\"
";
const LOCK: &str = "[[package]]
name = \"libm\"
version = \"0.2.15\"

[[package]]
name = \"lsk-net\"
version = \"0.1.0\"
source = \"git+https://github.com/fresolina/unity-starter-kit.git?rev=1111111111111111111111111111111111111111#1111111111111111111111111111111111111111\"
";
const CODE: &str = "pub fn laps() -> u32 {
    3
}

#[cfg(test)]
mod tests {
    // As many as the screen says.
}
";
const LIBRARY: &str = "Assets/Plugins/x86_64/game.dll";
const RECORD: &str = "Server/plugin/libraries.txt";

struct Game {
    folder: String,
}

impl Game {
    /// A game whose libraries are built from its code.
    fn new(name: &str) -> Self {
        let folder = format!("{}/{name}", env!("CARGO_TARGET_TMPDIR"));
        let _ = fs::remove_dir_all(&folder);
        let game = Self { folder };
        game.put("Server/Cargo.toml", MANIFEST);
        game.put("Server/Cargo.lock", LOCK);
        game.put("Server/race/src/lib.rs", CODE);
        game.put("Server/plugin/src/lib.rs", "pub use race::laps;\n");
        game.put(LIBRARY, "MZ\0 for Windows");
        game.put("Assets/Plugins/WebGL/libgame.a", "!<arch>\0 for the web");
        game.libraries().write().unwrap();
        assert_eq!(game.problem(), "");
        game
    }

    fn libraries(&self) -> Libraries<'_> {
        Libraries {
            repository: &self.folder,
            workspace: "Server",
            record: "plugin/libraries.txt",
            script: "Server/build-plugin.ps1",
            from: &["Cargo.toml", "Cargo.lock", "race/src", "plugin/src"],
            kit: true,
            files: &["../Assets/Plugins/x86_64/game.dll", "../Assets/Plugins/WebGL/libgame.a"],
        }
    }

    /// What the check says; nothing when all is well.
    fn problem(&self) -> String {
        self.libraries().compare().err().unwrap_or_default()
    }

    fn record(&self) -> String {
        fs::read_to_string(Path::new(&self.folder).join(RECORD)).unwrap()
    }

    fn put(&self, path: &str, bytes: impl AsRef<[u8]>) {
        let path = Path::new(&self.folder).join(path);
        fs::create_dir_all(path.parent().unwrap()).unwrap();
        fs::write(path, bytes).unwrap();
    }

    fn change(&self, path: &str, old: &str, new: &str) {
        let text = fs::read_to_string(Path::new(&self.folder).join(path)).unwrap();
        assert!(text.contains(old), "{path} has no {old}");
        self.put(path, text.replace(old, new));
    }
}

#[test]
fn changed_code_needs_new_libraries() {
    let game = Game::new("code");
    game.change("Server/race/src/lib.rs", "    3", "    4");
    assert_eq!(
        game.problem(),
        "The libraries do not belong to this code, as Server/plugin/libraries.txt shows:\n\
         - The code has changed: something in Server/Cargo.toml, Server/Cargo.lock, Server/race/src, Server/plugin/src.\n\
         Run Server/build-plugin.ps1, and commit the libraries and the record with the code."
    );
    assert_eq!(
        game.libraries().rewrite().unwrap_err(),
        game.problem(),
        "it would hide the change"
    );
    game.change("Server/race/src/lib.rs", "    4", "    3");
    assert_eq!(game.problem(), "");

    // Another file, and another version of a crate from elsewhere.
    game.put("Server/race/src/kart/wheel.rs", "");
    assert!(game.problem().contains("The code has changed"));
    fs::remove_dir_all(format!("{}/Server/race/src/kart", game.folder)).unwrap();
    game.change("Server/Cargo.lock", "0.2.15", "0.2.16");
    assert!(game.problem().contains("The code has changed"));
}

#[test]
fn tests_and_line_ends_are_no_change() {
    let game = Game::new("tests");
    game.change("Server/race/src/lib.rs", "As many", "Just as many");
    assert_eq!(game.problem(), "");
    for path in [
        "Server/Cargo.toml",
        "Server/Cargo.lock",
        "Server/race/src/lib.rs",
        RECORD,
    ] {
        game.change(path, "\n", "\r\n");
    }
    assert_eq!(game.problem(), "");
    game.libraries().write().unwrap();
    assert!(game.record().contains("\r\n"), "a record that is right is left alone");
}

/// It would count for nothing, so that nobody would hear that the libraries are old.
#[test]
fn code_after_the_tests_is_refused() {
    let game = Game::new("order");
    for (after, code) in [
        ("\npub fn karts() -> u32 {\n    8\n}\n", "pub fn karts() -> u32 {"),
        // Where it is easily overlooked: farther in, or with something else on its line.
        ("\n    pub fn karts() {}\n", "pub fn karts() {}"),
        ("\n#[inline] pub fn karts() {}\n", "#[inline] pub fn karts() {}"),
        ("\n/* 8 */ pub fn karts() {}\n", "/* 8 */ pub fn karts() {}"),
        ("\n#[cfg(test)]\nmod trace; pub fn karts() {}\n", "pub fn karts() {}"),
        ("\n#[cfg(test)]\nmod more {} pub fn karts() {}\n", "pub fn karts() {}"),
        ("\n#[cfg(test)]\nmod more {\n} pub fn karts() {}\n", "pub fn karts() {}"),
        // It may be anywhere in this, as the module's end is not where rustfmt puts it.
        (
            "\n#[cfg(test)]\nmod more {\n    }\npub const KARTS: u32 = 8;\n",
            "mod more {",
        ),
    ] {
        game.put("Server/race/src/lib.rs", format!("{CODE}{after}"));
        assert_eq!(
            game.problem(),
            format!("In Server: race/src/lib.rs has code after its tests, where it does not count: {code}")
        );
    }
}

#[test]
fn another_commit_of_the_kit_with_the_same_code_needs_only_a_new_record() {
    let game = Game::new("commit");
    game.change("Server/Cargo.toml", COMMIT, OTHER_COMMIT);
    game.change("Server/Cargo.lock", COMMIT, OTHER_COMMIT);
    assert_eq!(
        game.problem(),
        format!(
            "The libraries are up to date, but their record is not: Server/plugin/libraries.txt names commit {COMMIT} of the \
             starter kit, and Cargo.lock commit {OTHER_COMMIT}, which has the same code.\n\
             Run Server/build-plugin.ps1 -RecordOnly, and commit the record."
        )
    );
    game.libraries().rewrite().unwrap();
    assert_eq!(game.problem(), "");
}

/// The hash of the kit's code is of the checkout that lsk-record comes from, so everything else must come from it too.
#[test]
fn the_kits_crates_must_come_from_one_place() {
    let game = Game::new("places");
    let record = LOCK.replace("lsk-net", "lsk-record").replace(COMMIT, OTHER_COMMIT);
    game.put("Server/Cargo.lock", format!("{LOCK}{record}"));
    assert_eq!(
        game.problem(),
        format!(
            "Server/Cargo.lock takes the starter kit's crates from different places ({COMMIT} and {OTHER_COMMIT}): take all \
             from the same, in Cargo.toml or in the [patch] of .cargo/config.toml"
        )
    );
    // The one from a folder on this computer, as while both are being changed, and the other forgotten.
    let from_folder = LOCK.replace("source = ", "# source = ");
    game.put("Server/Cargo.lock", format!("{from_folder}{record}"));
    assert!(
        game.problem().contains(&format!("({OTHER_COMMIT} and none)")),
        "{}",
        game.problem()
    );
    game.put("Server/Cargo.lock", from_folder);
    game.libraries().write().unwrap();
    assert!(game.record().contains("\nkit-commit none\n"), "{}", game.record());
}

#[test]
fn other_code_of_the_kit_needs_new_libraries() {
    let game = Game::new("kit");
    // As if they had been built with another version of it.
    game.change(RECORD, "\nkit ", "\nkit 0");
    game.change(RECORD, COMMIT, OTHER_COMMIT);
    let problem = game.problem();
    assert!(
        problem.contains(&format!(
            "kit's code has changed: from commit {OTHER_COMMIT} to {COMMIT}.\nRun Server/build-plugin.ps1,"
        )),
        "{problem}"
    );
}

#[test]
fn a_library_must_be_the_one_that_was_built() {
    let game = Game::new("library");
    game.put(LIBRARY, "MZ\0 from somewhere else");
    let problem = game.problem();
    assert!(
        problem.contains(&format!("- {LIBRARY} is not the library that was built.\nRun ")),
        "{problem}"
    );
    assert!(!problem.contains("libgame.a"), "{problem}");

    // Without Git LFS there is a pointer in its place, to the library that was built or to another.
    let pointer = "version https://git-lfs.github.com/spec/v1\noid sha256:HASH\nsize 15\n";
    let record = game.record();
    let built = record.lines().find_map(|line| line.strip_prefix("file ")).unwrap();
    game.put(LIBRARY, pointer.replace("HASH", built.split_once(' ').unwrap().0));
    assert_eq!(game.problem(), "");
    game.put(LIBRARY, pointer.replace("HASH", &"0".repeat(64)));
    assert!(game.problem().contains(LIBRARY));

    fs::remove_file(format!("{}/{LIBRARY}", game.folder)).unwrap();
    assert_eq!(
        game.problem(),
        format!("{LIBRARY} is missing.\nRun Server/build-plugin.ps1.")
    );
}

/// Both sides of a merge can have built the libraries. Their record then has the code of one side and the library of the
/// other, whichever was kept of each.
#[test]
fn a_record_with_both_sides_of_a_merge_needs_new_libraries() {
    let game = Game::new("merge");
    let ours = game.record();
    game.change("Server/race/src/lib.rs", "    3", "    4");
    game.put(LIBRARY, "MZ\0 for Windows, with 4 laps");
    game.libraries().write().unwrap();
    let theirs = game.record();
    game.change("Server/race/src/lib.rs", "    4", "    3");
    for merged in [
        format!("<<<<<<< HEAD\n{ours}=======\n{theirs}>>>>>>> main\n"),
        format!("{ours}{theirs}"),
    ] {
        game.put(RECORD, &merged);
        assert_eq!(
            game.problem(),
            "Server/plugin/libraries.txt is not as the script writes it. After a merge it can have lines of both sides, and \
             then nothing tells whether the libraries belong to this code.\n\
             Run Server/build-plugin.ps1, and commit the libraries and the record with the code."
        );
        assert_eq!(game.libraries().rewrite().unwrap_err(), game.problem());
        assert_eq!(game.record(), merged);
    }
}

#[test]
fn a_record_must_be_there_and_whole() {
    let game = Game::new("record");
    game.change(RECORD, "# What", "# From what");
    assert!(
        game.problem()
            .contains("is not as the script writes it.\nRun Server/build-plugin.ps1 -RecordOnly")
    );
    fs::remove_file(Path::new(&game.folder).join(RECORD)).unwrap();
    assert_eq!(
        game.problem(),
        "Server/plugin/libraries.txt is missing.\nRun Server/build-plugin.ps1, which writes it."
    );
    game.put(RECORD, "");
    fs::remove_dir_all(format!("{}/Server/race", game.folder)).unwrap();
    assert_eq!(game.problem(), "In Server: race/src is missing");
}

/// The record of something else than a library, such as a level that was exported from a scene.
#[test]
fn the_files_of_any_record_can_be_checked() {
    let game = Game::new("files");
    game.put("Level one.txt", "a wall\r\n");
    let hash = lsk_record::hash_file(&Path::new(&game.folder).join("Level one.txt")).unwrap();
    let record =
        format!("# What it was exported from.\r\nfile {hash} Level one.txt\r\nfile {hash} Level two.txt\r\nfil\r\n");
    assert_eq!(
        changed_files(Path::new(&game.folder), &record),
        [
            "Level two.txt is missing: put it back, or take out what uses it",
            "line 4 of the record makes no sense: fil"
        ]
    );

    game.put("Level one.txt", "a tree\n");
    game.put("Level two.txt", "a wall\n");
    assert_eq!(
        changed_files(Path::new(&game.folder), &record)[0],
        "Level one.txt has changed"
    );
}
