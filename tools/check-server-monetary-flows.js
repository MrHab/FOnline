'use strict';

// Exercise the production adapters with real monetary and plot books. Geometry
// and transport are fixtures; no source-text assertion stands in for behaviour.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const ledger = require('../src/server/monetary-ledger');
const plots = require('../src/server/crafting-plots');
const lootBags = require('../src/server/loot-bags');
const siege = require('../src/server/siege-resolution');
const source = fs.readFileSync(require('node:path').join(__dirname, '../server.js'), 'utf8');
const plain = value => JSON.parse(JSON.stringify(value));
const amount = rows => (rows || []).filter(row => row.id === 'silver').reduce((sum, row) => sum + row.qty, 0);
const custody = total => ({ total, circulating: total, frozen: 0 });
function load(context, names) {
  for (const name of names) {
    const start = source.indexOf(`function ${name}(`);
    assert(start >= 0);
    vm.runInContext(source.slice(start, source.indexOf('\n}', start) + 2), context);
  }
}
function fixture(opening = 100) {
  const saves = { monetaryLedger: ledger.initialize(custody(opening)),
    kromkaClans: { clans: { a: { id: 'a', storage: {} }, b: { id: 'b', storage: {} } }, bases: {} } };
  const context = vm.createContext({ Math, Number, String, Object, Array, Date, JSON, Map, Set, crypto,
    players: new Map(), serverRewardBudgetPolicyReady: false,
    savesDb: saves, monetaryLedger: ledger, lootBags,
    SERVER_ITEM_IDS: new Set(['silver', 'ore', 'food', 'repairKit']),
    SERVER_WEAPONS: {},
    SERVER_GROUND_ITEM_TTL_MS: 1800000,
    serverBaseItemId: id => id, serverItemStackLimit: () => 100,
    sanitizeServerInventorySnapshot: rows => plain(rows || []),
    serverSinAccountFor: () => null, WORLD_ECONOMY: { accountSin: { itemId: 'blue' }, worldModel: { blackMarket: false } },
    KROMKA_ITEM_INDEXES: { basePrices: { ore: 10 } }, SERVER_REPAIRMAN_MIN_PRICE: 5, SERVER_REPAIRMAN_PRICE_PCT: .45,
    serverRecordItemFlow() {}, emitWorldContainersSnapshot() {},
    serverApplySiegeResolutionOnce: siege.applyResolutionOnce,
    KROMKA_SIEGE_CATALOG: { reward: { winnerSilver: 17 } }, KROMKA_CLAN_BASE_CATALOG: { bases: [] },
    persistSaves() {}, emitKromkaClanStateToAll() {}, emitKromkaSiegeStateToAll() {},
    serverEnsureCombatState: p => p.serverCombat ||= { weapons: {} },
    serverRepairmanTargets: () => [{ itemId: 'ore', runtimeId: '', condition: 20, cost: 7 }],
    serverSetPlayerItemCondition: (p, id, condition) => (p.itemConditions ||= {})[id] = condition,
    sanitizeCarrySnapshot() {},
    serverGroundDropStore: () => saves.groundDrops ||= {}, serverLootBagStore: () => saves.lootBags ||= {},
    scheduleServerGroundDropPersist() {}, sanitizeServerWeaponRuntimeRecord: record => record,
    serverAttachLootBags() {}, serverDecorateLootBag: bag => bag
  });
  load(context, ['serverReplacePlayerInventory', 'serverWithItemBasis', 'serverItemBasisActive', 'serverCraftItemBasisAction',
    'serverRecordRewardTelemetry', 'serverPlayerUseTelemetryId', 'serverRewardWearTelemetry', 'serverRepairmanPrice',
    'serverRecordPhysicalItemDestruction',
    'serverInventoryQty', 'serverInventoryAdd', 'serverInventoryRemove', 'serverExactLegacyMarks', 'serverRecordMonetaryFlow',
    'serverConsumeCost', 'serverGrantItems', 'serverSettleSiegePledges', 'serverFinalizeSiege', 'serverRepairmanRepair',
    'serverRemoveLootBag', 'cleanupGroundItems', 'sanitizeServerGroundDropRecord',
    'serverSyncRoomGroundDrops', 'serverRestoreRoomGroundDrops']);
  return { context, saves };
}
function balanced(f, total) {
  const report = ledger.audit(f.saves.monetaryLedger, custody(total)).lastAudit;
  assert.equal(report.gap, 0, JSON.stringify(report));
}

{
  const f = fixture(), p = { inventory: [{ id: 'silver', qty: 100 }, { id: 'ore', qty: 4 }] };
  assert.equal(f.context.serverConsumeCost(p, { silver: 5, ore: 99 }), false);
  assert.equal(f.saves.monetaryLedger.totals.burned, 0);
  assert.equal(f.context.serverConsumeCost(p, { silver: 13, ore: 2 }), true);
  balanced(f, amount(p.inventory));
  f.context.serverGrantItems(p, { silver: 30 });
  assert.equal(f.saves.monetaryLedger.totals.issued, 13, 'Stack overflow became phantom cash');
  balanced(f, amount(p.inventory));
  assert.equal(f.context.serverRepairmanRepair(p, {}).ok, true);
  assert.equal(f.saves.monetaryLedger.sources.repairman.totals.burned, 7);
  balanced(f, amount(p.inventory));
}
for (const status of ['cancelled', 'resolved']) {
  const f = fixture(), p = { inventory: [{ id: 'silver', qty: 100 }] };
  assert(f.context.serverConsumeCost(p, { silver: 50 }, { currencyKind: 'transfer', source: 'siege-pledges' }));
  assert.equal(f.saves.monetaryLedger.totals.burned, 0, 'Deposit burned before resolution');
  const event = { status, qualifiedAttackerClanId: 'b', challengers: [
    { clanId: 'a', pledge: { silver: 50 } }, { clanId: 'missing', pledge: { silver: 0 } }] };
  balanced(f, amount(p.inventory) + 50);
  assert(f.context.serverSettleSiegePledges(event, 1234));
  const refunded = status === 'cancelled' ? 50 : 25;
  assert.equal(f.saves.kromkaClans.clans.a.storage.silver, refunded);
  assert.equal(f.saves.monetaryLedger.totals.burned, 50 - refunded);
  balanced(f, amount(p.inventory) + refunded);
  const before = plain(f.saves.monetaryLedger);
  assert.equal(f.context.serverSettleSiegePledges(event, 1235), false);
  assert.deepEqual(plain(f.saves.monetaryLedger), before);
}
{
  const f = fixture(0);
  f.saves.kromkaClans.bases.base = { ownerClanId: 'a' };
  const event = { status: 'resolved', baseId: 'base', defenderClanId: 'a', winnerClanId: 'b', rewardClaims: {} };
  assert(f.context.serverFinalizeSiege(event, 1234).ok);
  assert.equal(f.saves.monetaryLedger.totals.issued, 17);
  balanced(f, 17);
  assert(f.context.serverFinalizeSiege(event, 1235).duplicate);
  assert.equal(f.saves.monetaryLedger.totals.issued, 17);
}
{
  const f = fixture(30), now = Date.now();
  const room = { id: 'room', groundItems: new Map([['drop', { id: 'drop', itemId: 'silver', qty: 11, createdAt: now - 1800001 }]]),
    lootBags: new Map(), containers: new Map() };
  const bag = { id: 'bag', loot: [{ id: 'silver', qty: 19 }], expiresAt: now - 1, createdAt: now - 1800001 };
  room.lootBags.set(bag.id, bag); room.containers.set(bag.id, bag);
  f.context.serverSyncRoomGroundDrops(room);
  assert.equal(room.groundItems.size + room.lootBags.size, 0);
  assert.equal(f.saves.monetaryLedger.totals.burned, 30);
  balanced(f, 0);
  f.context.serverRemoveLootBag(room, bag);
  f.context.serverSyncRoomGroundDrops(room);
  assert.equal(f.saves.monetaryLedger.totals.burned, 30, 'Cleanup counted its saved mirror again');
}
{
  const f = fixture(30), now = Date.now();
  f.saves.groundDrops = { room: [{ id: 'drop', itemId: 'silver', qty: 11, createdAt: now - 1800001 }] };
  f.saves.lootBags = { room: [{ id: 'bag', kind: 'sack', loot: [{ id: 'silver', qty: 19 }], createdAt: now - 1800001, expiresAt: now - 1 }] };
  const room = { id: 'room', groundItems: new Map(), lootBags: new Map(), containers: new Map() };
  assert.equal(f.context.serverRestoreRoomGroundDrops(room), 0);
  assert.equal(f.saves.monetaryLedger.totals.burned, 30);
  balanced(f, 0);
  assert.equal(f.context.serverRestoreRoomGroundDrops(room), 0);
  assert.equal(f.saves.monetaryLedger.totals.burned, 30, 'Expired saved cash burned again after restore');
}

for (const kind of ['tutorial', 'unleased', 'leased', 'site']) {
  const f = fixture(), p = { inventory: [{ id: 'silver', qty: 100 }], roomId: 'room', characterId: 'player', x: 0, z: 0 };
  const plotBook = plots.normalizeCraftingPlotState();
  const plot = { earned: 0 };
  const site = { id: 'site', stockpile: {} };
  const tutorial = kind === 'tutorial', usePlot = ['unleased', 'leased'].includes(kind);
  const loc = { id: tutorial ? 'tutorialCaravanYard' : 'city', objects: [{ id: tutorial ? 'yard_repair_bench' : 'station' }] };
  Object.assign(f.context, {
    rooms: new Map([['room', { locationId: loc.id }]]),
    SERVER_CRAFT_RECIPE_STATIONS: { recipe: 'kitchen' }, SERVER_CRAFT_RECIPE_OUTPUTS: { recipe: { id: 'food', qty: 1 } },
    serverCraftStationFeeForRecipe: () => 5, serverPlotsActive: () => true,
    normalizeLocationId: id => id, roomLocation: () => loc,
    serverCraftingObjectMatchesStation: () => true, serverLocationObjectWorldPoint: () => ({ x: 0, z: 0 }), locationTileDims: () => ({}),
    serverInteractionHasLineOfSight: () => true, serverLocationHasPlots: () => usePlot,
    ensurePlot: () => plot, serverCraftingPlotStore: () => plotBook, SERVER_ITEM_BASE_PRICES: { food: 10 },
    plotCraftFee: () => ({ fee: 5, payee: kind === 'leased' ? 'owner' : '' }),
    WASTELAND_SIM: { state: () => ({ sites: { site } }), save() {} },
    wastelandSitesForLocation: () => [site], wastelandSiteIsEconomic: () => true,
    syncServerActionProgressionPlayer: player => player, KROMKA_FIELD_RECIPE_INDEXES: { byId: {} },
    syncServerInventorySnapshot() {}, serverCraftInventoryRequirements: () => ({ silver: 5 }), serverCraftOutputQty: () => 1,
    serverClanBaseContextForPlayer: () => null,
    serverInventoryApplyCraftTransaction: () => ({ ok: true, inventory: [{ id: 'silver', qty: 95 }, { id: 'food', qty: 1 }],
      output: { id: 'food', qty: 1 }, requirements: { silver: 5 } }),
    serverInventoryWeightWithEquipment: () => 0, serverCarryCapacity: () => 100,
    rollPlotReturns: () => [], plotReturnRate: () => 0, serverCityRefinesRecipe: () => false,
    economicItemFlows: { netConsumed: rows => rows }, serverItemTierGroup: () => '', SERVER_REPAIRABLE_ITEM_IDS: new Set(),
    publicAuthoritativePlayerState: player => player, creditPlotPayout: plots.creditPayout,
    recordUnleasedPlotCraftFee: plots.recordUnleasedCraftFee, serverDeliverPlotPayout() {},
    scheduleServerPublicEventPersist() {}, publicPlot: () => ({}), refreshWastelandWarehouseRoomsForLocation() {}
  });
  load(f.context, ['recordWastelandCraftingStationFee']);
  const crafted = f.context.recordWastelandCraftingStationFee({ recipeId: 'recipe', station: 'kitchen', fee: 5,
    stationObjectId: loc.objects[0].id }, p);
  assert(crafted.ok, JSON.stringify(crafted));
  f.saves.monetaryLedger = ledger.syncCumulative(f.saves.monetaryLedger, { plots: plotBook.metrics });
  const frozen = Object.values(plotBook.payouts).reduce((sum, value) => sum + value, 0);
  balanced(f, amount(p.inventory) + frozen + Number(site.stockpile.silver || 0));
  assert.equal(f.saves.monetaryLedger.totals.burned, ['tutorial', 'unleased'].includes(kind) ? 5 : 0);
}
console.log('Server monetary flows OK: actual costs/capped grants, repairs, siege deposit/refund/burn/once-only victory, live and saved TTL removal, and tutorial/unleased/leased/site crafting fees.');
