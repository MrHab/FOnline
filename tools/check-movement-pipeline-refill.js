'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { EventEmitter } = require('node:events');
const { createRequire } = require('node:module');
const file = require.resolve('../src/server/network-io');
const realRequire = createRequire(file), pending = [], microtasks = [], timers = [], requests = [], events = [], peers = [];
let clock = 0;
class Worker extends EventEmitter { postMessage() {} unref() {} }
class Geometry {
  constructor() { this.closed = false; }
  request(peer, snapshot) { requests.push([peer.id, snapshot.data.seq, peer.applied || 0]); }
  close() { this.closed = true; }
  metrics() { return {}; }
}
const box = { exports: {} };
vm.runInNewContext(fs.readFileSync(file, 'utf8'), {
  module: box, exports: box.exports, __dirname: require('node:path').dirname(file),
  process: { env: { MOVEMENT_GEOMETRY_PREFETCH: '1' } }, console,
  queueMicrotask: fn => { microtasks.push(fn); },
  setImmediate: fn => { pending.push(fn); return fn; },
  clearImmediate: fn => { const i = pending.indexOf(fn); if (i >= 0) pending.splice(i, 1); },
  setTimeout: fn => { const t = { fn, unref() { return this; } }; timers.push(t); return t; },
  clearTimeout: () => {},
  require: id => id === 'node:worker_threads' ? { Worker }
    : id === 'node:perf_hooks' ? { performance: { now: () => clock } }
      : id === './movement-geometry-speculator' ? { MovementGeometrySpeculator: Geometry } : realRequire(id)
}, { filename: file });
const workScheduler={enqueue(fn){pending.push(fn);return fn;},cancel(fn){const i=pending.indexOf(fn);if(i>=0)pending.splice(i,1);}};
const { server, io } = box.exports.createNetworkServer(() => {}, { cors: {} }, { mode: 'worker', capacity: 32,workScheduler });
const runNamed = (name, queue = pending) => {
  const i = queue.findIndex(fn => fn.name === name); assert(i >= 0, `No scheduled ${name}`);
  queue.splice(i, 1)[0]();
};
io.on('connection', peer => {
  peers.push(peer);
  peer.on('state', data => { peer.applied = data.seq; events.push([peer.id, data.seq]); clock += .1; });
  peer.on('action', (_data, ack) => { events.push(['action', peer.applied]); ack({ last: peer.applied }); });
});
const write = (slot, ordinal, barrier = 0) => io.mailbox.write(slot, 1, barrier, ordinal,
  { seq: ordinal, x: ordinal, z: 0, vx: 1, vz: 0, angle: 0, moving: true, crouching: false, turning: false });
try {
  io.worker.emit('message', [0, 1, 2].map(slot => ({ op: 'connect', id: 'p' + slot, slot, generation: 1, handshake: {} })));
  runNamed('pump', microtasks); runNamed('flushOutput');
  write(0, 1); write(1, 1);
  const poll = timers[0].fn;
  poll(); assert.deepEqual(events, [], 'fresh geometry was applied before yielding');
  assert.equal(io.metrics().movementStaged, 2);
  write(0, 2); write(2, 1);
  runNamed('pollMovement');
  assert.deepEqual(events, [['p0', 1], ['p1', 1]], 'refilled snapshots drained in their capture turn');
  assert.equal(io.metrics().movementStaged, 4, 'spare slice failed to refill the pipeline');
  assert.equal(io.metrics().movementPipelineRefills, 2);
  assert.deepEqual(requests, [['p0', 1, 0], ['p1', 1, 0], ['p0', 2, 1], ['p2', 1, 0]],
    'new geometry was requested before applying the preceding movement');
  runNamed('pollMovement');
  assert.deepEqual(events, [['p0', 1], ['p1', 1], ['p0', 2], ['p2', 1]]);
  write(0, 3); poll();
  io.worker.emit('message', [{ op: 'event', id: 'p0', event: 'action', args: [{}], ack: 'a', barrier: 1,
    before: { ordinal: 4, data: { seq: 4 } } }]);
  runNamed('pump', microtasks);
  assert.deepEqual(events.slice(-3), [['p0', 3], ['p0', 4], ['action', 4]],
    'reliable action overtook captured or preceding movement');
  console.log('Movement pipeline refill PASS: actual production pump, next-turn application, same-slice refill, refreshed source and reliable action order.');
} finally {
  io.close(() => {}); io.worker.emit('exit', 0);
}
