'use strict';
const { EventEmitter } = require('node:events');
const { fork } = require('node:child_process');
const net = require('node:net');
const path = require('node:path');
const { OutgoingMovementQueue } = require('./outgoing-movement-queue');

function processPartition(capacity, count, index) {
  const base = Math.floor(capacity / count), remainder = capacity % count;
  return { offset: index * base + Math.min(index, remainder), capacity: base + (index < remainder ? 1 : 0) };
}

// Only connection admission runs here. Once handed off, TCP bytes flow directly
// between the client and its owner process, without a per-packet proxy hop.
class NetworkProcessPool extends EventEmitter {
  constructor(data, count) {
    super(); this.owners = new Map(); this.rooms = new Map(); this.channels = [];
    this.closing = false; this.next = 0; this.exited = 0; this.pendingSockets = new Set();
    this.transfers = new Map(); this.nextTransfer = 0;
    this.router = net.createServer({ pauseOnConnect: true }, socket => this.admit(socket));
    this.router.on('error', error => this.emit('error', error));
    for (let index = 0; index < count; index++) {
      const partition = processPartition(data.capacity, count, index);
      const child = fork(path.join(__dirname, 'network-io-process.js'), [], {
        execArgv: [], serialization: 'advanced', stdio: ['ignore', 'inherit', 'inherit', 'ipc']
      });
      const channel = { child, index, output: new OutgoingMovementQueue(), inFlight: 0, sending: false, ready: false, metrics: null };
      this.channels.push(channel);
      child.on('error', error => { if (!this.closing) this.emit('error', error); });
      child.on('exit', code => {
        if (!this.closing) { this.emit('error', new Error('Network process exited: ' + code)); this.terminate(); }
        if (++this.exited === count) this.emit('exit', code);
      });
      child.on('message', batch => {
        const forwarded = [];
        for (const message of batch) {
          const m = { ...message, owner: index };
          if (m.op === 'ready') { channel.ready = true; this.listenWhenReady(); }
          else if (m.op === 'socketPrepared') {
            const transfer = this.transfers.get(m.transferId);
            if (!transfer || transfer.channel !== channel) continue;
            if (transfer.socket.closed) { transfer.cancel(); continue; }
            // The child must not read/respond until the parent's duplicate is
            // closed. Otherwise an outstanding Windows read can consume the
            // client's first WS frame after the child sends its handshake.
            transfer.socket.once('close', () => {
              clearTimeout(transfer.timer); this.transfers.delete(m.transferId);
              this.pendingSockets.delete(transfer.socket);
              if (!this.closing && child.connected) child.send({ op: 'activateSocket', transferId: m.transferId });
            });
            transfer.socket.destroy();
          }
          else if (m.op === 'outputHandled') {
            channel.inFlight -= m.count;
            if (channel.inFlight < 0) this.emit('error', new Error('Invalid network process delivery credit'));
            this.flush(channel);
          } else if (m.op === 'metrics') {
            channel.metrics = m.metrics;
            forwarded.push({ op: 'metrics', metrics: this.metrics() });
          } else {
            if (m.op === 'connect') { this.owners.set(m.id, index); m.slot += partition.offset; }
            if (m.op === 'event' && m.ack) m.ack = index + ':' + m.ack;
            if (m.op === 'origin') m.id = index + ':' + m.id;
            forwarded.push(m);
          }
        }
        if (forwarded.length) this.emit('message', forwarded);
      });
      child.send({ op: 'init', data: { ...data, capacity: partition.capacity,
        owner: index, buffers: undefined, processPool: true } });
    }
  }
  metrics() {
    const rows = this.channels.map(c => ({ index: c.index, pid: c.child.pid, ...c.metrics,
      output: { queued: c.output.length, inFlight: c.inFlight, coalesced: c.output.coalesced } }));
    const sum = key => rows.reduce((n, r) => n + (r[key] || 0), 0);
    return { processes: rows, movementReceived: sum('movementReceived'), heapUsedMB: sum('heapUsedMB'),
      eventLoopUtilization: Math.max(...rows.map(r => r.eventLoopUtilization || 0)),
      eventLoopLagP95Ms: Math.max(...rows.map(r => r.eventLoopLagP95Ms || 0)),
      pendingCommands: sum('pendingCommands'), reliablePending: sum('reliablePending'),
      lifecyclePending: sum('lifecyclePending'), acknowledgements: sum('acknowledgements') };
  }
  admit(socket) {
    if (this.closing || this.pendingSockets.size >= 1024) { socket.destroy(); return; }
    this.pendingSockets.add(socket);
    let head = Buffer.alloc(0);
    const cleanup = () => { socket.removeListener('data', read); socket.setTimeout(0); };
    const read = chunk => {
      head = Buffer.concat([head, chunk]);
      const end = head.indexOf('\r\n\r\n');
      if ((end < 0 && head.length > 65536) || end > 65536) { cleanup(); socket.destroy(); return; }
      if (end < 0) return;
      socket.pause(); cleanup();
      const headers = head.subarray(0, end).toString('latin1');
      const request = headers.split('\r\n', 1)[0].split(' ')[1] || '/';
      let query; try { query = new URL(request, 'http://local').searchParams; } catch { socket.destroy(); return; }
      // Polling and its upgrade always belong to process zero. Browsers can
      // reuse one keep-alive HTTP connection across several polling sessions.
      const freshWebSocket = query.get('transport') === 'websocket' && !query.has('sid')
        && /\r\nupgrade:\s*websocket\s*(?:\r\n|$)/i.test(headers);
      const owner = freshWebSocket ? this.next++ % this.channels.length : 0;
      const child = this.channels[owner].child;
      if (!child.connected) { socket.destroy(); return; }
      const transferId = ++this.nextTransfer;
      const cancel = () => {
        const transfer = this.transfers.get(transferId); if (!transfer) return;
        clearTimeout(transfer.timer); this.transfers.delete(transferId); socket.destroy();
        if (child.connected) child.send({ op: 'cancelSocket', transferId });
      };
      const timer = setTimeout(cancel, 10000).unref();
      this.transfers.set(transferId, { channel: this.channels[owner], socket, timer, cancel });
      child.send({ op: 'socket', transferId, head }, socket, { keepOpen: true }, error => { if (error) cancel(); });
    };
    socket.on('data', read);
    socket.on('error', () => { cleanup(); socket.destroy(); });
    socket.once('close', () => this.pendingSockets.delete(socket));
    socket.setTimeout(10000, () => { cleanup(); socket.destroy(); }); socket.resume();
  }
  listenWhenReady() {
    if (!this.start || this.listening || !this.channels.every(c => c.ready)) return;
    this.listening = true;
    this.router.listen(this.start.port, this.start.host, () => this.emit('message', [{ op: 'ready', address: this.router.address() }]));
  }
  enqueue(channel, message) {
    channel.output.push(message);
    if (channel.output.length > 65536) throw new Error('Network pool output queue exceeded limit');
    this.flush(channel);
  }
  flush(channel) {
    if (channel.sending || !channel.output.length || channel.inFlight >= 256 || !channel.child.connected) return;
    const batch = [];
    while (channel.output.length && batch.length < 256 - channel.inFlight) batch.push(channel.output.shift());
    channel.inFlight += batch.length; channel.sending = true;
    channel.child.send(batch, error => {
      channel.sending = false;
      if (error) { if (!this.closing) this.emit('error', error); }
      else this.flush(channel);
    });
  }
  postMessage(batch) {
    for (const original of batch) {
      const m = { ...original };
      if (m.op === 'start') { this.start = m; this.listenWhenReady(); }
      if (m.op === 'shutdown') {
        this.closing = true; this.router.close();
        for (const transfer of this.transfers.values()) transfer.cancel();
        for (const socket of this.pendingSockets) socket.destroy();
      }
      let owner = m.owner ?? this.owners.get(m.id);
      if (m.op === 'origin' || m.op === 'ack') {
        const parts = String(m.id).split(':'); owner = Number(parts[0]); m.id = Number(parts[1]);
      }
      if (m.op === 'join') {
        if (!this.rooms.has(m.room)) this.rooms.set(m.room, new Map());
        this.rooms.get(m.room).set(m.id, owner);
      } else if (m.op === 'leave') {
        const room = this.rooms.get(m.room); room?.delete(m.id); if (!room?.size) this.rooms.delete(m.room);
      }
      if (m.op === 'emit') {
        const selected = m.rooms.length
          ? new Set(m.rooms.flatMap(room => [...(this.rooms.get(room)?.values() || [])]))
          : new Set(this.channels.map(c => c.index));
        for (const index of selected) if (this.channels[index]) this.enqueue(this.channels[index], m);
      } else if (owner !== undefined) {
        if (this.channels[owner]) this.enqueue(this.channels[owner], m);
        if (m.op === 'lifecycleHandled' && m.disconnected) this.owners.delete(m.id);
      } else if (m.op === 'start' || m.op === 'shutdown' || m.op === 'originPolicy') {
        for (const channel of this.channels) this.enqueue(channel, m);
      }
    }
    // Credits transfer to bounded per-process queues; each process has its own
    // 256-message window and returns its credits only after actual dispatch.
    setImmediate(() => this.emit('message', [{ op: 'outputHandled', count: batch.length }]));
  }
  terminate() {
    this.closing = true; this.router.close();
    for (const transfer of this.transfers.values()) transfer.cancel();
    for (const socket of this.pendingSockets) socket.destroy();
    for (const channel of this.channels) channel.child.kill();
  }
}
module.exports = { NetworkProcessPool, processPartition };
