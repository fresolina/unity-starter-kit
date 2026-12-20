// The page's side is window.gameLoading in the AcuratiPwa template's index.html; the game's is WebLoadingScreen.cs.
mergeInto(LibraryManager.library, {
  StarterKitLoading_IsShown: function () {
    return window.gameLoading && window.gameLoading.isShown() ? 1 : 0;
  },
  StarterKitLoading_Step: function (text, fraction) {
    if (window.gameLoading) window.gameLoading.step(UTF8ToString(text), fraction);
  },
  StarterKitLoading_Done: function () {
    if (window.gameLoading) window.gameLoading.done();
  },
});
