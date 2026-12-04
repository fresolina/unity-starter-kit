// The page the game runs in, for DesktopInput.cs.
mergeInto(LibraryManager.library, {
    StarterKitPage_HasFocus: function () {
        return document.hasFocus() ? 1 : 0;
    },
});
