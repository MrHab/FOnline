var RoaFrameCompressionPlugin = {
  RoaFrame_CompressionSupported: function () {
    try {
      if (typeof DecompressionStream !== 'function' || typeof TextDecoder !== 'function') return 0;
      new DecompressionStream('gzip');
      return 1;
    } catch (error) { return 0; }
  },
  RoaFrame_Inflate: function (encodedPtr, expected, id, callback) {
    var encoded = UTF8ToString(encodedPtr);
    var finish = function (text) {
      var ptr = 0;
      if (text !== null) {
        ptr = _malloc(lengthBytesUTF8(text) + 1);
        stringToUTF8(text, ptr, lengthBytesUTF8(text) + 1);
      }
      try { {{{ makeDynCall('vii', 'callback') }}}(id, ptr); }
      finally { if (ptr) _free(ptr); }
    };
    (async function () {
      try {
        if (expected <= 0 || expected > 262144 || encoded.length > 349528) return null;
        var binary = atob(encoded), packed = new Uint8Array(binary.length);
        for (var i = 0; i < binary.length; i++) packed[i] = binary.charCodeAt(i);
        var source = new ReadableStream({ start: function (controller) { controller.enqueue(packed); controller.close(); } });
        var reader = source.pipeThrough(new DecompressionStream('gzip')).getReader();
        var output = new Uint8Array(expected), used = 0;
        try {
          for (;;) {
            var chunk = await reader.read();
            if (chunk.done) break;
            if (used + chunk.value.length > expected) { await reader.cancel(); return null; }
            output.set(chunk.value, used); used += chunk.value.length;
          }
        } finally { reader.releaseLock(); }
        if (used !== expected) return null;
        return new TextDecoder('utf-8', { fatal: true }).decode(output);
      } catch (error) { return null; }
    })().then(finish);
  }
};
mergeInto(LibraryManager.library, RoaFrameCompressionPlugin);
