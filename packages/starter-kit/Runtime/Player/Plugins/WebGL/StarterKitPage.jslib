// The page the game runs in, for DesktopInput.cs and PlayerMode.cs.
mergeInto(LibraryManager.library, {
    StarterKitPage_HasFocus: function () {
        return document.hasFocus() ? 1 : 0;
    },
    // An iPad's browser says that it is a Mac's. No Mac has a touch screen.
    StarterKitPage_IsTouchMac: function () {
        return navigator.maxTouchPoints > 1 && /Macintosh/.test(navigator.userAgent) ? 1 : 0;
    },
});
