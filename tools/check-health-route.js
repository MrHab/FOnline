'use strict';
const assert = require('node:assert/strict'), path = require('node:path');
const { io } = require('socket.io-client');
const h = require('./check-combat-runtime');
const previousOptions = process.env.NODE_OPTIONS;
let socket;
(async () => {
  process.env.NODE_OPTIONS = `${previousOptions || ''} --require=${JSON.stringify(path.join(__dirname, 'lib/health-filesystem-guard.js'))}`.trim();
  const ready = await h.startServer();
  assert.equal(ready.ok, true);
  for (const url of ['/health', '/health?probe=1']) {
    const response = await h.request(url);
    assert.equal(response.statusCode, 200);
    const data = JSON.parse(response.body);
    assert.equal(data.ok, true);
    assert.equal(data.startupWarmup.ready, true);
    assert(data.realtimeNetwork && data.runtimeTick);
    assert.equal(data.shiftTick.failures, 0); assert.equal(data.mobilePartyPositionTick.failures, 0);
  }
  const head = await h.request('/health', { method: 'HEAD' });
  assert.equal(head.statusCode, 200); assert.equal(head.body, '');
  for (const url of ['/api/kromka/character-progression', '/API/kromka/character-progression?probe=1']) {
    const response = await h.request(url);
    assert.equal(response.statusCode, 200); assert.equal(JSON.parse(response.body).ok, true);
  }
  const unauthenticated = await h.request('/api/characters');
  assert.equal(unauthenticated.statusCode, 401);
  const asset = await h.request('/unity-unavailable.html');
  assert.equal(asset.statusCode, 200); assert(asset.body.length > 100);
  socket = io(h.baseUrl(), { transports: ['websocket'], forceNew: true, reconnection: false, timeout: 10000 });
  await new Promise((resolve, reject) => { socket.once('connect', resolve); socket.once('connect_error', reject); });
  const pong = await h.socketAck(socket, 'networkPing', { clientTime: 123 });
  assert.equal(pong.ok, true); assert.equal(pong.clientTime, 123);
  assert(Number.isFinite(pong.serverTime));
  console.log('Health/API routing OK: GET/query/HEAD and API case variants avoid filesystem lookup; authentication, static assets and actual Socket.IO remain available.');
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-3000)); process.exitCode = 1; })
  .finally(async () => {
    if (previousOptions === undefined) delete process.env.NODE_OPTIONS; else process.env.NODE_OPTIONS = previousOptions;
    socket?.close(); await h.stopServer(); h.cleanupSync();
  });
