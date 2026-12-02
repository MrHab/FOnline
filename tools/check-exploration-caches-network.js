#!/usr/bin/env node
'use strict';

// Real Socket.IO and durable character-local exploration rewards. All fixture
// accounts, authored definition copies and market stock live in a guarded
// temporary DATA_DIR; production data is never opened for writing.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
process.env.KROMKA_ZONE_CHANNEL_CAP = '1';
const h = require('./check-combat-runtime');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const cacheJournal = require('../src/server/exploration-caches');
const ROOT = path.resolve(__dirname, '..');
const accounts = {};
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const clone = value => structuredClone(value);
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const savesFile = path.join(h.DATA_DIR, 'saves.json');
const saved = () => read(savesFile);
const qty = require('./lib/authoritative-quantity');
const byId = rows => Object.fromEntries((rows || []).map(row => [row.id, row.qty]));
const cacheOf = (state, defId) => (state?.containers || []).find(row => row.defId === defId);
const core = read(path.join(ROOT, 'data', 'locations', 'coreZone.json'));
const authoredCache = core.containers.find(row => row.id === 'outskirts_cache_2');
const supplyCache = core.containers.find(row => row.id === 'outskirts_cache_1');
assert(authoredCache?.kind === 'explorationCache' && !authoredCache.locked);
assert(supplyCache?.kind === 'explorationCache' && !supplyCache.locked);

function world(definition, row) {
  return row.sceneVisual ? { x: row.x, z: row.z } : {
    x: (row.tx - definition.map.width / 4 + .5) * 2,
    z: (row.tz - definition.map.depth / 4 + .5) * 2
  };
}

function beside(definition, row, occupied = []) {
  const centre = world(definition, row);
  const collision = createLocationCollision({ tile: 2 });
  const blockers = (definition.objects || []).flatMap(object => collision.locationObjectBlockers(object));
  const candidates = [];
  for (let dx = -4; dx <= 4; dx += 2) for (let dz = -4; dz <= 4; dz += 2) {
    const x = centre.x + dx, z = centre.z + dz, distance = Math.hypot(dx, dz);
    if (distance >= 1 && distance <= 2.6) candidates.push({ x, z, distance });
  }
  for (const point of candidates.sort((a, b) => a.distance - b.distance)) {
    if (occupied.some(other => Math.hypot(other.x - point.x, other.z - point.z) < 2)) continue;
    if (blockers.some(blocker => circleBlockerPenalty(point.x, point.z, .6, blocker) > 0)) continue;
    const others = blockers.filter(blocker => blocker.objectId !== row.visualObjectId);
    let visible = true;
    for (let t = .05; t < 1 && visible; t += .05) visible = !others.some(blocker => circleBlockerPenalty(
      point.x + (centre.x - point.x) * t, point.z + (centre.z - point.z) * t, .05, blocker) > 0);
    if (visible) return { x: point.x, z: point.z };
  }
  throw new Error(`No reachable point beside ${definition.id}/${row.id}`);
}

function findChannelCache() {
  const directory = path.join(ROOT, 'data', 'zones', 'authored');
  for (const file of fs.readdirSync(directory).filter(file => file.endsWith('.json')).sort()) {
    const definition = read(path.join(directory, file));
    for (const row of definition.containers || []) {
      if (row.kind !== 'explorationCache' || row.locked || row.terminalLocked || !row.loot?.length) continue;
      try { return { definition, cache: row, point: beside(definition, row) }; } catch (_) { /* try the next reachable cache */ }
    }
  }
  throw new Error('No authored reachable unlocked sector cache');
}
const channel = findChannelCache();
const primaryPoint = beside(core, authoredCache);
const secondPoint = beside(core, authoredCache, [primaryPoint]);
const supplyPoint = beside(core, supplyCache);

function observe(account) {
  account.snapshots = [];
  account.worldStates = [];
  account.socket.on('worldContainersSnapshot', payload => account.snapshots.push(payload));
  account.socket.on('worldState', payload => account.worldStates.push(payload.state || payload));
}

async function join(role) {
  await h.connectAndJoin(accounts[role]);
  observe(accounts[role]);
  return accounts[role].join;
}

async function resync(role) {
  const response = await h.socketAck(accounts[role].socket, 'requestWorldState', { reason: 'exploration-cache-check' });
  assert(response.ok, JSON.stringify(response));
  return response.state;
}

async function closeAll() {
  Object.values(accounts).forEach(h.closeSocket);
  await wait(300);
  await h.stopServer();
}

function rowFor(store, users, role) {
  return store.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
}

function seed(store, users, role, definition, point) {
  h.seedCharacterState(accounts[role], {
    locationId: definition.id, spawnX: point.x, spawnZ: point.z, level: 50,
    special: { str: 10, per: 4, end: 4, cha: 4, int: 10, agi: 4, luck: 4 },
    skillRanks: { science: 100, repair: 100 }, talentRanks: {}
  }, users, store);
  const state = rowFor(store, users, role);
  state.inventory = { scrap: 1 };
  state.equipment = { weapon: 'fists', offhand: '', armor: '', helmet: '', boots: '', backpack: '', artifactBelt: '' };
  state.itemRuntime = {};
  state.player.dead = false;
  delete state.progressionLedger;
  if (definition.id === 'coreZone') state.territoryFaction = {
    version: 1, factionId: 'uprava', joinedAt: Date.now() - 1000,
    changeAllowedAt: Date.now() + 72 * 3600000, history: []
  };
  state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
  state.npcQuests = { klimSupplies: 'done', klimTerminal: 'available', klimTerminalHacked: false };
}

function assertClaimed(store, role, locationId, defId) {
  const entry = cacheJournal.getEntry(store.explorationCaches, `character:${accounts[role].characterId}`, locationId, defId);
  assert(entry?.claimedAt > 0, `${role}'s cache claim did not persist`);
  assert.deepEqual(entry.loot, [], 'A claimed cache retains transferable loot');
  return entry;
}

async function denyAll(role, id) {
  for (const event of ['openWorldContainer', 'lootWorldContainer', 'pickLock', 'hackTerminal']) {
    const response = await h.socketAck(accounts[role].socket, event, { id, mode: 'all' });
    assert.equal(response.ok, false, `${event} revived a claimed cache: ${JSON.stringify(response)}`);
  }
}

function verifyLateTerminalQuest(entry) {
  // Legacy quest actors may no longer exist in the city. Execute the actual
  // action handler with the real persisted terminal proof rather than fabricate
  // an actor over the network. This covers accepting after the cache vanished.
  const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
  const name = 'performServerNpcQuestAction';
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start) + 2;
  assert(start >= 0 && end > start, 'Quest action handler is unavailable');
  const context = vm.createContext({
    QUEST_DEFINITIONS: { klimTerminal: { id: 'klimTerminal' } },
    sanitizeServerNpcQuestState: input => ({ ...input }), explorationCaches: cacheJournal,
    savesDb: { explorationCaches: { version: 1, entries: saved().explorationCaches.entries } },
    serverExplorationOwner: player => `character:${player.characterId}`
  });
  vm.runInContext(source.slice(start, end) + '\nthis.action = performServerNpcQuestAction;', context);
  const player = { characterId: accounts.terminal.characterId,
    npcQuests: { klimTerminal: 'available', klimTerminalHacked: false } };
  context.publicAuthoritativePlayerState = actor => ({ characterId: actor.characterId, npcQuests: actor.npcQuests });
  assert(entry.security.terminalHacked, 'The terminal proof was not persisted');
  const accepted = context.action(player, {}, { action: 'accept', questId: 'klimTerminal' });
  assert(accepted.ok && player.npcQuests.klimTerminal === 'active' && player.npcQuests.klimTerminalHacked,
    'Accepting a quest after an early one-time terminal claim lost its completion proof');
}

async function main() {
  try {
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    for (const [role, name] of [['first', 'Искатель'], ['second', 'Следопыт'], ['far', 'Путник'],
      ['supply', 'Складовик'], ['terminal', 'Учёный'], ['channel', 'Разведчик'], ['anchor', 'Сторож']]) {
      const account = accounts[role] = await h.registerAccount(`cache${role}`, Date.now().toString(36));
      account.name = name;
      await h.connectAndJoin(account);
      h.closeSocket(account);
    }
    accounts.sibling = { ...accounts.first, role: 'sibling', characterId: `${accounts.first.characterId}_b`,
      name: 'Исследчик', clientInstanceId: `${accounts.first.clientInstanceId}_b`, socket: null };
    await wait(600);
    await h.connectAndJoin(accounts.sibling);
    h.closeSocket(accounts.sibling);
    await wait(300);
    await h.stopServer();
    const users = read(path.join(h.DATA_DIR, 'users.json'));
    const store = saved();
    for (const role of ['first', 'sibling']) seed(store, users, role, core, primaryPoint);
    seed(store, users, 'second', core, secondPoint);
    seed(store, users, 'far', core, { x: primaryPoint.x + 10, z: primaryPoint.z });
    seed(store, users, 'supply', core, supplyPoint);
    const wasteland = read(path.join(ROOT, 'data', 'locations', 'wasteland.json'));
    const terminalCache = wasteland.containers.find(row => row.id === 'wasteland_cache_3');
    seed(store, users, 'terminal', wasteland, beside(wasteland, terminalCache));
    for (const role of ['channel', 'anchor']) seed(store, users, role, channel.definition, channel.point);
    const copy = clone(core);
    copy.containers.find(row => row.id === supplyCache.id).loot = [
      { id: 'scrap', qty: 2 }, { id: 'medkit', qty: 3 }, { id: 'silver', qty: 10 }
    ];
    const locations = path.join(h.DATA_DIR, 'locations');
    fs.mkdirSync(locations, { recursive: true });
    fs.writeFileSync(path.join(locations, 'coreZone.json'), JSON.stringify(copy));
    store.blackMarket ||= {};
    store.blackMarket.stock ||= {};
    store.blackMarket.stock.medkit = [{ c: 100, qty: 1, t: Date.now(), source: 'exploration_fixture' }];
    fs.writeFileSync(savesFile, JSON.stringify(store));

    await h.startServer();
    for (const role of ['first', 'second', 'far', 'supply', 'terminal', 'channel']) await join(role);
    assert.equal(accounts.first.join.roomId, accounts.second.join.roomId, 'Visitors do not share the same world room');
    const first = cacheOf(accounts.first.join.worldState, authoredCache.id);
    const second = cacheOf(accounts.second.join.worldState, authoredCache.id);
    assert(first && second, `Nearby caches absent: ${JSON.stringify({ first: {
      locationId: accounts.first.join.locationId, x: accounts.first.join.self.x, z: accounts.first.join.self.z },
      second: { locationId: accounts.second.join.locationId, x: accounts.second.join.self.x, z: accounts.second.join.self.z },
      expected: [primaryPoint, secondPoint], containers: accounts.first.join.worldState.containers })}`);
    assert(first.personal && second.personal, 'Exploration containers are not personalized');
    assert(!cacheOf(accounts.far.join.worldState, authoredCache.id), 'A distant player sees a hidden cache');
    assert.equal((await h.socketAck(accounts.far.socket, 'openWorldContainer', { id: first.id })).ok, false,
      'A guessed cache ID bypassed discovery distance');
    const openedA = await h.socketAck(accounts.first.socket, 'openWorldContainer', { id: first.id });
    const openedB = await h.socketAck(accounts.second.socket, 'openWorldContainer', { id: second.id });
    assert(openedA.ok && openedB.ok, JSON.stringify({ openedA, openedB }));
    assert.deepEqual(byId(openedA.container.loot), byId(openedB.container.loot), 'Two characters do not get independent natural cache rewards');
    assert(openedA.container.loot.length > 1, 'The real cache has no partial-withdrawal scenario');
    const firstRow = openedA.container.loot[0];
    const partial = await h.socketAck(accounts.first.socket, 'lootWorldContainer', { id: first.id,
      requested: [{ id: firstRow.id, qty: 1 }] });
    assert(partial.ok && !partial.removed, JSON.stringify(partial));
    const remainder = byId(partial.container.loot);
    assert.equal(remainder[firstRow.id], firstRow.qty - 1);
    assert.deepEqual(byId((await h.socketAck(accounts.second.socket, 'openWorldContainer', { id: second.id })).container.loot),
      byId(openedB.container.loot), 'Another character lost loot when the first took an item');
    const dropped = await h.socketAck(accounts.first.socket, 'dropItem', { itemId: 'scrap', qty: 1, requestId: 'cache_drop_fixture' });
    assert(dropped.ok && dropped.bag?.lootBag, JSON.stringify(dropped));
    const dropId = dropped.bag.id, dropExpiry = dropped.bag.expiresAt;

    const supply = cacheOf(accounts.supply.join.worldState, supplyCache.id);
    assert(supply, 'Supply fixture was not discovered at its real authored coordinates');
    const beforeSupply = saved();
    const openedSupply = await h.socketAck(accounts.supply.socket, 'openWorldContainer', { id: supply.id });
    assert(openedSupply.ok, JSON.stringify(openedSupply));
    assert.equal(byId(openedSupply.container.loot).medkit, 1, 'A private cache minted absent manufactured items');
    assert.equal(byId(openedSupply.container.loot).silver, undefined, 'Cash remained transferable after its reward settlement');
    const supplyStore = saved();
    assert.equal(supplyStore.blackMarket.stock.medkit, undefined, 'Cache reward did not remove its finite stock unit');
    assert(supplyStore.blackMarket.metrics.issued > beforeSupply.blackMarket.metrics.issued, 'Exploration cash reward was not settled');
    const supplyMetrics = { issued: supplyStore.blackMarket.metrics.issued, activities: supplyStore.blackMarket.metrics.activities };
    assert.deepEqual(byId((await h.socketAck(accounts.supply.socket, 'openWorldContainer', { id: supply.id })).container.loot),
      byId(openedSupply.container.loot), 'Reopening redrew a supply cache');
    assert.equal(saved().blackMarket.metrics.issued, supplyMetrics.issued, 'Reopening issued cash twice');

    const channelCache = cacheOf(accounts.channel.join.worldState, channel.cache.id);
    assert(channelCache, `Channel cache not visible: ${JSON.stringify(accounts.channel.join.self)}`);
    assert.equal(accounts.channel.join.roomId, channel.definition.id);
    const channelTake = await h.socketAck(accounts.channel.socket, 'lootWorldContainer', { id: channelCache.id, mode: 'all' });
    assert(channelTake.ok && channelTake.removed, JSON.stringify(channelTake));

    const terminal = cacheOf(accounts.terminal.join.worldState, terminalCache.id);
    assert(terminal?.terminalLocked, 'Locked exploration terminal not discovered');
    assert.equal((await h.socketAck(accounts.terminal.socket, 'openWorldContainer', { id: terminal.id })).ok, false,
      'Opening bypassed a private terminal lock');
    let hacked;
    for (let attempt = 0; attempt < 12; attempt++) {
      hacked = await h.socketAck(accounts.terminal.socket, 'hackTerminal', { id: terminal.id });
      if (hacked.ok && hacked.success) break;
      assert(hacked.ok || hacked.cooldown, JSON.stringify(hacked));
      await wait(Math.max(800, Number(hacked.cooldownUntil || 0) - Date.now() + 80));
    }
    assert(hacked.ok && hacked.success, `Legitimate terminal attempts never succeeded: ${JSON.stringify(hacked)}`);
    assert.equal(hacked.self.npcQuests.klimTerminal, 'available', 'Fixture accidentally accepted the quest before exploration');
    const terminalTake = await h.socketAck(accounts.terminal.socket, 'lootWorldContainer', { id: terminal.id, mode: 'all' });
    assert(terminalTake.ok && terminalTake.removed, JSON.stringify(terminalTake));
    const terminalEntry = assertClaimed(saved(), 'terminal', wasteland.id, terminalCache.id);
    verifyLateTerminalQuest(terminalEntry);
    const issuedAfterOpenings = saved().blackMarket.metrics.issued;
    console.log('PASS character-private rows, hidden discovery, partial withdrawal, finite manufactured stock and early terminal proof');

    await closeAll();
    await h.startServer();
    for (const role of ['first', 'second', 'supply', 'terminal']) await join(role);
    const restored = await h.socketAck(accounts.first.socket, 'openWorldContainer', { id: first.id });
    assert(restored.ok, JSON.stringify(restored));
    assert.deepEqual(byId(restored.container.loot), remainder, 'Restart reset partial private loot');
    assert.deepEqual(byId((await h.socketAck(accounts.second.socket, 'openWorldContainer', { id: second.id })).container.loot),
      byId(openedB.container.loot), 'Restart mixed the two characters\' remaining rewards');
    assert(!cacheOf(accounts.terminal.join.worldState, terminalCache.id), 'A fully claimed terminal reappeared after restart');
    await denyAll('terminal', terminal.id);
    assert.equal(saved().blackMarket.metrics.issued, issuedAfterOpenings, 'Restart or terminal replay issued cache cash again');
    const supplyReopened = await h.socketAck(accounts.supply.socket, 'openWorldContainer', { id: supply.id });
    assert(supplyReopened.ok, JSON.stringify(supplyReopened));
    assert.deepEqual(byId(supplyReopened.container.loot), byId(openedSupply.container.loot), 'Restart redrew manufactured supply');
    const beforeClaim = saved();
    accounts.first.snapshots.length = 0;
    const full = await h.socketAck(accounts.first.socket, 'lootWorldContainer', { id: first.id, mode: 'all' });
    assert(full.ok && full.removed, JSON.stringify(full));
    assertClaimed(saved(), 'first', core.id, authoredCache.id);
    const stateA = await resync('first'), stateB = await resync('second');
    assert(!cacheOf(stateA, authoredCache.id), 'A claimed cache remained in resync');
    assert(cacheOf(stateB, authoredCache.id), 'Private resync hid another character\'s unclaimed cache');
    const bag = stateA.containers.find(row => row.id === dropId);
    assert(bag?.lootBag && bag.expiresAt === dropExpiry, 'Permanent exploration claims removed or retimed an ordinary drop bag');
    assert.deepEqual(byId(bag.loot), { scrap: 1 });
    await denyAll('first', first.id);
    await wait(180);
    assert(accounts.first.snapshots.length > 0, 'No worldContainersSnapshot was delivered after the claim');
    assert(accounts.first.snapshots.every(snapshot => !cacheOf(snapshot, authoredCache.id)),
      'A targeted or room-wide snapshot revived the first character\'s cache');
    assert.equal(saved().blackMarket.metrics.activities, beforeClaim.blackMarket.metrics.activities,
      'Claim/replay generated another activity reward');
    h.closeSocket(accounts.first);
    await wait(600);
    await join('sibling');
    assert.equal(accounts.sibling.login, accounts.first.login);
    assert.notEqual(accounts.sibling.characterId, accounts.first.characterId);
    const siblingCache = cacheOf(accounts.sibling.join.worldState, authoredCache.id);
    assert(siblingCache, 'A second character on the SAME account inherited the first character\'s permanent claim');
    const siblingTake = await h.socketAck(accounts.sibling.socket, 'lootWorldContainer', { id: siblingCache.id, mode: 'all' });
    assert(siblingTake.ok && siblingTake.removed, JSON.stringify(siblingTake));
    assertClaimed(saved(), 'sibling', core.id, authoredCache.id);
    assertClaimed(saved(), 'first', core.id, authoredCache.id);
    await join('anchor');
    assert.equal(accounts.anchor.join.roomId, channel.definition.id, 'A new visitor did not occupy the vacated first channel');
    await join('channel');
    assert.equal(accounts.channel.join.roomId, `${channel.definition.id}#ch2`, 'Full first channel did not select channel two');
    assert(!cacheOf(accounts.channel.join.worldState, channel.cache.id), 'A channel change renewed a character\'s exploration claim');
    await denyAll('channel', `ctr_${accounts.channel.join.roomId.replace(/[^a-zA-Z0-9_-]/g, '_')}_${channel.cache.id}`);
    assertClaimed(saved(), 'channel', channel.definition.id, channel.cache.id);
    console.log('PASS restart preserves partial loot, full claims vanish permanently, same-account characters remain independent, channels cannot renew rewards');

    await closeAll();
    await h.startServer();
    await join('first');
    assert(!cacheOf(accounts.first.join.worldState, authoredCache.id), 'Room reconstruction after a second restart revived the cache');
    await denyAll('first', first.id);
    const reopenedMarket = saved();
    assert.equal(reopenedMarket.blackMarket.stock.medkit, undefined, 'Restart replenished exhausted manufactured reward stock');
    assertClaimed(reopenedMarket, 'first', core.id, authoredCache.id);
    console.log('Exploration caches network OK: /health + real Socket.IO, hidden character-local discovery, partial/restart conservation, permanent endpoint rejection, same-account independence, channel identity, finite warehouse, terminal quest proof and unchanged ordinary bags.');
  } finally {
    Object.values(accounts).forEach(h.closeSocket);
    await wait(100);
    await h.stopServer();
    h.cleanupSync();
  }
}

main().catch(error => { console.error(error.stack); console.error(h.serverLogs().slice(-4000)); process.exitCode = 1; });
