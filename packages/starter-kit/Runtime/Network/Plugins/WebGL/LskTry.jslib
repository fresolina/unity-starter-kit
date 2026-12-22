// Rust cannot unwind in a browser: a mistake (a panic) in a world library ends in a trap there, and Unity's player with it.
// Only JavaScript can catch a trap, so guard in server/net/src/world_abi.rs makes its calls through here: then the race ends and
// the game goes on.
var LskTryLibrary = {
    LskTry__deps: ['$stackSave', '$stackRestore'],
    LskTry: function (call, job) {
        var stack = stackSave();
        try {
            {{{ makeDynCall('vi', 'call') }}}(job);
        } catch (error) {
            // A trap, or a stack that is too deep, which Firefox has a name of its own for. Anything else is somebody else's.
            if (!(error instanceof WebAssembly.RuntimeError || error instanceof RangeError || error.name === 'InternalError')) throw error;
            stackRestore(stack);
        }
    },
};
mergeInto(LibraryManager.library, LskTryLibrary);
