#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const os = require('node:os');
const vm = require('node:vm');
const { randomUUID } = require('node:crypto');
const retirement = require('../src/server/natural-creature-retirement');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { createRuntime } = require('./check-world-economic-mutation');
const monetaryLedger = require('../src/server/monetary-ledger');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const { pruneIdleRooms } = require('../src/server/room-lifecycle');

const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`);
  const end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing ${name}`);
  return source.slice(start, end + 2);
}
const copy = value => structuredClone(value);
const qty = (rows, id) => (rows || []).filter(row => row.id === id).reduce((sum, row) => sum + Number(row.qty || 0), 0);

const context = vm.createContext({
  structuredClone,
  savesDb: {}, serverEconomicMutationFrame: {}, persistSaves: () => true,
  serverAfterEconomicCommit: callback => callback(),
  crypto: { randomUUID },
  naturalCreatureRetirement: retirement,
  serverNpcIsNaturalCreature: actor => actor.naturalCreature === true,
  serverEnemyModelKeyForIdentity: () => 'mutant',
  sanitizeServerInventorySnapshot: rows => copy(rows || []),
  SERVER_NPC_WEAPON_ITEM_IDS: new Set(['rifle']),
  SERVER_NPC_AMMO_ITEM_IDS: new Set(['ammo556']),
  serverNaturalCreatureEquipment: () => ({ weapon: 'fists' })
});
for (const name of ['stripServerCreatureInventoryRows', 'normalizeServerNaturalCreatureState',
  'persistedNaturalCreatureArrayChanged', 'normalizePersistedNaturalCreatureEnemy'])
  vm.runInContext(production(name), context);

const live = { id: 'mutant-1', naturalCreature: true, dead: false,
  inventory: [{ id: 'silver', qty: 9 }, { id: 'rifle', qty: 1 }, { id: 'ammo556', qty: 5 }, { id: 'trophy', qty: 2 }],
  loot: [{ id: 'silver', qty: 9 }, { id: 'rifle', qty: 1 }, { id: 'ammo556', qty: 5 }, { id: 'trophy', qty: 2 }],
  itemRuntimeRecords: { rifle: [{ id: 'weapon-instance', condition: 0.8 }] } };
context.normalizeServerNaturalCreatureState(live);
assert.equal(qty(live.inventory, 'rifle'), 0);
assert.equal(qty(live.inventory, 'ammo556'), 0);
assert.equal(qty(live.inventory, 'trophy'), 2);
assert.equal(qty(live.legacyNaturalRetirement.goods, 'rifle'), 1);
assert.equal(qty(live.legacyNaturalRetirement.goods, 'ammo556'), 5);
assert.equal(live.legacyNaturalRetirement.rawRemoved.filter(row => row.id === 'silver').length, 1);
assert.equal(live.legacyNaturalRetirement.itemRuntimeRecords.rifle[0].id, 'weapon-instance');
assert.equal(live.legacyNaturalRetirement.source, 'legacy_natural_strip');
const first = copy(live.legacyNaturalRetirement);
context.normalizeServerNaturalCreatureState(live);
assert.deepEqual(copy(live.legacyNaturalRetirement), first, 'repeat normalization must not duplicate frozen rows');
const restored = copy(live);
context.normalizeServerNaturalCreatureState(restored);
assert.deepEqual(copy(restored.legacyNaturalRetirement), first, 'restart must keep the same evidence');

const historical = { id: 'old-mutant', naturalCreature: true, dead: true, corpseLootPrepared: true,
  inventory: [{ id: 'rifle', qty: 1 }], loot: [{ id: 'rifle', qty: 1 }, { id: 'ammo556', qty: 3 }] };
assert.equal(context.normalizePersistedNaturalCreatureEnemy(historical), true);
assert.equal(historical.legacyNaturalRetirement.source, 'historical_natural_snapshot');
assert.equal(qty(historical.legacyNaturalRetirement.goods, 'ammo556'), 3);
assert.equal(qty(historical.legacyNaturalRetirement.goods, 'rifle'), 1);
assert.equal(context.normalizePersistedNaturalCreatureEnemy(historical), false);
assert.equal(qty(historical.legacyNaturalRetirement.goods, 'ammo556'), 3);
assert.equal(context.savesDb.naturalCreatureRetirementEvidence, undefined,
  'historical character snapshots must never register actual live custody');

const temporary = fs.mkdtempSync(path.join(fs.realpathSync(os.tmpdir()), 'roa-natural-hold-'));
const worldFile = path.join(temporary, 'world.json');
let failWrites = false;
const globalMap = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', label: 'Ключи', x: 10, y: 10 }
] };
function world() {
  return createWastelandSimulation({ stateFile: worldFile, getGlobalMap: () => globalMap,
    worldSimulationConfig: {}, sharedRewardMarket: true, itemIds: new Set(['rifle', 'ammo556', 'trophy']),
    persistSnapshot(snapshot) {
      if (failWrites) throw new Error('Injected natural retirement save failure');
      fs.writeFileSync(worldFile, JSON.stringify(snapshot)); return true;
    } });
}
try {
  const sim = world();
  const actor = { id: 'world-mutant', monetaryWalletEpoch: 'natural-epoch-1', faction: 'wild',
    side: 'attacker', hp: 20, maxHp: 20, dead: false,
    inventory: [{ id: 'rifle', qty: 1 }, { id: 'ammo556', qty: 5 }, { id: 'trophy', qty: 2 }], loot: [] };
  sim.state().worldZones.push({ id: 'natural-zone', status: 'active', kind: 'battle',
    locationId: 'randomAshGrove', details: { simBattle: true, actors: [actor] } });
  sim.save(true);
  context.WASTELAND_SIM = sim;
  const liveWorld = { id: 'local-mutant', worldBattleActorId: actor.id,
    monetaryWalletEpoch: actor.monetaryWalletEpoch, naturalCreature: true, dead: false,
    inventory: copy(actor.inventory), loot: copy(actor.inventory) };
  const beforeFlows = copy(sim.state().itemFlowMetrics);
  context.normalizeServerNaturalCreatureState(liveWorld);
  const marker = copy(liveWorld.legacyNaturalRetirement);
  const held = Object.values(sim.state().itemRetirementHoldings)
    .find(row => row.sourceId === marker.sourceId);
  assert.equal(qty(liveWorld.inventory, 'rifle'), 0);
  assert.equal(qty(held?.goods, 'rifle'), 1);
  assert.equal(qty(held?.goods, 'ammo556'), 5);
  assert(sim.itemRetirementReceipt(marker.sourceId), 'exact source needs a durable world receipt');
  assert.deepEqual(copy(sim.state().itemFlowMetrics), beforeFlows, 'freezing old gear must not issue or destroy goods');
  context.normalizeServerNaturalCreatureState(liveWorld);
  assert.equal(Object.keys(sim.state().itemRetirementReceipts).length, 1, 'repeat cannot duplicate retirement');
  const restarted = world();
  assert(restarted.itemRetirementReceipt(marker.sourceId), 'restart lost exact retirement receipt');
  assert.equal(Object.keys(restarted.state().itemRetirementHoldings).filter(key => key.includes(':natural:')).length, 1);
  assert.deepEqual(copy(restarted.state().itemFlowMetrics), beforeFlows);
  const invalid = { ...liveWorld, id: 'another-local', worldBattleActorId: actor.id,
    legacyNaturalRetirement: undefined, inventory: [{ id: 'rifle', qty: 2 }], loot: [] };
  assert.throws(() => context.normalizeServerNaturalCreatureState(invalid), /receipt_conflict|previous_mismatch/);
  const faultActor = { ...actor, id: 'fault-mutant', monetaryWalletEpoch: 'natural-epoch-2',
    inventory: [{ id: 'rifle', qty: 1 }, { id: 'ammo556', qty: 4 }], loot: [] };
  sim.state().worldZones[0].details.actors.push(faultActor);
  sim.save(true);
  const faultLive = { id: 'fault-local', worldBattleActorId: faultActor.id,
    monetaryWalletEpoch: faultActor.monetaryWalletEpoch, naturalCreature: true,
    inventory: copy(faultActor.inventory), loot: copy(faultActor.inventory) };
  const holdingCount = Object.keys(sim.state().itemRetirementHoldings).length;
  failWrites = true;
  assert.throws(() => context.normalizeServerNaturalCreatureState(faultLive), /Injected natural retirement save failure/);
  failWrites = false;
  assert.equal(qty(faultLive.inventory, 'rifle'), 1, 'failed save stripped live physical inventory');
  assert.equal(qty(faultActor.inventory, 'rifle'), 1, 'failed save changed canonical actor');
  assert.equal(Object.keys(sim.state().itemRetirementHoldings).length, holdingCount, 'failed save left an uncommitted hold');
  assert.equal(Object.keys(sim.state().itemRetirementReceipts).length, 1, 'failed save left an uncommitted receipt');
  context.normalizeServerNaturalCreatureState(faultLive);
  assert.equal(qty(faultLive.inventory, 'rifle'), 0);
  assert.equal(Object.keys(sim.state().itemRetirementReceipts).length, 2, 'retry must commit once');
  const pending = { id: 'pending-local', worldBattleActorId: 'pending-world',
    monetaryWalletEpoch: 'natural-epoch-3', naturalCreature: true,
    inventory: [{ id: 'ammo556', qty: 3 }], loot: [{ id: 'ammo556', qty: 3 }] };
  context.normalizeServerNaturalCreatureState(pending);
  assert.equal(qty(pending.inventory, 'ammo556'), 3,
    'unknown canonical owner must retain actual physical rows');
  assert.equal(retirement.pending(pending), true);
  assert.equal(qty(pending.legacyNaturalRetirement.goods, 'ammo556'), 3,
    'unknown canonical owner must keep exact local pending custody');
  assert.equal(Object.keys(sim.state().itemRetirementReceipts).length, 2);
  sim.state().worldZones[0].details.actors.push({ ...actor, id: pending.worldBattleActorId,
    monetaryWalletEpoch: pending.monetaryWalletEpoch,
    inventory: [{ id: 'ammo556', qty: 3 }], loot: [] });
  sim.save(true);
  context.normalizeServerNaturalCreatureState(pending);
  assert.equal(qty(pending.inventory, 'ammo556'), 0);
  assert.equal(retirement.pending(pending), false);
  assert.equal(Object.keys(sim.state().itemRetirementReceipts).length, 3,
    'pending local goods must freeze after the canonical owner appears');
  const cashOnly = { id: 'cash-only-local', worldBattleActorId: 'cash-only-unknown',
    monetaryWalletEpoch: 'cash-only-epoch', naturalCreature: true,
    inventory: [{ id: 'silver', qty: 9 }], loot: [{ id: 'silver', qty: 9 }] };
  context.normalizeServerNaturalCreatureState(cashOnly);
  const cashEvidence = context.savesDb.naturalCreatureRetirementEvidence;
  context.normalizeServerNaturalCreatureState(cashOnly);
  assert.equal(context.savesDb.naturalCreatureRetirementEvidence, cashEvidence,
    'cash-only pending capture must deduplicate despite marker property order');
  assert.equal(cashEvidence.conflict, undefined);
  assert.equal(qty(cashOnly.inventory, 'silver'), 9);
} finally {
  const root = path.resolve(fs.realpathSync(os.tmpdir()));
  assert(path.resolve(temporary).startsWith(root + path.sep));
  fs.rmSync(temporary, { recursive: true, force: true });
}

{
  const r = createRuntime();
  try {
    const c = r.context;
    Object.assign(c, {
      naturalCreatureRetirement: retirement, npcItemProvenance,
      serverNpcIsNaturalCreature: actor => actor.naturalCreature === true,
      serverEnemyModelKeyForIdentity: () => 'mutant',
      serverNaturalCreatureEquipment: () => ({ weapon: 'fists' }),
      stripServerCreatureInventoryRows: rows => copy(rows || [])
        .filter(row => !['silver', 'scrap'].includes(row.id))
    });
    vm.runInContext(production('serverNpcItemProofSnapshot'), c);
    vm.runInContext(production('normalizeServerNaturalCreatureState'), c);
    const epoch = 'natural-cash-old-epoch';
    const worldActor = { id: 'natural-cash-world', monetaryWalletEpoch: epoch,
      faction: 'wild', side: 'attacker', hp: 20, maxHp: 20, dead: false,
      inventory: [{ id: 'silver', qty: 9 }, { id: 'scrap', qty: 1 }], loot: [] };
    r.sim.state().worldZones.push({ id: 'natural-cash-zone', status: 'active', kind: 'battle',
      locationId: 'randomAshGrove', details: { simBattle: true, actors: [worldActor] } });
    const local = { id: 'natural-cash-local', worldBattleActorId: worldActor.id,
      monetaryWalletEpoch: epoch, naturalCreature: true, hp: 20, maxHp: 20,
      inventory: copy(worldActor.inventory), loot: copy(worldActor.inventory) };
    r.room.enemies = new Map([[local.id, local]]);
    r.sim.save(true);
    r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(),
      c.serverMonetaryCounterSources(), Date.now());
    c.persistSaves({ audit: true });
    const priorWorld = r.read('world');
    const before = copy(r.sim.state().monetaryMetrics);
    r.fault('before-journal');
    assert.throws(() => c.normalizeServerNaturalCreatureState(local), /before-journal/);
    assert.equal(qty(local.inventory, 'silver'), 0);
    assert.equal(qty(worldActor.inventory, 'silver'), 0);
    assert.equal(qty(r.read('world').worldZones.find(zone => zone.id === 'natural-cash-zone')
      .details.actors[0].inventory, 'silver'), 9, 'failed prepare changed durable world');
    assert.equal(qty(local.legacyNaturalRetirement?.rawRemoved, 'silver'), 9,
      'failed prepare lost pending local cash witness');
    r.clearFault();
    c.normalizeServerNaturalCreatureState(local);
    assert.equal(local.legacyNaturalRetirement, undefined, 'successful joint commit kept pending local witness');
    const saved = r.read('world');
    const savedActor = saved.worldZones.find(zone => zone.id === 'natural-cash-zone').details.actors[0];
    const receipt = Object.values(saved.itemRetirementReceipts).find(row => row.actorId === worldActor.id);
    assert.equal(qty(savedActor.inventory, 'silver'), 0);
    assert.equal(receipt.silver, 9);
    assert.notEqual(receipt.moneyHoldingEpoch, epoch);
    assert.equal(saved.monetaryLifecycle.holdings[receipt.moneyHoldingEpoch].silver, 9);
    assert.equal(saved.monetaryLifecycle.holdings[receipt.moneyHoldingEpoch].status, 'frozen');
    assert.equal(saved.monetaryMetrics.transferred - before.transferred, 9);
    assert.equal(saved.monetaryMetrics.issued, before.issued);
    assert.equal(saved.monetaryMetrics.burned, before.burned);
    assert.equal(c.serverSyncMonetaryLedger([], true).lastAudit.gap, 0);
    const persisted = JSON.stringify(saved);
    c.normalizeServerNaturalCreatureState(local);
    assert.equal(JSON.stringify(r.read('world')), persisted, 'repeat normalization changed saved reserves');
    assert.equal(priorWorld.monetaryMetrics.transferred, before.transferred);
    const reboot = createWastelandSimulation({ stateFile: r.files.world,
      getGlobalMap: () => ({ nodes: [], cells: {}, grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 } }),
      worldSimulationConfig: {}, sharedRewardMarket: true, itemIds: new Set(['silver', 'scrap']),
      persistSnapshot(snapshot) { fs.writeFileSync(r.files.world, JSON.stringify(snapshot)); return true; } });
    assert.equal(reboot.state().monetaryLifecycle.holdings[receipt.moneyHoldingEpoch].silver, 9,
      'restart lost the separate frozen cash owner');
    assert.equal(reboot.state().monetaryMetrics.transferred - before.transferred, 9,
      'restart repeated the cash transfer');
  } finally { r.cleanup(); }
}

{
  const r = createRuntime({ actorMarks: 9 });
  try {
    const c = r.context;
    Object.assign(c, {
      naturalCreatureRetirement: retirement, npcItemProvenance,
      serverNpcIsNaturalCreature: actor => actor.naturalCreature === true,
      serverEnemyModelKeyForIdentity: () => 'mutant',
      serverNaturalCreatureEquipment: () => ({ weapon: 'fists' }),
      stripServerCreatureInventoryRows: rows => copy(rows || [])
        .filter(row => !['silver', 'scrap'].includes(row.id)),
      pruneIdleRooms, sleepingZoneRooms: new Map(), ZONE_SLEEP_MS: 1,
      EPHEMERAL_ROOM_IDLE_TTL_MS: 1, currentGameDayIndex: () => 1,
      roomLocation: () => ({ encounterOnly: true }), locationUsesSharedReality: () => false
    });
    c.ZONE_RUNTIME.isZone = () => true;
    for (const name of ['serverNpcItemProofSnapshot', 'normalizeServerNaturalCreatureState',
      'serverPrepareNpcCorpseLoot', 'applyEnemyProgressionLoot', 'serverDropNpcLootBag',
      'markRoomEnemyStructureDirty', 'roomEnemySet', 'serverRetireLocalNpcItems', 'roomEnemyDelete', 'clearRoomEnemies',
      'serverBurnDiscardedNpcWallet', 'roomHasActiveWorldOwner',
      'pruneSleepingZoneRooms', 'pruneExpiredEphemeralRooms']) vm.runInContext(production(name), c);
    const local = r.actor;
    Object.assign(local, { worldBattleActorId: 'missing-natural-world',
      monetaryWalletEpoch: 'missing-natural-epoch', naturalCreature: true,
      hp: 0, maxHp: 20, dead: true,
      inventory: [{ id: 'silver', qty: 9 }, { id: 'scrap', qty: 1 }],
      loot: [{ id: 'silver', qty: 9 }, { id: 'scrap', qty: 1 }] });
    const physical = copy(local.inventory), opening = copy(r.savesDb.monetaryLedger.opening);
    const before = copy(r.sim.state().monetaryMetrics);
    r.fault('before-journal');
    assert.throws(() => c.normalizeServerNaturalCreatureState(local), /before-journal/);
    assert.deepEqual(copy(local.inventory), physical, 'failed pending-evidence commit stripped live cash');
    assert.equal(r.read('saves').naturalCreatureRetirementEvidence, undefined);
    const failedWitness = copy(local.legacyNaturalRetirement);
    r.clearFault();
    c.normalizeServerNaturalCreatureState(local);
    const marker = copy(local.legacyNaturalRetirement);
    assert.deepEqual(marker, failedWitness, 'retry changed exact pending source identity');
    assert.equal(retirement.pending(local), true);
    assert.deepEqual(copy(local.inventory), physical);
    assert.deepEqual(copy(local.loot), physical);
    assert.equal(qty(marker.rawRemoved, 'silver'), 9);
    assert.equal(qty(marker.goods, 'scrap'), 1);
    const recorded = r.read('saves').naturalCreatureRetirementEvidence.entries[marker.sourceId];
    assert.equal(recorded.status, 'pending');
    assert.equal(recorded.actorId, local.worldBattleActorId);
    assert.equal(recorded.walletEpoch, local.monetaryWalletEpoch);
    assert.deepEqual(recorded.inventory, physical);
    assert.deepEqual(recorded.loot, physical);
    assert.deepEqual(recorded.marker, marker);
    const immediateAudit = r.read('saves').monetaryLedger.lastAudit;
    assert.equal(immediateAudit.gap, 0);
    assert.equal(immediateAudit.coverageComplete, false,
      'accepted evidence creation must invalidate the cached audit in its own commit');
    assert(immediateAudit.unresolved.some(row => row.reason === 'naturalRetirementOwnerUnproven'));
    const acceptedWrites = r.writes.length;
    c.normalizeServerNaturalCreatureState(local);
    assert.equal(r.writes.length, acceptedWrites, 'accepted pending evidence must deduplicate repeated observations');
    assert.deepEqual(copy(c.serverPrepareNpcCorpseLoot(local, r.room)), [],
      'pending corpse must expose no loot for transfer');
    assert.equal(c.applyEnemyProgressionLoot(r.room, local), false);
    assert.equal(local.progressionLootApplied, undefined);
    assert.equal(c.serverDropNpcLootBag(r.room, local), null);
    assert.equal(c.roomEnemyDelete(r.room, local.id), false,
      'actual deletion caller must honor unresolved retirement');
    assert.equal(c.clearRoomEnemies(r.room), false,
      'bulk deletion caller must retain unresolved physical owner');
    assert.equal(c.roomEnemySet(r.room, local.id, { id: local.id }), false,
      'a replacement must not overwrite the retained physical owner');
    assert.equal(r.room.enemies.get(local.id), local);
    assert.deepEqual(copy(local.legacyNaturalRetirement), marker);
    assert.deepEqual(copy(local.inventory), physical);
    assert.deepEqual(copy(local.loot), physical);
    r.room.id = 'pending#room'; r.room.emptySince = 1;
    c.rooms.clear(); c.rooms.set(r.room.id, r.room);
    assert.deepEqual(copy(c.pruneSleepingZoneRooms(100)), []);
    assert.deepEqual(copy(c.pruneExpiredEphemeralRooms(100)), []);
    assert.equal(c.rooms.get(r.room.id), r.room, 'room retirement dropped the unresolved body');
    const custody = c.serverMonetaryCustody();
    assert.equal(custody.byCustody.npcWallets.total, 9);
    assert.equal(custody.byCustody.npcWallets.frozen, 9);
    assert.equal(custody.unresolved.find(row => row.reason === 'naturalRetirementOwnerUnproven')?.amount, 9);
    c.persistSaves({ audit: true });
    const pendingAudit = r.read('saves').monetaryLedger.lastAudit;
    assert.equal(pendingAudit.gap, 0);
    assert.equal(pendingAudit.coverageComplete, false, 'balanced unresolved cash cannot claim complete coverage');
    assert(pendingAudit.unresolved.some(row => row.reason === 'naturalRetirementOwnerUnproven'),
      'accepted audit lost the unresolved incident');
    assert.deepEqual(copy(r.sim.state().monetaryMetrics), before);
    assert.equal(Object.keys(r.sim.state().itemRetirementHoldings).length, 0);
    assert.equal(Object.keys(r.sim.state().itemRetirementReceipts).length, 0);
    assert.deepEqual(copy(r.savesDb.monetaryLedger.opening), opening);
    const restartCustody = collectMonetaryCustody({ saves: r.read('saves'), world: r.read('world') });
    const restartAudit = monetaryLedger.audit(r.read('saves').monetaryLedger, restartCustody, Date.now()).lastAudit;
    assert(restartAudit.unresolved.some(row => row.reason === 'naturalRetirementOwnerUnproven'),
      'fresh restart audit lost the unresolved record when the live actor was absent');
    assert.equal(restartAudit.coverageComplete, false);
    assert.equal(restartCustody.byCustody.npcWallets.total, 0,
      'restart must not restore cash from forensic rows');
    const zero = { ...copy(local), inventory: [], loot: [] };
    const zeroCustody = collectMonetaryCustody({ rooms: [{ id: 'old-pending', enemies: [zero] }] });
    assert.equal(zeroCustody.total, 0, 'raw evidence must never become another cash owner');
    assert.equal(zeroCustody.unresolved.find(row => row.reason === 'naturalRetirementOwnerUnproven')?.amount, 0,
      'an older stripped pending witness must still block coverage');

    r.sim.state().worldZones.push({ id: 'reconciled-natural-zone', status: 'active', kind: 'battle',
      locationId: 'randomAshGrove', details: { simBattle: true, actors: [{
        id: local.worldBattleActorId, monetaryWalletEpoch: local.monetaryWalletEpoch,
        faction: 'wild', side: 'attacker', hp: 0, maxHp: 20, dead: true,
        inventory: copy(physical), loot: copy(physical)
      }] } });
    r.sim.save(true);
    r.fault('before-journal');
    assert.throws(() => c.normalizeServerNaturalCreatureState(local), /before-journal/);
    assert.equal(r.read('saves').naturalCreatureRetirementEvidence.entries[marker.sourceId].status, 'pending',
      'failed resolution prepare changed durable evidence');
    assert.equal(r.read('world').itemRetirementReceipts[marker.sourceId], undefined,
      'failed resolution prepare published its world receipt separately');
    r.clearFault();
    c.normalizeServerNaturalCreatureState(local);
    assert.equal(retirement.pending(local), false);
    assert.equal(local.legacyNaturalRetirement, undefined);
    assert.equal(qty(local.inventory, 'silver'), 0);
    const receipt = r.sim.itemRetirementReceipt(marker.sourceId);
    assert.equal(receipt.silver, 9);
    assert.equal(r.sim.state().monetaryLifecycle.holdings[receipt.moneyHoldingEpoch].silver, 9);
    const resolvedEvidence = r.read('saves').naturalCreatureRetirementEvidence.entries[marker.sourceId];
    assert.equal(resolvedEvidence.status, 'resolved');
    assert.deepEqual(resolvedEvidence.inventory, physical);
    assert.equal(r.read('world').itemRetirementReceipts[marker.sourceId].silver, 9,
      'evidence resolution must commit with its actual world receipt');
    const missingReceiptWorld = r.read('world');
    delete missingReceiptWorld.itemRetirementReceipts[marker.sourceId];
    assert(collectMonetaryCustody({ saves: r.read('saves'), world: missingReceiptWorld }).unresolved
      .some(row => row.reason === 'naturalRetirementOwnerUnproven'),
    'a resolved status alone must not clear missing source proof');
    assert.equal(c.roomEnemyDelete(r.room, local.id), true,
      'proven retirement should release its retained local body');
    assert.equal(r.room.enemies.size, 0);
    const audit = c.serverSyncMonetaryLedger([], true).lastAudit;
    assert.equal(audit.gap, 0);
    assert(!audit.unresolved.some(row => row.reason === 'naturalRetirementOwnerUnproven'));
    assert.equal(r.sim.state().monetaryMetrics.transferred - before.transferred, 9);
    assert.equal(r.sim.state().monetaryMetrics.issued, before.issued);
    assert.equal(r.sim.state().monetaryMetrics.burned, before.burned);
    assert.deepEqual(copy(r.savesDb.monetaryLedger.opening), opening);
  } finally { r.cleanup(); }
}

{
  const r = createRuntime({ actorMarks: 9 });
  try {
    const c = r.context;
    Object.assign(c, { naturalCreatureRetirement: retirement,
      serverNpcIsNaturalCreature: actor => actor.naturalCreature === true,
      serverEnemyModelKeyForIdentity: () => 'mutant',
      serverNaturalCreatureEquipment: () => ({ weapon: 'fists' }),
      stripServerCreatureInventoryRows: rows => copy(rows || []).filter(row => row.id !== 'silver') });
    vm.runInContext(production('normalizeServerNaturalCreatureState'), c);
    const actor = r.actor;
    Object.assign(actor, { worldBattleActorId: 'oversized-unknown-natural',
      monetaryWalletEpoch: 'oversized-unknown-epoch', naturalCreature: true, dead: true, hp: 0, maxHp: 20,
      inventory: [{ id: 'silver', qty: 9, rawLegacyPayload: 'x'.repeat(4 * 1024 * 1024) }],
      loot: [] });
    c.normalizeServerNaturalCreatureState(actor);
    assert.equal(qty(actor.inventory, 'silver'), 9, 'capacity limit must retain actual cash');
    assert.equal(retirement.pending(actor), true);
    const saved = r.read('saves');
    assert.equal(saved.naturalCreatureRetirementEvidence.overflow, true);
    assert.equal(Object.keys(saved.naturalCreatureRetirementEvidence.entries).length, 0);
    assert(saved.monetaryLedger.lastAudit.unresolved.some(row => row.reason === 'naturalRetirementEvidenceCapacity'));
    assert.equal(saved.monetaryLedger.lastAudit.byCustody.npcWallets.total, 9);
    const noLive = collectMonetaryCustody({ saves: saved, world: r.read('world') });
    assert.equal(noLive.byCustody.npcWallets.total, 0);
    assert(noLive.unresolved.some(row => row.reason === 'naturalRetirementEvidenceCapacity'),
      'capacity blocker must survive restart without a live actor');
    const writes = r.writes.length;
    c.normalizeServerNaturalCreatureState(actor);
    assert.equal(r.writes.length, writes, 'repeated capacity overflow must deduplicate');
  } finally { r.cleanup(); }
}

{
  const entries = Object.fromEntries(Array.from({ length: 1024 }, (_, index) =>
    [`bounded:${index}`, { status: 'pending', sourceId: `bounded:${index}` }]));
  const state = { version: 1, entries };
  const actor = { worldBattleActorId: 'capacity-actor', monetaryWalletEpoch: 'capacity-epoch' };
  const marker = { version: 1, source: 'legacy_natural_strip', sourceId: 'bounded:excess', pendingProof: true };
  const next = retirement.recordEvidence(state, actor, marker, [], [], 1);
  assert.equal(next.overflow, true);
  assert.equal(next.entries, entries, 'capacity overflow must never evict an unresolved witness');
  assert.equal(Object.keys(next.entries).length, 1024);
  assert.equal(retirement.recordEvidence(next, actor, marker, [], [], 2), next,
    'repeated capacity rejection must deduplicate');
}

console.log('Natural creature retirement OK: exact holds, joint silver, fault retry, restart, unknown-owner retention and deletion guards.');
