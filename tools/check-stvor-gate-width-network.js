#!/usr/bin/env node
'use strict';
process.env.NODE_ENV = 'test'; process.env.KROMKA_TEST_TRAVEL = '1';
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const { validBounds, containsBounds } = require('../src/server/transition-bounds');
const layout = require('../data/kromka/stvor-infrastructure-layout.json');
const authored = require('../data/locations/sluiceCity.json');
const { measureGateOpening } = require('./lib/stvor-gate-openings');
const fs = require('node:fs'); const path = require('node:path');
const folder = path.resolve(__dirname, '../unity-client/Library/StvorPopulationProbe');
(async () => {
  let account;
  try {
    await h.startServer(); assert.equal((await h.request('/health')).statusCode, 200);
    account = await h.registerAccount('gatewidth', Date.now().toString(36)); await h.connectAndJoin(account);
    const city = JSON.parse((await h.request('/api/locations/sluiceCity')).body).location;
    const gates = city.transitions.filter(t => t.type === 'zoneGate'); assert.equal(gates.length, 4);
    for (const gate of gates) {
      const spec = layout.gates.find(g => g.direction === gate.direction), measured = measureGateOpening(authored, layout, gate.direction);
      const width = measured.width, b = gate.activationBounds, ns = ['north', 'south'].includes(gate.direction);
      assert(validBounds(b)); assert(Math.abs((ns ? b.maxX - b.minX : b.maxZ - b.minZ) - width) < 1e-6);
      assert.equal(ns ? b.minX : b.minZ, measured.min); assert.equal(ns ? b.maxX : b.maxZ, measured.max);
      const center = { x: (b.minX + b.maxX) / 2, z: (b.minZ + b.maxZ) / 2 };
      assert(Math.abs(center[ns ? 'x' : 'z'] - measured.center) < 1e-6, 'activation aligned with native jamb faces');
      assert(containsBounds(b, center, gate.direction)); assert(!validBounds({ ...b, minX: NaN }));
      // The real authority must accept both jamb-side lanes and the center.
      // The fixture transfer uses 2 m cell centres. Leave one half-cell plus
      // capsule clearance so the requested lane does not quantize into a jamb.
      for (const offset of [-width / 2 + 1.5, 0, width / 2 - 1.5]) {
        // Test the opening at the native wall plane. The partly open retained
        // leaves can narrow the inward approach without changing jamb spacing.
        const wallPlane = layout.quarantinePerimeter.halfExtent * (['north', 'east'].includes(gate.direction) ? 1 : -1);
        const p = { x: ns ? center.x + offset : wallPlane, z: ns ? wallPlane : center.z + offset };
        const at = await h.socketAck(account.socket, 'qaTravel', { to: 'sluiceCity', ...p }); assert(at.ok, JSON.stringify(at));
        // qaTravel selects a safe 2m tile center; do not mistake that documented
        // quantization for a blocked lane, or silently accept a center fallback.
        assert(Math.hypot(at.x - p.x, at.z - p.z) < 1.5 && containsBounds(b, at, gate.direction), 'lane unavailable: ' + gate.direction + '/' + offset + ' actual ' + JSON.stringify({x:at.x,z:at.z}));
        if (offset) assert(Math.abs((ns ? at.x - center.x : at.z - center.z)) >= width / 2 - 2.5, 'edge lane fell back to center');
        const result = await h.socketAck(account.socket, 'changeLocation', { locationId: gate.to, entryKey: gate.entryKey });
        assert(result.ok && result.locationId === gate.to, gate.direction + '/' + offset + ': ' + JSON.stringify(result).slice(0, 400));
        assert(Number.isFinite(result.x) && Number.isFinite(result.z));
      }
      for (const sign of [-1, 1]) {
        // Just behind the wall plane, but outside the opening: no sideward slack.
        const p = { x: center.x + (ns ? sign * (width / 2 + 5) : gate.direction === 'east' ? -3 : 3),
          z: center.z + (!ns ? sign * (width / 2 + 5) : gate.direction === 'north' ? -3 : 3) };
        const at = await h.socketAck(account.socket, 'qaTravel', { to: 'sluiceCity', ...p }); assert(at.ok, JSON.stringify(at));
        assert(!containsBounds(b, at, gate.direction, 1), 'outside test was moved into the opening ' + gate.direction + ' ' + JSON.stringify({x:at.x,z:at.z}));
        assert.equal((await h.socketAck(account.socket, 'changeLocation', { locationId: gate.to })).ok, false, 'no exit through wall beside ' + gate.direction);
      }
    }
    console.log('PASS Stvor gate width: /health, Socket.IO, all 12 left/center/right departures through four openings; eight departures beside walls refused.');
    if (process.argv.includes('--fixture')) {
      h.closeSocket(account);
      const logout = await h.request('/api/auth/logout', { method: 'POST', headers: { Authorization: `Bearer ${account.token}`, 'X-Device-Id': account.deviceId, 'X-Client-Instance-Id': account.clientInstanceId }, json: {} }); assert.equal(logout.statusCode, 200);
      fs.mkdirSync(folder, { recursive: true }); assert(!fs.existsSync(path.join(folder, 'server.json')), 'another fixture owns the editor channel');
      fs.writeFileSync(path.join(folder, 'server.json'), JSON.stringify({ baseUrl: h.baseUrl(), login: account.login, password: account.password }));
      console.log('Owned gate fixture ready; temporary saves and ephemeral port.');
      const deadline = Date.now() + 30 * 60 * 1000;
      while (!fs.existsSync(path.join(folder, 'stop')) && Date.now() < deadline) await new Promise(r => setTimeout(r, 500));
      fs.unlinkSync(path.join(folder, 'server.json')); if (fs.existsSync(path.join(folder, 'stop'))) fs.unlinkSync(path.join(folder, 'stop'));
    }
  } finally { h.closeSocket(account); await h.stopServer(); h.cleanupSync(); }
})().catch(e => { console.error(e.stack); console.error(h.serverLogs().slice(-1800)); process.exitCode = 1; });
