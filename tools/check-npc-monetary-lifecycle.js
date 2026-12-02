'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const os = require('node:os');
const path = require('node:path');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const npc = require('../src/server/npc-inventory');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const naturalCreatureRetirement = require('../src/server/natural-creature-retirement');
const monetaryLedger = require('../src/server/monetary-ledger');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const { normalizeMarketStore, creditShelfSilver } = require('../src/server/faction-market');
const ephemeral = require('../src/server/ephemeral-money');
const rewardMarket = require('../src/server/reward-market');
const { loadWorldEconomy, npcRemnantRows } = require('../src/server/world-economy');
const kromkaTiers = require('../src/server/kromka-tiers');
const catalogs = kromkaTiers.readTieredCatalogs('data');
const items = catalogs.itemCatalog.items;
const byId = Object.fromEntries(items.map(item => [item.id, item]));
const economy = loadWorldEconomy('data/kromka/economy.json');
const source = fs.readFileSync('server.js', 'utf8');
const plain = value => JSON.parse(JSON.stringify(value));
function production(name) {
  const start = source.indexOf(`function ${name}(`);
  assert.ok(start >= 0, `Missing production function ${name}`);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}

function runtime({ world = { sites: {}, parties: {}, worldZones: [] }, openingRooms = [] } = {}) {
  let serial = 0;
  const players = [];
  const market = rewardMarket.attachCatalog(rewardMarket.normalizeState({}, economy.blackMarket), items);
  const savesDb = { market: normalizeMarketStore(null), monetaryLedger: monetaryLedger.initialize(collectMonetaryCustody({ world, rooms: openingRooms,
    accountMarksEnabled: false, isNaturalCreature: actor => actor.natural === true, now: 1 }), {}, 1) };
  const context = vm.createContext({ console, Object, Number, String, Array, Map, Set, Math, Date, crypto, structuredClone,
    savesDb, monetaryLedger, rewardMarket, npcRemnantRows, kromkaTiers,
    npcItemProvenance, naturalCreatureRetirement,
    serverEconomicMutationFrame: null,
    players: { get: id => players.find(player => player.id === id) },
    SERVER_PENDING_PLAYER_PERSISTENCE: new Set(),
    ...npc, WORLD_ECONOMY: economy, KROMKA_TIER_CONFIG: catalogs.config,
    KROMKA_ITEM_INDEXES: { byId }, SERVER_ITEM_IDS: new Set(items.map(item => item.id)),
    SERVER_WEAPONS: { pistol: { ammoType: 'ammo9' }, rifle: { ammoType: 'ammo556' }, knife: {}, fists: {} },
    SERVER_TRADER_PROFILES: {}, SERVER_RANDOM_ENEMY_TYPE_INDICES: [0],
    SERVER_ENEMY_TYPES: [{ name: 'Guard', hp: 100, xp: 10, atk: 5, visual: 'human' }],
    ENEMY_SENSE_INTERVAL_MS: 1000, ECONOMY_RULES: { randomLootTables: false },
    WASTELAND_SIM: { state: () => world, itemFlowReceipt: () => null, latestItemFlowReceipt: () => null }, OPEN_WORLD_ALIFE: { caravanRobberyRewards: {
      1: [{ id: 'silver', qty: 999 }, { id: 'medkit', qty: 1 }] } },
    clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    ensureRoomWorld: () => true, roomLocation: room => room,
    aliveEnemyCount: room => [...room.enemies.values()].filter(actor => !actor.dead).length,
    livePlayersInRoom: () => players, serverRoomTier: room => room.tier || 1,
    serverEnemyTypeIndexByCreatureId: () => -1, serverEnemyTypeIndexByName: () => 0,
    serverEnemyTierSpecies: () => '', applyServerEnemyVariant: type => type, rollServerEnemyVariant: () => null,
    findRoomSafeSpawnTile: (room, tx, tz) => room.blocked ? null : { tx, tz },
    tileToWorld: (tx, tz) => ({ x: tx, z: tz }), roomTileDims: () => ({ w: 30, h: 30 }),
    worldToTile: (x, z) => ({ tx: Math.round(x), tz: Math.round(z) }), serverNpcEquipmentSnapshot: equipment => equipment,
    isRoomSpawnSafeTile: () => true,
    serverNpcIsNaturalCreature: (type, options) => options.natural === true,
    stripServerCreatureInventoryRows: rows => rows.filter(row => row.id !== 'silver'),
    normalizeServerNaturalCreatureState: () => {}, serverNaturalCreatureEquipment: () => ({ weapon: 'fists' }),
    serverEnemyModelKeyForIdentity: () => 'human', serverDefaultFactionForEnemyType: (type, options) => options.faction || 'neutral',
    rollServerNpcDefaultEquipment: () => ({ weapon: 'fists' }), sanitizeServerNpcEquipment: row => row,
    serverEquipmentForTier: row => row, rollServerNaturalCreatureLoot: () => [], addServerNpcEquipmentLoot: () => {},
    roomFactionHostilePlayerIds: () => [], createServerNpcProfile: seed => ({ id: seed }),
    npcSchedulePackageAt: () => null, npcScheduleLabel: () => '', ensureServerFriendlyNpcSocialState: () => {},
    serverFactionKey: id => id, serverRefreshPersonalNpcTradeStock: actor => actor.traderStock || [],
    serverTradeShelfPrice: (_id, price) => price || 1, serverNpcTradeRefusedCategories: () => [],
    makeServerEntityId: () => `npc_${++serial}`, economicItemFlows: { naturalInput: () => false },
    serverBaseItemId: id => String(id || ''), serverItemStackLimit: id => byId[id]?.stackLimit || 9999,
    locationPvpMode: room => room.mode || 'pve', serverBlackMarketStore: () => market,
    ZONE_RUNTIME: { cityOf: id => id === 'settlement' }, serverAuctionStore: () => savesDb.market,
    marketCreditShelfSilver: creditShelfSilver,
    serverRecordItemFlow: input => rewardMarket.recordItemFlow(market, economy.blackMarket, input),
    serverBlackMarketItemPrice: id => byId[id]?.basePrice || 0,
    serverPremiumMultiplier: player => player.premium ? 1.5 : 1,
    serverInventoryAdd: (player, id, qty) => { player.inventory[id] = (player.inventory[id] || 0) + qty; },
    serverGrantXp: (player, xp) => { player.xp = (player.xp || 0) + xp; },
    publicAuthoritativePlayerState: player => player, io: { to: () => ({ emit: () => {} }) },
    serverMarkBlackMarketDirty: () => {}, dangerEcologyState: null,
    // This fixture asserts monetary custody; actual physical deletion and
    // restart witnesses are exercised in check-ephemeral-items.js.
    serverRetireLocalNpcItems: () => false,
    serverCloseCaravanTrade: () => {}, serverEcologyMemberHp: () => null,
    serverEcologyRoomsHolding: () => [], ecologySetGroupOffline: () => {}
  });
  for (const name of ['serverQueueEconomicParticipants', 'serverQueueMonetaryRecipient', 'serverAfterEconomicCommit', 'sanitizeServerInventorySnapshot', 'serverInventoryQty', 'serverInventorySetRows',
    'serverInventoryMergeRows', 'serverInventoryEnsureMinimumRows', 'serverNpcFactionSupply', 'serverNpcPersonalInventory',
    'serverNpcInventoryCaps', 'serverNpcSetInventoryCaps', 'serverNpcRetailWallet', 'serverRefreshNpcRetailWallet',
    'serverNpcPersonalBuyInterests', 'ensureServerFriendlyNpcSocialState', 'serverNpcFactionTradeContext', 'serverNpcTradeMarket',
    'rollEnemyStartingInventoryServer', 'serverRecordMonetaryFlow', 'serverPayMarketProceeds', 'serverNpcWalletMarks', 'serverCheckSettledNpcCurrency', 'serverNpcWalletCustody',
    'serverBurnNpcRewardWallet', 'serverBurnDiscardedNpcWallet', 'markRoomEnemyStructureDirty', 'roomEnemySet',
    'serverNpcItemProofSnapshot', 'serverStageNpcItemTransition', 'serverNpcRewardSupplyItem',
    'serverMonetaryActorSnapshot', 'serverSyncRetiringNpcWallets',
    'worldZoneActorSnapshotsFromRoom', 'serverOnsiteActorSnapshot', 'serverSyncNpcOwningWorldActors', 'serverSyncNpcMonetaryBurnProof',
    'roomEnemyDelete', 'clearRoomEnemies', 'spawnServerEnemy', 'serverNpcGearKind', 'serverApplyNpcCorpseEconomy',
    'serverSettleNpcReward', 'serverPrepareNpcCorpseLoot', 'serverEcologyReleaseRoom']) {
    vm.runInContext(production(name), context);
  }
  return { context, savesDb, world, players, market,
    room: id => ({ id, locationId: id, tier: 1, mode: 'pve', enemies: new Map(), rng: () => .5 }),
    audit(rooms) {
      const metrics = market.metrics;
      savesDb.monetaryLedger = monetaryLedger.syncCumulative(savesDb.monetaryLedger, {
        'world-sim': world.monetaryMetrics || { issued: 0, burned: 0, transferred: 0 },
        'reward-market': { issued: (metrics.issued || 0) + (metrics.procurementIssued || 0),
          burned: metrics.burned || 0, transferred: metrics.procurementTransferred || 0 }
      }, 20);
      return monetaryLedger.audit(savesDb.monetaryLedger, collectMonetaryCustody({ saves: savesDb, world, rooms,
        players, accountMarksEnabled: false, isNaturalCreature: actor => actor.natural === true, now: 20 }), 20).lastAudit;
    }
  };
}

// Final physical wallet is emitted once, after insertion; unused templates do
// not emit money and a failed preferred spawn owns nothing.
{
  const r = runtime(), room = r.room('fresh');
  r.context.serverNpcPersonalInventory({ id: 'unused' }, 'guard', 'neutral', { weapon: 'fists' });
  assert.equal(r.savesDb.monetaryLedger.totals.issued, 0);
  const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, role: 'guard', caps: 77 });
  assert.equal(r.context.serverNpcWalletMarks(actor), 77);
  assert.equal(r.savesDb.monetaryLedger.sources['npc-wallet-spawn'].totals.issued, 77);
  assert.equal(r.audit([room]).gap, 0);
  room.blocked = true;
  assert.equal(r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, requirePreferredSpawn: true }), null);
  assert.equal(r.savesDb.monetaryLedger.totals.issued, 77);
  room.blocked = false;
  const target = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, role: 'trainingTarget' });
  assert.equal(r.context.serverNpcWalletMarks(target), 0, 'Training prop generated spendable cash');
  assert.equal(r.savesDb.monetaryLedger.totals.issued, 77);
}

// Restore every supported saved schema without refilling cash. Version 0 may
// import its original scalar only when no positive physical cash row exists.
{
  const r = runtime(), room = r.room('restore');
  for (const version of [0, 1, 2, 3]) for (const cash of [0, 2]) {
    const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
      role: 'guard', authoredEquipment: { weapon: 'knife' }, inventoryVersion: version,
      inventory: cash ? [{ id: 'silver', qty: cash }] : [],
      ...(version ? { caps: 99 } : {}) });
    assert.equal(r.context.serverNpcWalletMarks(actor), cash, `Schema ${version} refilled a spent wallet`);
    if (version < npc.NPC_PERSONAL_INVENTORY_VERSION)
      assert.ok(actor.inventory.some(row => row.id !== 'silver'), 'Old physical loadout migration disappeared');
  }
  const legacy = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
    inventoryVersion: 0, inventory: [], caps: '19.9', traderCaps: 80 });
  assert.equal(r.context.serverNpcWalletMarks(legacy), 19);
  const original = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
    inventoryVersion: 0, inventory: [{ id: 'silver', qty: 2 }], caps: 99 });
  assert.equal(r.context.serverNpcWalletMarks(original), 2);
  for (const caps of [NaN, -1, 0]) {
    const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, inventory: [], inventoryVersion: 0, caps });
    assert.equal(r.context.serverNpcWalletMarks(actor), 0);
  }
  const natural = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, natural: true,
    inventory: [{ id: 'silver', qty: 50 }], inventoryVersion: 0, caps: 99 });
  assert.equal(r.context.serverNpcWalletMarks(natural), 0);
  assert.equal(r.savesDb.monetaryLedger.totals.issued, 0);
}

// One real death destroys its actual cash independently of the reward budget.
// With nobody participating, only the burn is recorded; retry cannot burn twice.
{
  const r = runtime(), room = r.room('death');
  const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 73 });
  actor.dead = true;
  r.context.serverPrepareNpcCorpseLoot(actor, room);
  assert.equal(r.savesDb.monetaryLedger.sources['npc-wallet-reward-conversion'].totals.burned, 73);
  assert.equal(r.market.metrics.issued || 0, 0);
  r.context.serverPrepareNpcCorpseLoot(actor, room);
  r.context.serverSettleNpcReward(actor, room);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 73);
  assert.equal(r.audit([room]).gap, 0);
  r.context.roomEnemyDelete(room, actor.id);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 73);
}

{
  const r = runtime(), room = r.room('caravan');
  const player = { id: 'socket', userId: 'user', characterId: 'char', x: 4, z: 4, inventory: {}, xp: 0 };
  r.players.push(player);
  const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 23 });
  Object.assign(actor, { dead: true, ecologyCaravanMerchant: true, ecologyCaravanRewardTier: 1,
    rewardBaseMarks: 10, rewardBaseXp: 2, rewardAllowGear: false,
    rewardContributions: { char: { damage: 100, at: Date.now() } } });
  r.context.serverPrepareNpcCorpseLoot(actor, room);
  assert.equal(r.savesDb.monetaryLedger.sources['npc-wallet-reward-conversion'].totals.burned, 23,
    'Robbery reward hint was burned as physical cash');
  assert.ok(player.inventory.silver > 0);
  const serialized = JSON.stringify({ actor, ledger: r.savesDb.monetaryLedger, market: r.market, player });
  r.context.serverPrepareNpcCorpseLoot(actor, room);
  assert.equal(JSON.stringify({ actor, ledger: r.savesDb.monetaryLedger, market: r.market, player }), serialized);
  assert.equal(r.audit([room]).gap, 0);

  const empty = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, inventory: [], inventoryVersion: 3 });
  Object.assign(empty, { dead: true, ecologyCaravanMerchant: true, loot: [{ id: 'silver', qty: 999 }],
    rewardAllowGear: false, rewardContributions: { char: { damage: 100, at: Date.now() } } });
  r.context.serverPrepareNpcCorpseLoot(empty, room);
  assert.equal(empty.rewardWalletMarks, 0);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 23, 'Spent inventory fell back to a virtual reward hint');
}

// Deletion and ecology release burn only disposable owners. Saved world and
// retail mirrors retain their actual custody; an unknown mirror fails closed.
{
  const world = { sites: { city: { retailMarkets: { shop: { key: 'shop', caps: 50 } } } },
    parties: { patrol: { actorSnapshots: [{ id: 'worldGuard', inventoryVersion: 3,
      inventory: [{ id: 'silver', qty: 30 }] }] } }, worldZones: [] };
  const r = runtime({ world }), room = r.room('cleanup');
  const retail = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
    caps: 50, traderMarketKey: 'shop', traderMarket: { siteId: 'city' } });
  const saved = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
    inventory: [{ id: 'silver', qty: 30 }], inventoryVersion: 3 });
  saved.worldBattleActorId = 'worldGuard';
  assert.equal(r.context.serverNpcWalletCustody(room, retail), 'persistent');
  assert.equal(r.context.serverNpcWalletCustody(room, saved), 'persistent');
  assert.equal(r.audit([room]).gap, 0);
  r.context.roomEnemyDelete(room, retail.id);
  r.context.roomEnemyDelete(room, saved.id);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 0);
  assert.equal(r.audit([room]).gap, 0);

  const local = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 17 });
  r.context.roomEnemyDelete(room, local.id);
  assert.equal(r.savesDb.monetaryLedger.sources['npc-wallet-despawn'].totals.burned, 17);
  assert.equal(r.context.roomEnemyDelete(room, local.id), false);
  const ecology = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 11 });
  Object.assign(ecology, { ecologyGroupId: 'group', ecologyMemberId: 'member' });
  room.ecologyGroupIds = new Set(['group']);
  r.context.dangerEcologyState = { groups: new Map([['group', { members: [] }]]) };
  r.context.serverEcologyReleaseRoom(room, 25);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 28);
  assert.equal(r.audit([room]).gap, 0);

  const doomed = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 9 });
  assert.equal(r.context.clearRoomEnemies(room), true);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 37);
  assert.equal(r.audit([room]).gap, 0);
  assert.equal(r.context.clearRoomEnemies(room), false);
  assert.equal(r.context.serverNpcWalletCustody(room, { worldBattleActorId: 'missing' }), 'unresolved');
  assert.equal(r.context.serverNpcWalletCustody(room, { traderMarketKey: 'missing' }), 'unresolved');
  assert.equal(r.context.serverNpcWalletMarks({ dead: true, inventory: [], loot: [{ id: 'silver', qty: 3 }] }), 3);
}

// Reward issuance includes overflow on a real auction shelf. Authored lair and
// boss-cache money is a budget hint, never an NPC wallet that can be burned.
{
  const r = runtime(), room = r.room('overflow');
  const cap = byId.silver.stackLimit;
  const player = { id: 'socket', userId: 'user', characterId: 'char', x: 4, z: 4,
    inventory: { silver: cap - 1 }, premium: true };
  r.players.push(player);
  r.savesDb.monetaryLedger = monetaryLedger.initialize(collectMonetaryCustody({ saves: r.savesDb,
    players: r.players, world: r.world, rooms: [room], accountMarksEnabled: false,
    isNaturalCreature: () => false, now: 1 }), {}, 1);
  for (const kind of ['lair', 'cache']) {
    const cache = { id: kind, dead: true, x: 4, z: 4, rewardEventId: kind,
      rewardActivityKind: kind, rewardBaseMarks: 10, rewardAllowGear: false, maxHp: 100,
      loot: [{ id: 'silver', qty: 500 }], rewardContributions: { char: { damage: 100, at: Date.now() } } };
    r.context.serverSettleNpcReward(cache, room);
    assert.equal(cache.rewardWalletMarks, 0);
  }
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 0, 'Reward hints generated fictitious cash burn');
  assert.equal(player.inventory.silver, cap);
  assert.ok(r.savesDb.market.shelves.char.silver > 0, 'Capped wallet lost its premium reward overflow');
  assert.equal(r.audit([room]).gap, 0);
}

// Retail mirrors always read their canonical purse, including zero. Changing
// the authoritative fixture tests display refresh, not transaction issuance.
{
  const world = { sites: { city: { retailMarkets: {
    zero: { key: 'zero', caps: 0 }, shop: { key: 'shop', caps: 50 }
  } } }, parties: {}, worldZones: [] };
  const r = runtime({ world }), room = r.room('retail');
  const zero = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, role: 'merchant',
    hostileToPlayer: false, caps: 0, traderMarketKey: 'zero', traderMarket: { siteId: 'city' } });
  assert.equal(zero.personalTrade, false, 'Empty stock turned a retail mirror into a personal wallet');
  assert.equal(r.context.serverNpcWalletMarks(zero), 0, 'Canonical zero market generated personal pocket money');
  const trader = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, role: 'merchant',
    hostileToPlayer: false, caps: 999, traderMarketKey: 'shop', traderMarket: { siteId: 'city' } });
  assert.equal(r.context.serverNpcWalletMarks(trader), 50, 'Authored scalar replaced an existing retail owner');
  assert.equal(r.savesDb.monetaryLedger.totals.issued, 0);
  assert.equal(r.audit([room]).gap, 0);
  // The canonical owner changes independently of a stale visible mirror.
  world.sites.city.retailMarkets.shop.caps = 63;
  assert.equal(r.context.serverNpcTradeMarket(trader, null, room).caps, 63);
  assert.equal(r.context.serverNpcWalletMarks(trader), 63);
  assert.equal(r.savesDb.monetaryLedger.totals.issued, 0, 'Mirror refresh emitted money again');
  world.sites.city.retailMarkets.shop.caps = 0;
  assert.equal(r.context.serverNpcTradeMarket(trader, null, room).caps, 0);
  assert.equal(r.context.serverNpcWalletMarks(trader), 0);
  assert.equal(r.savesDb.monetaryLedger.totals.burned, 0, 'Mirror refresh burned money owned by the site');

  // Personal wallets with a claimed market label are not silently overwritten:
  // there is no evidence that their actual transferred cash belongs to a site.
  const personal = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
    personalTrade: true, inventoryVersion: 3, inventory: [{ id: 'silver', qty: 9 }],
    traderMarketKey: 'zero', traderMarket: { siteId: 'city' } });
  assert.equal(r.context.serverNpcWalletMarks(personal), 9);
  assert.equal(r.context.serverRefreshNpcRetailWallet(personal), false);
}

// Real canonical world sync accepts the server proof before a reward commit,
// saves its wallet and burn together, and replays safely after a world restart.
{
  const tempParent = fs.realpathSync(os.tmpdir());
  const directory = fs.mkdtempSync(path.join(tempParent, 'roa-npc-money-'));
  let stateFile;
  const create = () => createWastelandSimulation({ stateFile,
    getGlobalMap: () => ({ grid: { cols: 1, rows: 1, cellPoints: 1, cellKm: 10 }, nodes: [], cells: { '0:0': {} } }),
    worldSimulationConfig: {}, sharedRewardMarket: true, itemIds: new Set(items.map(item => item.id)) });
  try {
    for (const kind of ['simBattle', 'onsiteParty', 'partyEncounter']) {
      stateFile = path.join(directory, `${kind}.json`);
      const sim = create(), world = sim.state();
      const canonical = { id: `world_${kind}`, faction: 'uprava', role: 'guard', side: 'defender',
        hp: 100, maxHp: 100, inventoryVersion: 3, inventory: [{ id: 'silver', qty: 30 }] };
      world.worldZones = [{ id: `zone_${kind}`, kind: 'battle', status: 'active', locationId: 'randomAshGrove',
        roomId: `room_${kind}`, details: { [kind]: true, actors: [canonical,
          { id: `buddy_${kind}`, faction: 'uprava', side: 'defender', hp: 100, maxHp: 100,
            inventoryVersion: 3, inventory: [] },
          { id: `enemy_${kind}`, faction: 'raiders', side: 'attacker', hp: 100, maxHp: 100,
            inventoryVersion: 3, inventory: [] }] } }];
      world.parties = {};
      const r = runtime({ world }), room = r.room(`room_${kind}`);
      room.worldZoneId = `zone_${kind}`;
      r.context.WASTELAND_SIM = sim;
      const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4,
        inventory: plain(canonical.inventory), inventoryVersion: 3 });
      Object.assign(actor, { worldBattleActorId: canonical.id, worldZoneId: room.worldZoneId, dead: true, hp: 0 });
      r.context.serverPrepareNpcCorpseLoot(actor, room);
      assert.equal(r.savesDb.monetaryLedger.totals.burned, 0, 'Canonical burn was counted again by the local ledger');
      assert.equal(actor.monetaryBurnProof.silver, 30);
      assert.deepEqual(plain(r.context.serverOnsiteActorSnapshot(actor).monetaryBurnProof), plain(actor.monetaryBurnProof));
      const proof = { ...actor.monetaryBurnProof };
      actor.monetaryBurnProof.silver = 29;
      assert.throws(() => r.context.serverSyncNpcMonetaryBurnProof(room, actor), /not been staged in its owning world/,
        'A mismatched canonical wallet allowed the server to proceed to reward persistence');
      assert.equal(world.monetaryMetrics.burned, 0);
      assert.equal(npc.rowQty(sim.worldZoneById(room.worldZoneId).details.actors.find(row => row.id === canonical.id).inventory, 'silver'), 30);
      actor.monetaryBurnProof = proof;
      assert.equal(r.context.serverSyncNpcMonetaryBurnProof(room, actor), true);
      assert.equal(world.monetaryMetrics.burned, 30);
      const owner = sim.worldZoneById(room.worldZoneId).details.actors.find(row => row.id === canonical.id);
      assert.equal(npc.rowQty(owner.inventory, 'silver'), 0);
      assert.equal(r.audit([room]).gap, 0);
      const resumed = create();
      assert.equal(resumed.state().monetaryMetrics.burned, 30);
      assert.equal(npc.rowQty(resumed.worldZoneById(room.worldZoneId).details.actors.find(row => row.id === canonical.id).inventory, 'silver'), 0);
      r.context.WASTELAND_SIM = resumed;
      assert.equal(r.context.serverSyncNpcMonetaryBurnProof(room, actor), true);
      assert.equal(resumed.state().monetaryMetrics.burned, 30, 'Server replay burned a canonical wallet twice');
    }
  } finally {
    const resolved = fs.realpathSync(directory);
    assert.equal(path.dirname(resolved), tempParent);
    assert.ok(path.basename(resolved).startsWith('roa-npc-money-'));
    fs.rmSync(resolved, { recursive: true, force: true });
  }
}

// Restart snapshot is a receipt of disposable holdings, not a second wallet.
// It excludes proven and ambiguous mirrors and survives normalization intact.
{
  const r = runtime(), room = r.room('restart');
  const actor = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 21 });
  const receipt = ephemeral.snapshot(new Map([[room.id, room]]), {
    custodyOf: r.context.serverNpcWalletCustody, marksOf: r.context.serverNpcWalletMarks, now: 30 });
  assert.equal(receipt.total, 21);
  assert.deepEqual(ephemeral.normalize(plain(receipt)), receipt);
  r.savesDb.monetaryLedger = monetaryLedger.normalize(plain(r.savesDb.monetaryLedger));
  r.context.serverRecordMonetaryFlow('npc-wallet-restart', { burned: receipt.total }, 40);
  room.enemies.clear();
  assert.equal(r.audit([room]).gap, 0);
  const replacement = r.context.spawnServerEnemy(room, { force: true, tx: 4, tz: 4, caps: 21 });
  assert.notEqual(replacement.id, actor.id);
  assert.equal(r.audit([room]).gap, 0);
}

console.log('NPC monetary lifecycle OK: actual final issuance, spent-schema restore, scalar precedence, conversion burn, robbery hints, no-player deaths, mirrored custody, ecology despawn and restart receipts.');
