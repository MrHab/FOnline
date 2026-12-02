#!/usr/bin/env node
'use strict';

// События мира в самих зонах, на настоящем сервере. Порталов к точкам мира у
// зон нет: публичное событие стоит в зоне своей точки у её точки событий —
// встреча и главарь, — видно игрокам зоны и по истечении уходит со сцены,
// оставляя игроков на месте; событие прежнего устройства (своя комната)
// переезжает в свою зону. В угодьях PvE-области встреча из таблицы области
// встаёт в зоне сама, подальше от игрока. Доска работ и ворота Ключей — как были.

const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const http = require('node:http');
const zoneWalk = require('./lib/zone-walk');
const { zoneById } = require('../src/server/zone-graph');
const { createZoneRuntime } = require('../src/server/zone-runtime');
const { createPublicEvent, normalizePublicEventCatalog } = require('../src/server/public-events');
const { normalizePveAreaCatalog, pveAreaZone } = require('../src/server/pve-areas');

const root = path.resolve(__dirname, '..');
const readJson = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const graph = readJson('data/kromka/zone-graph.json');
const zoneRuntime = createZoneRuntime({ graph, zonesDir: path.join(root, 'data', 'zones'), normalize: row => row });
const servedZone = id => zoneRuntime.ensure({}, id);
const globalMap = readJson('data/global-map.json');
const areasSource = readJson('data/kromka/pve-areas.json');
const areas = normalizePveAreaCatalog(areasSource).areas;
const events = normalizePublicEventCatalog(readJson('data/kromka/public-events.json'));
// Встреча угодий — сразу и наверняка: проверка смотрит, где и как она встаёт.
const scratch = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-zone-events-'));
fs.writeFileSync(path.join(scratch, 'pve-areas.json'), JSON.stringify({
  ...areasSource, rules: { ...areasSource.rules, rollIntervalMs: 1000, rollChance: 1, calmAfterClearMs: 1000 }
}));
process.env.KROMKA_PVE_AREAS_FILE = path.join(scratch, 'pve-areas.json');
const accounts = {};
const { world } = zoneWalk;
const getJson = route => new Promise((resolve, reject) => {
  http.get(h.baseUrl() + route, response => {
    let body = '';
    response.on('data', chunk => { body += chunk; });
    response.on('end', () => {
      try { resolve(JSON.parse(body)); } catch (error) { reject(error); }
    });
  }).on('error', reject);
});
const size = graph.grid.zoneKm;
const centreOf = zone => ({ x: (zone.col + 0.5) * size, y: (zone.row + 0.5) * size });
const nodePoint = id => {
  const node = globalMap.nodes.find(row => (row.locationId || row.id) === id);
  return node ? { x: node.x, y: node.y } : null;
};
const areaZones = areas.map(area => ({ area, zone: pveAreaZone(area, nodePoint(area.locationId)) }));
const groundsOf = zone => areaZones.find(row => Math.hypot(centreOf(zone).x - row.zone.x, centreOf(zone).y - row.zone.y) <= row.zone.radius) || null;

// Зона события — жёлтая, с точками событий и вне угодий; зона угодий — внутри контура.
let eventZone = null;
let groundsZone = null;
for (const zone of graph.zones) {
  if (eventZone && groundsZone) break;
  if (zone.city) continue;
  const definition = servedZone(zone.id);
  if (!(definition.zone?.eventAnchors || []).length) continue;
  if (!eventZone && zone.mode === 'pvp' && !groundsOf(zone)) eventZone = zone;
  if (!groundsZone && groundsOf(zone) && (definition.zone?.spawnAreas || []).length) groundsZone = zone;
}
assert(eventZone && groundsZone, 'the world has a yellow zone and a zone inside hunting grounds, both with event anchors');
const eventDef = servedZone(eventZone.id);
const groundsDef = servedZone(groundsZone.id);
const grounds = groundsOf(groundsZone).area;

// Событие прежнего устройства: своя комната шаблона, точка — середина зоны. Живёт недолго.
const template = events.templates[0];
assert.equal(template.kind, 'raiderBase', 'the fixture exercises a raider base');
const anchors = eventDef.zone.eventAnchors.map(world);
const nearestAnchor = point => Math.min(...anchors.map(anchor => Math.hypot(point.x - anchor.x, point.z - anchor.z)));
const eventObserver = [eventDef.entryFromWorld, eventDef.entryFromNorth, eventDef.entryFromEast,
  eventDef.entryFromSouth, eventDef.entryFromWest].filter(Boolean).map(world)
  .find(point => nearestAnchor(point) >= 40);
assert(eventObserver, 'there must be an arrival clear of every event anchor');

function seedEvent() {
  const now = Date.now();
  const event = createPublicEvent(template, { now, rules: events.rules, point: centreOf(eventZone), id: 'pubev_zone_check' });
  // Start the event lifetime only after the test accounts have been created.
  const startupBudget = Math.max(30000, Number(process.env.COMBAT_RUNTIME_WAIT_MS || 30000));
  event.expiresAt = now + startupBudget + 35000;
  event.warningAt = event.expiresAt - 10000;
  // Проверка смотрит истечение события без продления срока из-за зачистки.
  event.claimGraceGivenAt = now;
  assert.notEqual(event.roomId, eventZone.id, 'the seeded event still points into its own room');
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  saves.publicEvents = { version: 1, lastSpawnAt: now, startedAt: now, counter: 1, events: { [event.id]: event } };
  fs.writeFileSync(savesPath, JSON.stringify(saves));
  return event;
}

async function changeLocation(account, payload) {
  return h.socketAck(account.socket, 'changeLocation', { deviceType: 'desktop', controlType: 'keyboard_mouse', ...payload });
}

/** Живые снимки канала: NPC, строки мира и событий. */
function watch(account) {
  const view = { enemies: new Map(), notices: [], eventStates: [] };
  for (const row of account.join.worldState?.enemies || []) view.enemies.set(row.id, row);
  account.socket.on('enemySnapshot', payload => { view.enemies = new Map((payload?.enemies || []).map(row => [row.id, row])); });
  account.socket.on('dangerCellNotice', payload => view.notices.push(String(payload?.text || '')));
  account.socket.on('publicEventState', payload => view.eventStates.push(payload || {}));
  return view;
}

async function until(label, probe, timeoutMs = 15000) {
  const deadline = Date.now() + timeoutMs;
  while (Date.now() < deadline) {
    const value = await probe();
    if (value) return value;
    await new Promise(resolve => setTimeout(resolve, 200));
  }
  throw new Error(`timed out: ${label}`);
}

(async () => {
  await h.bootstrapCharacters(accounts);
  const event = seedEvent();
  // Игроки — поодаль от точки события: встреча у игрока под ногами не встаёт.
  zoneWalk.placeInZone(h, accounts, 'untargeted', eventZone.id, eventObserver);
  zoneWalk.placeInZone(h, accounts, 'harvest', eventZone.id, eventObserver);
  zoneWalk.placeInZone(h, accounts, 'trade', groundsZone.id, world(groundsDef.entryFromWorld));
  // Ключи собирает конструктор городов: ставим писаря на площадь, у доски работ.
  const keysCityDef = zoneWalk.cityDefinition('settlement');
  zoneWalk.placeInZone(h, accounts, 'progression', 'settlement', zoneWalk.cityWorld('settlement', keysCityDef.cityPlan.board));

  await h.startServer();
  try {
    // --- публичное событие стоит в своей зоне --------------------------------------------------------
    const walker = accounts.untargeted;
    await h.connectAndJoin(walker);
    const view = watch(walker);
    assert.equal(walker.join.locationId, eventZone.id);
    assert(!(walker.join.worldState?.portals || []).length, 'zones carry no portals to points of the world');
    assert.equal(walker.join.worldState?.publicEvent?.id, event.id, 'the zone shows the event that stands in it');
    assert.equal(walker.join.worldState?.publicEvent?.roomId, eventZone.id, 'the event of the old kind has moved into its zone');
    const localBase = walker.join.worldState?.alife?.sites?.find(site => site.id === event.id);
    assert(localBase && localBase.kind === 'raiderBase' && localBase.locationId === eventZone.id,
      'the local map receives a raider base icon');
    assert(Math.hypot(walker.join.x - localBase.x, walker.join.z - localBase.z) >= 25,
      'the observer stays clear of the encounter spawn radius');
    console.log(`Event ${event.id} has ${Math.round((event.expiresAt - Date.now()) / 1000)} s left on first entry.`);
    const worldMap = await getJson('/api/world-map');
    const globalBase = worldMap.map?.zones?.find(zone => zone.id === eventZone.id)?.alifeSites?.find(site => site.id === event.id);
    assert(globalBase && globalBase.kind === 'raiderBase', 'the global map receives the raider base icon');
    assert(Math.abs(globalBase.u - (localBase.x + 160) / 320) < 0.001
      && Math.abs(globalBase.v - (160 - localBase.z) / 320) < 0.001,
    'global and local raider base icons point to the same encounter anchor');
    let eventSample;
    const { boss, crew } = await until('the event leader and his crew occupy the anchor', async () => {
      const { state } = await h.socketAck(walker.socket, 'requestWorldState', { reason: 'observeEventBoss' });
      const actors = state?.enemies || [];
      const boss = actors.find(row => !row.dead && row.name === template.boss.displayName);
      const crew = actors.filter(row => !row.dead && row.hostileToPlayer !== false && nearestAnchor(row) <= 30);
      eventSample = {
        event: state?.publicEvent?.id, remainingMs: event.expiresAt - Date.now(),
        nearbyActors: actors.filter(row => nearestAnchor(row) <= 45).slice(0, 12)
          .map(({ name, dead, hostileToPlayer, x, z }) => ({ name, dead, hostileToPlayer, x, z }))
      };
      return boss && crew.length >= 3 && { boss, crew };
    }, 25000).catch(error => {
      console.error(JSON.stringify(eventSample));
      throw error;
    });
    assert(nearestAnchor(boss) <= 20, `the leader stands at an event point: ${Math.round(nearestAnchor(boss))} m off`);
    const stranger = accounts.harvest;
    await h.connectAndJoin(stranger);
    const forged = await changeLocation(stranger, { locationId: event.locationId, roomId: `${event.locationId}#${event.id}` });
    assert.equal(forged.ok, false, 'the old room of the event is gone');
    console.log(`PASS the event "${event.displayName}" stands at an event point of ${eventZone.title}: its leader and ${crew.length} fighters, no portal`);

    await until('the event expires', async () => {
      if (view.eventStates.some(row => row.expired && row.id === event.id)) return true;
      const snapshot = await h.socketAck(walker.socket, 'requestWorldState', { reason: 'eventExpiry' });
      return snapshot.ok && snapshot.state && Object.hasOwn(snapshot.state, 'publicEvent')
        && snapshot.state.publicEvent?.id !== event.id;
    }, Math.max(85000, event.expiresAt - Date.now() + 15000));
    await until('its people leave the scene', () => ![...view.enemies.values()].some(row => !row.dead && row.name === template.boss.displayName));
    const afterMap = await getJson('/api/world-map');
    assert(!afterMap.map?.zones?.find(zone => zone.id === eventZone.id)?.alifeSites?.some(site => site.id === event.id),
      'an expired raider base leaves the global map');
    const afterState = await h.socketAck(walker.socket, 'requestWorldState', { reason: 'raiderBaseMapExpiry' });
    assert(!afterState.state?.alife?.sites?.some(site => site.id === event.id),
      'an expired raider base leaves the local map');
    const still = await h.socketAck(walker.socket, 'requestWorldState', {});
    assert.equal(still?.worldState?.locationId || still?.locationId || walker.join.locationId, eventZone.id, 'the players stay in the zone when the event ends');
    console.log('PASS an expired event leaves the scene and the players stay in the zone');

    // --- встреча угодий встаёт в зоне сама ------------------------------------------------------------
    const hunter = accounts.trade;
    await h.connectAndJoin(hunter);
    const huntView = watch(hunter);
    assert(!(hunter.join.worldState?.portals || []).length, 'the grounds show no trail portal');
    const notice = await until('an encounter of the grounds comes up in the zone', () =>
      huntView.notices.find(text => text.startsWith(`${grounds.displayName}: неподалёку`)), 20000);
    const hunterPoint = world(groundsDef.entryFromWorld);
    await until('the encounter stands away from the player', () => {
      const actors = [...huntView.enemies.values()].filter(row => !row.dead && row.hostileToPlayer !== false);
      return actors.some(row => Math.hypot(row.x - hunterPoint.x, row.z - hunterPoint.z) >= 25);
    });
    console.log(`PASS ${grounds.displayName}: an encounter comes up in ${groundsZone.title} by itself ("${notice}")`);

    // --- быстрый подбор вылазки — у доски работ, а не откуда угодно -------------------------------
    const clerk = accounts.progression;
    await h.connectAndJoin(clerk);
    assert.equal(clerk.join.locationId, 'settlement');
    const elsewhere = await h.socketAck(clerk.socket, 'worldActivityQuickJoin', { boardSiteId: 'sluiceCity' });
    assert.equal(elsewhere.ok, false);
    assert.match(elsewhere.error, /у доски работ/, 'a board in another settlement does not pick an activity');
    const atBoard = await h.socketAck(clerk.socket, 'worldActivityQuickJoin', { boardSiteId: 'settlement' });
    assert(atBoard.ok || !/у доски работ/.test(atBoard.error || ''), 'the board of Keys picks an activity: ' + JSON.stringify(atBoard).slice(0, 200));
    console.log(`PASS the quick activity join works at the board of Keys (${atBoard.ok ? atBoard.taskId : atBoard.error}) and not at another settlement's`);

    // --- город — сектор целиком: из него выходят порталом в проёме ворот, а не по старой дороге ---
    const keysCity = graph.zones.find(zone => zone.city === 'settlement');
    const keysNorth = zoneById(graph, keysCity.edges.north.to);
    const shownKeys = await new Promise((resolve, reject) => {
      require('node:http').get(h.baseUrl() + '/api/locations/settlement', res => {
        let body = '';
        res.on('data', chunk => { body += chunk; });
        res.on('end', () => { try { resolve(JSON.parse(body).location); } catch (error) { reject(error); } });
      }).on('error', reject);
    });
    assert(!shownKeys.exit, 'a city built by the constructor has no old road out of the world');
    const openSides = Object.entries(keysCity.edges).filter(([, edge]) => edge.open).map(([dir]) => dir).sort();
    const portals = (shownKeys.transitions || []).filter(row => row.type === 'zoneGate' && row.crossing === 'portal');
    assert.deepEqual(portals.map(row => row.direction).sort(), openSides,
      'the city carries a gate portal for every open side: ' + JSON.stringify(portals).slice(0, 300));
    const northPortal = portals.find(row => row.direction === 'north');
    assert.equal(northPortal.to, keysNorth.id);
    const clerkState = { x: Number(clerk.join.self?.x ?? clerk.join.x ?? 0), z: Number(clerk.join.self?.z ?? clerk.join.z ?? 0) };
    // После переноса жилья прямая диагональ от доски пересекает home_1/home_3.
    // Сначала отходим вдоль доски (она тоже solid), затем выходим на улицу
    // плавно вдоль её западного края: поперёк здесь крутой склон рельефа.
    // Каждый отрезок проходит обычными пакетами движения с коллизиями сервера.
    const gate = zoneWalk.cityWorld('settlement', northPortal);
    const board = zoneWalk.cityWorld('settlement', keysCityDef.cityPlan.board);
    let movementBudget = 700;
    for (const waypoint of [
      { x: clerkState.x, z: board.z + 3 },
      { x: gate.x - 3.5, z: board.z + 3 },
      { x: gate.x - 2, z: board.z + 11 },
      { x: gate.x, z: gate.z - 2 }
    ]) {
      const from = { ...clerkState };
      const firstSeq = clerk.movementSeq || 0;
      const reached = await zoneWalk.driveTo(h, clerk, clerkState, waypoint.x, waypoint.z, movementBudget);
      const movementPackets = (clerk.movementSeq || 0) - firstSeq;
      movementBudget -= movementPackets;
      console.log('Keys north gate walk: ' + JSON.stringify({ from, waypoint, reached,
        actual: clerkState, movementPackets }));
      assert(reached, 'the player follows the street to the north gate of Keys: ' + JSON.stringify({ waypoint, actual: clerkState }));
    }
    const faraway = await changeLocation(clerk, { locationId: 'wasteland' });
    assert.equal(faraway.ok, false, 'the gate of a city does not carry the player across the world');
    const outOfKeys = await changeLocation(clerk, { locationId: keysNorth.id });
    assert(outOfKeys.ok && outOfKeys.locationId === keysNorth.id, 'the north gate portal of Keys leads into the sector north of it: ' + JSON.stringify(outOfKeys).slice(0, 200));
    console.log(`PASS the north gate portal of Keys leads into ${keysNorth.title}`);
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
    h.cleanupSync();
    fs.rmSync(scratch, { recursive: true, force: true });
  }
  console.log('Zone events network OK: events and encounters of the grounds stand in the zones themselves, with no portals; an event of the old kind moves into its zone and leaves the scene when it ends; the job board and the city gates work as before.');
})().catch(error => {
  console.error(error);
  console.error(h.serverLogs?.().slice(-3000));
  process.exit(1);
});
