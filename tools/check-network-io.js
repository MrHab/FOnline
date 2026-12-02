'use strict';
const assert = require('node:assert/strict');
const http = require('node:http');
const net = require('node:net');
const express = require('express');
const { io: connect } = require('socket.io-client');
const { createNetworkServer } = require('../src/server/network-io');
const { SharedMovementMailbox, compactMovement } = require('../src/server/shared-movement-mailbox');
const { privateHttpHandler, proxyHeaders } = require('../src/server/network-private-http');
const { processPartition } = require('../src/server/network-io-pool');
const { authorizeDevRequest, createDevAccessPolicy } = require('../src/server/dev-access');
const { Worker } = require('node:worker_threads');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const state = (seq, flags = {}) => ({ seq, x: seq / 10, z: -seq, vx: 1, vz: 0, angle: .1, moving: true, crouching: false, turning: false, ...flags });
function request(port, path = '/', headers = {}, localAddress) {
  return new Promise((resolve, reject) => {
    const req = http.get({ host: '127.0.0.1', port, path, headers, localAddress }, res => {
      let body = ''; res.setEncoding('utf8'); res.on('data', chunk => body += chunk);
      res.on('end', () => resolve({ status: res.statusCode, body, headers: res.headers }));
    }); req.on('error', reject);
  });
}
async function socket(url, transports, extra = {}) {
  const peer = connect(url, { transports, forceNew: true, reconnection: false, timeout: 5000, ...extra });
  await new Promise((resolve, reject) => { peer.once('connect', resolve); peer.once('connect_error', reject); }); return peer;
}
function ack(peer, event, ...args) {
  return new Promise((resolve, reject) => peer.timeout(5000).emit(event, ...args, (error, result) => error ? reject(error) : resolve(result)));
}
async function main() {
  for (let capacity = 1; capacity <= 33; capacity++) for (let count = 1; count <= Math.min(4, capacity); count++) {
    const slots = [];
    for (let index = 0; index < count; index++) {
      const part = processPartition(capacity, count, index);
      assert(part.capacity >= 1);
      slots.push(...Array.from({ length: part.capacity }, (_, slot) => slot + part.offset));
    }
    assert.deepEqual(slots, Array.from({ length: capacity }, (_, slot) => slot));
  }
  const mailbox = new SharedMovementMailbox(1);
  assert(compactMovement(state(1))); assert(!compactMovement({ ...state(1), equipment: {} }));
  assert(!compactMovement(state(Infinity))); assert(!compactMovement(state(1, { moving: 1 })));
  mailbox.write(0, 1, 0, 1, state(1)); assert.deepEqual(mailbox.read(0, 1, 0, 0).data, state(1));
  const unityMove = state(4294968055, { invisible: false });
  assert(compactMovement(unityMove));
  assert(!compactMovement({ ...unityMove, invisible: true }));
  assert(!compactMovement({ ...unityMove, equipment: {} }));
  const unityMailbox = new SharedMovementMailbox(1);
  unityMailbox.write(0, 1, 0, 1, unityMove);
  assert.deepEqual(unityMailbox.read(0, 1, 0, 0).data, unityMove);
  assert.equal(mailbox.read(0, 1, 0, 1), null); mailbox.fence(0, 1, 1);
  assert.equal(mailbox.read(0, 1, 0, 0), null); mailbox.write(0, 2, 0, 1, state(2));
  assert.equal(mailbox.read(0, 1, 0, 0), null); assert.equal(mailbox.read(0, 2, 0, 0).data.seq, 2);
  mailbox.fence(0, 3, 0); assert.equal(mailbox.read(0, 3, 0, 0), null, 'A reused slot must start empty');
  const concurrent = new SharedMovementMailbox(1);
  const writer = new Worker(`const {parentPort,workerData}=require('node:worker_threads');
    const {SharedMovementMailbox}=require(workerData.module);const m=new SharedMovementMailbox(1,workerData.buffers);
    parentPort.on('message',()=>{for(let n=1;n<=100000;n++)m.write(0,1,0,n,{seq:n,x:n,z:-n,vx:n,vz:-n,angle:n,moving:true,crouching:false,turning:false});parentPort.postMessage('done')});`,
    { eval: true, workerData: { module: require.resolve('../src/server/shared-movement-mailbox'), buffers: concurrent.buffers() } });
  let finished = false, observed = 0;
  writer.once('message', () => { finished = true; }); writer.postMessage('start');
  while (!finished) {
    for (let n = 0; n < 2000; n++) {
      const snapshot = concurrent.read(0, 1, 0, observed);
      if (!snapshot) continue;
      const p = snapshot.data; assert.equal(p.x, p.seq); assert.equal(p.z, -p.seq);
      assert.equal(p.vx, p.seq); assert.equal(p.vz, -p.seq); assert.equal(p.angle, p.seq); observed = snapshot.ordinal;
    }
    await new Promise(resolve => setImmediate(resolve));
  }
  assert(observed > 0); assert.equal(concurrent.read(0, 1, 0, 0).ordinal, 100000); await writer.terminate();

  // A private hop is authenticated and does not turn external clients into
  // loopback clients, including when different peers reuse one backend socket.
  const secret = 'private-test-' + require('node:crypto').randomBytes(32).toString('hex');
  const app = express(); app.set('trust proxy', ip => ip === '127.0.0.1');
  app.get('/', (req, res) => res.json({ address: req.socket.remoteAddress, ip: req.ip,
    allowed: authorizeDevRequest(createDevAccessPolicy({ mode: 'local' }), req).allowed,
    leaked: Object.keys(req.headers).filter(key => key.startsWith('x-roa-private-')),
    raw: req.rawHeaders.filter(value => String(value).startsWith('x-roa-private-')) }));
  let staleReadAttempts = 0;
  app.get('/stale-private-connection', (req, res) => {
    staleReadAttempts++;
    if (staleReadAttempts === 2) req.socket.destroy();
    else res.send('ready');
  });
  const privateServer = http.createServer(privateHttpHandler(app, secret));
  await new Promise(resolve => privateServer.listen(0, '127.0.0.1', resolve));
  const privatePort = privateServer.address().port;
  try {
    assert.equal((await request(privatePort)).status, 403);
    assert.equal((await request(privatePort, '/', { 'x-roa-private-token': 'forged' })).status, 403);
    const proof = { host: '127.0.0.1', 'x-dev-local': '1' };
    const forwarded = proxyHeaders({ headers: { ...proof, 'x-roa-private-address': '127.0.0.1' }, socket: { remoteAddress: '192.0.2.11', remotePort: 100 } }, secret);
    const external = JSON.parse((await request(privatePort, '/', forwarded)).body);
    assert.equal(external.address, '192.0.2.11'); assert.equal(external.ip, external.address); assert.equal(external.allowed, false);
    assert.deepEqual(external.leaked, []); assert.deepEqual(external.raw, []);
    const local = JSON.parse((await request(privatePort, '/', proxyHeaders({ headers: proof, socket: { remoteAddress: '127.0.0.1' } }, secret))).body);
    assert.equal(local.allowed, true);
  } finally { await new Promise(resolve => privateServer.close(resolve)); }

  const options = { cors: { origin: (origin, callback) => callback(origin && origin !== 'http://allowed.test' ? new Error('Denied') : null, true) }, transports: ['polling', 'websocket'] };
  for (const mode of ['pool', 'worker', 'inline']) {
    const { server, io } = createNetworkServer(app, options, { mode, capacity: mode === 'pool' ? 9 : 4, processes: 2 });
    const peers = [], traces = new Map();
    io.on('connection', peer => {
      const trace = []; traces.set(peer.id, trace);
      peer.use((packet, next) => { if (packet[0] === 'blocked') packet.at(-1)({ blocked: true }); else next(); });
      peer.on('state', (data, reply) => { trace.push(['state', data.seq, data.moving, data.profileOnly]); reply?.({ seq: data.seq }); });
      peer.on('action', (value, reply) => { trace.push(['action', value]); reply({ trace: [...trace], address: peer.handshake.address }); });
      peer.on('join-room', (room, reply) => { peer.join(room); reply({ ok: true }); });
      peer.on('leave-room', (room, reply) => { peer.leave(room); reply({ ok: true }); });
    });
    await new Promise(resolve => server.listen(0, '127.0.0.1', resolve));
    const port = server.address().port, url = 'http://127.0.0.1:' + port;
    try {
      assert.equal((await request(port)).status, 200);
      if (mode === 'worker') {
        assert.equal((await request(port, '/stale-private-connection')).status, 200);
        const recovered = await request(port, '/stale-private-connection');
        assert.equal(recovered.status, 200, 'A read lost to a reused private socket must be retried');
        assert.equal(recovered.body, 'ready');
        assert.equal(staleReadAttempts, 3, 'Only the failed read may be repeated');
      }
      if (mode === 'pool') {
        const response = await new Promise((resolve, reject) => {
          let body = ''; const raw = net.connect(port, '127.0.0.1');
          raw.setTimeout(3000, () => raw.destroy(new Error('Split HTTP admission timed out')));
          raw.once('connect', () => {
            raw.write('GET / HTTP/1.1\r\nHost: localhost\r\n');
            setTimeout(() => raw.write('Connection: close\r\n\r\n'), 10);
          });
          raw.on('data', chunk => body += chunk); raw.on('end', () => resolve(body)); raw.on('error', reject);
        });
        assert(response.startsWith('HTTP/1.1 200'), 'Split HTTP headers were lost during socket handoff');
        await new Promise((resolve, reject) => {
          const raw = net.connect(port, '127.0.0.1');
          raw.setTimeout(3000, () => raw.destroy(new Error('Oversized header was not bounded')));
          raw.once('connect', () => raw.write('GET / HTTP/1.1\r\nX-Too-Large: ' + 'x'.repeat(66000)));
          raw.on('error', error => { if (error.code !== 'ECONNRESET') reject(error); });
          raw.on('close', () => resolve());
        });
        // Disconnect during descriptor transfer: prepared child handles must
        // not crash an owner or prevent the next valid HTTP/WS admission.
        await Promise.all(Array.from({ length: 32 }, () => new Promise((resolve, reject) => {
          const raw = net.connect(port, '127.0.0.1');
          raw.setTimeout(3000, () => raw.destroy(new Error('Aborted admission did not close')));
          raw.once('connect', () => raw.write('GET / HTTP/1.1\r\nHost: localhost\r\nConnection: keep-alive\r\n\r\n', () => raw.destroy()));
          raw.on('error', error => { if (error.code !== 'ECONNRESET') reject(error); });
          raw.once('close', resolve);
        })));
      }
      const external = JSON.parse((await request(port, '/', { host: '127.0.0.1', 'x-dev-local': '1', 'x-roa-private-address': '127.0.0.1' }, '127.0.0.2')).body);
      assert.equal(external.address, '127.0.0.2'); assert.equal(external.allowed, false);
      if (mode !== 'inline') {
        const pending = () => {
          const worker = io.metrics().worker;
          return (worker?.processes || [worker]).reduce((sum, row) => sum + (row?.namespaceAdmission?.pending || 0), 0);
        };
        const waitPending = async count => {
          const deadline = Date.now() + 3000;
          while (pending() !== count && Date.now() < deadline) await delay(25);
          assert.equal(pending(), count, 'Namespace admission diagnostics did not follow transport lifecycle');
        };
        for (const complete of [false, true]) {
          const engine = new (require('engine.io-client').Socket)(url, { path: '/socket.io', transports: ['websocket'] });
          try {
            await new Promise((resolve, reject) => { engine.once('open', resolve); engine.once('error', reject); });
            await waitPending(1);
            if (complete) {
              const connected = new Promise(resolve => engine.once('message', resolve));
              engine.send('0');
              assert.equal((await connected)[0], '0', 'Namespace CONNECT was not answered');
              await waitPending(0);
            }
          } finally { engine.close(); }
          await waitPending(0);
        }
      }
      for (const transports of [['websocket'], ['polling']]) peers.push(await socket(url, transports));
      const [a, b] = peers;
      // The worker may replace intermediate same-flag movement, but not the
      // last movement before an action, a stop, profile update, or ACK request.
      for (const seq of [1, 2, 3]) a.emit('state', state(seq, { invisible: false }));
      const first = await ack(a, 'action', 'attack');
      assert.deepEqual(first.trace.at(-2), ['state', 3, true, null]); assert.deepEqual(first.trace.at(-1), ['action', 'attack']);
      a.emit('state', state(4, { moving: false })); a.emit('state', state(5));
      a.emit('state', { profileOnly: true, seq: 6 });
      assert.equal((await ack(a, 'state', state(7))).seq, 7);
      const second = await ack(a, 'action', 'buy');
      const stop = second.trace.findIndex(row => row[0] === 'state' && row[1] === 4);
      assert(stop >= 0); assert.deepEqual(second.trace[stop], ['state', 4, false, null]);
      assert.deepEqual(second.trace.slice(-4), [['state', 5, true, null], ['state', 6, null, true], ['state', 7, true, null], ['action', 'buy']]);
      // No ACK or subsequent reliable action may be needed to publish ordinary
      // movement through the private datagram/mailbox path.
      a.emit('state', state(8));
      for (let n = 0; n < 50 && !traces.get(a.id).some(row => row[0] === 'state' && row[1] === 8); n++) await delay(10);
      assert(traces.get(a.id).some(row => row[0] === 'state' && row[1] === 8), 'Pure movement was only applied by a later action');
      assert.deepEqual(await ack(a, 'blocked'), { blocked: true });
      await ack(a, 'join-room', 'one'); await ack(b, 'join-room', 'two');
      const received = [[], []]; peers.forEach((peer, i) => peer.on('notice', value => received[i].push(value)));
      io.to('one').emit('notice', { binary: Buffer.from([1,2,3]), value: 1 });
      io.to(['one', 'two']).except(a.id).emit('notice', { value: 2 });
      for (let n = 0; n < 100 && received.some(rows => rows.length === 0); n++) await delay(25);
      assert.equal(received[0].length, 1); assert.equal(received[1].length, 1);
      assert.deepEqual([...received[0][0].binary], [1,2,3]); assert.equal(received[1][0].value, 2);
      await ack(a, 'leave-room', 'one'); io.to('one').emit('notice', { value: 3 });
      await delay(40); assert.equal(received[0].length, 1);
      if (mode === 'pool') {
        const cross = await socket(url, ['websocket']); peers.push(cross);
        const crossNotices = []; cross.on('notice', value => crossNotices.push(value));
        // The second fresh WebSocket belongs to the other network process.
        // ACK ids are process-local and must never resolve another peer's ACK.
        const replies = await Promise.all([ack(a, 'action', 'owner-zero'), ack(cross, 'action', 'owner-one')]);
        assert.equal(replies[0].trace.at(-1)[1], 'owner-zero');
        assert.equal(replies[1].trace.at(-1)[1], 'owner-one');
        await ack(cross, 'join-room', 'two');
        io.to('two').except(b.id).emit('notice', { value: 'cross-process', binary: Buffer.from([4, 5]) });
        await ack(cross, 'action', 'after-cross-broadcast');
        assert.equal(crossNotices.length, 1); assert.equal(crossNotices[0].value, 'cross-process');
        assert.deepEqual([...crossNotices[0].binary], [4, 5]); assert.equal(received[1].length, 1);
        await ack(cross, 'leave-room', 'two'); io.to('two').emit('notice', { value: 'after-leave' });
        await ack(cross, 'action', 'after-leave'); assert.equal(crossNotices.length, 1);
        cross.close(); await delay(40);
        // Polling upgrades stay with their original owner.
        const upgraded = await socket(url, ['polling', 'websocket']); peers.push(upgraded);
        if (upgraded.io.engine.transport.name !== 'websocket') await new Promise((resolve, reject) => {
          const timer = setTimeout(() => reject(new Error('Polling upgrade did not complete')), 5000);
          upgraded.io.engine.once('upgrade', () => { clearTimeout(timer); resolve(); });
        });
        assert.equal((await ack(upgraded, 'action', 'after-upgrade')).trace.at(-1)[1], 'after-upgrade');
        upgraded.close(); await delay(40);
      }
      const start = received[0].length;
      for (let n = 0; n < 1024; n++) io.to(a.id).emit('notice', { value: n });
      await ack(a, 'action', 'after-delivery-credits');
      assert.deepEqual(received[0].slice(start).map(row => row.value), Array.from({ length: 1024 }, (_, i) => i));
      const texts = []; a.on('text', value => texts.push(value));
      for (const length of [80, 200, 70000]) io.to(a.id).emit('text', 'К'.repeat(length));
      await ack(a, 'action', 'after-utf8-frames');
      assert.deepEqual(texts.map(value => value.length), [80, 200, 70000]);
      // Reuse a freed shared slot: old actor movement must not reach a new peer.
      a.close(); await delay(50); const c = await socket(url, ['websocket']); peers.push(c);
      assert.deepEqual((await ack(c, 'action', 'new')).trace, [['action', 'new']]);
      const denied = connect(url, { transports: ['polling'], extraHeaders: { Origin: 'http://denied.test' }, reconnection: false, timeout: 2000 });
      await new Promise(resolve => denied.once('connect_error', resolve)); denied.close();
      if (mode !== 'inline') {
        const flood = await socket(url, ['websocket']); peers.push(flood);
        const disconnected = new Promise((resolve, reject) => {
          const timeout = setTimeout(() => reject(new Error('Unanswered ACK flood was not bounded')), 3000);
          flood.once('disconnect', () => { clearTimeout(timeout); resolve(); });
        });
        for (let n = 0; n < 129; n++) flood.emit('never-acknowledged', n, () => {});
        await disconnected;
        assert.equal((await ack(b, 'action', 'healthy-after-flood')).trace.at(-1)[1], 'healthy-after-flood');
      }
      const compact = await socket(url, ['websocket'], { parser: require('../src/server/player-frame-parser') }); peers.push(compact);
      await ack(compact,'action','binary-ready');
      const compactFrames = []; let binaryPackets = 0;
      compact.on('playerFrame', frame => compactFrames.push(frame));
      compact.io.engine.on('data', packet => { if (typeof packet !== 'string') binaryPackets++; });
      io.to(compact.id).emit('playerFrame', { roomId:'binary-room',t:123,reliable:true,
        playersBinary:require('../src/server/player-frame-binary').encodeRows([['actor',1,1.234,-2.345,.125,0,1.2345,3]],()=>123) });
      await ack(compact,'action','after-binary-frame');
      assert.equal(binaryPackets,1); assert.equal(compactFrames.length,1);
      assert.deepEqual(compactFrames[0].players,[[123,1,1.234,-2.345,.125,0,1.2345,3]]);
      compact.close(); await delay(30);
      console.log(mode + ': HTTP identity/DEV isolation, WebSocket/polling, ordered movement/actions/stop/profile/ACK, middleware, single-frame compact movement, binary rooms/exclusions, disconnect/slot reuse and CORS passed.');
    } finally { for (const peer of peers) peer.close(); await delay(30); await new Promise(resolve => server.close(resolve)); }
  }
  // Uneven small capacities must still give every process a nonempty partition,
  // with distinct global slots and functional pure movement at every owner.
  const small = createNetworkServer(app, options, { mode: 'pool', capacity: 5, processes: 4 });
  const peers = [], states = new Map();
  small.io.on('connection', peer => {
    peer.on('state', value => states.set(peer.id, value));
    peer.on('ready', reply => reply({ ok: true }));
  });
  await new Promise(resolve => small.server.listen(0, '127.0.0.1', resolve));
  try {
    const url = 'http://127.0.0.1:' + small.server.address().port;
    for (let n = 0; n < 5; n++) {
      const peer = await socket(url, [n === 4 ? 'polling' : 'websocket']); peers.push(peer);
      assert((await ack(peer, 'ready')).ok); peer.emit('state', state(n + 1));
    }
    for (let n = 0; n < 50 && states.size < 5; n++) await delay(10);
    assert.equal(states.size, 5);
    assert.equal(new Set([...small.io.sockets.sockets.values()].map(peer => peer.slot)).size, 5);
    peers.forEach((peer, n) => assert.equal(states.get(peer.id).seq, n + 1));
    console.log('pool: all five slots across four uneven process partitions delivered pure movement.');
  } finally { for (const peer of peers) peer.close(); await delay(30); await new Promise(resolve => small.server.close(resolve)); }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
