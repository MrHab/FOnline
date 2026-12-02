#!/usr/bin/env node
'use strict';

// Strict canonical-wallet rejection after a real NPC award must still retain
// every paid holder for the joint timer retry. No invented delta fixes the proof.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const rewardMarket = require('../src/server/reward-market');
const monetaryLedger = require('../src/server/monetary-ledger');
const lootBags = require('../src/server/loot-bags');
const { finalizeNpcDeathState } = require('../src/server/enemy-ai');
const { npcRemnantRows } = require('../src/server/world-economy');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const catalogs = readTieredCatalogs(path.join(__dirname, '../data'));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, name);
  return source.slice(start, end + 2);
}

const r = createRuntime({ playerMarks: 10, secondMarks: 20 });
try {
  const c = r.context, now = Date.now(), room = r.room;
  Object.assign(room, { locationId: 'randomAshGrove', worldZoneId: 'proof_reject_zone',
    tier: 1, mode: 'pvp', rng: () => .99, sockets: new Set([r.player.id, r.second.id]) });
  for (const player of [r.player, r.second]) Object.assign(player, { x: 0, z: 0, roomId: room.id });
  const canonical = { id: 'canonical_guard', faction: 'uprava', side: 'defender', role: 'guard',
    hp: 100, maxHp: 100, inventoryVersion: 3, inventory: [{ id: 'silver', qty: 30 }] };
  r.world.worldZones = [{ id: room.worldZoneId, kind: 'battle', status: 'active',
    locationId: room.locationId, roomId: room.id, details: { simBattle: true, actors: [canonical,
      { id: 'buddy', faction: 'uprava', side: 'defender', hp: 100, maxHp: 100, inventoryVersion: 3, inventory: [] },
      { id: 'opponent', faction: 'raiders', side: 'attacker', hp: 100, maxHp: 100, inventoryVersion: 3, inventory: [] }] } }];
  r.world.parties = {};
  const enemy = r.actor;
  Object.assign(enemy, { worldBattleActorId: canonical.id, worldZoneId: room.worldZoneId,
    worldBattleSide: 'defender', faction: 'uprava', dead: false, hp: 0, maxHp: 100, x: 0, z: 0,
    inventory: [{ id: 'silver', qty: 31 }], inventoryVersion: 3,
    rewardEventId: 'strict_rejected_proof', rewardBaseMarks: 100, rewardBaseXp: 0, rewardAllowGear: false,
    rewardContributions: { char_one: { damage: 50, at: now }, char_two: { damage: 50, at: now } } });
  Object.assign(c, { crypto, rewardMarket, lootBags, npcRemnantRows, finalizeNpcDeathState,
    KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(catalogs.itemCatalog.items.map(row => [row.id, row])) },
    SERVER_WEAPONS: {}, serverRoomTier: () => 1, roomLocation: () => room, locationPvpMode: () => 'pvp',
    livePlayersInRoom: target => [...r.players.values()].filter(player => player.roomId === target.id),
    serverBlackMarketStore: () => rewardMarket.attachCatalog(c.savesDb.blackMarket, catalogs.itemCatalog.items),
    serverAuctionStore: () => c.savesDb.market,
    ZONE_RUNTIME: { cityOf: id => id === 'settlement' }, serverPremiumMultiplier: () => 1,
    serverBlackMarketItemPrice: () => 0, serverMarkBlackMarketDirty: () => {}, serverGrantXp: () => {},
    marketCreditShelfSilver: () => { throw new Error('Small fixture unexpectedly overflowed'); },
    serverRecordItemFlow: () => {}, serverNpcIsKromkaOnboardingProtected: () => false,
    serverNoteWorldBossKill: () => false, serverNotePublicEventBossKill: () => false,
    applyEnemyProgressionLoot: () => false, serverSpawnCarcass: () => null,
    serverSyncRoomGroundDrops: () => {}, serverNpcEquipmentSnapshot: () => ({ weapon: 'fists' }),
    worldToTile: (x, z) => ({ tx: x, tz: z }), roomTileDims: () => ({ w: 30, h: 30 }),
    sanitizeServerInventorySnapshot: c.sanitizeServerInventorySnapshot,
    recordServerWorldActivityEnemyKill: () => {}, maybeReportEncounterOutcome: () => {},
    serverEcologyNoteDeath: () => {}, maybeClaimClearedWastelandSite: () => {},
    io: { ...c.io, to: () => ({ emit: () => {} }) }
  });
  c.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState({}, c.WORLD_ECONOMY.blackMarket, now), catalogs.itemCatalog.items);
  for (const name of ['serverInventoryMergeRows', 'serverNpcGearKind', 'serverApplyNpcCorpseEconomy',
    'serverQueueMonetaryRecipient', 'serverPayMarketProceeds', 'serverBurnNpcRewardWallet',
    'serverSettleNpcReward', 'serverPrepareNpcCorpseLoot', 'serverFinalizeNpcDeathState',
    'serverCheckSettledNpcCurrency', 'serverIsBlackMarketActor', 'serverNpcHoldsTraderBalance', 'serverDropNpcLootBag', 'worldZoneActorSnapshotsFromRoom',
    'serverFinishNpcBagSource', 'serverExactLegacyMarks', 'serverSyncNpcOwningWorldActors',
    'serverSyncNpcMonetaryBurnProof', 'serverFinishEnemyKilledByPlayer']) vm.runInContext(production(name), c);
  c.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), now);
  r.sim.withDeferredPersistence(() => r.sim.save(true)); c.persistSaves();
  r.writes.length = 0;
  const diskBefore = r.read('saves'), burnedBefore = r.world.monetaryMetrics.burned;
  assert.throws(() => c.serverFinishEnemyKilledByPlayer(room, enemy, r.player, now),
    /not been staged in its owning world/, 'Invalid canonical proof did not stop the real death pipeline');
  assert.equal(enemy.monetaryBurnProof.silver, 31);
  assert.equal(r.sim.monetaryBurnReceipt(enemy.monetaryBurnProof.id), null);
  assert.equal(r.world.monetaryMetrics.burned, burnedBefore);
  assert.equal(r.sim.worldZoneById(room.worldZoneId).details.actors.find(row => row.id === canonical.id)
    .inventory.find(row => row.id === 'silver').qty, 30, 'Mismatch destroyed the canonical wallet');
  assert.deepEqual(r.read('saves'), diskBefore, 'Rejected frame committed before its queued retry');
  const receipt = clone(c.savesDb.blackMarket.receipts.npc_strict_rejected_proof);
  assert.equal(receipt.awards.length, 2);
  assert(c.SERVER_PENDING_PLAYER_PERSISTENCE.has(r.player), 'Killer holder was not queued');
  assert(c.SERVER_PENDING_PLAYER_PERSISTENCE.has(r.second), 'Non-killer paid holder was lost after proof rejection');
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 2, 'Idle unrelated holder was queued');
  const paidOne = 10 + receipt.awards.find(row => row.id === 'char_one').marks;
  const paidTwo = 20 + receipt.awards.find(row => row.id === 'char_two').marks;
  assert.equal(c.serverInventoryQty(r.player.inventory, 'silver'), paidOne);
  assert.equal(c.serverInventoryQty(r.second.inventory, 'silver'), paidTwo);
  c.persistSaves({ audit: true });
  const committed = r.read('saves');
  assert.equal(committed.accounts.user_one.marks, paidOne);
  assert.equal(committed.accounts.user_two.marks, paidTwo);
  assert.deepEqual(committed.blackMarket.receipts.npc_strict_rejected_proof, receipt);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
  assert.equal(r.read('world').monetaryMetrics.burned, burnedBefore);
  assert.equal(r.read('world').monetaryBurnReceipts?.[enemy.monetaryBurnProof.id], undefined);
  assert.equal(committed.monetaryLedger.lastAudit.coverageComplete, false,
    'Rejected wallet provenance was incorrectly advertised as complete coverage');

  // Reload the actual committed saves and market. The retained receipt remains
  // the authority even if a restored actor has not retained the settled flag.
  Object.assign(c.savesDb, committed);
  c.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState(committed.blackMarket,
    c.WORLD_ECONOMY.blackMarket), catalogs.itemCatalog.items);
  r.player.inventory = [{ id: 'silver', qty: committed.accounts.user_one.marks }];
  r.second.inventory = [{ id: 'silver', qty: committed.accounts.user_two.marks }];
  const previous = clone(c.savesDb.blackMarket.metrics);
  const restoredActor = { ...clone(enemy), rewardMarketSettled: false, inventory: [], loot: [] };
  assert.equal(c.serverSettleNpcReward(restoredActor, room), false);
  assert.equal(c.serverInventoryQty(r.player.inventory, 'silver'), paidOne);
  assert.equal(c.serverInventoryQty(r.second.inventory, 'silver'), paidTwo);
  assert.deepEqual(clone(c.savesDb.blackMarket.metrics), previous);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0, 'Receipt replay queued a second payout');
  assert.equal(r.sim.monetaryBurnReceipt(enemy.monetaryBurnProof.id), null);
  console.log('NPC proof recipient persistence OK: real death/settlement/world proof, strict canonical30/runtime31 rejection, both paid holders queued, exact joint generic retry/restart and receipt replay once; mismatched wallet remains an unresolved provenance case.');
} finally { r.cleanup(); }
