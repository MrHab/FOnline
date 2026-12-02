#!/usr/bin/env node
'use strict';

// Authored requests describe rewards, not an inexhaustible shared room stock.
// Check production loot switches, permanent personal discoveries, confirmed
// PvE cycles, nominal reward value and parity with the territory generator.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { execFileSync } = require('node:child_process');
const { createRequire } = require('node:module');
const explorationCaches = require('../src/server/exploration-caches');
const pveActivity = require('../src/server/pve-container-activity');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');

const root = path.resolve(__dirname, '..');
const readJson = relative => JSON.parse(fs.readFileSync(path.join(root, relative), 'utf8'));
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const items = new Map(readTieredCatalogs(path.join(root, 'data')).itemCatalog.items.map(row => [row.id, row]));
const economy = readJson('data/kromka/economy.json');
const territory = readJson('data/kromka/territory.json');
const lootTables = readJson('data/loot-tables.json');

function functionSource(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, `server.js has no function ${name}`);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}

// --- выключатели экономики: поведение, а не текст -------------------------------------
{
  const rules = /const ECONOMY_RULES = Object\.freeze\(\{[\s\S]*?\}\);/.exec(source);
  assert(rules, 'server.js must declare ECONOMY_RULES');
  let respawned = 0;
  const context = vm.createContext({
    Object, Array, Number, String, Math, Map, Set,
    SERVER_ITEM_IDS: new Set(items.keys()),
    SERVER_CONTAINER_LOOT_TABLES: lootTables.containers,
    SERVER_ENEMY_LOOT_TABLES: lootTables.enemies,
    serverBaseItemId: id => String(id || ''),
    clamp: (value, min, max) => Math.min(max, Math.max(min, value)),
    addLootStack: (loot, id, qty) => { if (qty > 0) loot.push({ id, qty }); return loot; },
    currentGameDayIndex: () => 7,
    spawnRoomWorldContainers: () => { respawned += 1; },
    refreshRoomWorldState: () => {},
    emitWorldContainersSnapshot: () => {}
  });
  vm.runInContext(rules[0].replace('const ECONOMY_RULES', 'var ECONOMY_RULES'), context);
  for (const name of [
    'rollIntRange', 'normalizeContainerLootTier', 'normalizeEnemyLootTier', 'rollServerLootTable',
    'rollContainerLootTable', 'rollEnemyStartingInventoryServer', 'rollWorldContainerLootServer',
    'restockRoomWorldContainersIfNeeded'
  ]) vm.runInContext(functionSource(name), context);
  const room = { rng: () => 0, worldReady: true, containersRestockDay: 1, sockets: new Set() };
  const plain = value => JSON.parse(JSON.stringify(value));

  // Бросок 0 проходит любой шанс таблицы: включённая таблица обязательно что-то дала бы.
  for (const tier of Object.keys(lootTables.containers)) {
    assert.deepEqual(plain(context.rollWorldContainerLootServer(room, { tier })), [],
      `a ${tier} container without an authored list must stay empty: random tables are off`);
  }
  for (const lootTier of Object.keys(lootTables.enemies)) {
    assert.deepEqual(plain(context.rollEnemyStartingInventoryServer(room, { lootTier, startingCaps: 5 })), [],
      `a ${lootTier} enemy must not start with a rolled inventory`);
  }
  const authored = [{ id: 'ore', qty: 4 }, { id: 'medicine', qty: 2 }];
  assert.deepEqual(plain(context.rollWorldContainerLootServer(room, { tier: 'rare', loot: authored })), authored,
    'a container yields exactly its authored list');
  assert.deepEqual(plain(context.rollWorldContainerLootServer(room, { tier: 'rare', loot: authored, lootTable: true })), authored,
    'the tier table is not rolled on top of the authored reward either');
  assert.deepEqual(plain(context.rollWorldContainerLootServer(room, {
    loot: [{ id: 'wood', qty: 0 }, { id: 'scrap', qty: 4 }, { id: 'water', qty: 1 },
      { id: 'ammoParts', qty: 1 }, { id: 'noSuchItem', qty: 3 }, { id: 'ore', qty: 2.9 }]
  })), [{ id: 'ore', qty: 2 }], 'unknown items and empty stacks never reach a container');
  assert.equal(context.restockRoomWorldContainersIfNeeded(room), false, 'a new game day does not refill containers');
  assert.equal(respawned, 0, 'calendar restock cannot renew personal claims or bypass PvE completion');
}

// --- авторские контейнеры ---------------------------------------------------------------
const locationsDir = path.join(root, 'data', 'locations');
const containers = [];
for (const file of fs.readdirSync(locationsDir).filter(name => name.endsWith('.json')).sort()) {
  const location = JSON.parse(fs.readFileSync(path.join(locationsDir, file), 'utf8'));
  for (const row of Array.isArray(location.containers) ? location.containers : []) {
    containers.push({ location, row, key: `${location.id}/${row.id}`, loot: Array.isArray(row.loot) ? row.loot : [] });
  }
}
// Sector discoveries use the same explicit contract as named locations.
const zonesDir = path.join(root, 'data', 'zones', 'authored');
for (const file of fs.readdirSync(zonesDir).filter(name => name.endsWith('.json')).sort()) {
  const zone = JSON.parse(fs.readFileSync(path.join(zonesDir, file), 'utf8'));
  for (const row of zone.containers || []) {
    containers.push({ location: zone, row, key: `${zone.id}/${row.id}`, loot: row.loot || [] });
  }
}
assert(containers.length > 0, 'the world has authored containers');

assert.deepEqual(readJson('data/locations/tutorialCaravanYard.json').containers, [],
  'Gleb issues the training kit directly, with no tutorial container exception');
// These authored requests contain materials, consumables and marks; gear
// fulfillment is owned by the reward warehouse and is checked separately.
const ALLOWED_CATEGORIES = new Set(['materials', 'aid', 'misc', 'ammo', 'currency']);
// Семейные компоненты стабилизации дают только лаборатории Сердцевины и Хранитель.
const familyComponents = new Set(territory.labs.map(lab => (lab.rewardComponents || [])[0]).filter(Boolean));
const labLocations = new Set([...territory.labs.map(lab => lab.id), ...territory.centralLab.levels.map(level => level.id)]);
assert.equal(familyComponents.size, territory.labs.length, 'every laboratory names its family component');

const value = entry => entry.loot.reduce((sum, row) => sum + items.get(row.id).basePrice * row.qty, 0);
const protectedBy = row => (row.locked ? 1 : 0) + (row.terminalLocked ? 1 : 0);

for (const entry of containers) {
  assert(['explorationCache', 'pveReward'].includes(entry.row.kind), `${entry.key}: uncategorized free loot`);
  if (entry.row.kind === 'explorationCache') {
    assert.equal(entry.row.hidden, true, `${entry.key}: discoveries must be hidden`);
    assert.equal(entry.row.discoveryRadius, 2.6, `${entry.key}: explicit discovery radius`);
  } else {
    assert(entry.row.bossLoot || entry.row.rewardGate === 'locationClear', `${entry.key}: PvE reward requires a completion gate`);
  }
  assert(entry.loot.length > 0,
    `${entry.key}: an authored container without a loot list is always empty — author its loot or remove it`);
  const seen = new Set();
  for (const row of entry.loot) {
    const item = items.get(row.id);
    assert(item, `${entry.key}: unknown item ${row.id}`);
    assert(!seen.has(row.id), `${entry.key}: ${row.id} is listed twice`);
    seen.add(row.id);
    assert(Number.isInteger(row.qty) && row.qty > 0 && row.qty <= item.stackLimit, `${entry.key}: bad quantity of ${row.id}: ${row.qty}`);
    assert(ALLOWED_CATEGORIES.has(item.category),
      `${entry.key}: ${row.id} is ${item.category} — this author request only supports materials, consumables and marks`);
    if (familyComponents.has(row.id)) {
      assert(labLocations.has(entry.location.id), `${entry.key}: the family component ${row.id} belongs to the laboratories`);
    }
    if (row.id === 'silver') {
      assert(protectedBy(entry.row) > 0 && entry.location.pvpMode !== 'peaceful',
        `${entry.key}: marks wait behind a lock in a dangerous zone, not in an open box of a safe town`);
    }
  }
}

// --- durable personal claims and actual authored PvE objective cycles ------------------
{
  const cache = containers.find(entry => entry.row.kind === 'explorationCache' && entry.loot[0].qty > 1);
  assert(cache, 'a partial-withdrawal fixture exists');
  const identity = { ownerId: 'character:container-check-a', locationId: cache.location.id, defId: cache.row.id };
  const now = 1791890000000;
  let journal = explorationCaches.normalizeState();
  const opened = explorationCaches.stageOpen(journal, { ...identity, loot: cache.loot, now });
  assert.equal(opened.created, true);
  const partial = explorationCaches.stageTake(opened.state,
    { ...identity, rows: [{ id: cache.loot[0].id, qty: 1 }], now: now + 1 });
  assert.equal(partial.ok, true);
  assert.equal(partial.claimed, false);
  journal = explorationCaches.normalizeState(JSON.parse(JSON.stringify(partial.state)));
  const reopened = explorationCaches.stageOpen(journal, { ...identity, roomId: 'another-channel', loot: cache.loot, now: now + 2 });
  assert.equal(reopened.created, false, `${cache.key}: restart/channel change must not redraw a partial cache`);
  assert.deepEqual(reopened.entry.loot, partial.entry.loot);
  const other = explorationCaches.stageOpen(journal, { ...identity, ownerId: 'character:container-check-b', loot: cache.loot, now: now + 2 });
  assert.equal(other.created, true, 'another character has a separate discovery');
  const completed = explorationCaches.stageTake(other.state, { ...identity, rows: partial.entry.loot, now: now + 3 });
  assert.equal(completed.claimed, true);
  journal = explorationCaches.normalizeState(JSON.parse(JSON.stringify(completed.state)));
  const renewed = explorationCaches.stageOpen(journal, { ...identity, loot: cache.loot, now: now + 300000 });
  assert.equal(renewed.created, false, 'a personal claim remains permanent beyond room/day/PvE reset');
  assert.deepEqual(renewed.entry.loot, []);

  const adapters = vm.createContext({ Math, Number, String, Array, Object });
  for (const name of ['locationDefinitionObjectTags', 'locationDefinitionObjectEntity',
    'locationDefinitionObjectModel', 'locationDefinitionObjectIsNpc'])
    vm.runInContext(functionSource(name), adapters);
  for (const location of new Map(containers.filter(entry => entry.row.rewardGate === 'locationClear')
    .map(entry => [entry.location.id, entry.location])).values()) {
    const requiredIds = (location.objects || []).filter(row => adapters.locationDefinitionObjectIsNpc(row)
      && adapters.locationDefinitionObjectEntity(row).hostileToPlayer === true).map(row => row.id);
    const options = { sourceId: location.pveActivity.id, locationId: location.id,
      requiredIds, resetMs: location.pveActivity.resetMs, now };
    assert(requiredIds.length > 0, `${location.id}: no actual spawnable hostile objective`);
    let cycle = pveActivity.stageEnsure(pveActivity.normalizeState(), options);
    assert.equal(cycle.newCycle, true);
    assert.equal(pveActivity.canClaim(cycle.activity), false, 'arrival does not unlock rewards');
    for (let i = 0; i < requiredIds.length; i++) {
      cycle = pveActivity.stageDefeat(cycle.state, { sourceId: options.sourceId, npcId: requiredIds[i],
        participantIds: [identity.ownerId], now: now + i + 1 });
      assert.equal(pveActivity.canClaim(cycle.activity), i === requiredIds.length - 1,
        `${location.id}: only confirmed defeat of every required guard unlocks the reward`);
    }
    const saved = pveActivity.normalizeState(JSON.parse(JSON.stringify(cycle.state)));
    assert.equal(pveActivity.stageEnsure(saved, { ...options, now: cycle.activity.resetAt - 1 }).newCycle, false);
    const next = pveActivity.stageEnsure(saved, { ...options, now: cycle.activity.resetAt });
    assert.equal(next.newCycle, true);
    assert.notEqual(next.activity.eventId, cycle.activity.eventId);
    assert.equal(pveActivity.canClaim(next.activity), false, 'a fresh five-minute cycle needs a new clearance');
  }
}

// --- лестница ценности ------------------------------------------------------------------
// Keep the authored Core lock-value ladder. A laboratory's family component
// and a finite, individually authored discovery are not interchangeable prices.
const richness = mode => Number(economy.zones.lootMultiplier[mode] ?? 1);
const caches = containers.filter(entry => entry.row.kind === 'explorationCache');
const coreCaches = caches.filter(entry => entry.location.id === 'coreZone');
assert.equal(coreCaches.length, 14, 'all authored Core discoveries participate in the protection ladder');
const span = rows => ({ min: Math.min(...rows.map(value)), max: Math.max(...rows.map(value)) });
for (const zone of new Set(coreCaches.map(entry => entry.location.pvpMode))) {
  const inZone = coreCaches.filter(entry => entry.location.pvpMode === zone);
  const open = inZone.filter(entry => protectedBy(entry.row) === 0);
  const single = inZone.filter(entry => protectedBy(entry.row) === 1);
  const double = inZone.filter(entry => protectedBy(entry.row) === 2);
  assert(open.length > 0, `${zone}: the zone keeps an open cache to compare with`);
  if (single.length) {
    assert(span(single).min > span(open).max,
      `${zone}: a lock or a terminal must pay — ${span(single).min} against an open ${span(open).max}`);
  }
  if (double.length) {
    assert(span(double).min > span([...open, ...single]).max,
      `${zone}: a lock with a terminal must pay the most — ${span(double).min} against ${span([...open, ...single]).max}`);
  }
}

// Compare like-for-like sector requests through the actual generator: identical
// ingredients, rolls and tier, changing only risk and protection. Real authored
// sectors have different ingredients/tiers, so their min/max ranges may overlap.
const modes = ['pve', 'pvp', 'pvpFullDrop', 'pvpBlack'].sort((a, b) => richness(a) - richness(b));
assert.equal(new Set(caches.map(entry => entry.location.pvpMode)).size, 4,
  'personal discoveries remain available in blue, yellow, red and black zones');
{
  const builderFile = path.join(root, 'src/server/zone-builder.js');
  const builder = vm.createContext({ require: createRequire(builderFile), module: { exports: {} } });
  vm.runInContext(fs.readFileSync(builderFile, 'utf8'), builder);
  const rng = locked => ({ chance: () => locked, int: () => 2,
    shuffle: list => ['ore', 'chemicals', 'electronics', ...list.filter(id => !['ore', 'chemicals', 'electronics'].includes(id))] });
  for (let tier = 1; tier <= 5; tier++) {
    let previousOpen = 0, previousLocked = 0;
    for (const mode of modes) {
      const generate = locked => builder.containerRow(rng(locked), { mode, difficulty: tier }, 'value-fixture', { tx: 80, tz: 80 });
      const open = generate(false);
      const openValue = value({ loot: open.loot });
      assert.equal(open.locked, false);
      assert(openValue > previousOpen, `T${tier}/${mode}: equal generated requests must grow with risk`);
      previousOpen = openValue;
      if (mode === 'pve') continue; // Blue discovery generation has no locks.
      const locked = generate(true);
      const lockedValue = value({ loot: locked.loot });
      assert.equal(locked.locked, true);
      assert(lockedValue > openValue, `T${tier}/${mode}: a generated lock must pay`);
      assert(lockedValue > previousLocked, `T${tier}/${mode}: equal locked requests must grow with risk`);
      previousLocked = lockedValue;
    }
  }

  // Weighting may draw ore or wood twice. Merge after drawing, retaining every
  // quantity and the exact chance/shuffle/int calls of the original contract.
  const weightedPool = ['ore', 'chemicals', 'electronics', 'medicine', 'wood', 'weaponParts', 'ore', 'wood'];
  const generationScale = { pve: 1, pvp: 1.3, pvpFullDrop: 2.2, pvpBlack: 2.6 };
  const plain = value => JSON.parse(JSON.stringify(value));
  for (const duplicateId of ['ore', 'wood']) for (let tier = 1; tier <= 5; tier++) {
    let previousOpen = 0, previousLocked = 0;
    for (const mode of modes) {
      const danger = mode === 'pvpFullDrop' || mode === 'pvpBlack';
      const generate = locked => {
        const calls = [], otherId = duplicateId === 'ore' ? 'wood' : 'ore';
        const prefix = [duplicateId, duplicateId, otherId];
        const rng = {
          chance: probability => { calls.push(['chance', probability]); return locked; },
          int: (min, max) => { calls.push(['int', min, max]); return 2; },
          shuffle: list => {
            calls.push(['shuffle', plain(list)]);
            const rest = [...list];
            for (const id of prefix) {
              const index = rest.indexOf(id);
              assert(index >= 0, `weighted duplicate fixture lost ${id}`);
              rest.splice(index, 1);
            }
            return [...prefix, ...rest];
          }
        };
        const row = builder.containerRow(rng, { mode, difficulty: tier }, 'duplicate-fixture', { tx: 80, tz: 80 });
        const count = locked ? 3 : 2;
        const expectedCalls = [
          ...(danger || mode === 'pvp' ? [['chance', danger ? .7 : .35]] : []),
          ['shuffle', weightedPool], ...Array.from({ length: count }, () => ['int', 0, 3]),
          ...(locked && danger ? [['int', 0, 8]] : [])
        ];
        assert.deepEqual(calls, expectedCalls, `${mode}: aggregation changed weighted RNG calls`);
        const quantity = Math.max(1, Math.round(4 * generationScale[mode] * (locked ? 1.5 : 1)));
        const expected = [{ id: duplicateId, qty: quantity * 2 },
          ...(locked ? [{ id: otherId, qty: quantity }] : [])].sort((a, b) => a.id.localeCompare(b.id));
        if (locked && danger) expected.push({ id: 'silver', qty: 10 * tier });
        assert.deepEqual(plain(row.loot), expected, `${mode}: duplicate aggregation lost a drawn quantity`);
        assert.equal(new Set(row.loot.map(item => item.id)).size, row.loot.length);
        return value({ loot: row.loot });
      };
      const open = generate(false);
      assert(open > previousOpen, `${duplicateId}/T${tier}/${mode}: duplicate draw risk value must grow`);
      previousOpen = open;
      if (mode === 'pve') continue;
      const locked = generate(true);
      assert(locked > open && locked > previousLocked,
        `${duplicateId}/T${tier}/${mode}: duplicate draw protection/risk value must grow`);
      previousLocked = locked;
    }
  }
}

// --- генератор Сердцевины и данные говорят одно и то же ---------------------------------
// Перезапуск генератора стирает геометрию, которую дописал экспортёр Unity, поэтому
// строки правят и в нём, и в JSON; здесь видно, что они не разошлись.
{
  const out = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-territory-'));
  try {
    execFileSync(process.execPath, [path.join(root, 'tools', 'build-kromka-territory-locations.js'), `--out=${out}`], { stdio: 'pipe' });
    const generated = fs.readdirSync(out).filter(name => name.endsWith('.json'));
    assert(generated.length > 0, 'the territory generator writes its locations');
    for (const file of generated) {
      const fresh = JSON.parse(fs.readFileSync(path.join(out, file), 'utf8'));
      const committed = JSON.parse(fs.readFileSync(path.join(locationsDir, file), 'utf8'));
      assert.deepEqual(committed.containers || [], fresh.containers || [],
        `${file}: containers differ from tools/build-kromka-territory-locations.js — change both`);
    }
  } finally {
    const resolved = path.resolve(out);
    if (resolved.startsWith(path.resolve(os.tmpdir()) + path.sep) && path.basename(resolved).startsWith('kromka-territory-')) {
      fs.rmSync(resolved, { recursive: true, force: true });
    }
  }
}

const discoveryValue = caches.reduce((sum, entry) => sum + value(entry), 0);
const rewards = containers.filter(entry => entry.row.kind === 'pveReward');
const rewardValue = rewards.reduce((sum, entry) => sum + value(entry), 0);
console.log(`World containers OK: ${caches.length} hidden personal discoveries and ${rewards.length} gated PvE rewards; `
  + `partial/permanent character claims and authored guard cycles survive restart; `
  + `nominal requested value ${Math.round(discoveryValue)} per character's one-time discoveries and ${Math.round(rewardValue)} per authored PvE reward set, `
  + `comparable generated value rises ${modes.join(' < ')} and with protection; `
  + 'random tables/daily refill stay off, no tutorial exception, the Core generator matches the data. Warehouse fulfillment is verified separately.');
