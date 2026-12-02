#!/usr/bin/env node
'use strict';

// Места, стоящие площадкой прямо в зоне (src/server/zone-sites.js), на настоящем
// сервере. Проверяется каждое встроенное место графа (overrides.sites):
//   - сектор отдаёт строку площадки, портала в место и точки выхода из него нет;
//   - стоящий на островке видит его в self.zone.site, стоящий у входа — нет;
//   - шаг за черту — подсказка «безопасная зона» и прибытие в место для квеста
//     (цель type: "location" засчитывается входом, как раньше порталом);
//   - шаг обратно — подсказка о правилах зоны;
//   - именной житель места стоит на площадке;
//   - сохранение, сделанное в месте до переноса, просыпается в его секторе у места.

const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const assert = require('node:assert/strict');
const { spawnSync } = require('node:child_process');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const { normalizeSite, siteContains } = require('../src/server/zone-sites');
const sectorTerrain = require('../src/server/sector-terrain');
const lairPresentation = require('../src/server/lair-presentation');

const root = path.resolve(__dirname, '..');
const readJson = (...parts) => JSON.parse(fs.readFileSync(path.join(root, ...parts), 'utf8'));
const graph = readJson('data', 'kromka', 'zone-graph.json');
const quests = readJson('data', 'kromka', 'quests.json');
const npcs = readJson('data', 'kromka', 'npcs.json');
const accounts = {};

const sites = graph.zones.flatMap(zone => (zone.places || [])
  .filter(place => place.site)
  .map(place => ({ zone, place })));
assert.equal(sites.length, 16, 'all sixteen integrated places must have a network scenario');
assert.equal(sites.filter(({ place }) => place.safe === true).length, 3, 'three integrated places are safe islands');
if (!process.env.KROMKA_SITE_ID) {
  const failures = [];
  for (const { zone, place } of sites) {
    const run = spawnSync(process.execPath, [__filename], {
      cwd: root, encoding: 'utf8', maxBuffer: 8 * 1024 * 1024, timeout: 600000,
      env: { ...process.env, KROMKA_SITE_ID: place.locationId }
    });
    if (run.stdout) process.stdout.write(run.stdout);
    if (run.status !== 0) failures.push(`${zone.id}/${place.locationId}: ${run.error?.message || run.stderr || `exit ${run.status}`}`);
  }
  if (failures.length) {
    console.error(`Zone sites network: ${failures.length}/${sites.length} site scenario(s) failed:\n${failures.join('\n')}`);
    process.exit(1);
  }
  console.log(`Zone sites network OK: ${sites.length} integrated places, 3 safe islands and 13 ordinary sites.`);
  process.exit(0);
}
const selected = sites.filter(({ place }) => place.locationId === process.env.KROMKA_SITE_ID);
assert.equal(selected.length, 1, `one integrated site with ID ${process.env.KROMKA_SITE_ID}`);
const { zone, place } = selected[0];
const definition = readJson('data', 'zones', 'authored', `${zone.id}.json`);
const site = normalizeSite(definition.sites.find(row => row.id === place.locationId));
assert.equal(site.safe, place.safe === true, `${site.id}: authored and graph safe flags agree`);
const { locationObjectBlockers } = createLocationCollision({ tile: 2 });
function movementClearance(location) {
  const blockers = [
    ...sectorTerrain.staticBlockers(zone.id),
    ...(location.alifeLairs || []).flatMap(lair => lairPresentation.blockers(lair, lair.speciesId)),
    ...(location.objects || []).flatMap(row => locationObjectBlockers(
      row.surfacePlacement ? { ...row, position: row.surfacePlacement } : row))
  ];
  const halfX = Number(location.map?.width || 320) / 2 - 0.8;
  const halfZ = Number(location.map?.depth || 320) / 2 - 0.8;
  return (x, z) => Math.abs(x) <= halfX && Math.abs(z) <= halfZ
    && !sectorTerrain.isWaterAt(zone.id, x, z, 0.8)
    && blockers.every(blocker => circleBlockerPenalty(x, z, 0.8, blocker) <= 0);
}
const clear = movementClearance(definition);

// A straight command can stop against native scrap even when both endpoints
// are free. Search a one-metre grid and validate every leg with the server's
// blockers and full player water clearance. Relief remains a Unity walk gate.
function movementRoute(from, to, isClear) {
  const segmentClear = (a, b) => {
    // The real server rejects uphill movement on a steep ground triangle.
    // Search the same traversable surface instead of aiming a straight
    // collision-free leg across a cliff face.
    if (sectorTerrain.steepUphill(zone.id, a.x, a.z, b.x, b.z)) return false;
    const steps = Math.max(1, Math.ceil(Math.hypot(b.x - a.x, b.z - a.z) / 0.15));
    for (let i = 0; i <= steps; i++) {
      const t = i / steps;
      const x = a.x + (b.x - a.x) * t;
      const z = a.z + (b.z - a.z) * t;
      if (!isClear(x, z)) return false;
      if (i > 0) {
        const previous = (i - 1) / steps;
        // Server proposals check short uphill legs with a minimum 0.45 m lookahead.
        if (sectorTerrain.steepUphill(zone.id,
          a.x + (b.x - a.x) * previous, a.z + (b.z - a.z) * previous, x, z)) return false;
      }
    }
    return true;
  };
  if (segmentClear(from, to)) return [to];
  assert.ok(isClear(from.x, from.z), `${zone.id}: authoritative route start is blocked`);
  assert.ok(isClear(to.x, to.z), `${zone.id}: route destination is blocked`);
  const key = point => `${point.x},${point.z}`;
  const heuristic = point => Math.hypot(point.x - to.x, point.z - to.z);
  const open = [], costs = new Map(), parents = new Map(), points = new Map(), closed = new Set();
  const enqueue = (point, cost, parent) => {
    const id = key(point);
    if (cost >= (costs.get(id) ?? Infinity)) return;
    costs.set(id, cost); parents.set(id, parent); points.set(id, point);
    open.push({ id, point, cost, score: cost + heuristic(point) });
  };
  for (let x = Math.round(from.x) - 2; x <= Math.round(from.x) + 2; x++) {
    for (let z = Math.round(from.z) - 2; z <= Math.round(from.z) + 2; z++) {
      const point = { x, z };
      if (segmentClear(from, point)) enqueue(point, Math.hypot(x - from.x, z - from.z), null);
    }
  }
  let end = null;
  while (open.length) {
    let best = 0;
    for (let i = 1; i < open.length; i++) if (open[i].score < open[best].score) best = i;
    const current = open[best]; open[best] = open[open.length - 1]; open.pop();
    if (closed.has(current.id) || current.cost !== costs.get(current.id)) continue;
    closed.add(current.id);
    if (heuristic(current.point) <= 2 && segmentClear(current.point, to)) { end = current.id; break; }
    for (let dx = -1; dx <= 1; dx++) for (let dz = -1; dz <= 1; dz++) {
      if (!dx && !dz) continue;
      const next = { x: current.point.x + dx, z: current.point.z + dz };
      if (closed.has(key(next)) || !segmentClear(current.point, next)) continue;
      enqueue(next, current.cost + Math.hypot(dx, dz), current.id);
    }
  }
  assert.ok(end !== null, `${zone.id}: no collision-validated route to (${to.x}, ${to.z})`);
  const route = [to];
  for (let id = end; id !== null; id = parents.get(id)) route.push(points.get(id));
  route.push(from); route.reverse();
  const legs = [];
  for (let i = 0; i < route.length - 1;) {
    let next = route.length - 1;
    while (next > i + 1 && !segmentClear(route[i], route[next])) next--;
    legs.push(route[next]); i = next;
  }
  return legs;
}

// Intermediate corners must be reached closely: the next validated leg begins
// at that corner, whereas the shared final-destination helper accepts 0.4 m.
async function driveIntermediateTo(account, position, point, maxFrames) {
  for (let frame = 0; frame < maxFrames; frame++) {
    const dx = point.x - position.x, dz = point.z - position.z;
    const length = Math.hypot(dx, dz);
    if (length <= 0.02) return true;
    const result = await h.socketAck(account.socket, 'state', {
      seq: account.movementSeq = (account.movementSeq || 0) + 1,
      x: point.x, z: point.z, angle: Math.atan2(dx, dz),
      moving: true, turning: false, crouching: false,
      vx: 5.5 * dx / Math.max(0.001, length), vz: 5.5 * dz / Math.max(0.001, length)
    });
    const self = result?.self || result || {};
    if (Number.isFinite(Number(self.x))) position.x = Number(self.x);
    if (Number.isFinite(Number(self.z))) position.z = Number(self.z);
    await zoneWalk.delay(58);
  }
  return false;
}

async function driveRouteTo(account, position, destination, location, maxFrames) {
  const isClear = movementClearance(location);
  const start = { ...position };
  const route = movementRoute(start, destination, isClear);
  const initialSeq = account.movementSeq || 0;
  for (const [index, point] of route.entries()) {
    // Share the original packet budget across all legs; sequence numbers live
    // on the same account and positions come only from authoritative replies.
    const remaining = maxFrames - ((account.movementSeq || 0) - initialSeq);
    if (remaining <= 0) return false;
    const reached = index < route.length - 1
      ? await driveIntermediateTo(account, position, point, remaining)
      : await zoneWalk.driveTo(h, account, position, point.x, point.z, remaining);
    if (!reached) {
      const current = await h.socketAck(account.socket, 'requestWorldState', { reason: 'zoneSiteRouteDiagnostic' });
      const { hp, maxHp, dead, downed } = (await h.socketAck(account.socket, 'state', { profileOnly: true })).self || {};
      const closest = (current.state?.enemies || []).filter(actor => !actor.dead)
        .map(({ id, name, x, z }) => ({ id, name, x, z, distance: Math.hypot(x - position.x, z - position.z) }))
        .sort((a, b) => a.distance - b.distance).slice(0, 3);
      assert.fail(`${zone.id}/${site.id}: movement stalled on leg ${index + 1}/${route.length} `
        + JSON.stringify({ start, waypoint: point, position, destination, remaining, hp, maxHp, dead, downed, closest }));
    }
  }
  return true;
}

// Свободная точка площадки у её центра и точка входа снаружи — узел тропы к месту.
function freeSpot(inside, isClear = clear) {
  for (let ring = 0; ring < 40; ring++) {
    for (let step = 0; step < Math.max(1, ring * 8); step++) {
      const angle = step / Math.max(1, ring * 8) * Math.PI * 2;
      const x = site.x + Math.cos(angle) * ring * 0.5;
      const z = site.z + Math.sin(angle) * ring * 0.5;
      if (inside(x, z) && isClear(x, z)) return { x, z };
    }
  }
  throw new Error(`${site.id}: no free spot on the site`);
}
const insideSpot = freeSpot((x, z) => siteContains(site, x, z, -2));
const approachNode = (definition.zone?.nav?.nodes || []).find(node => node.id === `place_${site.id}`);
assert.ok(approachNode, `${zone.id}: the zone trail must still lead to ${site.id}`);
const outsideSpot = zoneWalk.world(approachNode);
assert.ok(!siteContains(site, outsideSpot.x, outsideSpot.z), 'the trail ends outside the site');

// Цель квеста, которую засчитывает прибытие в это место.
const allQuests = [...(quests.campaign || []), ...(quests.factionQuests || []), ...(quests.mechanicQuests || []), ...(quests.personalQuests || [])];
const bound = Object.entries(quests.objectiveBindings || {})
  .filter(([, binding]) => binding.type === 'location' && !binding.required && (binding.locationIds || []).includes(site.id))
  .map(([objective]) => objective);
const quest = allQuests.find(row => bound.includes((row.objectives || [])[0]));
const resident = (npcs.npcs || []).find(npc => npc.homeLocationId === site.id);

const getJson = route => new Promise((resolve, reject) => {
  http.get(h.baseUrl() + route, res => {
    let body = '';
    res.on('data', chunk => { body += chunk; });
    res.on('end', () => { try { resolve({ status: res.statusCode, json: JSON.parse(body) }); } catch (error) { reject(error); } });
  }).on('error', reject);
});

function editSave(role, edit) {
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  edit(saves.characters[users.users[accounts[role].login].id][accounts[role].characterId].state);
  fs.writeFileSync(savesPath, JSON.stringify(saves));
}

function collect(socket, event) {
  const rows = [];
  socket.on(event, payload => rows.push(payload));
  return rows;
}

(async () => {
  await h.bootstrapCharacters(accounts);
  zoneWalk.placeInZone(h, accounts, 'target', zone.id, insideSpot);
  zoneWalk.placeInZone(h, accounts, 'progression', zone.id, outsideSpot);
  if (quest) editSave('progression', state => {
    state.kromkaQuestState = { ...(state.kromkaQuestState || {}), active: { [quest.id]: { objectiveIndex: 0, startedAt: 1 } } };
  });
  // Сохранение из прежней локации места.
  editSave('untargeted', state => {
    state.currentLocationId = site.id;
    state.player = { ...(state.player || {}), x: 0, z: -20 };
    state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    delete state.serverLocationContext;
  });

  await h.startServer();
  try {
    const served = await getJson(`/api/locations/${zone.id}`);
    assert.equal(served.status, 200);
    const sector = served.json.location || served.json;
    assert.ok((sector.sites || []).some(row => row.id === site.id && row.safe === (place.safe === true)), 'the sector serves its site row and safety rule');
    assert.ok(!(sector.transitions || []).some(row => row.to === site.id), 'no portal leads into the site');
    assert.ok(!sector[`entryFromPlace_${site.id}`.slice(0, 32)], 'no exit point from the site any more');

    const inside = accounts.target;
    await h.connectAndJoin(inside);
    assert.equal(inside.join.locationId, zone.id);
    assert.equal(inside.join.self.zone?.site?.id, site.id, 'a player on the island sees it in self.zone.site');
    assert.equal(inside.join.self.zone.site.safe, place.safe === true);
    if (resident) {
      const actor = (inside.join.worldState?.enemies || []).find(row => row.kromkaNamedNpcId === resident.id || row.npcId === resident.id || row.id === resident.id);
      assert.ok(actor, `${resident.id} lives on the site`);
      assert.ok(siteContains(site, Number(actor.x), Number(actor.z), 1), `${resident.id} stands on the site (${actor.x}, ${actor.z})`);
    }

    const walker = accounts.progression;
    await h.connectAndJoin(walker);
    assert.equal(walker.join.self.zone?.site ?? null, null, 'at the trail end the player is outside the line');
    const notices = collect(walker.socket, 'dangerCellNotice');
    const states = collect(walker.socket, 'authoritativePlayerState');
    const position = { x: Number(walker.join.self.x), z: Number(walker.join.self.z) };
    const reservedClearance = movementClearance(sector);
    const clearedEntry = freeSpot((x, z) => siteContains(site, x, z, -2), reservedClearance);
    assert.ok(await driveRouteTo(walker, position, clearedEntry, sector, 400), 'the trail leads through the gate onto the island');
    await zoneWalk.delay(200);
    assert.ok(notices.some(row => String(row.text).includes(site.name)
      && (place.safe === true ? String(row.text).includes('безопасная зона') : !String(row.text).includes('безопасная зона'))),
      'stepping over the line names the site with its safety rule: ' + JSON.stringify(notices));
    const entered = states.find(row => row.reason === 'site');
    assert.equal(entered?.zone?.site?.id, site.id, 'the new self.zone.site arrives with the step');
    if (quest) {
      assert.ok((entered.questProgress || []).some(row => row.questId === quest.id), `arriving counts for ${quest.id}`);
    }
    assert.ok(await driveRouteTo(walker, position, outsideSpot, sector, 400), 'and back out');
    await zoneWalk.delay(200);
    if (place.safe === true)
      assert.ok(notices.some(row => String(row.text).includes('Вы вышли за черту')), 'leaving a safe island warns about the zone rules');
    else
      assert.ok(!notices.some(row => String(row.text).includes('Вы вышли за черту')), 'an ordinary site does not claim safe-island protection');

    const migrated = accounts.untargeted;
    await h.connectAndJoin(migrated);
    assert.equal(migrated.join.locationId, zone.id, 'a save made inside the former place wakes in its zone');
    assert.ok(Math.hypot(Number(migrated.join.self.x) - site.x, Number(migrated.join.self.z) - site.z) < 60, 'near the site');
    console.log(`Zone site network OK: ${site.name} (${site.id}) in ${zone.title}: the sector serves the site without a portal, the site shows in self.zone, `
      + `stepping in names it${quest ? ` and counts ${quest.id}` : ''}, stepping out warns, `
      + `${resident ? `${resident.id} lives there, ` : ''}an old save wakes beside it.`);
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer();
  }
})().catch(error => {
  console.error(`Zone sites network check failed: ${error?.stack || error}`);
  const logs = h.serverLogs().trim();
  if (logs) console.error(logs.slice(-4000));
  process.exitCode = 1;
});
