// The page's side is window.demoLoading in WebGLTemplates/AcuratiPwa/index.html; the game's is LoadingScreen.cs.
mergeInto(LibraryManager.library, {
  DemoLoadingIsShown: function () {
    return window.demoLoading && window.demoLoading.isShown() ? 1 : 0;
  },
  DemoLoadingStep: function (text, fraction) {
    if (window.demoLoading) window.demoLoading.step(UTF8ToString(text), fraction);
  },
  DemoLoadingDone: function () {
    if (window.demoLoading) window.demoLoading.done();
  },
});
