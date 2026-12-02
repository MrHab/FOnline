#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { io } = require('socket.io-client');
const DEV_TOKEN = 'caravan-map-check-0123456789abcdef';
process.env.DEV_API_MODE = 'token';
process.env.DEV_ADMIN_TOKEN = DEV_TOKEN;
const h = require('./check-combat-runtime');
const { zoneRoadRoute, pointAlongZoneRoad } = require('../src/server/zone-road-route');
const zoneWalk = require('./lib/zone-walk');

const delay = ms => new Promise(resolve => setTimeout(resolve, ms));

(async () => {
  const location = require('../data/zones/authored/z_09_11.json');
  await h.startServer();
  const observer = await h.registerAccount('caravanmap', Date.now().toString(36));
  await h.connectAndJoin(observer);
  h.closeSocket(observer);
  await h.stopServer();
  zoneWalk.placeInZone(h, { observer }, 'observer', location.id, zoneWalk.world(location.spawn));
  // Fresh worlds keep their caravans in cities for several minutes. Place two
  // valid travelling groups in a road sector so this checks live positions.
  const now = Date.now();
  const route = [{ sx: 9, sy: 12 }, { sx: 9, sy: 11 }, { sx: 9, sy: 10 }];
  const fixture = (id, speciesId, type) => ({ id, speciesId, lairId: '', sx: 9, sy: 11,
    members: [{ id: 'm1', type, spec: 0, hp: 60, maxHp: 60 }],
    state: 'travel', restUntil: 0, nextStepAt: now + 60000, stepStartedAt: now - 60000,
    size0: 1, bornAt: now - 60000, home: 'caravanCamp', dest: 'secondHaven', route, routeIndex: 1 });
  fs.writeFileSync(path.join(h.DATA_DIR, 'danger-ecology.json'), JSON.stringify({ version: 1,
    nextId: 9002, groups: [fixture('g9000', 'city_caravan', 'caravaneer'),
      fixture('g9001', 'road_patrol', 'patrol_guard')] }));
  const health = await h.startServer();
  assert.equal(health.ok, true, 'the test server answers /health');
  const socket = io(h.baseUrl(), { transports: ['websocket'], forceNew: true,
    reconnection: false, timeout: 8000 });
  const batchObservers = [];
  try {
    await new Promise((resolve, reject) => {
      socket.once('connect', resolve);
      socket.once('connect_error', reject);
    });
    const snapshots = [];
    socket.on('caravan:positions', payload => snapshots.push(payload));
    for (let offset = 0; offset < 130; offset += 16) {
      await Promise.all(Array.from({ length: Math.min(16, 130 - offset) }, async () => {
        const peer = { socket: io(h.baseUrl(), { transports: ['websocket'], forceNew: true,
          reconnection: false, timeout: 8000 }), snapshots: [] };
        batchObservers.push(peer);
        peer.socket.on('caravan:positions', payload => { peer.snapshots.push(payload); if (peer.snapshots.length > 8) peer.snapshots.shift(); });
        await new Promise((resolve, reject) => { peer.socket.once('connect', resolve); peer.socket.once('connect_error', reject); });
      }));
    }
    const sharedSnapshot = () => snapshots.find(row => batchObservers.every(peer =>
      peer.snapshots.some(sample => sample.serverNow === row.serverNow)));
    const deadline = Date.now() + 10000;
    while (Date.now() < deadline && (snapshots.length < 2
      || batchObservers.some(peer => peer.snapshots.length < 2) || !sharedSnapshot()
      || !snapshots.some(row => row.sites?.some(site => site.kind === 'caravan'))
      || !snapshots.some(row => row.sites?.some(site => site.kind === 'patrol'))))
      await delay(250);
    assert(snapshots.length >= 2, 'the server broadcasts successive caravan positions');
    const shared = sharedSnapshot();
    assert(shared, 'all 130 subscribers across multiple batches receive the same position epoch');
    for (const peer of batchObservers) {
      const matching = peer.snapshots.find(row => row.serverNow === shared.serverNow);
      assert.deepEqual(matching, shared, 'splitting fanout must preserve the complete position payload');
      assert(peer.snapshots.every((row, i, rows) => !i || row.serverNow > rows[i - 1].serverNow),
        'a later map epoch cannot overtake an earlier batch');
    }
    const populated = snapshots.find(row => row.sites?.some(site => site.kind === 'caravan')
      && row.sites?.some(site => site.kind === 'patrol'));
    assert(populated, 'offline caravans and patrols appear without players in their zones: '
      + JSON.stringify(snapshots.slice(-2).map(row => row.sites?.map(site => [site.id, site.kind, site.locationId]))));
    for (const site of populated.sites) {
      assert(['caravan', 'patrol'].includes(site.kind));
      assert(site.id && site.locationId, 'the map receives a stable group and sector ID');
      assert(Number.isFinite(site.x) && Number.isFinite(site.z)
        && site.u >= 0 && site.u <= 1 && site.v >= 0 && site.v <= 1,
      'the map receives usable local and global coordinates');
    }
    const cityZones = new Set(require('../data/kromka/zone-graph.json').zones
      .filter(zone => zone.city).map(zone => zone.id));
    assert(populated.sites.every(site => !cityZones.has(site.locationId)),
      'no marker points into a city where ecology NPCs are never materialized');
    const caravan = populated.sites.find(site => site.id === 'g9000');
    assert(caravan, 'the fixture caravan appears in its road sector');
    const group = fixture('g9000', 'city_caravan', 'caravaneer');
    const road = zoneRoadRoute(location.zone.nav, location.entryFromSouth, 'gate_north');
    const position = pointAlongZoneRoad(road, Math.max(0.1, Math.min(0.9,
      (populated.serverNow - group.stepStartedAt) / (group.nextStepAt - group.stepStartedAt))));
    assert(Math.abs(caravan.x - (position.tx - 79.5) * 2) <= 2
      && Math.abs(caravan.z - (position.tz - 79.5) * 2) <= 2,
    'offscreen caravan marker follows the authored road and matches the NPC spawn');
    const patrol = populated.sites.find(site => site.kind === 'patrol');
    assert(patrol.displayName && patrol.faction, 'a patrol map marker identifies its group and faction');
    const worldResponse = await fetch(h.baseUrl() + '/api/world-map');
    assert.equal(worldResponse.status, 200);
    const world = await worldResponse.json();
    const zone = world.map?.zones?.find(row => row.id === patrol.locationId);
    assert(zone?.alifeSites?.some(site => site.id === patrol.id && site.kind === 'patrol'),
      'the world map places the patrol in its current sector');
    await h.connectAndJoin(observer);
    assert.equal(observer.join.self.locationId, location.id, 'the observer entered the caravan sector');
    let liveActors = [];
    const liveDeadline = Date.now() + 15000;
    while (Date.now() < liveDeadline) {
      const response = await fetch(h.baseUrl() + '/api/dev/danger-ecology?sx=9&sy=11&radius=0',
        { headers: { 'x-dev-token': DEV_TOKEN } });
      const ecology = await response.json();
      liveActors = ecology.near?.find(row => row.id === 'g9000')?.actors
        ?.filter(actor => !actor.dead && actor.roomId === observer.join.roomId) || [];
      if (liveActors.length && snapshots.at(-1)?.sites?.some(site => site.id === 'g9000'
        && Math.hypot(site.x - liveActors[0].x, site.z - liveActors[0].z) < 12)) break;
      await delay(250);
    }
    assert(liveActors.length, 'the caravan marker resolves to actual NPCs when a player enters the sector');
    const latest = snapshots.at(-1)?.sites?.find(site => site.id === 'g9000');
    assert(latest && liveActors.some(actor => Math.hypot(latest.x - actor.x, latest.z - actor.z) < 12),
      'the live marker follows caravan NPCs in the observed scene: '
      + JSON.stringify({ latest, actors: liveActors.map(actor => ({ x: actor.x, z: actor.z })),
        recent: snapshots.slice(-5).map(row => row.sites?.map(site => [site.id, site.x, site.z])) }));
    console.log(`PASS /health, Socket.IO, 130 batched subscribers, world map and ${populated.sites.length} live caravan/patrol positions`);
  } finally {
    h.closeSocket(observer);
    socket.close();
    for (const peer of batchObservers) peer.socket.close();
    await h.stopServer();
    h.cleanupSync();
  }
})().catch(error => {
  console.error(error);
  console.error(h.serverLogs().slice(-3000));
  process.exitCode = 1;
});
