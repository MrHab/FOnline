'use strict';
const { EventEmitter } = require('node:events');
const { runNetworkWorker } = require('./network-io-worker');
const port = new EventEmitter();
let ready = false, queue = [], sending = false;
const preparedSockets = new Map();
function flush() {
  if (sending || !queue.length || !process.connected) return;
  sending = true; const batch = queue; queue = [];
  process.send(batch, error => {
    sending = false;
    if (error) process.exitCode = 1;
    else flush();
  });
}
port.postMessage = batch => {
  queue.push(...batch);
  if (queue.length > 65536) throw new Error('Network process input queue exceeded limit');
  flush();
};
port.close = () => { if (process.connected) process.disconnect(); };
process.on('message', (message, socket) => {
  if (message.op === 'init' && !ready) {
    ready = true; runNetworkWorker(port, message.data);
  } else if (message.op === 'socket' && ready && socket) {
    socket.pause();
    const onError = () => socket.destroy();
    socket.on('error', onError);
    preparedSockets.set(message.transferId, { socket, head: message.head, onError });
    process.send([{ op: 'socketPrepared', transferId: message.transferId }]);
  } else if (message.op === 'activateSocket' && ready) {
    const prepared = preparedSockets.get(message.transferId);
    preparedSockets.delete(message.transferId);
    if (prepared) {
      port.accept(prepared.socket, prepared.head);
      prepared.socket.off('error', prepared.onError);
    }
  } else if (message.op === 'cancelSocket') {
    const prepared = preparedSockets.get(message.transferId);
    preparedSockets.delete(message.transferId); prepared?.socket.destroy();
  }
  else if (ready && Array.isArray(message)) port.emit('message', message);
});
process.on('disconnect', () => process.exit());
