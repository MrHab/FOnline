'use strict';
const { EventEmitter } = require('node:events');
const http = require('node:http');
const crypto = require('node:crypto');
const path = require('node:path');
const { Worker } = require('node:worker_threads');
const { performance } = require('node:perf_hooks');
const { Server } = require('socket.io');
const { SharedMovementMailbox } = require('./shared-movement-mailbox');
const { privateHttpHandler } = require('./network-private-http');
const { OutgoingMovementQueue } = require('./outgoing-movement-queue');
const { prepareMovementBroadcasts } = require('./prepared-movement-adapter');
const {runtimeWorkScheduler}=require('./runtime-work-scheduler');

class Broadcast {
  constructor(io, rooms = [], except = [], volatile = false) {
    this.io = io; this.rooms = rooms; this.excluded = except; this.isVolatile = volatile;
  }
  to(room) { return new Broadcast(this.io, [...this.rooms, ...(Array.isArray(room) ? room : [room])], this.excluded, this.isVolatile); }
  except(room) { return new Broadcast(this.io, this.rooms, [...this.excluded, ...(Array.isArray(room) ? room : [room])], this.isVolatile); }
  get volatile() { return new Broadcast(this.io, this.rooms, this.excluded, true); }
  emit(event, ...args) { this.io.send({ op: 'emit', rooms: this.rooms, except: this.excluded, volatile: this.isVolatile, event, args }); return true; }
}
class Peer extends EventEmitter {
  constructor(io, row) {
    super(); this.io = io; this.id = row.id; this.handshake = row.handshake;
    this.slot = row.slot; this.generation = row.generation; this.barrier = 0; this.ordinal = 0;
    this.movementSnapshot = { ordinal: 0, data: null };
    this.connected = true; this.data = {}; this.rooms = new Set(); this.middleware = []; this.join(this.id);
  }
  use(fn) { this.middleware.push(fn); return this; }
  join(room) {
    if (Array.isArray(room)) { for (const id of room) this.join(id); return; }
    if (this.rooms.has(room)) return;
    this.rooms.add(room);
    const rooms = this.io.sockets.adapter.rooms;
    if (!rooms.has(room)) rooms.set(room, new Set());
    rooms.get(room).add(this.id); this.io.send({ op: 'join', id: this.id, room });
  }
  leave(room) {
    this.rooms.delete(room); const ids = this.io.sockets.adapter.rooms.get(room);
    ids?.delete(this.id); if (!ids?.size) this.io.sockets.adapter.rooms.delete(room);
    this.io.send({ op: 'leave', id: this.id, room });
  }
  to(room) { return this.io.to(room).except(this.id); }
  get volatile() { return new Broadcast(this.io, [this.id], [], true); }
  emit(event, ...args) { return this.io.to(this.id).emit(event, ...args); }
  disconnect() { this.io.send({ op: 'disconnectPeer', id: this.id }); this.disconnected('server namespace disconnect'); return this; }
  disconnected(reason) {
    if (!this.connected) return;
    this.connected = false; this.io.sockets.sockets.delete(this.id); this.io.engine.clientsCount--;
    if (this.io.movementPeers[this.slot] === this) this.io.movementPeers[this.slot] = null;
    for (const room of [...this.rooms]) this.leave(room);
    super.emit('disconnect', reason);
  }
  incoming(event, args, ack) {
    if (!this.connected) return;
    if (ack) args.push((...values) => this.io.send({ op: 'ack', id: ack, args: values }));
    this.dispatch([event, ...args]);
  }
  dispatch(packet) {
    if (!this.connected) return;
    let at = 0;
    const next = error => {
      if (error || !this.connected) return;
      const middleware = this.middleware[at++];
      if (middleware) middleware(packet, next);
      else {
        if (packet.length === 2) super.emit(packet[0], packet[1]);
        else super.emit(packet[0], ...packet.slice(1));
      }
    };
    next();
  }
  movement(snapshot) {
    if (!snapshot || snapshot.ordinal <= this.ordinal) return;
    this.ordinal = snapshot.ordinal; this.dispatch(['state', snapshot.data]); this.io.stats.movementDispatched++;
  }
}
class WorkerSocketServer extends EventEmitter {
  constructor(server, options, secret, capacity, processes = 0, allowedOrigins = null,workScheduler=runtimeWorkScheduler) {
    super(); this.sockets = { sockets: new Map(), adapter: { rooms: new Map() } }; this.engine = { clientsCount: 0 };
    this.stats = { mode: processes ? 'pool' : 'worker', movementDispatched: 0, reliableDispatched: 0, maxDispatchSliceMs: 0 };
    const geometryPrefetch = process.env.MOVEMENT_GEOMETRY_PREFETCH === '1';
    const requestedStageLimit = Number(process.env.MOVEMENT_GEOMETRY_BATCH_LIMIT || 128);
    const movementStageLimit = Math.min(capacity, Number.isInteger(requestedStageLimit)
      && requestedStageLimit >= 32 && requestedStageLimit <= 512 ? requestedStageLimit : 128);
    if (geometryPrefetch) this.stats.movementStageLimit = movementStageLimit;
    this.mailbox = new SharedMovementMailbox(capacity, undefined, { observe: geometryPrefetch, observerOnWrite: false });
    if (geometryPrefetch) this.movementGeometry = new (require('./movement-geometry-speculator').MovementGeometrySpeculator)(
      this.mailbox, id => this.sockets.sockets.get(id));
    const stagedMovement = new Map();
    const flushStagedMovement = peer => {
      const snapshot = stagedMovement.get(peer);
      if (snapshot) { stagedMovement.delete(peer); peer.movement(snapshot); }
    };
    this.movementPeers = new Array(capacity).fill(null);
    const { origin, ...cors } = options.cors || {};
    const workerData = { capacity, buffers: this.mailbox.buffers(), secret, options: { ...options, cors }, allowedOrigins };
    this.worker = new Worker(path.join(__dirname, processes ? 'network-io-pool-thread.js' : 'network-io-worker.js'),
      { execArgv: [], workerData: { ...workerData, processes } });
    const output = new OutgoingMovementQueue();
    this.outputMetrics = () => ({ inFlight, queued: output.length, movementFramesCoalesced: output.coalesced });
    let inFlight = 0, outputWake = null, ackWake = false, queue = [], cursor = 0, draining = false, closed = false, closing = false;
    const flushOutput = () => {
      outputWake = null; ackWake = false;
      if (closed || !output.length || inFlight >= 256) return;
      const batch = [];
      while (output.length && batch.length < 256 - inFlight) batch.push(output.shift());
      inFlight += batch.length; this.worker.postMessage(batch);
    };
    this.send = message => {
      if (closed) return;
      output.push(message);
      if (output.length > 65536) throw new Error('Network worker output queue exceeded limit');
      if (ackWake || inFlight >= 256) return;
      if (message.op === 'ack') {
        // Flush the ordered batch after the handler, before unrelated world timers.
        if (outputWake) clearImmediate(outputWake);
        outputWake = null; ackWake = true;
        queueMicrotask(flushOutput);
      } else if (!outputWake) outputWake = setImmediate(flushOutput);
    };
    this.setAllowedOrigins = origins => {
      if (!Array.isArray(origins) || origins.some(origin => typeof origin !== 'string')) throw new TypeError('Invalid origin policy');
      this.send({ op: 'originPolicy', origins: origins.slice() });
    };
    const apply = m => {
      if (m.op === 'connect') {
        const peer = new Peer(this, m); this.sockets.sockets.set(m.id, peer); this.engine.clientsCount++;
        this.movementPeers[peer.slot] = peer;
        this.mailbox.markChanged(peer.slot);
        super.emit('connection', peer);
        this.send({ op: 'lifecycleHandled', id: m.id, owner: m.owner });
      } else if (m.op === 'event') {
        const peer = this.sockets.sockets.get(m.id);
        if (peer) {
          flushStagedMovement(peer);
          peer.movement(m.before); peer.barrier = m.barrier; peer.incoming(m.event, m.args, m.ack);
          // A future-barrier snapshot may already have been noticed and held
          // back. Read it again once the preceding reliable action is applied.
          this.mailbox.markChanged(peer.slot);
        }
        this.stats.reliableDispatched++; this.send({ op: 'handled', id: m.id, count: 1 });
      } else if (m.op === 'disconnect') {
        const peer = this.sockets.sockets.get(m.id);
        if (peer) { flushStagedMovement(peer); peer.movement(m.before); peer.disconnected(m.reason); }
        this.send({ op: 'lifecycleHandled', id: m.id, owner: m.owner, disconnected: true });
      }
    };
    const pump = () => {
      const started = performance.now();
      while (cursor < queue.length) {
        const m = queue[cursor]; queue[cursor++] = null; apply(m);
        if (performance.now() - started >= 4) break;
      }
      this.stats.maxDispatchSliceMs = Math.max(this.stats.maxDispatchSliceMs, performance.now() - started);
      if (cursor >= queue.length) { queue = []; cursor = 0; draining = false; }
      else { if (cursor >= 4096) { queue = queue.slice(cursor); cursor = 0; } setImmediate(pump); }
    };
    this.worker.on('message', batch => {
      for (const m of batch) {
        if (m.op === 'origin') {
          if (typeof origin === 'function') origin(m.origin, (error, allowed) => this.send({ op: 'origin', id: m.id, error: error?.message, allowed }));
          else this.send({ op: 'origin', id: m.id, allowed: origin === undefined ? true : origin });
        } else if (m.op === 'ready') { this.address = m.address; this.ready?.(); }
        else if (m.op === 'metrics') this.workerMetrics = m.metrics;
        else if (m.op === 'outputHandled') {
          inFlight -= m.count;
          if (inFlight < 0) { server.emit('error', new Error('Invalid network worker delivery credit')); return; }
          if (output.length && !outputWake && !ackWake) outputWake = setImmediate(flushOutput);
        }
        else if (m.op === 'error') server.emit('error', Object.assign(new Error(m.message), { code: m.code }));
        else queue.push(m);
      }
      if (queue.length - cursor > 65536) { server.emit('error', new Error('Network worker input queue exceeded limit')); return; }
      if (!draining && cursor < queue.length) { draining = true; queueMicrotask(pump); }
    });
    this.worker.on('error', error => server.emit('error', error));
    this.worker.on('exit', code => { if (!closing) server.emit('error', new Error('Network I/O worker exited: ' + code)); });
    // Shared change bits replace full peer scans. The mailbox retains pending
    // masks between slices, so a continuously active early slot cannot starve
    // later players. No per-packet wake messages are needed.
    let movementTimer, movementImmediate, movementQueuedAt = null;
    const scheduleMovement = () => {
      movementQueuedAt = performance.now();
      movementImmediate = workScheduler.enqueue(pollMovement,{deadline:movementQueuedAt+20,label:'movement'});
    };
    const pollMovement = () => {
      movementImmediate = null; movementTimer = null;
      if (closing) return;
      const version = this.mailbox.wakeVersion();
      const started = performance.now(); let checked = 0, exhausted = false;
      // Refill after delivering the prior batch when this slice has time left.
      // Newly requested geometry still gets a complete event-loop turn before
      // authoritative application; only entry-time snapshots may drain now.
      let remainingStaged = stagedMovement.size;
      const deliveringStaged = remainingStaged > 0;
      const prefetch = this.movementGeometry && !this.movementGeometry.closed;
      if (prefetch && !deliveringStaged) this.stats.movementStagePasses = (this.stats.movementStagePasses || 0) + 1;
      if (movementQueuedAt !== null) {
        const waited = started - movementQueuedAt;
        this.stats.movementYieldWaitMs = (this.stats.movementYieldWaitMs || 0) + waited;
        this.stats.maxMovementYieldWaitMs = Math.max(this.stats.maxMovementYieldWaitMs || 0, waited);
        movementQueuedAt = null;
      }
      this.movementBatchRunning=true;this.movementBatchBegin?.();
      try {
      while (checked < capacity) {
        // One event-loop turn gives the geometry thread work to overlap with
        // world callbacks. Reliable actions flush their earlier staged motion
        // immediately; they never wait for speculative results.
        if (remainingStaged > 0 && stagedMovement.size) {
          remainingStaged--;
          flushStagedMovement(stagedMovement.keys().next().value);
          if (performance.now() - started >= 2) break;
          continue;
        }
        const slot = this.mailbox.takeChangedSlot();
        if (slot < 0) { exhausted = true; break; }
        checked++;
        const peer = this.movementPeers[slot];
        if (peer?.connected) {
          const result = this.mailbox.readInto(slot, peer.generation, peer.barrier, peer.ordinal, peer.movementSnapshot);
          if (result === 1) {
            if (prefetch) {
              const snapshot = { ordinal: peer.movementSnapshot.ordinal, data: peer.movementSnapshot.data };
              stagedMovement.set(peer, snapshot); this.movementGeometry.request(peer, snapshot);
              this.stats.movementStaged = (this.stats.movementStaged || 0) + 1;
              if (deliveringStaged) this.stats.movementPipelineRefills = (this.stats.movementPipelineRefills || 0) + 1;
            } else peer.movement(peer.movementSnapshot);
          }
          else if (result === -1) this.mailbox.markChanged(slot);
        }
        if (performance.now() - started >= 2 || stagedMovement.size >= movementStageLimit) break;
      }
      } finally {this.movementBatchRunning=false;this.movementBatchEnd?.();}
      this.stats.movementSlotsChecked = (this.stats.movementSlotsChecked || 0) + checked;
      if (this.movementGeometry) this.stats.maxMovementStagedBatch = Math.max(this.stats.maxMovementStagedBatch || 0, stagedMovement.size);
      const elapsed = performance.now() - started;
      this.stats.movementPolls = (this.stats.movementPolls || 0) + 1;
      this.stats.movementDispatchMs = (this.stats.movementDispatchMs || 0) + elapsed;
      this.stats.maxDispatchSliceMs = Math.max(this.stats.maxDispatchSliceMs, elapsed);
      if (!exhausted || checked) scheduleMovement();
      else {
        const wait = this.mailbox.waitForChanges(version);
        if (!wait) movementTimer = setTimeout(pollMovement, 5);
        else if (!wait.async) scheduleMovement();
        else wait.value.then(() => {
          if (closing) return;
          this.stats.movementWakeups = (this.stats.movementWakeups || 0) + 1;
          scheduleMovement();
        });
      }
    };
    movementTimer = setTimeout(pollMovement, 5);
    const listen = server.listen.bind(server), address = server.address.bind(server), close = server.close.bind(server);
    server.listen = (port, host, callback) => {
      this.ready = callback;
      listen(0, '127.0.0.1', () => this.send({ op: 'start', port, host, backendPort: address().port })); return server;
    };
    server.address = () => this.address || address();
    server.close = callback => {
      closing = true;
      this.movementGeometry?.close();
      this.mailbox.cancelWait();
      clearTimeout(movementTimer); workScheduler.cancel(movementImmediate);
      this.send({ op: 'shutdown' });
      const timeout = setTimeout(() => this.worker.terminate(), 2000).unref();
      this.worker.once('exit', () => { clearTimeout(timeout); closed = true; close(callback); });
      return server;
    };
    this.close = callback => server.close(callback);
  }
  to(room) { return new Broadcast(this).to(room); }
  get volatile() { return new Broadcast(this, [], [], true); }
  emit(event, ...args) { return new Broadcast(this).emit(event, ...args); }
  metrics() { return { ...this.stats, connections: this.engine.clientsCount, output: this.outputMetrics(), worker: this.workerMetrics || null,
    ...(this.movementGeometry ? { geometryPrefetch: this.movementGeometry.metrics() } : {}) }; }
}

function createNetworkServer(app, options, { mode = process.env.NETWORK_IO_MODE || 'worker', capacity = 32768,
  processes = Number(process.env.NETWORK_IO_PROCESSES || 2), allowedOrigins = null,workScheduler=runtimeWorkScheduler } = {}) {
  if (allowedOrigins !== null && (!Array.isArray(allowedOrigins) || allowedOrigins.some(origin => typeof origin !== 'string')))
    throw new TypeError('Invalid origin policy');
  if (mode === 'inline') {
    const server = http.createServer(app), io = new Server(server, { ...options, parser: require('./player-frame-parser').serverParser });
    prepareMovementBroadcasts(io); return { server, io };
  }
  if (!['worker', 'pool'].includes(mode)) throw new Error('NETWORK_IO_MODE must be inline, worker or pool');
  if (mode === 'pool' && (!Number.isInteger(processes) || processes < 1 || processes > 4 || processes > capacity)) throw new Error('NETWORK_IO_PROCESSES must be 1..4 and no larger than capacity');
  const secret = crypto.randomBytes(32).toString('hex');
  const server = http.createServer(privateHttpHandler(app, secret));
  return { server, io: new WorkerSocketServer(server, options, secret, capacity, mode === 'pool' ? processes : 0, allowedOrigins?.slice() || null,workScheduler) };
}
module.exports = { createNetworkServer };
