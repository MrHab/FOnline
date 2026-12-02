#!/usr/bin/env node
'use strict';

// Verify the Circuit doorway against the running server, including its legacy exit alias.
process.env.NODE_ENV = 'test';
process.env.KROMKA_TEST_TRAVEL = '1';

const assert = require('node:assert/strict');
const { randomBytes } = require('node:crypto');
const h = require('./check-combat-runtime');
const { driveTo } = require('./lib/zone-walk');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');

async function location(id) {
  const response = await h.request('/api/locations/' + id, { timeoutMs: 12000 });
  assert.equal(response.statusCode, 200);
  return JSON.parse(response.body).location;
}

function assertArrival(result, destination, key) {
  assert(result.ok, result.error);
  assert.equal(result.locationId, destination.id);
  const entry = destination[key];
  const expectedX = (entry.tx + 0.5) * 2 - destination.map.width / 2;
  const expectedZ = (entry.tz + 0.5) * 2 - destination.map.depth / 2;
  assert(Math.hypot(result.x - expectedX, result.z - expectedZ) < 0.1, 'Wrong arrival for ' + key);
}

async function main() {
  let player;
  try {
    assert((await h.startServer()).ok);
    player = await h.registerAccount('airlock', randomBytes(4).toString('hex'));
    await h.connectAndJoin(player);
    const send = (event, payload) => h.socketAck(player.socket, event, payload, 12000);
    const city = await location('secondHaven');
    const registrar = city.objects.find(row => row.entity?.service === 'registrar' && row.entity.territoryFactionId === 'seconds');
    assert(registrar, 'The city registrar must offer a faction contract.');
    const atRegistrar = await send('qaTravel', { to: city.id, x: registrar.position.x, z: registrar.position.z });
    assert(atRegistrar.ok, atRegistrar.error);
    const joined = await send('territoryFactionAction', { action: 'join', factionId: 'seconds', requestId: 'airlock-city-contract' });
    assert(joined.ok, joined.error);

    const lab = await location('coreLabCircuit');
    const core = await location('coreZone');
    const sill = lab.objects.find(row => row.id === 'room_coreLabCircuit_exit_sill');
    const { x, z } = sill.position;
    const dx = sill.footprint.x / 2 + 0.01;
    const dz = sill.footprint.z / 2 + 0.01;
    let position;
    for (const [targetX, targetZ, entryKey] of [
      [1, -33], // The former portal tile.
      [x - dx, z], [x + dx, z], [x, z - dz], [x, z + dz],
      [-17, 31, 'entryFromLabCircuitVent'],
      [x, z, 'entryFromLabCircuit']
    ]) {
      const placed = await send('qaTravel', { to: lab.id, x: targetX, z: targetZ });
      assert(placed.ok, placed.error);
      position = { x: placed.x, z: placed.z };
      assert(await driveTo(h, player, position, targetX, targetZ, 60, 0.003), 'Cannot reach ' + JSON.stringify([targetX, targetZ]));
      const result = await send('changeLocation', { locationId: core.id });
      if (!entryKey) {
        assert.equal(result.ok, false, 'Accepted a return outside the doorway at ' + JSON.stringify(position));
        continue;
      }
      assertArrival(result, core, entryKey);
      position = { x: result.x, z: result.z };
    }

    // Walk from the actual Core arrival. The service airlock faces diagonally:
    // evaluate both edges in its own frame, including a point inside its world AABB.
    const exterior = core.objects.find(row => row.id === 'coreLabCircuit_door');
    const yaw = exterior.rotation.y;
    const cos = Math.cos(yaw), sin = Math.sin(yaw);
    const walk = async (px, pz) => assert(await driveTo(h, player, position, px, pz, 100, 0.003),
      'Cannot walk to ' + JSON.stringify([px, pz]) + ' from ' + JSON.stringify(position));
    const doorPoint = (across, depth) => [
      exterior.position.x + across * cos + depth * sin,
      exterior.position.z - across * sin + depth * cos
    ];
    const blockers = createLocationCollision().locationObjectBlockers(exterior);
    const blocksPlayer = (across, depth) => blockers.some(box => circleBlockerPenalty(...doorPoint(across, depth), 0.48, box) > 0);
    for (const across of [-2.2, 2.2])
      assert(blocksPlayer(across, 1), 'A side wing of the Circuit door has no collision');
    for (let depth = -1.7; depth < 3.2; depth += 0.1)
      assert(!blocksPlayer(0, depth), 'Circuit steps obstruct the corridor at '+depth);
    await walk(-65, 67); // Former portal tile, close to the doorway but outside its strip.
    assert.equal((await send('changeLocation', { locationId: lab.id })).ok, false);
    for (const [along, depth, inside] of [
      [-0.71, 0, false], [0.71, 0, false], [0, -0.31, false], [0, 0.31, false],
      [0.40, 0.31, false], [0.57, 0, true], [0, 0, true]
    ]) {
      const localZ = depth - 0.65;
      await walk(...doorPoint(along, localZ));
      const enter = await send('changeLocation', { locationId: lab.id });
      if (!inside) {
        assert.equal(enter.ok, false, 'Accepted an exterior entry past the strip at ' + JSON.stringify(position));
        continue;
      }
      assertArrival(enter, lab, 'entryFromCore');
      position = { x: enter.x, z: enter.z };
      await walk(x, z);
      const leave = await send('changeLocation', { locationId: core.id });
      assertArrival(leave, core, 'entryFromLabCircuit');
      position = { x: leave.x, z: leave.z };
    }
    console.log('Circuit airlock: exterior and interior edges refused, both approaches walkable, round trips and vent reach their authored arrivals.');
  } finally {
    h.closeSocket(player);
    await h.stopServer();
    h.cleanupSync();
  }
}

main().catch(error => { console.error(error); process.exitCode = 1; });
