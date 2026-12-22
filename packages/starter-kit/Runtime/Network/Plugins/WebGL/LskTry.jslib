// Rust cannot unwind in a browser: a mistake (a panic) in a world library ends in a trap there, and Unity's player with it.
// Only JavaScript can catch a trap, so guard in server/net/src/world_abi.rs makes its calls through here: then the race ends and
// the game goes on. Returns 1 when the call came back by itself.
var LskTryLibrary = {
    LskTry__deps: ['$stackSave', '$stackRestore'],
    LskTry: function (call, job) {
        var stack = stackSave();
        try {
            {{{ makeDynCall('vi', 'call') }}}(job);
            return 1;
        } catch (error) {
            // Anything but a trap is somebody else's.
            if (!(error instanceof WebAssembly.RuntimeError)) throw error;
            stackRestore(stack);
            return 0;
        }
    },
};
mergeInto(LibraryManager.library, LskTryLibrary);
