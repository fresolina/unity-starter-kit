//! The libraries in the package are built from this code. `plugin/libraries.txt` says what they were built from (see
//! [`lsk_record`]), and `build-plugin.ps1` writes it: with `LSK_RECORD=write` this test does that instead.

use lsk_record::Libraries;

#[test]
fn the_libraries_are_built_from_this_code() {
    let libraries = Libraries {
        repository: concat!(env!("CARGO_MANIFEST_DIR"), "/../.."),
        workspace: "server",
        record: "plugin/libraries.txt",
        script: "server/build-plugin.ps1",
        from: &[
            "Cargo.toml",
            "Cargo.lock",
            "net/Cargo.toml",
            "net/src",
            "plugin/Cargo.toml",
            "plugin/src",
            "testplugin/Cargo.toml",
            "testplugin/src",
        ],
        // This is the kit: its code is all above.
        kit: false,
        files: &[
            "../packages/starter-kit/Runtime/Network/Plugins/x86_64/lsk_plugin.dll",
            "../packages/starter-kit/Runtime/Network/Plugins/WebGL/liblsk_plugin.a",
            "../packages/starter-kit/Tests/Editor/Plugins/x86_64/lsk_test.dll",
        ],
    };
    libraries.check();
}
