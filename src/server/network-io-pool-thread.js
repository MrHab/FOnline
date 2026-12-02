'use strict';
const { parentPort, workerData } = require('node:worker_threads');
const { NetworkProcessPool, processPartition } = require('./network-io-pool');
const { SharedMovementMailbox } = require('./shared-movement-mailbox');
const { decodeMovementDatagram, createMovementReceiver, STRIDE } = require('./network-movement-datagrams');
const secret = require('node:crypto').randomBytes(16);
const mailbox = new SharedMovementMailbox(workerData.capacity, workerData.buffers);
const peers = new Map();
const slots = new Map();
const movementSocket = createMovementReceiver();
const datagrams = { received: 0, rowsReceived: 0, rowsAccepted: 0, rowsIgnored: 0, rejected: 0, receiveBufferBytes: 0 };
let udpClosed = false;
const closeMovementSocket = () => { if (!udpClosed) { udpClosed = true; try { movementSocket.close(); } catch {} } };
let pool, pending = [];
movementSocket.on('message', (packet, remote) => {
  if (remote.address !== '127.0.0.1') return;
  const decoded = decodeMovementDatagram(packet, secret, workerData.processes);
  if (!decoded) { datagrams.rejected++; return; }
  datagrams.received++; datagrams.rowsReceived += decoded.count;
  const { offset } = processPartition(workerData.capacity, workerData.processes, decoded.owner), rows = decoded.rows;
  for (let row = 0; row < decoded.count; row++) {
    const at = row * STRIDE * 8, value = index => rows.getFloat64(at + index * 8, true);
    const slot = offset + value(0), peer = slots.get(slot);
    const barrier = value(2), ordinal = value(3);
    if (!peer || peer.generation !== value(1) || ((barrier - peer.barrier) | 0) < 0 || ordinal <= peer.ordinal) {
      datagrams.rowsIgnored++; continue;
    }
    datagrams.rowsAccepted++;
    peer.ordinal = ordinal;
    mailbox.writeValues(slot, peer.generation, barrier, ordinal, value(4), value(5), value(6), value(7), value(8), value(9), value(10));
  }
});
movementSocket.on('error', error => parentPort.postMessage([{ op: 'error', message: error.message }]));
movementSocket.bind(0, '127.0.0.1', () => {
datagrams.receiveBufferBytes = movementSocket.getRecvBufferSize();
pool = new NetworkProcessPool({ ...workerData, movementUdpPort: movementSocket.address().port,
  movementSecret: secret.toString('hex') }, workerData.processes);
pool.on('message', batch => {
  const reliable = [];
  for (const m of batch) {
    if (m.op === 'metrics') m.metrics.movementDatagrams = { ...datagrams };
    if (m.op === 'connect') {
      const peer = { slot: m.slot, generation: m.generation, barrier: 0, ordinal: 0 };
      peers.set(m.id, peer); slots.set(m.slot, peer);
      mailbox.fence(m.slot, m.generation, 0);
    }
    const peer = peers.get(m.id);
    if (m.op === 'movementBatch') {
      const rows = m.rows, { offset } = processPartition(workerData.capacity, workerData.processes, m.owner);
      for (let at = 0; at < rows.length; at += 11) {
        const slot = offset + rows[at], current = slots.get(slot);
        if (current?.generation !== rows[at+1]) continue;
        mailbox.writeValues(slot, current.generation, rows[at+2], rows[at+3], rows[at+4], rows[at+5], rows[at+6],
          rows[at+7], rows[at+8], rows[at+9], rows[at+10]);
      }
      continue;
    }
    if (m.op === 'event' && peer) {
      peer.barrier = m.barrier; peer.ordinal = Math.max(peer.ordinal, m.before?.ordinal || 0);
      mailbox.fence(peer.slot, peer.generation, m.barrier);
    }
    if (m.op === 'disconnect' && peer) {
      mailbox.fence(peer.slot, peer.generation, -1); peers.delete(m.id); slots.delete(peer.slot);
    }
    reliable.push(m);
  }
  if (reliable.length) parentPort.postMessage(reliable);
});
pool.on('error', error => parentPort.postMessage([{ op: 'error', message: error.message, code: error.code }]));
pool.on('exit', () => { closeMovementSocket(); parentPort.close(); });
for (const batch of pending) pool.postMessage(batch); pending = [];
});
parentPort.on('message', batch => pool ? pool.postMessage(batch) : pending.push(batch));
parentPort.on('close', () => { pool?.terminate(); closeMovementSocket(); });
