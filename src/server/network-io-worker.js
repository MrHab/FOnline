'use strict';
const http = require('node:http');
const { Server } = require('socket.io');
const { monitorEventLoopDelay, performance } = require('node:perf_hooks');
const { SharedMovementMailbox, compactMovement, movementFlags } = require('./shared-movement-mailbox');
const { proxyHeaders } = require('./network-private-http');
const { OutgoingMovementQueue } = require('./outgoing-movement-queue');
const { encodeMovementDatagram, MAX_ROWS } = require('./network-movement-datagrams');
const { prepareMovementBroadcasts } = require('./prepared-movement-adapter');

function runNetworkWorker(parentPort, workerData) {
const mailbox = new SharedMovementMailbox(workerData.capacity, workerData.buffers);
const peers = new Map(), acknowledgements = new Map(), origins = new Map();
const pendingNamespaces = new Map();
function trackNamespaceAdmission(engine) {
  const row = { openedAt: Date.now(), receivedPackets: 0, connectPackets: 0 };
  const packet = value => {
    row.receivedPackets++;
    if (value.type === 'message' && typeof value.data === 'string' && value.data[0] === '0') row.connectPackets++;
  };
  const cleanup = () => { pendingNamespaces.delete(engine); engine.off('packet', packet); engine.off('close', cleanup); };
  row.cleanup = cleanup; pendingNamespaces.set(engine, row);
  engine.on('packet', packet); engine.once('close', cleanup);
}
function namespaceAdmissionMetrics(now) {
  let oldestMs = 0, receivedPackets = 0, connectPackets = 0, bufferedPackets = 0;
  for (const [engine, row] of pendingNamespaces) {
    oldestMs = Math.max(oldestMs, now - row.openedAt);
    receivedPackets += row.receivedPackets; bufferedPackets += engine.writeBuffer.length;
    connectPackets += row.connectPackets;
  }
  return { pending: pendingNamespaces.size, oldestMs, receivedPackets, connectPackets, bufferedPackets };
}
const generations = new Int32Array(workerData.capacity);
const free = Array.from({ length: workerData.capacity }, (_, i) => workerData.capacity - i - 1);
const agent = new http.Agent({ keepAlive: true, maxSockets: 128 });
let nextAck = 0, nextOrigin = 0, backendPort = 0, io, closing = false;
let allowedOrigins = workerData.allowedOrigins || null;
let queued = [], scheduled = false;
const lag = monitorEventLoopDelay({ resolution: 10 }); lag.enable();
let previousUtilization = performance.eventLoopUtilization();
let movementReceived = 0;
const eventCounts = Object.create(null);
let reliablePending = 0, lifecyclePending = 0;
function send(message) {
  queued.push(message);
  if (!scheduled) { scheduled = true; setImmediate(() => {
    scheduled = false; const batch = queued; queued = []; parentPort.postMessage(batch);
  }); }
}
const front = http.createServer((req, res) => {
  const headers = proxyHeaders(req, workerData.secret);
  const bodylessRead = (req.method === 'GET' || req.method === 'HEAD')
    && headers['transfer-encoding'] === undefined
    && (headers['content-length'] === undefined || headers['content-length'] === '0');
  let upstream;
  function forward(freshSocket) {
    const outgoing = http.request({ agent: freshSocket ? false : agent, host: '127.0.0.1', port: backendPort,
      method: req.method, path: req.url, headers }, response => {
      res.writeHead(response.statusCode, response.headers);
      response.on('error', () => res.destroy());
      response.pipe(res);
    });
    upstream = outgoing;
    outgoing.on('error', error => {
      if (req.aborted || res.destroyed) return;
      // The private server can close an idle socket while the worker is reusing it.
      if (bodylessRead && !freshSocket && outgoing.reusedSocket && error.code === 'ECONNRESET' && !res.headersSent) {
        forward(true);
        return;
      }
      if (res.headersSent) res.destroy();
      else { res.writeHead(502); res.end(); }
    });
    if (bodylessRead) outgoing.end();
    else req.pipe(outgoing);
  }
  req.on('aborted', () => upstream.destroy());
  res.on('close', () => { if (!res.writableEnded) upstream.destroy(); });
  if (bodylessRead) req.resume();
  forward(false);
});
front.on('error', error => send({ op: 'error', message: error.message, code: error.code }));
parentPort.accept = (socket, head) => {
  // Replay through the readable buffer, preserving stream backpressure and
  // parser/upgrade ordering. A synthetic data event bypasses that state while
  // the handed-off socket is paused.
  if (head?.length) socket.unshift(head);
  front.emit('connection', socket);
  socket.resume();
};
// Process workers cannot share the world's mailbox. Publish each peer's latest
// pure movement privately; reliable events include their preceding movement.
const dirtyMoves = new Set(); let movementImmediate = null;
const movementSocket = workerData.movementUdpPort ? require('node:dgram').createSocket({ type: 'udp4', sendBufferSize: 1024 * 1024 }) : null;
const movementSecret = workerData.movementSecret ? Buffer.from(workerData.movementSecret, 'hex') : null;
let pendingDatagrams = 0, movementDatagramsSent = 0, movementRowsPublished = 0, movementDatagramErrors = 0;
if (movementSocket) { movementSocket.unref(); movementSocket.on('error', error => send({ op: 'error', message: error.message })); }
function publishMovement() {
  movementImmediate = null;
  if (!dirtyMoves.size) return;
  const rows = new Float64Array(dirtyMoves.size * 11); let at = 0;
  for (const peer of dirtyMoves) if (peer.latest) {
    const { data, ordinal } = peer.latest;
    rows[at++] = peer.slot; rows[at++] = peer.generation; rows[at++] = peer.barrier; rows[at++] = ordinal;
    rows[at++] = data.seq; rows[at++] = data.x; rows[at++] = data.z; rows[at++] = data.vx;
    rows[at++] = data.vz; rows[at++] = data.angle; rows[at++] = movementFlags(data);
  }
  dirtyMoves.clear();
  if (movementSocket) {
    for (let offset = 0; offset < at && pendingDatagrams < 32; offset += MAX_ROWS * 11) {
      const packet = encodeMovementDatagram(rows.subarray(offset, Math.min(at, offset + MAX_ROWS * 11)), workerData.owner, movementSecret);
      pendingDatagrams++;
      const count = (packet.length - 24) / 88;
      movementSocket.send(packet, workerData.movementUdpPort, '127.0.0.1', error => {
        pendingDatagrams--;
        if (error) movementDatagramErrors++;
        else { movementDatagramsSent++; movementRowsPublished += count; }
      });
    }
  } else if (at) send({ op: 'movementBatch', rows: at === rows.length ? rows : rows.slice(0, at) });
}

function boundary(peer, message) {
  // Bound reliable queues by disconnecting a flooding sender, never by silently
  // discarding purchases/attacks or replacing them with newer commands.
  if (peer.pending >= 512 || reliablePending >= 32768) { peer.socket.disconnect(true); return; }
  peer.pending++; reliablePending++;
  dirtyMoves.delete(peer);
  peer.barrier = (peer.barrier + 1) | 0;
  mailbox.fence(peer.slot, peer.generation, peer.barrier);
  send({ ...message, id: peer.socket.id, before: peer.latest, barrier: peer.barrier });
  peer.latest = null;
}
function connected(socket) {
  pendingNamespaces.get(socket.conn)?.cleanup();
  if (!free.length || lifecyclePending >= 16384) { socket.disconnect(true); return; }
  const slot = free.pop(), generation = ++generations[slot];
  const peer = { socket, slot, generation, barrier: 0, ordinal: 0, latest: null, pending: 0, ackIds: new Set(), lastSeq: 0, flags: null };
  peers.set(socket.id, peer); mailbox.fence(slot, generation, 0);
  lifecyclePending++; send({ op: 'connect', id: socket.id, slot, generation, handshake: socket.handshake });
  socket.onAny((event, ...args) => {
    if (closing || !socket.connected) return;
    const callback = typeof args.at(-1) === 'function' ? args.pop() : null;
    const data = args[0];
    if (event === 'state' && !callback && args.length === 1 && compactMovement(data)
      && data.seq > peer.lastSeq && (peer.flags === null || peer.flags === movementFlags(data))) {
      movementReceived++; peer.lastSeq = data.seq; peer.flags = movementFlags(data);
      peer.latest = { ordinal: ++peer.ordinal, data };
      if (workerData.processPool) {
        dirtyMoves.add(peer);
        if (!movementImmediate) movementImmediate = setImmediate(publishMovement);
      } else {
        mailbox.write(slot, generation, peer.barrier, peer.ordinal, data);
      }
      return;
    }
    let ack = 0;
    if (callback) {
      if (peer.ackIds.size >= 128 || acknowledgements.size >= 16384) { socket.disconnect(true); return; }
      ack = ++nextAck; peer.ackIds.add(ack);
      acknowledgements.set(ack, { callback, peer, expires: Date.now() + 30000 });
    }
    boundary(peer, { op: 'event', event, args, ack });
    // Discrete movement transitions themselves stay in the reliable queue.
    if (event === 'state' && compactMovement(data) && data.seq > peer.lastSeq) {
      peer.lastSeq = data.seq; peer.flags = movementFlags(data);
    }
  });
  socket.on('disconnect', reason => {
    dirtyMoves.delete(peer);
    mailbox.fence(slot, generation, (peer.barrier + 1) | 0);
    peers.delete(socket.id); free.push(slot);
    for (const id of peer.ackIds) acknowledgements.delete(id);
    lifecyclePending++; send({ op: 'disconnect', id: socket.id, reason, before: peer.latest });
  });
}
const expiry = setInterval(() => {
  const now = Date.now();
  const utilization = performance.eventLoopUtilization(previousUtilization); previousUtilization = performance.eventLoopUtilization();
  send({ op: 'metrics', metrics: { movementReceived, heapUsedMB: Math.round(process.memoryUsage().heapUsed / 1048576),
    eventLoopUtilization: utilization.utilization, eventLoopLagP95Ms: lag.percentile(95) / 1e6,
    pendingCommands: input.length, reliablePending, lifecyclePending, movementFramesCoalesced: input.coalesced,
    namespaceAdmission: namespaceAdmissionMetrics(now),
    movementDatagramsSent, movementRowsPublished, movementDatagramErrors, eventCounts, acknowledgements: acknowledgements.size,
    preparedMovement: io?.of('/').adapter.preparedMovementMetrics || null } }); lag.reset();
  for (const [id, row] of acknowledgements) if (row.expires <= now) {
    acknowledgements.delete(id); row.peer.ackIds.delete(id);
    row.callback({ ok: false, error: 'Server action timeout' });
  }
  for (const [id, row] of origins) if (row.expires <= now) {
    origins.delete(id); row.callback(new Error('Origin validation timeout'));
  }
}, 1000).unref();

const input = new OutgoingMovementQueue(); let processing = false;
function processInput() {
 const started = performance.now(); let handled = 0;
 while (input.length) {
  const message = input.shift();
  handled += message._networkCredits || 1;
  const m = message;
  if (m.op === 'start') {
    backendPort = m.backendPort;
    io = new Server(front, { ...workerData.options, parser: require('./player-frame-parser').serverParser, cors: {
      ...workerData.options.cors,
      origin(origin, callback) {
        // An explicit authoritative allowlist is independent of world state.
        // Arbitrary origin callbacks retain the original RPC path.
        if (allowedOrigins) {
          if (!origin || allowedOrigins.includes('*') || allowedOrigins.includes(origin)) callback(null, true);
          else callback(new Error('Origin not allowed: ' + origin));
          return;
        }
        if (origins.size >= 4096) { callback(new Error('Origin validation busy')); return; }
        const id = ++nextOrigin; origins.set(id, { callback, expires: Date.now() + 5000 });
        send({ op: 'origin', id, origin });
      }
    } });
    prepareMovementBroadcasts(io);
    io.engine.on('connection', trackNamespaceAdmission);
    io.on('connection', connected);
    if (workerData.processPool) send({ op: 'ready' });
    else front.listen(m.port, m.host, () => send({ op: 'ready', address: front.address() }));
  } else if (m.op === 'originPolicy') allowedOrigins = m.origins;
  else if (m.op === 'emit') {
    eventCounts[m.event] = (eventCounts[m.event] || 0) + 1;
    let target = m.rooms.length ? io.to(m.rooms) : io;
    if (m.except.length) target = target.except(m.except);
    if (m.volatile) target = target.volatile;
    target.emit(m.event, ...m.args);
  } else if (m.op === 'join') peers.get(m.id)?.socket.join(m.room);
  else if (m.op === 'leave') peers.get(m.id)?.socket.leave(m.room);
  else if (m.op === 'disconnectPeer') peers.get(m.id)?.socket.disconnect(true);
  else if (m.op === 'handled') {
    reliablePending = Math.max(0, reliablePending - m.count);
    const peer = peers.get(m.id); if (peer) peer.pending = Math.max(0, peer.pending - m.count);
  }
  else if (m.op === 'lifecycleHandled') lifecyclePending = Math.max(0, lifecyclePending - 1);
  else if (m.op === 'ack') {
    const row = acknowledgements.get(m.id); acknowledgements.delete(m.id);
    if (row) { row.peer.ackIds.delete(m.id); row.callback(...m.args); }
  } else if (m.op === 'origin') {
    const row = origins.get(m.id); origins.delete(m.id);
    row?.callback(m.error ? new Error(m.error) : null, m.allowed);
  } else if (m.op === 'shutdown') {
    closing = true; clearInterval(expiry); clearImmediate(movementImmediate); dirtyMoves.clear(); lag.disable(); agent.destroy();
    if (movementSocket) movementSocket.close();
    io.close(() => parentPort.close()); front.closeIdleConnections();
  }
  if (performance.now() - started >= 8) break;
 }
 if (handled) send({ op: 'outputHandled', count: handled });
 if (!input.length) processing = false;
 else setImmediate(processInput);
}
parentPort.on('message', batch => {
 for (const message of batch) input.push({ ...message, _networkCredits: 1 });
 if (input.length > 65536) throw new Error('Network worker command queue exceeded limit');
 if (!processing) { processing = true; setImmediate(processInput); }
});
}
const { parentPort, workerData } = require('node:worker_threads');
if (parentPort) runNetworkWorker(parentPort, workerData);
module.exports = { runNetworkWorker };
