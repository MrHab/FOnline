#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { randomUUID } = require('node:crypto');
const provenance = require('../src/server/npc-item-provenance');
const economicItemFlows = require('../src/server/economic-item-flows');
const { consumeNpcAmmo } = require('../src/server/npc-inventory');

const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf(`function ${name}(`);
  const end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing ${name}`);
  return source.slice(start, end + 2);
}
const clone = value => structuredClone(value);
const qty = (rows, id) => (rows || []).filter(row => row.id === id)
  .reduce((sum, row) => sum + Number(row.qty || 0), 0);

function runtime() {
  const flows = [], receipts = new Map(), market = { stock: { ammo9: 6, pistol: 2 } };
  const player = { id: 'socket-one', characterId: 'char-one', x: 0, z: 0, dead: false, downed: false };
  const context = vm.createContext({
    structuredClone,
    npcItemProvenance: provenance,
    economicItemFlows,
    WASTELAND_SIM: { itemFlowReceipt: id => receipts.get(id) || null,
      latestItemFlowReceipt: epoch => [...receipts.values()]
        .filter(row => row.walletEpoch === epoch)
        .sort((a, b) => b.sequence - a.sequence)[0] || null },
    crypto: { randomUUID },
    serverRecordItemFlow: legs => {
      flows.push(clone(legs));
      return Object.values(legs).some(rows => Array.isArray(rows) && rows.length);
    },
    KROMKA_ITEM_INDEXES: { byId: {
      ammo9: { category: 'ammo' }, food: { materialKind: 'cooked' },
      pistol: { category: 'weapons' }, scrap: { category: 'materials' },
      trophy: { materialKind: 'trophy' }
    } },
    WORLD_ECONOMY: { worldModel: { npcGearDrops: false }, lootPerks: {},
      blackMarket: { procurementSinks: {} } },
    SERVER_ITEM_IDS: new Set(['ammo9', 'food', 'pistol', 'scrap', 'trophy', 'silver']),
    SERVER_WEAPONS: { pistol: { id: 'pistol', ammoType: 'ammo9', magSize: 8 }, fists: { id: 'fists' } },
    serverNpcWeaponDef: () => ({ id: 'pistol', ammoType: 'ammo9', magSize: 8 }),
    consumeNpcAmmo,
    livePlayersInRoom: () => [],
    serverNpcWalletMarks: () => 0,
    serverBurnNpcRewardWallet: () => false,
    serverCheckSettledNpcCurrency: () => false,
    serverNpcGearKind: id => id === 'pistol' ? 'firearm' : '',
    npcRemnantRows: (_config, gear) => gear.length ? [{ id: 'scrap', qty: 2 }] : [],
    sanitizeServerInventorySnapshot: rows => clone(rows || []),
    serverNpcIsNaturalCreature: enemy => enemy.naturalCreature === true,
    normalizeServerNaturalCreatureState: () => {},
    stripServerCreatureInventoryRows: rows => clone(rows || []),
    rewardMarket: {
      baseActivityMarks: () => 0,
      awardActivity: () => ({ replay: false, awards: [], supplies: [], loot: null })
    },
    serverBlackMarketStore: () => market,
    serverRoomTier: () => 1,
    roomLocation: () => ({}),
    locationPvpMode: () => 'peaceful',
    kromkaTiers: { enemyTier: () => 1 }, KROMKA_TIER_CONFIG: {},
    serverBlackMarketItemPrice: () => 1,
    serverPremiumMultiplier: () => 1,
    serverInventoryMergeRows: (before, additions) => {
      const result = clone(before || []);
      for (const row of additions || []) {
        const found = result.find(existing => existing.id === row.id);
        if (found) found.qty += row.qty;
        else result.push(clone(row));
      }
      return result;
    },
    serverMarkBlackMarketDirty: () => {},
    ZONE_RUNTIME: { cityOf: () => true },
    serverAuctionStore: () => ({}),
    serverPayMarketProceeds: () => {}, serverQueueMonetaryRecipient: () => {},
    serverGrantXp: () => {}, serverAfterEconomicCommit: () => {},
    io: { to: () => ({ emit: () => {} }) }, publicAuthoritativePlayerState: () => ({}),
    serverHasTrait: () => true, serverTalentLevel: () => 0,
    remnantShareMultiplier: () => 1,
    scavengerLoot: (_config, rows) => ({ changed: true,
      loot: [...clone(rows.filter(row => row.id !== 'trophy')), { id: 'trophy', qty: qty(rows, 'trophy') + 1 }] })
  });
  for (const name of ['serverNpcItemProofSnapshot', 'serverStageNpcItemTransition',
    'serverNpcRewardSupplyItem', 'serverNpcConsumeCombatAmmo',
    'serverSettleNpcReward', 'serverApplyNpcCorpseEconomy',
    'serverPrepareNpcCorpseLoot', 'applyEnemyProgressionLoot'])
    vm.runInContext(production(name), context);
  return { context, flows, receipts, market, player };
}

function helperContract() {
  assert.deepEqual(provenance.rows([{ id: 'silver', qty: 9 }, { id: 'scrap', qty: 2 },
    { id: 'scrap', qty: 3 }, { id: 'fists', qty: 1 }]), [{ id: 'scrap', qty: 5 }]);
  assert.deepEqual(provenance.positive([{ id: 'scrap', qty: 2 }],
    [{ id: 'scrap', qty: 4 }, { id: 'pistol', qty: 1 }]),
  [{ id: 'pistol', qty: 1 }, { id: 'scrap', qty: 2 }]);
  assert.deepEqual(provenance.conversion([{ id: 'pistol', qty: 1 }, { id: 'scrap', qty: 2 }],
    [{ id: 'scrap', qty: 4 }], id => id === 'pistol' ? 'firearm' : ''),
  { destroyed: [{ id: 'pistol', qty: 1 }], recycled: [{ id: 'scrap', qty: 2 }] });
  assert.equal(provenance.nextProof(null, [{ id: 'pistol', qty: 1 }],
    [{ id: 'pistol', qty: 1 }], false, 'same'), null);
}

function actualSpawn() {
  const r = runtime(), c = r.context;
  Object.assign(c, {
    ensureRoomWorld: () => {}, roomLocation: () => ({ id: 'zone', safe: false }),
    aliveEnemyCount: () => 0, serverEnemyTypeIndexByCreatureId: () => -1,
    SERVER_ENEMY_TYPES: [{ name: 'Raider', hp: 20, atk: 3, xp: 0, visual: 'npc' }],
    SERVER_RANDOM_ENEMY_TYPE_INDICES: [0], clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    serverEnemyTypeIndexByName: () => 0, applyServerEnemyVariant: type => type,
    rollServerEnemyVariant: () => 1, serverEnemyTierSpecies: () => null,
    findRoomSafeSpawnTile: () => ({ tx: 3, tz: 4 }),
    tileToWorld: (tx, tz) => ({ x: tx, z: tz }), roomTileDims: () => ({ w: 20, h: 20 }),
    serverEnemyModelKeyForIdentity: () => 'npc', serverDefaultFactionForEnemyType: () => 'raiders',
    serverNpcFactionSupply: () => ({ items: new Set(['water', 'ammo9', 'pistol']) }),
    rollServerNpcDefaultEquipment: () => ({ weapon: 'pistol' }),
    chooseFactionEquipment: () => ({ weapon: 'pistol' }),
    sanitizeServerNpcEquipment: equipment => equipment,
    serverEquipmentForTier: equipment => equipment,
    rollEnemyStartingInventoryServer: () => [{ id: 'ammo9', qty: 2 }],
    addServerNpcEquipmentLoot: loot => { loot.push({ id: 'pistol', qty: 1 }); return loot; },
    roomFactionHostilePlayerIds: () => [], createServerNpcProfile: () => ({ id: 'npc-seed' }),
    serverNpcPersonalInventory: () => [{ id: 'ammo9', qty: 5 }, { id: 'water', qty: 1 }],
    serverInventoryEnsureMinimumRows: (input, minimum) => {
      const output = clone(input);
      for (const row of minimum) {
        const found = output.find(value => value.id === row.id);
        if (found) found.qty = Math.max(found.qty, row.qty);
        else output.push(clone(row));
      }
      return output;
    },
    serverInventorySetRows: (input, id, count) => [...clone(input).filter(row => row.id !== id),
      ...(count > 0 ? [{ id, qty: count }] : [])],
    buildNpcEquipmentInventory: () => [{ id: 'pistol', qty: 1 }],
    NPC_PERSONAL_INVENTORY_VERSION: 2, NPC_INVENTORY_VERSION: 3, NPC_CAPS_INVENTORY_VERSION: 1,
    ENEMY_SENSE_INTERVAL_MS: 1000,
    npcSchedulePackageAt: () => null, npcScheduleLabel: () => '',
    makeServerEntityId: () => `enemy-${Math.random()}`,
    normalizeServerNaturalCreatureState: () => {}, ensureServerFriendlyNpcSocialState: () => {},
    serverRefreshNpcRetailWallet: () => {},
    roomEnemySet: (room, id, enemy) => { room.enemies.set(id, enemy); return true; },
    markRoomEnemyStructureDirty: () => {},
    serverRecordMonetaryFlow: () => {},
    serverRoomTier: () => 1,
    isRoomSpawnSafeTile: () => true,
    serverNaturalCreatureEquipment: () => ({ weapon: 'fists' }),
    rollServerNaturalCreatureLoot: () => []
  });
  vm.runInContext(production('spawnServerEnemy'), c);
  const room = { id: 'zone-room', locationId: 'zone', enemies: new Map(), rng: () => 0.5 };
  const fresh = c.spawnServerEnemy(room, { force: true, tx: 3, tz: 4, role: 'guard' });
  assert(fresh);
  assert.equal(qty(fresh.inventory, 'ammo9'), 5);
  assert.equal(qty(fresh.inventory, 'pistol'), 1);
  assert.equal(qty(fresh.inventory, 'water'), 1);
  assert.equal(r.flows.length, 1);
  assert.equal(qty(r.flows[0].world, 'ammo9'), 5);
  assert.equal(qty(r.flows[0].world, 'water'), 1);
  assert.equal(fresh.naturalFlowSettled, true);
  const restored = c.spawnServerEnemy(room, { force: true, tx: 3, tz: 4, role: 'guard',
    inventoryVersion: 3, inventory: [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 1 }] });
  assert(restored);
  assert.equal(qty(restored.inventory, 'ammo9'), 1, 'saved ammunition refilled');
  assert.equal(r.flows.length, 1, 'restored snapshot counted as fresh world supply');
  const repaired = c.spawnServerEnemy(room, { force: true, tx: 3, tz: 4, role: 'guard',
    inventoryVersion: 1, inventory: [{ id: 'ammo9', qty: 1 }] });
  assert(repaired);
  assert.equal(qty(r.flows[1].world, 'ammo9'), 4);
  assert.equal(qty(r.flows[1].world, 'water'), 1);
  assert.equal(qty(r.flows[1].world, 'pistol'), 1);
  const owner = { actorId: 'restored-owner', walletEpoch: 'restored-epoch',
    eventId: 'restored-receipt', sequence: 7, version: 1, reason: 'server_accounted',
    previous: [], next: [{ id: 'ammo9', qty: 1 }] };
  r.receipts.set(owner.eventId, clone(owner));
  const migrated = c.spawnServerEnemy(room, { force: true, tx: 3, tz: 4, role: 'guard',
    worldBattleActorId: owner.actorId, monetaryWalletEpoch: owner.walletEpoch,
    itemFlowProof: owner, inventoryVersion: 1, inventory: owner.next });
  assert.equal(migrated.worldBattleActorId, owner.actorId);
  assert.equal(migrated.monetaryWalletEpoch, owner.walletEpoch);
  assert.equal(migrated.itemFlowProof.sequence, 8, 'restored spawn reused an accepted item sequence');
  assert.equal(qty(migrated.itemFlowProof.previous, 'ammo9'), 1);
  assert.equal(qty(migrated.itemFlowProof.next, 'ammo9'), 5);
  assert.deepEqual(owner.previous, [], 'spawn mutated its saved proof');
  const pending = c.spawnServerEnemy(room, { force: true, tx: 3, tz: 4, role: 'guard',
    worldBattleActorId: owner.actorId, monetaryWalletEpoch: owner.walletEpoch,
    itemFlowProof: { ...owner, eventId: 'pending-spawn', sequence: 8, previous: owner.next,
      next: [{ id: 'ammo9', qty: 2 }] }, inventoryVersion: 1, inventory: [{ id: 'ammo9', qty: 2 }] });
  assert.equal(pending.itemFlowProof.sequence, 9);
  assert.equal(qty(pending.itemFlowProof.previous, 'ammo9'), 1, 'pending spawn lost its original owner baseline');
  const flowCount = r.flows.length;
  c.roomEnemySet = () => false;
  assert.equal(c.spawnServerEnemy(room, { force: true, tx: 3, tz: 4, role: 'guard' }), null);
  assert.equal(r.flows.length, flowCount, 'failed spawn emitted goods');
}

function ammoAndCorpse() {
  const r = runtime(), c = r.context;
  const enemy = { id: 'enemy-one', worldBattleActorId: 'world-one', monetaryWalletEpoch: 'epoch-one',
    x: 0, z: 0, hp: 0, maxHp: 20, dead: false, rewardBaseXp: 0,
    inventory: [{ id: 'silver', qty: 5 }, { id: 'pistol', qty: 1 },
      { id: 'ammo9', qty: 3 }, { id: 'scrap', qty: 2 }], loot: [] };
  c.serverStageNpcItemTransition(enemy, [], enemy.inventory,
    { world: provenance.rows(enemy.inventory) });
  assert.equal(r.flows.length, 1);
  assert.equal(qty(r.flows[0].world, 'ammo9'), 3);
  const ammo = c.serverNpcConsumeCombatAmmo(enemy, c.SERVER_WEAPONS.pistol, null, Date.now());
  assert.equal(ammo.consumed, 1);
  assert.equal(qty(r.flows[1].consumed, 'ammo9'), 1);
  assert.deepEqual(provenance.rows(enemy.itemFlowProof.previous), []);
  assert.equal(qty(enemy.itemFlowProof.next, 'ammo9'), 2);
  assert.equal(enemy.itemFlowProof.sequence, 2, 'pending local transitions must advance the actor sequence');
  const accepted = c.serverNpcItemProofSnapshot(enemy);
  assert.equal(accepted.actorId, 'world-one');
  assert.equal(accepted.walletEpoch, 'epoch-one');
  r.receipts.set(accepted.eventId, clone(accepted));
  enemy.dead = true;
  c.serverPrepareNpcCorpseLoot(enemy, { rng: () => 0 });
  assert.equal(qty(enemy.loot, 'scrap'), 4);
  assert.equal(qty(enemy.loot, 'ammo9'), 0);
  assert.equal(qty(r.flows[2].destroyed, 'pistol'), 1);
  assert.equal(qty(r.flows[2].recycled, 'scrap'), 2);
  assert.equal(qty(r.flows[3].destroyed, 'ammo9'), 2);
  assert.notEqual(enemy.itemFlowProof.eventId, accepted.eventId,
    'accepted actor item receipt was mutated by corpse conversion');
  assert.equal(qty(enemy.itemFlowProof.previous, 'ammo9'), 2);
  assert.equal(qty(enemy.itemFlowProof.next, 'scrap'), 4);
  assert.equal(enemy.itemFlowProof.sequence, 4, 'accepted and pending transitions must not reuse sequence');
  const count = r.flows.length;
  c.serverPrepareNpcCorpseLoot(enemy, { rng: () => 0 });
  assert.equal(r.flows.length, count, 'corpse/reward retry produced another item source or sink');
  const failed = { inventory: [{ id: 'ammo9', qty: 2 }], equipment: { weapon: 'pistol' },
    weapon: 'pistol', itemFlowProof: { eventId: 'existing', previous: [], next: [{ id: 'ammo9', qty: 2 }] } };
  const oldInventory = clone(failed.inventory), oldProof = clone(failed.itemFlowProof);
  c.serverRecordItemFlow = () => false;
  assert.throws(() => c.serverNpcConsumeCombatAmmo(failed, c.SERVER_WEAPONS.pistol), /no item-flow entry/);
  assert.deepEqual(failed.inventory, oldInventory, 'failed counter write consumed real NPC ammo');
  assert.deepEqual(failed.itemFlowProof, oldProof, 'failed counter write changed actor proof');
}

function onsiteBattleRoomOwnership() {
  const rooms = new Map(), battleRooms = [], partyRooms = [];
  const context = vm.createContext({ Date, Set, Map,
    normalizeLocationId: id => id,
    worldTransferId: id => id,
    sanitizeEncounterRoomId: (id, location) => id.startsWith(location + '#') ? id : '',
    getOrCreateRoom: (id, locationId) => {
      if (!rooms.has(id)) rooms.set(id, { id, locationId, sockets: new Set() });
      return rooms.get(id);
    },
    roomLocation: () => ({}), normalizeLocationPvpMode: mode => mode, locationPvpMode: () => 'peaceful',
    ensureWastelandSiteResourceNodes: () => false, refreshRoomWorldState: () => {},
    setupRandomEncounterRoom: room => battleRooms.push(room), ensureRoomWorld: () => {},
    setupWorldZoneBattleRoom: room => { partyRooms.push(room); return { ready: true }; },
    serverNpcIsNaturalCreature: () => false, NPC_INVENTORY_VERSION: 3,
    WASTELAND_SIM: {}, rooms,
    players: new Map()
  });
  for (const name of ['prepareWorldZoneTransferRoom', 'syncWorldOnsitePartyTransfers'])
    vm.runInContext(production(name), context);
  for (const roomId of ['oldDepot', 'oldDepot#site_depot']) {
    rooms.clear(); battleRooms.length = 0; partyRooms.length = 0;
    const zone = { id: 'onsite_depot', roomId, locationId: 'oldDepot', status: 'active',
      partyId: 'patrol', details: { simBattle: true, onsiteParty: true, actors: [] } };
    context.prepareWorldZoneTransferRoom(zone);
    context.syncWorldOnsitePartyTransfers({ worldZones: [zone], parties: {} });
    assert.equal(rooms.size, 1, 'onsite battle created a second physical NPC room');
    assert.equal(battleRooms[0], partyRooms[0]);
    assert.equal(battleRooms[0].id, roomId);
  }
  const isolated = context.prepareWorldZoneTransferRoom({ id: 'ambush', locationId: 'randomRuinedRoad', details: {} });
  assert.equal(isolated.id, 'randomRuinedRoad#ambush', 'ordinary encounters lost their isolated room');
}

function warehouseReplacement() {
  const r = runtime(), c = r.context;
  const now = Date.now();
  c.livePlayersInRoom = () => [r.player];
  c.rewardMarket.awardActivity = market => {
    market.stock.ammo9 -= 1;
    market.stock.pistol -= 1;
    return { replay: false, awards: [], supplies: [{ id: 'ammo9', qty: 1 }],
      loot: { itemId: 'pistol', condition: 70 } };
  };
  const enemy = { id: 'enemy-two', worldBattleActorId: 'world-two', monetaryWalletEpoch: 'epoch-two',
    x: 0, z: 0, hp: 0, maxHp: 20, dead: true, rewardBaseXp: 0,
    rewardContributions: { 'char-one': { damage: 20, at: now } },
    inventory: [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 2 }, { id: 'scrap', qty: 1 }], loot: [] };
  c.serverPrepareNpcCorpseLoot(enemy, { rng: () => 0 });
  assert.equal(enemy.rewardMarketSettled, true);
  assert.equal(r.market.stock.ammo9, 5);
  assert.equal(r.market.stock.pistol, 1);
  assert.equal(qty(enemy.loot, 'ammo9'), 1);
  assert.equal(qty(enemy.loot, 'pistol'), 1);
  assert.equal(qty(r.flows[0].destroyed, 'pistol'), 1);
  assert.equal(qty(r.flows[1].destroyed, 'ammo9'), 2);
  assert(!r.flows.some(flow => qty(flow.world, 'ammo9') || qty(flow.world, 'pistol')),
    'warehouse withdrawal was counted as newly produced goods');
  const count = r.flows.length;
  c.serverPrepareNpcCorpseLoot(enemy, { rng: () => 0 });
  assert.equal(r.flows.length, count);
}

function naturalPerk() {
  const r = runtime(), c = r.context;
  const enemy = { id: 'creature', naturalCreature: true, dead: true, hp: 0, maxHp: 10,
    inventory: [{ id: 'trophy', qty: 1 }], loot: [{ id: 'trophy', qty: 1 }],
    generatedNaturalLoot: [{ id: 'trophy', qty: 1 }],
    naturalFlowRecorded: [{ id: 'trophy', qty: 1 }], naturalFlowSettled: true };
  c.applyEnemyProgressionLoot({ rng: () => 0 }, enemy, {});
  assert.equal(qty(enemy.inventory, 'trophy'), 2);
  assert.equal(r.flows.length, 1);
  assert.equal(qty(r.flows[0].world, 'trophy'), 1);
  c.serverSettleNpcReward(enemy, { rng: () => 0 });
  assert.equal(r.flows.length, 1, 'natural perk reissued at corpse settlement');
}

helperContract();
actualSpawn();
onsiteBattleRoomOwnership();
ammoAndCorpse();
warehouseReplacement();
naturalPerk();
console.log('NPC item provenance OK: actual ammo, corpse conversion, warehouse replacement, perk and replay.');
