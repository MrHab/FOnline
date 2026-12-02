#!/usr/bin/env node
'use strict';

// One isolated real server/account: preparing a destination must not enter it.
process.env.NODE_ENV = 'test';
process.env.KROMKA_TEST_TRAVEL = '1';
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const definition = async id => {
  const response = await h.request(`/api/locations/${encodeURIComponent(id)}`, { timeoutMs: 20000 });
  assert.equal(response.statusCode, 200);
  return JSON.parse(response.body).location;
};
const point = (def, row) => ({ x: (row.tx - def.map.width / 4 + .5) * 2, z: (row.tz - def.map.depth / 4 + .5) * 2 });
let account, sequence = 0;
const ack = (event, data) => h.socketAck(account.socket, event, data, 15000);
const place = async (id, at) => {
  const result = await ack('qaTravel', { to: id, ...at });
  assert.equal(result.ok, true, JSON.stringify(result));
  assert.equal(result.locationId, id);
  return result;
};
async function confirmPosition(at) {
  const result = await ack('state', { seq: ++sequence, x: at.x, z: at.z, vx: 0, vz: 0, moving: false, angle: 0, crouching: false });
  assert.equal(result.ok, true, JSON.stringify(result));
}
async function main() {
  try {
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    account = await h.registerAccount('prepared', Date.now().toString(36));
    await h.connectAndJoin(account);
    const city = await definition('sluiceCity');
    const gate = city.transitions.find(row => row.type === 'zoneGate' && row.crossing === 'portal');
    assert.ok(gate, 'City has no real outgoing gate');
    const source = await place(city.id, { x: 0, z: 0 });
    const target = await definition(gate.to);
    const unchanged = await ack('requestWorldState', { reason: 'prefetchContract' });
    assert.equal(unchanged.ok, true);
    assert.equal(unchanged.state.roomId, source.roomId, 'GET preparation changed authoritative room');
    const denied = await ack('changeLocation', { locationId: gate.to, entryKey: gate.entryKey });
    assert.equal(denied.ok, false, 'Preparation bypassed the gate proximity rule');
    const at = await place(city.id, point(city, gate));
    await confirmPosition(at);
    const into = await ack('changeLocation', { locationId: gate.to, entryKey: gate.entryKey, deviceType: 'desktop', controlType: 'keyboard_mouse' });
    assert.equal(into.ok, true, JSON.stringify(into));
    assert.equal(into.locationId, target.id);
    assert.equal(into.worldState.roomId, into.roomId);
    assert.ok(Array.isArray(into.worldState.map) && into.worldState.map.length > 0);
    assert.ok(Number.isFinite(into.x) && Number.isFinite(into.z));
    const back = target.transitions.find(row => row.to === city.id);
    assert.ok(back, 'No return city portal');
    const returnAt = await place(target.id, point(target, back));
    await confirmPosition(returnAt);
    const returned = await ack('changeLocation', { locationId: city.id, entryKey: back.entryKey, deviceType: 'mobile', controlType: 'touch' });
    assert.equal(returned.ok, true, JSON.stringify(returned));
    assert.equal(returned.locationId, city.id);

    // A genuine adjacent-zone crossing still uses authority coordinates and
    // arrives inside the neighbour, beyond its return strip.
    const zone = await definition('z_10_13');
    const edge = zone.transitions.find(row => row.crossing === 'edge');
    assert.ok(edge, 'Fixture has no open edge');
    let crossed = null;
    for (const along of [.5, .15, .85]) {
      const halfW = zone.map.width / 2, halfD = zone.map.depth / 2;
      const p = edge.direction === 'north' ? { x: (along * 2 - 1) * halfW, z: halfD - 1 }
        : edge.direction === 'south' ? { x: (along * 2 - 1) * halfW, z: -halfD + 1 }
          : edge.direction === 'west' ? { x: -halfW + 1, z: (along * 2 - 1) * halfD }
            : { x: halfW - 1, z: (along * 2 - 1) * halfD };
      const positioned = await place(zone.id, p);
      await confirmPosition(positioned);
      const result = await ack('changeLocation', { locationId: edge.to, entryKey: edge.entryKey });
      if (result.ok) { crossed = result; break; }
    }
    assert.ok(crossed, 'No sampled point could cross the real edge');
    assert.equal(crossed.locationId, edge.to);
    assert.equal(crossed.worldState.roomId, crossed.roomId);
    const neighbour = await definition(edge.to);
    const half = edge.direction === 'north' || edge.direction === 'south' ? neighbour.map.depth / 2 : neighbour.map.width / 2;
    const axis = edge.direction === 'north' || edge.direction === 'south' ? crossed.z : crossed.x;
    assert.ok(half - Math.abs(axis) >= 6, 'Arrival remains inside the return strip');
    const after = await ack('requestWorldState', { reason: 'afterPreparedTravel' });
    assert.equal(after.state.roomId, crossed.roomId);
    console.log('Prepared transitions network PASS: /health, real Socket.IO join, speculative GET leaves room unchanged, remote gate denied, final position ack, desktop/mobile city portals and adjacent-zone crossing with fresh room snapshot and safe return-strip inset.');
  } finally {
    h.closeSocket(account); await delay(50); await h.stopServer(); h.cleanupSync();
  }
}
if (require.main === module) main().catch(error => { console.error(error); console.error(h.serverLogs().slice(-3500)); process.exitCode = 1; });
