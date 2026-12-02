mergeInto(LibraryManager.library, {
  RoaWebGl_DiagnosticFlags: function () {
    // Read only the explicit opt-in flags. Never inspect fields, credentials or input events.
    var search = new URLSearchParams(window.location.search);
    var hash = new URLSearchParams(window.location.hash.slice(1));
    var enabled = function (key) { return search.get(key) === '1' || hash.get(key) === '1'; };
    return (enabled('roaperf') ? 1 : 0) | (enabled('roadebug') ? 2 : 0);
  }
});
