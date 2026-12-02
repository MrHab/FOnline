var RoaUiViewportPlugin = {
  // CSS visual viewport mapped back to the real canvas framebuffer.
  RoaUi_ChatFormVisibleY: function (minPtr, maxPtr) {
    var canvas = Module['canvas'];
    var view = window.visualViewport;
    if (!canvas || !view || !view.height) return 0;
    var rect = canvas.getBoundingClientRect();
    if (!(rect.height > 0 && canvas.height > 0)) return 0;
    var top = Math.max(rect.top, view.offsetTop);
    var bottom = Math.min(rect.bottom, view.offsetTop + view.height);
    if (!(bottom > top)) return 0;
    var factor = canvas.height / rect.height;
    HEAPF32[minPtr >> 2] = (rect.bottom - bottom) * factor;
    HEAPF32[maxPtr >> 2] = (rect.bottom - top) * factor;
    return 1;
  },
  RoaUi_CanvasPixelRatio: function () {
    var canvas = Module['canvas'];
    if (!canvas || typeof canvas.getBoundingClientRect !== 'function') return 1;
    var rect = canvas.getBoundingClientRect();
    var x = canvas.width / rect.width;
    var y = canvas.height / rect.height;
    if (!Number.isFinite(x) || !Number.isFinite(y) || x <= 0 || y <= 0) return 1;
    // The game canvas fills the viewport with the same aspect in CSS and its
    // native backing buffer. Read their actual ratio, including browser zoom.
    return Math.min(x, y);
  }
};
mergeInto(LibraryManager.library, RoaUiViewportPlugin);
