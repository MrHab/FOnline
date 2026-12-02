#!/usr/bin/env node
'use strict';
process.env.NODE_ENV = 'test';
process.env.KROMKA_TEST_TRAVEL = '1';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const h = require('./check-combat-runtime');
const perimeter = require('../src/server/world-perimeter-wall').create(require('../data/kromka/world-perimeter-wall.json'));
const { circleBlockerPenalty } = require('../src/server/location-collision');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
let walker, seq = 1;
async function drive(target, frames = 20) {
  let last;
  for (let i = 0; i < frames; i++) {
    const ack = await h.socketAck(walker.socket, 'state', { seq: seq++, x: target.x, z: target.z,
      angle: 0, moving: true, turning: false, crouching: false, vx: 0, vz: 0 }, 12000);
    last = ack?.self || ack;
    assert(Number.isFinite(Number(last?.x)) && Number.isFinite(Number(last?.z)), 'Missing authoritative movement acknowledgement');
    await delay(60);
  }
  return { x: Number(last.x), z: Number(last.z) };
}
(async () => {
  const report = { status: 'RUNNING', cases: [] };
  try {
    await h.startServer(); assert.equal((await h.request('/health')).statusCode, 200);
    walker = await h.registerAccount('perimeter', Date.now().toString(36)); await h.connectAndJoin(walker);
    for (const c of [
      { id: 'z_01_07', side: 'west', start: { x: -153, z: -80 }, target: { x: -155.47, z: -80 } },
      { id: 'z_17_04', side: 'east', start: { x: 153, z: -14.11765 }, target: { x: 155.47, z: -14.11765 } },
      { id: 'z_10_00', side: 'north', start: { x: 0, z: 153 }, target: { x: 0, z: 155.47 } },
      { id: 'z_09_14', side: 'south', start: { x: 0, z: -153 }, target: { x: 0, z: -155.47 } },
      { id: 'z_10_01', side: 'concave', start: { x: -153, z: 153 }, target: { x: -157, z: 157 } }
    ]) {
      const placed = await h.socketAck(walker.socket, 'qaTravel', { to: c.id, ...c.start }, 12000);
      assert(placed?.ok && Math.hypot(placed.x - c.start.x, placed.z - c.start.z) < 2.2,
        'Unavailable actual approach in ' + c.id + ': ' + JSON.stringify({ ok: placed?.ok, error: placed?.error, x: placed?.x, z: placed?.z }));
      const target = { ...c.target };
      if(c.side === 'east' || c.side === 'west') target.z = placed.z;
      if(c.side === 'north' || c.side === 'south') target.x = placed.x;
      const end = await drive(target);
      assert(Math.hypot(end.x - placed.x, end.z - placed.z) > 1, 'Movement did not reach the tested wall');
      if (c.side === 'concave') {
        const overlap = Math.max(0,...perimeter.blockers(c.id).map(b => circleBlockerPenalty(end.x,end.z,.48,b)));
        assert(overlap <= .002 && Math.hypot(end.x-target.x,end.z-target.z) > .5
          && !(end.x < -156.4071 && end.z > 156.4071), 'Server crossed the concave contour: '+JSON.stringify(end));
      }
      else assert(Math.abs(c.side === 'east' || c.side === 'west' ? end.x : end.z) <= 155.385, 'Server crossed the visible concrete face');
      report.cases.push({ locationId: c.id, side: c.side, start: c.start, end });
    }
    report.status = 'PASS'; report.health = 200; report.socketIo = true;
    fs.writeFileSync('D:/FOnline-work-runtime/world-perimeter-wall/network.json', JSON.stringify(report, null, 2));
    console.log(JSON.stringify(report));
  } finally { h.closeSocket(walker); await h.stopServer(); h.cleanupSync(); }
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-2500)); process.exitCode = 1; });
