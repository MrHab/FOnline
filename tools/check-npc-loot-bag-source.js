#!/usr/bin/env node
'use strict';

// Exercise the actual source-to-bag adapters with the real world simulation
// and joint temporary writer. No NPC pickup or invented wallet reconciliation.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const lootBags = require('../src/server/loot-bags');
const monetaryLedger = require('../src/server/monetary-ledger');
const culinary = require('../src/server/culinary');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const catalogs = readTieredCatalogs(path.join(root, 'data'));
const modifications = JSON.parse(fs.readFileSync(path.join(root,
  'data/generated/kromka/weapon-modifications.json'), 'utf8'));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing production helper ${name}`);
  return source.slice(start, end + 2);
}
const amount = rows => rows.filter(row => row.id === 'silver').reduce((total, row) => total + row.qty, 0);
const counter = (saves, name, field) => saves.monetaryLedger.sources[name]?.totals[field] || 0;

function harness({ marks = 0, records = true } = {}) {
  const r = createRuntime(), c = r.context, room = r.room, now = Date.now();
  Object.assign(c, { lootBags: { ...lootBags }, crypto, culinary, npcItemProvenance,
    KROMKA_CULINARY_CATALOG: catalogs.culinaryConfig,
    KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row])) },
    KROMKA_ARTIFACT_INDEXES: { byItem: {} },
    SERVER_WEAPONS: { rifle: { id: 'rifle', ammoType: 'ammo556', magSize: 5, dmg: [28, 40], range: 24 } },
    SERVER_PHYSICAL_WEAPON_MODS: createWeaponModifications(modifications, catalogs.itemCatalog.items),
    SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(modifications.modifications.map(row => [row.id, row])),
    SERVER_GROUND_ITEM_TTL_MS: 30 * 60 * 1000,
    serverNpcEquipmentSnapshot: equipment => clone(equipment || {}),
    worldToTile: (x, z) => ({ tx: Math.round(x), tz: Math.round(z) }),
    roomTileDims: () => ({ w: 30, h: 30 }), isRoomWalkableWorld: () => true,
    securityDifficultyInfo: () => ({ difficulty: 1, id: 'veryEasy', label: 'Легко', required: 0 }),
    currentGameDayIndex: () => 1, scheduleServerGroundDropPersist: () => {},
    refreshRoomWorldState: () => {}, emitWorldContainersSnapshot: () => {}, serverMarkBlackMarketDirty: () => {} });
  c.SERVER_ITEM_IDS.add('rifle');
  c.SERVER_ITEM_IDS.add('ammo556');
  for (const name of ['serverNpcItemProofSnapshot', 'serverBaseItemId', 'serverRuntimeItemKey', 'serverNewWeaponRuntimeId',
    'serverWeaponModRefundMap', 'sanitizeServerWeaponModifications', 'serverApplyWeaponModificationEffects',
    'sanitizeServerWeaponRuntimeRecord', 'serverIsBlackMarketActor', 'serverNpcHoldsTraderBalance',
    'serverCheckSettledNpcCurrency', 'worldZoneActorSnapshotsFromRoom',
    'serverSyncNpcOwningWorldActors', 'serverSyncNpcMonetaryBurnProof',
    'serverAttachLootBags', 'serverDecorateLootBag', 'serverPlaceLootBag',
    'serverFinishNpcBagSource', 'serverDropNpcLootBag', 'serverRecordItemFlow',
    'serverRecordPhysicalItemDestruction', 'serverRemoveLootBag',
    'serverGroundDropStore', 'serverLootBagStore', 'sanitizeServerGroundDropRecord',
    'cleanupGroundItems', 'serverSyncRoomGroundDrops', 'serverRestoreRoomGroundDrops']) {
    vm.runInContext(production(name), c);
  }
  Object.assign(room, { locationId: 'randomAshGrove', worldZoneId: 'bag_source_zone',
    containers: new Map(), lootBags: new Map(), groundItems: new Map(), rng: () => .25 });
  const rows = [{ id: 'water', qty: 1 }, ...(records ? [{ id: 'rifle', qty: 2 }] : []),
    ...(marks ? [{ id: 'silver', qty: marks }] : [])];
  const zone = r.sim.upsertWorldZone({ id: room.worldZoneId, kind: 'battle',
    roomId: room.id, locationId: room.locationId, x: 10, y: 10, expiresHour: 1000,
    details: { partyEncounter: true, actors: [{ id: 'bag_source_actor', side: 'defender', faction: 'uprava',
      role: 'guard', hp: 40, maxHp: 40, inventoryVersion: 3, inventory: clone(rows), loot: [] }] } });
  const canonical = zone.details.actors[0], enemy = r.actor;
  Object.assign(enemy, { worldBattleActorId: canonical.id, worldZoneId: zone.id,
    monetaryWalletEpoch: canonical.monetaryWalletEpoch, worldBattleSide: canonical.side,
    dead: true, hp: 0, maxHp: 40, role: 'guard', faction: 'uprava', name: 'Дозорный',
    x: 0, z: 0, inventoryVersion: 3, inventory: clone(rows), loot: clone(rows),
    corpseLootPrepared: true, rewardMarketSettled: marks === 0 });
  const weaponRecords = records ? [1, 2].map(index => clone(c.sanitizeServerWeaponRuntimeRecord({
    id: `ui_rifle_a${index}_b${index}`, baseId: 'rifle', loaded: index + 1,
    condition: 43.35 + index, weaponMods: { scope: 'scope_reflex', barrel: 'barrel_suppressor' }, createdAt: now - 1000
  }))) : [];
  if (records) {
    enemy.itemRuntimeRecords = { rifle: clone(weaponRecords) };
    // The legacy singular market pointer aliases one record already owned by
    // the body. It must not append a duplicate instance to the new bag.
    enemy.blackMarketLoot = { itemId: 'rifle', condition: weaponRecords[0].condition,
      record: clone(weaponRecords[0]) };
  }
  c.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), now);
  r.sim.withDeferredPersistence(() => r.sim.save(true));
  c.persistSaves();
  r.writes.length = 0;
  return { ...r, c, now, enemy, canonical, weaponRecords };
}

function assertLateCorpseAndStaleReplay() {
  for (const ownership of ['active', 'resolved', 'party']) for (const marks of [0, 7]) {
    const r = harness({ marks });
    try {
      const zone = r.world.worldZones.find(row => row.id === r.room.worldZoneId);
      if (ownership === 'resolved') zone.status = 'resolved';
      else if (ownership === 'party') {
        r.world.parties.late = { id: 'late', kind: 'raid', members: 1, actorRosterVersion: 1,
          actorSnapshots: clone(zone.details.actors) };
        r.world.worldZones = r.world.worldZones.filter(row => row !== zone);
      }
      const bag = r.c.serverDropNpcLootBag(r.room, r.enemy, r.now);
      assert(bag, `${ownership} owner refused its real late death`);
      assert.equal(amount(bag.loot), marks);
      const savedWorld = r.read('world');
      const actor = ownership !== 'party'
        ? savedWorld.worldZones.find(row => row.id === zone.id).details.actors[0]
        : savedWorld.parties.late.actorSnapshots[0];
      assert.equal(actor.dead, true);
      assert.equal(actor.lootBagId, bag.id);
      assert.deepEqual(actor.inventory, []);
      assert.equal(counter(r.read('saves'), 'npc-loot-bag-transfer', 'transferred'), marks);
      assert.deepEqual(clone(bag.itemRuntimeRecords.rifle), r.weaponRecords);

      // A stale corpse must not recreate a bag after players consumed it.
      r.c.serverRemoveLootBag(r.room, bag);
      delete r.enemy.lootBagId;
      r.enemy.inventory = [{ id: 'water', qty: 1 }];
      r.enemy.loot = clone(r.enemy.inventory);
      r.enemy.looted = false;
      const before = clone(r.world);
      assert.equal(r.c.serverDropNpcLootBag(r.room, r.enemy, r.now + 1), null);
      assert.equal(r.room.lootBags.size, 0, 'Consumed bag was recreated from a stale corpse');
      assert.deepEqual(clone(r.world), before, 'Stale corpse repopulated the saved source');
    } finally { r.cleanup(); }
  }
  const r = harness({ marks: 7, records: false });
  try {
    r.world.worldZones.find(row => row.id === r.room.worldZoneId).status = 'resolved';
    r.enemy.inventory = r.enemy.inventory.filter(row => row.id !== 'silver');
    r.enemy.loot = r.enemy.loot.filter(row => row.id !== 'silver');
    r.enemy.monetaryBurnProof = { id: 'late_reward_conversion', silver: 7,
      reason: 'reward_conversion', walletEpoch: r.enemy.monetaryWalletEpoch };
    const before = r.world.monetaryMetrics.burned;
    const bag = r.c.serverDropNpcLootBag(r.room, r.enemy, r.now);
    assert(bag);
    assert.equal(amount(bag.loot), 0);
    assert.equal(r.world.monetaryMetrics.burned - before, 7);
    assert.equal(r.sim.monetaryBurnReceipt(r.enemy.monetaryBurnProof.id).silver, 7);
    assert.equal(counter(r.read('saves'), 'npc-loot-bag-transfer', 'transferred'), 0);
  } finally { r.cleanup(); }
}

if (process.argv.includes('--late-corpse')) {
  assertLateCorpseAndStaleReplay();
  console.log('NPC late corpse source OK: resolved and party owners, exact legacy purse/proof, joint bag transfer, consumed bag stale replay refused.');
  process.exit(0);
}

for (const marks of [0, 7]) {
  const r = harness({ marks });
  try {
    const { c, room, enemy, now, weaponRecords } = r;
    assert.equal(r.canonical.dead, false, 'Fixture must start with a live owning actor');
    assert.equal(enemy.dead, true);
    const heads = clone(r.world.monetaryMetrics), commits = r.store.metrics().commits;
    const bag = c.serverDropNpcLootBag(room, enemy, now);
    assert(bag, 'Canonical live actor prevented a legitimate death-to-bag transfer');
    assert.equal(r.store.metrics().commits, commits + 1, 'Source and bag were not committed together');
    assert.deepEqual(r.writes.map(row => row.component), ['journal', 'world', 'saves']);
    assert.equal(bag.sourceType, 'npc');
    assert.equal(bag.sourceId, enemy.id);
    assert.equal(bag.rewardMarketSettled, marks === 0);
    assert.equal(amount(bag.loot), marks);
    assert.deepEqual(clone(bag.itemRuntimeRecords.rifle), weaponRecords);
    assert.equal(bag.itemRuntimeRecords.rifle.length, 2, 'Market record alias duplicated a weapon');
    assert.equal(bag.blackMarketLoot, null);
    assert.deepEqual(clone(enemy.inventory), []);
    assert.deepEqual(clone(enemy.loot), []);
    assert.deepEqual(clone(enemy.itemRuntimeRecords), {});
    const savedWorld = r.read('world'), savedSaves = r.read('saves');
    const savedActor = savedWorld.worldZones.find(zone => zone.id === room.worldZoneId).details.actors[0];
    assert.equal(savedActor.dead, true);
    assert.equal(savedActor.lootBagId, bag.id);
    assert.equal(savedActor.corpseLootPrepared, true);
    assert.equal(savedActor.looted, true);
    assert.deepEqual(savedActor.inventory, []);
    assert.deepEqual(savedActor.loot, []);
    assert.deepEqual(savedWorld.monetaryMetrics, heads, 'Bag relocation minted or burned canonical currency');
    assert.equal(counter(savedSaves, 'npc-loot-bag-transfer', 'transferred'), marks);
    assert.deepEqual(savedSaves.lootBags[room.id][0].itemRuntimeRecords.rifle, weaponRecords);
    const savedRows = clone(savedSaves.lootBags[room.id]);
    r.writes.length = 0;
    assert.equal(c.serverDropNpcLootBag(room, enemy, now + 1), null);
    assert.equal(r.writes.length, 0, 'Live bag replay requested another commit');
    assert.equal(room.lootBags.size, 1);
    assert.equal(counter(c.savesDb, 'npc-loot-bag-transfer', 'transferred'), marks);

    // A real cold world loader retains the owning tombstone. Restore the saved
    // runtime actor and actual bag adapters, then repeat the same death hook.
    c.serverWorldPersistenceReady = false;
    c.serverMonetaryReady = false;
    const restored = createWastelandSimulation({ stateFile: r.files.world,
      getGlobalMap: () => ({ nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } }),
      sharedRewardMarket: true, worldSimulationConfig: {},
      getLiveMonetaryActors: () => c.serverLiveMonetaryActors(),
      persistSnapshot: snapshot => c.serverPersistWorldSnapshot(snapshot) });
    c.WASTELAND_SIM = restored;
    c.serverWorldPersistenceReady = true;
    c.serverMonetaryReady = true;
    const reloadedActor = restored.state().worldZones.find(zone => zone.id === room.worldZoneId).details.actors[0];
    const runtimeActor = { ...clone(reloadedActor), id: enemy.id,
      worldBattleActorId: reloadedActor.id, worldZoneId: room.worldZoneId };
    room.enemies.set(enemy.id, runtimeActor);
    Object.assign(c.savesDb, savedSaves);
    room.lootBags.clear(); room.containers.clear();
    assert.equal(c.serverRestoreRoomGroundDrops(room), 1);
    assert.deepEqual(clone([...room.lootBags.values()].map(lootBags.persistedLootBag)), savedRows);
    r.writes.length = 0;
    assert.equal(c.serverDropNpcLootBag(room, runtimeActor, now + 2), null);
    assert.equal(room.lootBags.size, 1, 'Cold death replay produced a second bag');
    assert.equal(r.writes.length, 0);
    assert.equal(counter(c.savesDb, 'npc-loot-bag-transfer', 'transferred'), marks);
  } finally { r.cleanup(); }
}

// The canonical actor is still alive with seven marks while the actual death
// reward has already consumed its wallet. Drop must synchronize the trusted
// proof before it finalizes a zero-money bag; the bag adds no second burn.
{
  const r = harness({ marks: 7 });
  try {
    const { c, room, enemy, now } = r;
    const heads = clone(r.world.monetaryMetrics);
    enemy.inventory = enemy.inventory.filter(row => row.id !== 'silver');
    enemy.loot = enemy.loot.filter(row => row.id !== 'silver');
    enemy.rewardMarketSettled = true;
    enemy.monetaryBurnProof = { id: 'source_bag_reward_conversion', silver: 7,
      reason: 'reward_conversion', walletEpoch: enemy.monetaryWalletEpoch };
    const bag = c.serverDropNpcLootBag(room, enemy, now);
    assert(bag, 'Pending canonical death prevented the zero-money reward bag');
    assert.equal(amount(bag.loot), 0);
    assert.equal(bag.rewardMarketSettled, true);
    assert.deepEqual(clone(r.sim.monetaryBurnReceipt(enemy.monetaryBurnProof.id)), {
      actorId: enemy.worldBattleActorId, walletEpoch: enemy.monetaryWalletEpoch,
      silver: 7, reason: 'reward_conversion' });
    assert.equal(r.world.monetaryMetrics.burned, heads.burned + 7);
    assert.equal(r.world.monetaryMetrics.issued, heads.issued);
    assert.equal(counter(r.read('saves'), 'npc-loot-bag-transfer', 'transferred'), 0);
    assert.deepEqual(r.read('world').monetaryBurnReceipts[enemy.monetaryBurnProof.id],
      clone(r.sim.monetaryBurnReceipt(enemy.monetaryBurnProof.id)));
    assert.equal(c.serverDropNpcLootBag(room, enemy, now + 1), null);
    assert.equal(r.world.monetaryMetrics.burned, heads.burned + 7);
    assert.equal(room.lootBags.size, 1);
  } finally { r.cleanup(); }
}

// A failed builder cannot clear the body, canonical wallet or weapon instances.
{
  const r = harness({ marks: 7 });
  try {
    const beforeEnemy = clone(r.enemy), beforeWorld = clone(r.world), beforeSaves = r.read('saves');
    const original = r.c.lootBags.buildLootBag;
    r.c.lootBags.buildLootBag = () => null;
    assert.equal(r.c.serverDropNpcLootBag(r.room, r.enemy, r.now), null);
    assert.deepEqual(clone(r.enemy), beforeEnemy);
    assert.deepEqual(clone(r.world), beforeWorld);
    assert.deepEqual(r.read('saves'), beforeSaves);
    assert.equal(r.room.lootBags.size, 0);
    assert.equal(r.writes.length, 0);
    r.c.lootBags.buildLootBag = original;
    assert(r.c.serverDropNpcLootBag(r.room, r.enemy, r.now + 1), 'Preserved source cannot retry its failed bag builder');
    assert.equal(counter(r.c.savesDb, 'npc-loot-bag-transfer', 'transferred'), 7);
  } finally { r.cleanup(); }
}

// Both the live owner and its expired saved image must burn the complete raw
// quantity. Item-stack caps and the inventory row limit do not bound money.
for (const raw of [false, true]) for (const lateSilver of [false, true]) {
  const r = harness({ records: false });
  try {
    const marks = 1_000_000_007, c = r.c, now = Date.now();
    const rows = [...(lateSilver ? Array.from({ length: 170 }, () => ({ id: 'water', qty: 1 })) : []),
      { id: 'silver', qty: marks }];
    const bag = { id: `expired_${Number(raw)}_${Number(lateSilver)}`, kind: 'sack', lootBag: true,
      sourceType: 'npc', sourceId: 'old_npc', sourceFaction: 'uprava',
      loot: rows, createdAt: now - 11 * 60 * 1000, expiresAt: now - 60_000, itemRuntimeRecords: {} };
    if (raw) c.savesDb.lootBags = { [r.room.id]: [clone(bag)] };
    else { r.room.lootBags.set(bag.id, bag); r.room.containers.set(bag.id, bag); }
    const before = counter(c.savesDb, 'loot-bag-removal', 'burned');
    c.serverRunWorldEconomicMutation([], () => {
      if (raw) assert.equal(c.serverRestoreRoomGroundDrops(r.room), 0);
      else { c.serverRemoveLootBag(r.room, bag); c.serverSyncRoomGroundDrops(r.room); }
      c.persistSaves();
    });
    assert.equal(counter(c.savesDb, 'loot-bag-removal', 'burned') - before, marks,
      `Expiry clipped ${raw ? 'saved' : 'live'} cash${lateSilver ? ' after row cutoff' : ''}`);
    assert.equal(r.room.lootBags.size, 0);
    assert.equal(r.read('saves').lootBags?.[r.room.id], undefined);
    assert.equal(counter(r.read('saves'), 'loot-bag-removal', 'burned') - before, marks);
    const committed = counter(c.savesDb, 'loot-bag-removal', 'burned');
    if (raw) c.serverRestoreRoomGroundDrops(r.room); else c.serverRemoveLootBag(r.room, bag);
    assert.equal(counter(c.savesDb, 'loot-bag-removal', 'burned'), committed, 'Expired bag replay burned twice');
  } finally { r.cleanup(); }
}

for (const invalid of ['7', 1.5, -1, Number.MAX_SAFE_INTEGER + 1]) {
  const r = harness({ records: false });
  try {
    const c = r.c, bag = { id: 'invalid_live', lootBag: true, loot: [{ id: 'silver', qty: invalid }] };
    r.room.lootBags.set(bag.id, bag); r.room.containers.set(bag.id, bag);
    const ledger = clone(c.savesDb.monetaryLedger);
    assert.throws(() => c.serverRemoveLootBag(r.room, bag), /exact safe balance/);
    assert.equal(r.room.lootBags.get(bag.id), bag, 'Invalid currency lost its actual live owner');
    assert.equal(r.room.containers.get(bag.id), bag);
    assert.deepEqual(clone(c.savesDb.monetaryLedger), ledger);
    r.room.lootBags.clear(); r.room.containers.clear();
    const raw = { ...bag, id: 'invalid_saved', kind: 'sack', createdAt: r.now - 700_000, expiresAt: r.now - 1 };
    c.savesDb.lootBags = { [r.room.id]: [clone(raw)] };
    assert.throws(() => c.serverRestoreRoomGroundDrops(r.room), /exact safe balance/);
    assert.deepEqual(clone(c.savesDb.lootBags[r.room.id]), [clone(raw)], 'Invalid saved currency was filtered before rejection');
    assert.deepEqual(clone(c.savesDb.monetaryLedger), ledger);
    r.enemy.loot = [{ id: 'silver', qty: invalid }];
    r.enemy.inventory = clone(r.enemy.loot);
    const beforeEnemy = clone(r.enemy), beforeWorld = clone(r.world);
    assert.throws(() => c.serverDropNpcLootBag(r.room, r.enemy, r.now), /exact safe balance/);
    assert.deepEqual(clone(r.enemy), beforeEnemy, 'Invalid body currency lost its source before rejection');
    assert.deepEqual(clone(r.world), beforeWorld, 'Invalid body currency reached the owning world');
    assert.deepEqual(clone(c.savesDb.monetaryLedger), ledger);
  } finally { r.cleanup(); }
}

assertLateCorpseAndStaleReplay();
console.log('NPC loot bag source OK: live and late canonical actor death, zero/legacy cash exact one-way joint transfer, weapon records, failed builder retry, cold restart/stale replay, complete raw expiry burns and invalid-money owner preservation.');
