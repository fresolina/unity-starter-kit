//! The example in `tests/example`: a small workspace with a record whose hashes are right. The kit's C# reads it too, so
//! that both make the same hashes. It has what two implementations may well do differently:
//!
//! - line ends of every kind, a byte order mark, letters that are not ASCII (its `.gitattributes` keeps every byte);
//! - `Zone.rs`, first by its bytes and last in a dictionary, and `kart2.rs`, which comes after `kart/wheel.rs` but before
//!   `kart\wheel.rs`;
//! - tests to leave out, and lines that only look like the start of them;
//! - lines of the starter kit's in `Cargo.toml` and `Cargo.lock`, and a file that is no code;
//! - a library, and a Git LFS pointer that stands for it. The pointer lacks the `size` that a real one has: Git LFS would
//!   otherwise take it for one of its own and look for the file when somebody pushes.

use lsk_record::{changed_files, hash_code};
use std::path::Path;

#[test]
fn the_example_has_the_hashes_in_its_record() {
    let example = Path::new(concat!(env!("CARGO_MANIFEST_DIR"), "/tests/example"));
    let record = std::fs::read_to_string(example.join("plugin/libraries.txt")).unwrap();
    let value = |key: &str| record.lines().find_map(|line| line.strip_prefix(key)).unwrap();
    let from: Vec<&str> = value("from ").split(' ').collect();
    assert_eq!(hash_code(example, &from).unwrap(), value("code "));
    assert_eq!(changed_files(example, &record), [""; 0]);
}
