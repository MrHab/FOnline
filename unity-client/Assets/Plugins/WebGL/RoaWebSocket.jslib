// Мост к браузерному WebSocket для RoaWebGlWebSocket (RoaWebSocketTransport.cs).
// Standard text events/ACKs and negotiated single-frame binary movement.
var RoaWebSocketPlugin = {
  $RoaWs: {
    sockets: {},
    nextId: 1,
    onOpen: null,
    onMessage: null,
    onBinary: null,
    onClose: null,
    onError: null,
    callString: function (cb, id, text) {
      var length = lengthBytesUTF8(text) + 1;
      var ptr = _malloc(length);
      stringToUTF8(text, ptr, length);
      try { {{{ makeDynCall('vii', 'cb') }}}(id, ptr); } finally { _free(ptr); }
    },
    callClose: function (cb, id, code, reason) {
      var length = lengthBytesUTF8(reason) + 1;
      var ptr = _malloc(length);
      stringToUTF8(reason, ptr, length);
      try { {{{ makeDynCall('viii', 'cb') }}}(id, code, ptr); } finally { _free(ptr); }
    }
  },

  RoaWs_Init: function (onOpen, onMessage, onClose, onError) {
    RoaWs.onOpen = onOpen;
    RoaWs.onMessage = onMessage;
    RoaWs.onClose = onClose;
    RoaWs.onError = onError;
  },

  RoaWs_InitBinary: function (onBinary) { RoaWs.onBinary = onBinary; },

  RoaWs_Connect: function (urlPtr) {
    var url = UTF8ToString(urlPtr);
    var id = RoaWs.nextId++;
    var socket;
    try {
      socket = new WebSocket(url);
    } catch (e) {
      return -1;
    }
    RoaWs.sockets[id] = socket;
    socket.binaryType = 'arraybuffer';
    socket.onopen = function () {
      if (RoaWs.onOpen) {{{ makeDynCall('vi', 'RoaWs.onOpen') }}}(id);
    };
    socket.onmessage = function (event) {
      if (typeof event.data === 'string') {
        if (RoaWs.onMessage) RoaWs.callString(RoaWs.onMessage, id, event.data);
      } else if (event.data instanceof ArrayBuffer && RoaWs.onBinary) {
        var bytes = new Uint8Array(event.data);
        if (bytes.length < 17 || bytes.length > 262144) {
          if (RoaWs.onError) RoaWs.callString(RoaWs.onError, id, 'Invalid binary frame size');
          return;
        }
        var ptr = _malloc(bytes.length);
        try {
          HEAPU8.set(bytes, ptr);
          {{{ makeDynCall('viii', 'RoaWs.onBinary') }}}(id, ptr, bytes.length);
        } finally { _free(ptr); }
      }
    };
    socket.onerror = function () {
      if (RoaWs.onError) RoaWs.callString(RoaWs.onError, id, 'WebSocket error');
    };
    socket.onclose = function (event) {
      if (RoaWs.onClose) RoaWs.callClose(RoaWs.onClose, id, event.code || 0, event.reason || '');
      delete RoaWs.sockets[id];
    };
    return id;
  },

  RoaWs_Send: function (id, textPtr) {
    var socket = RoaWs.sockets[id];
    if (!socket || socket.readyState !== 1) return;
    socket.send(UTF8ToString(textPtr));
  },

  RoaWs_Close: function (id) {
    var socket = RoaWs.sockets[id];
    if (!socket) return;
    try { socket.close(1000, 'client shutdown'); } catch (e) {}
    delete RoaWs.sockets[id];
  },

  // 0 — connecting, 1 — open, 2 — closing, 3 — closed/нет
  RoaWs_State: function (id) {
    var socket = RoaWs.sockets[id];
    return socket ? socket.readyState : 3;
  },

  RoaWs_BufferedBytes: function (id) {
    var socket = RoaWs.sockets[id];
    return socket ? Math.min(socket.bufferedAmount, 2147483647) : 0;
  }
};

autoAddDeps(RoaWebSocketPlugin, '$RoaWs');
mergeInto(LibraryManager.library, RoaWebSocketPlugin);
