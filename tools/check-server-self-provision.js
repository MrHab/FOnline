#!/usr/bin/env node
'use strict';

// Execute production gathering inventory adapters, the complete station craft
// action, reload/shot wrappers, reward policy capture and the real joint journal.
// Scene geometry, progression presentation and transport remain fixture data.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const { runtime: playerRuntime, production } = require('./check-player-reward-telemetry');
const selfProvisionBasis = require('../src/server/self-provision-basis');
const rewardIncomeAttribution = require('../src/server/reward-income-attribution');
const rewardBudgetProduction = require('../src/server/reward-budget-production');
const rewardMarket = require('../src/server/reward-market');
const economicItemFlows = require('../src/server/economic-item-flows');
const factionMarket = require('../src/server/faction-market');
const cityAuctions = require('../src/server/city-auctions');
const criticalActions = require('../src/server/kromka-critical-actions');
const tiers = require('../src/server/kromka-tiers');
const { fieldRecipeCatalogIndexes } = require('../src/server/kromka-items');
const copy = value => JSON.parse(JSON.stringify(value));
const catalogs = tiers.readTieredCatalogs(path.join(__dirname, '../data'));
const recipes = fieldRecipeCatalogIndexes(catalogs.recipeCatalog);

function runtime() {
  const r = playerRuntime(), { c, p } = r;
  const location = { id: 'fixture', objects: [{ id: 'ammo_station', craftingStation: 'ammo_bench',
    worksiteId: 'fixture', position: { x: 0, z: 0 } }] };
  r.room.locationId = location.id; p.x = 0; p.z = 0;
  Object.assign(c, {
    selfProvisionBasis, rewardIncomeAttribution, economicItemFlows, rewardBudgetProduction,
    SERVER_ITEM_BASIS_FRAMES: new WeakMap(), serverRewardBudgetPolicyReady: true,
    serverCanonicalWeaponInventoryPresentation: player => Object.fromEntries(r.entries(player).map(entry => [entry.itemKey, 1])),
    SERVER_CRAFT_RECIPE_COSTS: recipes.costs, SERVER_CRAFT_RECIPE_OUTPUTS: recipes.outputs,
    SERVER_CRAFT_RECIPE_STATIONS: recipes.stations, KROMKA_FIELD_RECIPE_INDEXES: recipes,
    SERVER_ITEM_BASE_PRICES: c.KROMKA_ITEM_INDEXES.basePrices, SERVER_ARMOR_ITEMS: {},
    serverPlotsActive: () => false, normalizeLocationId: id => String(id || ''),
    roomLocation: () => location, locationTileDims: () => ({ w: 10, h: 10 }),
    serverCraftingObjectMatchesStation: (object, station) => object.craftingStation === station,
    serverLocationObjectWorldPoint: object => object.position,
    serverInteractionHasLineOfSight: () => true, serverLocationHasPlots: () => false,
    wastelandSitesForLocation: () => [r.world.sites.fixture], wastelandSiteIsEconomic: () => true,
    syncServerActionProgressionPlayer: player => player, serverClanBaseContextForPlayer: () => null,
    serverItemTierGroup: id => id, serverKromkaQuestById: () => null,
    refreshWastelandWarehouseRoomsForLocation: () => {},
    mergeAuthoritativeCharacterState: (previous, _client, player) => ({ ...previous,
      inventory: copy(player.inventory), equipment: copy(player.equipment), equipmentRuntime: copy(player.equipmentRuntime),
      serverCombat: copy(player.serverCombat), itemConditions: copy(player.itemConditions) })
  });
  for (const name of ['serverPublishRewardTelemetry', 'serverItemBasisActive', 'serverItemBasisSnapshot',
    'serverItemBasisOwner', 'serverStoreItemBasisOwner', 'serverWithItemBasis', 'serverReplacePlayerInventory',
    'serverRewardIncomeCommodity', 'serverRewardIncomeSourceKey', 'serverRegisterNpcIncomeSource', 'serverTakeNaturalIncomeSource',
    'serverCraftItemBasisAction', 'serverCaptureItemBasis', 'serverItemBasisQuantityDeltas',
    'serverItemBasisUseAction', 'serverItemBasisReloadAction', 'serverCraftStationFeeForRecipe',
    'serverCraftOutputQty', 'serverCraftInventoryRequirements', 'serverInventoryHasRequirements',
    'serverInventorySetRows', 'serverInventoryMergeRows', 'serverInventoryApplyCraftTransaction',
    'recordWastelandCraftingStationFee', 'serverRewardBudgetContext', 'serverPlanActivityMoneyBudget'])
    vm.runInContext(production(name), c);
  const captures = new Map(), capture = c.serverCaptureItemBasis;
  c.serverCaptureItemBasis = (value, eventId) => {
    const result = capture(value, eventId); captures.set(eventId, copy(result.proof)); return result;
  };
  const own = () => c.serverItemBasisOwner(r.savesDb.blackMarket.budgetTelemetry, p.characterId).state;
  function gather(id, qty = 1) { c.serverInventoryAdd(p, id, qty, { kind: 'gather' }); }
  function craft() {
    let result;
    c.serverRunWorldEconomicMutation([p], () => {
      result = c.recordWastelandCraftingStationFee({ recipeId: 'ammo9craft', station: 'ammo_bench',
        stationObjectId: 'ammo_station', locationId: 'fixture', fee: 1 }, p);
      assert(result.ok, JSON.stringify(result));
    });
    return result;
  }
  function award(eventId) {
    let result;
    c.serverRunWorldEconomicMutation([p], () => {
      c.serverSyncMonetaryLedger([p], true);
      const current = r.savesDb.blackMarket, staged = rewardMarket.stageTransaction(current, [], { deferReceipts: true });
      rewardMarket.attachMoneyBudgetPolicy(staged, c.serverPlanActivityMoneyBudget);
      result = rewardMarket.awardActivity(staged, c.WORLD_ECONOMY.blackMarket, { eventId, now: Date.now(),
        kind: 'mutant', creatureTypeId: 'dustling', tier: 1, mode: 'pve', baseMarks: 100, baseXp: 0,
        allowGear: false, participants: [{ id: p.characterId, contribution: 1 }] });
      if (!result.replay) {
        r.savesDb.blackMarket = rewardMarket.commitTransaction(staged, current);
        c.serverInventoryAdd(p, 'silver', result.awards[0].marks);
        c.persistActivePlayerState(p);
      }
    });
    return result;
  }
  return { ...r, captures, own, gather, craft, award };
}
function qty(r, id) { return r.c.serverInventoryQty(r.p.inventory, id); }
function goods(r, id, slot = 'bag') { return r.own()?.goods[JSON.stringify([slot, id])]; }
function savedOwner(saves, c, p) { return c.serverItemBasisOwner(saves.blackMarket.budgetTelemetry, p.characterId).state; }

function freshProductionAndRestart() {
  const r = runtime(); let restarted;
  try {
    const { c, p } = r, marks = qty(r, 'silver'), siteMarks = r.world.sites.fixture.stockpile.silver;
    r.gather('ore'); r.gather('wood');
    assert.equal(goods(r, 'ore').lots[0].cashBasisMicros, 0);
    assert.equal(goods(r, 'wood').lots[0].cashBasisMicros, 0);
    const crafted = r.craft(); assert.equal(crafted.output.id, 'ammo9'); assert.equal(crafted.output.qty, 8);
    assert.equal(crafted.fee, 1); assert.equal(qty(r, 'silver'), marks - 1);
    assert.equal(r.world.sites.fixture.stockpile.silver, siteMarks + 1);
    assert.equal(goods(r, 'ammo9').lots[0].cashBasisMicros, 1000000);
    assert.equal(r.own().pending.usedQty, 0, 'Craft inputs or fee were counted as combat use');
    const now = Date.now(); assert(c.serverApplyReload(p, {}, now).ok);
    assert.equal(qty(r, 'ammo9'), 0); assert.equal(p.serverCombat.weapons.ui_pistol_one.loaded, 8);
    assert.equal(goods(r, 'ammo9', 'mag:ui_pistol_one').lots[0].cashBasisMicros, 1000000);
    assert(r.shot('actual-paid-round', now + 100).ok);
    assert.equal(r.own().pending.usedQty, 1); assert.equal(r.own().pending.knownQty, 1);
    assert.equal(r.own().pending.cashBasisMicros, 125000);
    const cost = r.own().pending.cashBasisMicros, award = r.award('completed-production-one');
    assert.equal(award.replay, false);
    const captured = r.captures.get('completed-production-one');
    assert(captured, 'Actual reward policy did not capture the production episode');
    const measured = captured.current.find(row => row.ownerKey === p.characterId);
    assert.equal(measured.selfProvision.cashBasisMicros, cost); assert.equal(measured.selfProvision.knownQty, 1);
    assert.equal(measured.selfProvision.unknownQty, 0); assert.equal(measured.selfProvision.complete, true);
    assert.equal(measured.resources.ammo9, 1, 'Basis disagrees with accepted production resource use');
    assert.equal(r.own().pending.cashBasisMicros, 0); assert.equal(r.own().eventHead, 1);
    const durable = r.read('saves');
    assert.equal(savedOwner(durable, c, p).eventHead, 1);
    assert.equal(durable.characters[p.userId][p.characterId].state.serverCombat.weapons.ui_pistol_one.loaded, 7);
    assert.equal(durable.characters[p.userId][p.characterId].state.selfProvision, undefined,
      'Proof was stored in character state instead of the server sidecar');
    assert.equal(durable.accounts[p.userId].marks, qty(r, 'silver'));
    assert.equal(durable.blackMarket.receipts['completed-production-one'].eventId, 'completed-production-one');
    const accepted = copy(r.savesDb.blackMarket);
    assert(r.award('completed-production-one').replay); assert.equal(r.own().eventHead, 1);
    assert.deepEqual(copy(r.savesDb.blackMarket), accepted, 'Reward replay consumed a new episode or issued cash');

    restarted = runtime();
    const rr = restarted, saved = durable.characters[p.userId][p.characterId].state;
    Object.assign(rr.p, copy(saved), { inventory: [{ id: 'silver', qty: durable.accounts[p.userId].marks }, ...copy(saved.inventory)] });
    rr.savesDb.blackMarket = rewardMarket.attachCatalog(rewardMarket.normalizeState(durable.blackMarket,
      rr.c.WORLD_ECONOMY.blackMarket), catalogs.itemCatalog.items);
    assert.equal(rr.own().eventHead, 1); assert.equal(rr.own().pending.cashBasisMicros, 0);
    const old = copy(rr.own());
    const replayedEpisode = selfProvisionBasis.consumeEpisode(rr.own(),
      { ownerKey: rr.p.characterId, eventId: 'completed-production-one', eventHead: 1 });
    assert.equal(replayedEpisode.episode, null); assert.deepEqual(copy(rr.own()), old);
    assert(rr.shot('after-json-restart', now + 1000).ok);
    assert.equal(rr.own().pending.cashBasisMicros, 125000);
    assert.equal(rr.own().pending.knownQty, 1); assert.equal(rr.p.serverCombat.weapons.ui_pistol_one.loaded, 6);
  } finally { if (restarted) restarted.cleanup(); r.cleanup(); }
}

function unknownTransitionsAndGuards() {
  const r = runtime();
  try {
    const { c, p } = r;
    r.gather('ore', 3); r.gather('wood', 3);
    const first = r.own().epoch;
    c.serverInventoryAdd(p, 'silver', 1); c.serverInventoryAdd(p, 'scrap', 1);
    assert.equal(r.own().epoch, first + 2);
    assert.equal(goods(r, 'ore').lots[0].cashBasisMicros, 0); assert.equal(goods(r, 'wood').lots[0].cashBasisMicros, 0);
    const before = copy(p.inventory);
    c.serverReplacePlayerInventory(p, copy(p.inventory), { kind: 'unknown', touched: [{ id: 'ore', slot: 'bag' }] });
    assert.deepEqual(copy(p.inventory), before); assert.equal(goods(r, 'ore'), undefined);
    assert(goods(r, 'wood'), 'Equal-net ore replacement destroyed unrelated known wood');
    c.serverInventoryRemove(p, 'wood', 1); c.serverInventoryAdd(p, 'wood', 1);
    assert.equal(qty(r, 'wood'), 3); assert.equal(goods(r, 'wood'), undefined, 'Drop/pick retained consumed item provenance');

    const oldBook = r.savesDb.blackMarket, oldCopy = copy(oldBook), draft = copy(p);
    let calls = 0;
    assert(c.serverItemBasisActive(draft));
    c.serverWithItemBasis(draft, () => { calls++; c.serverInventoryAdd(draft, 'ore', 1, { kind: 'gather' }); return 'draft'; });
    assert.equal(calls, 1); assert.equal(qty(r, 'ore'), 3); assert.deepEqual(copy(r.savesDb.blackMarket), oldCopy);
    assert.equal(r.savesDb.blackMarket, oldBook);
    c.serverRewardBudgetPolicyReady = false; assert(c.serverItemBasisActive(p));
    c.serverWithItemBasis(p, () => { calls++; c.serverInventoryAdd(p, 'ore', 1, { kind: 'gather' }); });
    assert.equal(calls, 2); assert.equal(qty(r, 'ore'), 4);
    assert.equal(r.savesDb.blackMarket, oldBook); assert.deepEqual(copy(r.savesDb.blackMarket), oldCopy,
      'A not-ready wrapper created global proof despite its readiness guard');
    assert.equal(c.serverConsumeOwnedItem(p, 'scrap', 1), true, 'No-policy action recursed instead of completing once');
    // Existing use telemetry is independent of basis readiness; compare only
    // the guarded sidecar, not the pre-existing resource-use telemetry system.
    assert.deepEqual(copy(r.own()), copy(c.serverItemBasisOwner(oldBook.budgetTelemetry, p.characterId).state));
    c.serverRewardBudgetPolicyReady = true;
    assert.equal(c.SERVER_ITEM_BASIS_FRAMES.has(p), false);
  } finally { r.cleanup(); }
}

function journalFaultsAndCopyOnWrite() {
  for (const stage of ['before-journal', 'after-journal', 'before-world', 'before-saves']) {
    const r = runtime();
    try {
      const { c, p } = r;
      r.gather('ore'); r.gather('wood'); c.persistActivePlayerState(p);
      const acceptedBook = r.savesDb.blackMarket, accepted = copy(acceptedBook), beforeDisk = r.read('saves');
      const beforeWorld = r.read('world'), marks = qty(r, 'silver');
      r.fault(stage, true);
      if (stage === 'before-journal') {
        assert.throws(() => r.craft(), /before-journal failure/);
        assert.deepEqual(copy(acceptedBook), accepted, 'Unaccepted production mutated the accepted reward book');
        assert.deepEqual(r.read('saves'), beforeDisk, 'Pre-journal failure published staged proof or inventory');
        assert.deepEqual(r.read('world'), beforeWorld, 'Pre-journal failure published the station fee');
        assert.equal(r.store.needsRecovery(), false);
      } else {
        assert.doesNotThrow(() => r.craft()); assert.equal(r.store.needsRecovery(), true);
        assert.deepEqual(copy(acceptedBook), accepted, 'Prepared production mutated its older accepted book');
        let ran = false; r.fault('before-world', true);
        assert.throws(() => c.serverRunWorldEconomicMutation([p], () => { ran = true; }), /before-world/);
        assert.equal(ran, false, 'A second production operation ran before journal recovery');
      }
      r.clearFault();
      if (stage === 'before-journal') c.persistSaves({ audit: true }); else c.serverRequireStateRecovery();
      const durable = r.read('saves'), own = savedOwner(durable, c, p);
      assert.equal(durable.accounts[p.userId].marks, marks - 1);
      assert.equal(durable.characters[p.userId][p.characterId].state.inventory.find(row => row.id === 'ammo9').qty, 8);
      assert.equal(own.goods[JSON.stringify(['bag', 'ammo9'])].lots[0].cashBasisMicros, 1000000);
      assert.equal(r.read('world').sites.fixture.stockpile.silver, beforeWorld.sites.fixture.stockpile.silver + 1);
      assert.equal(r.store.needsRecovery(), false);
      assert.equal(r.store.recover(), false, 'One accepted intent was replayed twice');
      assert.equal(qty(r, 'silver'), marks - 1); assert.equal(qty(r, 'ammo9'), 8);
      assert.equal(c.SERVER_ITEM_BASIS_FRAMES.has(p), false);
    } finally { r.cleanup(); }
  }
}

function actualPurchases() {
  const r = runtime();
  try {
    const { c, p } = r, caravan = { id: 'caravan_fixture', ecologyCaravanMerchant: true };
    Object.assign(c, {
      locationPvpMode: () => 'pve', serverRewardMarketTrades: () => [],
      quoteBlackMarketSale: rewardMarket.quoteSale, applyBlackMarketSale: rewardMarket.applySale,
      serverValidateWeaponRuntimeRemoval: () => ({ ok: true, runtimeIds: [], ammoReturns: [] }),
      serverCaptureWeaponRuntimeRecords: () => [], serverFinalizeWeaponRuntimeRemoval: () => {},
      serverCarryCapacityAfterRuntimeRemovals: () => 100,
      serverBlackMarketTradeMarket: () => ({}), publicEnemy: actor => ({ id: actor.id }),
      scheduleServerPublicEventPersist: () => {}, refreshRoomWorldState: () => {}
    });
    for (const name of ['serverBlackMarketAccepts', 'serverBlackMarketItemPrice', 'serverRequestedWeaponRuntimeIds',
      'serverTradeRequestRows', 'serverWeaponRuntimeReturnedAmmoRows', 'serverBuildTradeInventory',
      'performServerBlackMarketSale']) vm.runInContext(production(name), c);
    r.savesDb.blackMarket.stock.ammo9 = [{ qty: 8, c: 100, source: 'fixture-paid-stock', t: Date.now() }];
    const config = c.WORLD_ECONOMY.blackMarket;
    rewardMarket.maintenanceProcurement(r.savesDb.blackMarket, config, c.serverBlackMarketItemPrice, Date.now());
    const buyQuote = rows => rewardMarket.buySupplies(rewardMarket.stageTransaction(r.savesDb.blackMarket,
      rows.map(row => row.id)), config, rows, 'pve', () => []);
    const buy = buyQuote([{ id: 'ammo9', qty: 2 }]); assert(buy.ok && buy.total > 0);
    const request = { buys: [{ id: 'ammo9', qty: 2 }], sells: [], marketRevision: r.savesDb.blackMarket.revision,
      expectedBuyTotal: buy.total, expectedSellTotal: 0 };
    const old = copy({ book: r.savesDb.blackMarket, inventory: p.inventory });
    const rejected = c.performServerBlackMarketSale(r.room, caravan, { ...request, expectedBuyTotal: buy.total + 1 }, p);
    assert.equal(rejected.ok, false);
    const actualRejected = copy({ book: r.savesDb.blackMarket, inventory: p.inventory });
    actualRejected.book.procurementReservations.asOf = old.book.procurementReservations.asOf;
    assert.deepEqual(actualRejected, old,
      'Rejected caravan price changed inventory, cash, stock or cost proof');
    const marks = qty(r, 'silver'); let result;
    c.serverRunWorldEconomicMutation([p], () => {
      result = c.performServerBlackMarketSale(r.room, caravan, request, p); assert(result.ok, JSON.stringify(result));
    });
    assert.equal(result.buyTotal, buy.total); assert.equal(qty(r, 'silver'), marks - buy.total);
    assert.equal(qty(r, 'ammo9'), 2); assert.equal(rewardMarket.stockCount(r.savesDb.blackMarket, 'ammo9'), 6);
    assert.equal(goods(r, 'ammo9').lots[0].cashBasisMicros, buy.total * 1000000,
      'Caravan cost was not bound to its actual accepted cash debit');
    assert.equal(r.read('saves').accounts[p.userId].marks, marks - buy.total);
    assert.equal(savedOwner(r.read('saves'), c, p).goods[JSON.stringify(['bag', 'ammo9'])].lots[0].cashBasisMicros,
      buy.total * 1000000);
    const now = Date.now(); assert(c.serverApplyReload(p, {}, now).ok); assert(r.shot('purchased-round', now + 100).ok);
    assert.equal(r.own().pending.cashBasisMicros, buy.rows[0].unitPrice * 1000000);
    assert.equal(r.own().pending.knownQty, 1);

    // The accepted combined trade includes a real sold material and bought
    // supply. Its ambiguous provenance is deliberately downgraded, while a
    // different physical magazine retains the earlier purchase proof.
    r.gather('ore');
    rewardMarket.noteDemand(r.savesDb.blackMarket, config, 'ore', 5, Date.now());
    const quoteBook = rewardMarket.stageTransaction(r.savesDb.blackMarket, ['ore', 'ammo9']);
    const sell = rewardMarket.quoteSale(quoteBook, config, [{ id: 'ore', qty: 1, conditions: [100], records: [] }],
      c.serverBlackMarketItemPrice, c.serverBlackMarketAccepts, { coefficient: config.caravanBuy.pve });
    assert(sell.ok, JSON.stringify(sell));
    assert(rewardMarket.applySale(quoteBook, config, sell, c.serverBlackMarketItemPrice).ok);
    const mixedBuy = rewardMarket.buySupplies(quoteBook, config, [{ id: 'ammo9', qty: 1 }], 'pve', () => []);
    assert(mixedBuy.ok);
    c.serverRunWorldEconomicMutation([p], () => {
      result = c.performServerBlackMarketSale(r.room, caravan, { buys: [{ id: 'ammo9', qty: 1 }],
        sells: [{ id: 'ore', qty: 1 }], marketRevision: r.savesDb.blackMarket.revision,
        expectedBuyTotal: mixedBuy.total, expectedSellTotal: sell.total }, p);
      assert(result.ok, JSON.stringify(result));
    });
    assert.equal(qty(r, 'ore'), 0); assert.equal(qty(r, 'ammo9'), 1);
    assert.equal(goods(r, 'ammo9'), undefined, 'Mixed trade invented a trusted acquisition cost');
    assert(goods(r, 'ammo9', 'mag:ui_pistol_one'), 'Mixed trade invalidated another physical custody');
    assert(c.serverConsumeOwnedItem(p, 'ammo9', 1));
    assert.equal(r.own().pending.unknownQty, 1, 'Unknown mixed trade quantity disappeared from use');
  } finally { r.cleanup(); }

  // This narrower receipt adapter verifies generic actual paid acquisition.
  // Its caller performs the fixture's real debit; it is not an auction test.
  const paid = runtime();
  try {
    const { c, p } = paid, marks = qty(paid, 'silver');
    c.serverRunWorldEconomicMutation([p], () => {
      assert(c.serverConsumeCost(p, { silver: 5 }));
      c.serverInventoryAdd(p, 'ore', 2, { kind: 'purchase', cashCostMicros: 5000000 });
      c.persistActivePlayerState(p);
    });
    assert.equal(qty(paid, 'silver'), marks - 5); assert.equal(goods(paid, 'ore').lots[0].cashBasisMicros, 5000000);
    assert(c.serverConsumeOwnedItem(p, 'ore', 1)); assert.equal(paid.own().pending.cashBasisMicros, 2500000);
  } finally { paid.cleanup(); }
}

function auctionFixture({ capacity = 100 } = {}) {
  const r = runtime(), { c, p } = r;
  r.savesDb.markets = cityAuctions.normalizeCityMarkets(null, null);
  const hubId = c.WORLD_ECONOMY.worldModel.cityAuctions ? 'fixture' : 'wasteland';
  const book = cityAuctions.cityBook(r.savesDb.markets, hubId);
  const location = { id: 'fixture', safe: true, name: 'Fixture market' };
  let handler, deliveryCapacity = capacity;
  Object.assign(c, {
    KROMKA_ITEM_CATALOG: catalogs.itemCatalog, KROMKA_ARTIFACT_CATALOG: {},
    KROMKA_AUCTION_RULES: c.WORLD_ECONOMY.auctions.rules,
    roomLocation: () => location, serverNearbyServiceActor: () => true,
    serverCityMarkets: () => r.savesDb.markets, serverAuctionStore: () => book,
    adoptLegacyShelf: cityAuctions.adoptLegacyShelf, cityAuctionRulesForSeller: cityAuctions.rulesForSeller,
    serverPlayerHasPremium: () => false, serverResidentTradePct: () => 0,
    serverSinTradedOnlyInExchange: () => false, serverItemProtectedFromPvpDrop: () => false,
    marketExpireOrders: factionMarket.expireOrders, marketSetupFee: factionMarket.setupFeeFor,
    marketPlaceBuyOrder: factionMarket.placeBuyOrder, marketPlaceSellOrder: factionMarket.placeSellOrder,
    marketTakeSellOrder: factionMarket.takeSellOrder, marketCreditShelfItems: factionMarket.creditShelfItems,
    marketShelfFor: factionMarket.shelfFor, marketCommitShelfClaim: factionMarket.commitShelfClaim,
    publicMarket: factionMarket.publicMarket, publicArtifactRecord: record => record,
    beginCriticalAction: criticalActions.beginCriticalAction, commitCriticalAction: criticalActions.commitCriticalAction,
    serverRestoreWeaponRuntimeRecords: () => {}, sanitizeArtifactLoadout: () => {},
    serverApplyDerivedVitals: () => {}, scheduleServerPublicEventPersist: () => {},
    emitAuthoritativePlayerState: () => {},
    serverLimitItemsByCarry: (player, _data, rows) => {
      let available = Math.max(0, deliveryCapacity - c.serverInventoryQty(player.inventory, 'ammo9'));
      return { items: rows.flatMap(row => {
        const count = row.id === 'ammo9' ? Math.min(row.qty, available) : row.qty;
        if (row.id === 'ammo9') available -= count;
        return count ? [{ ...row, qty: count }] : [];
      }), carry: {} };
    },
    socket: { id: p.id, on(event, callback) { assert.equal(event, 'auctionAction'); handler = callback; } }
  });
  c.KROMKA_ITEM_INDEXES.categories = Object.fromEntries(catalogs.itemCatalog.items.map(item => [item.id, item.category]));
  for (const name of ['serverAuctionRulesFor', 'serverMarketItemIsFungible', 'serverClaimAuctionShelf'])
    vm.runInContext(production(name), c);
  const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
  const start = source.indexOf("  socket.on('auctionAction',"), end = source.indexOf('\n  });', start);
  assert(start >= 0 && end > start, 'Production auction handler can be loaded');
  vm.runInContext(source.slice(start, end + '\n  });'.length), c);
  const rules = c.serverAuctionRulesFor(p);
  function sell(owner, qty, price) {
    // Seed custody through the real market engine; it owns these offered units.
    const result = factionMarket.placeSellOrder(book, { ownerCharacterId: owner, ownerName: owner,
      itemId: 'ammo9', category: 'ammo', qty, price, taxPct: rules.taxPct }, rules);
    assert(result.ok, JSON.stringify(result)); return result.order;
  }
  function act(data) {
    let result;
    c.serverRunWorldEconomicMutation([p], () => { handler(data, value => { result = copy(value); }); });
    assert(result, 'Production auction action acknowledged'); return result;
  }
  return { ...r, book, rules, sell, act, setCapacity(value) { deliveryCapacity = value; } };
}

function auctionPurchases() {
  const direct = auctionFixture();
  try {
    const r = direct, { c, p } = r, offered = r.sell('auction_seller_one', 3, 7), marks = qty(r, 'silver');
    const request = { action: 'buyNow', requestId: 'actual_buy_now', orderId: offered.id, qty: 2,
      expectedPrice: 7, deliverToInventory: true };
    const beforeQuote = copy({ inventory: p.inventory, book: r.book, telemetry: r.savesDb.blackMarket.budgetTelemetry || null });
    assert.equal(r.act({ ...request, expectedPrice: 8, requestId: 'wrong_quote' }).ok, false);
    assert.deepEqual(copy({ inventory: p.inventory, book: r.book, telemetry: r.savesDb.blackMarket.budgetTelemetry || null }),
      beforeQuote, 'Rejected auction quote changed cash, custody or basis');
    const bought = r.act(request); assert(bought.ok, JSON.stringify(bought));
    assert.equal(bought.cost, 14); assert.equal(qty(r, 'silver'), marks - 14); assert.equal(qty(r, 'ammo9'), 2);
    assert.equal(goods(r, 'ammo9').lots[0].cashBasisMicros, 14000000);
    assert.equal(r.book.orders[offered.id].qty, 1);
    const accepted = copy({ inventory: p.inventory, book: r.book, telemetry: r.savesDb.blackMarket.budgetTelemetry });
    assert(r.act(request).reused);
    assert.deepEqual(copy({ inventory: p.inventory, book: r.book, telemetry: r.savesDb.blackMarket.budgetTelemetry }), accepted,
      'Auction buyNow replay consumed new cash or changed provenance');
    const shelfPurchase = r.act({ action: 'buyNow', requestId: 'actual_buy_now_shelf', orderId: offered.id,
      qty: 1, expectedPrice: 7, deliverToInventory: false });
    assert(shelfPurchase.ok && shelfPurchase.shelved === 1);
    assert.equal(qty(r, 'silver'), marks - 21); assert.equal(qty(r, 'ammo9'), 2);
    assert.equal(goods(r, 'ammo9').lots[0].cashBasisMicros, 14000000,
      'Shelf custody was credited as an owned bag purchase');
    assert.equal(factionMarket.shelfFor(r.book, p.characterId).items[0].qty, 1);
    assert(c.serverConsumeOwnedItem(p, 'ammo9', 2));
    assert.equal(r.own().pending.cashBasisMicros, 14000000);
    const claimed = r.act({ action: 'claim', requestId: 'actual_claim_shelf' }); assert(claimed.ok);
    assert.equal(qty(r, 'ammo9'), 1); assert.equal(goods(r, 'ammo9'), undefined);
    assert(c.serverConsumeOwnedItem(p, 'ammo9', 1));
    assert.equal(r.own().pending.cashBasisMicros, 14000000); assert.equal(r.own().pending.unknownQty, 1,
      'A shelf claim invented a new paid acquisition receipt');
  } finally { direct.cleanup(); }

  const partial = auctionFixture({ capacity: 3 });
  try {
    const r = partial, { c, p } = r;
    r.sell('auction_seller_low', 2, 3); r.sell('auction_seller_high', 2, 4);
    const marks = qty(r, 'silver'), request = { action: 'buy', requestId: 'actual_two_fills',
      itemId: 'ammo9', qty: 6, price: 8, deliverToInventory: true };
    const setupFee = factionMarket.setupFeeFor(request.qty, request.price, r.rules);
    assert(setupFee > 0, 'Authored auction rules provide a real fee for the scenario');
    const bought = r.act(request); assert(bought.ok, JSON.stringify(bought));
    assert.equal(bought.boughtQty, 4); assert.equal(bought.restingQty, 2); assert.equal(bought.shelved, 1);
    assert.equal(bought.spent, 14); assert.equal(bought.escrow, 16); assert.equal(bought.setupFee, setupFee);
    assert.equal(qty(r, 'silver'), marks - 14 - 16 - setupFee); assert.equal(qty(r, 'ammo9'), 3);
    const feeFirst = Number(BigInt(setupFee) * 1000000n * 2n / 6n);
    const feeSecond = Number(BigInt(setupFee) * 1000000n / 6n);
    const expectedBasis = 10000000 + feeFirst + feeSecond;
    assert.deepEqual(copy(goods(r, 'ammo9').lots), [
      { qty: 2, cashBasisMicros: 6000000 + feeFirst }, { qty: 1, cashBasisMicros: 4000000 + feeSecond }
    ], 'Actual fill prices and one pro-rata fee share per delivered unit were not preserved');
    assert.equal(r.book.orders[bought.orderId].qty, 2); assert.equal(r.book.orders[bought.orderId].escrow, 16);
    assert.equal(factionMarket.shelfFor(r.book, p.characterId).items.reduce((n, row) => n + row.qty, 0), 1);
    assert.equal(savedOwner(r.read('saves'), c, p).goods[JSON.stringify(['bag', 'ammo9'])].qty, 3);
    const accepted = copy({ inventory: p.inventory, book: r.book, telemetry: r.savesDb.blackMarket.budgetTelemetry });
    assert(r.act(request).reused);
    assert.deepEqual(copy({ inventory: p.inventory, book: r.book, telemetry: r.savesDb.blackMarket.budgetTelemetry }), accepted);
    const escrowOnly = r.act({ action: 'buy', requestId: 'actual_escrow_only', itemId: 'ammo9', qty: 1,
      price: 1, deliverToInventory: true });
    assert(escrowOnly.ok && escrowOnly.boughtQty === 0 && escrowOnly.restingQty === 1);
    assert.equal(qty(r, 'ammo9'), 3);
    assert.equal(goods(r, 'ammo9').lots.reduce((n, row) => n + row.cashBasisMicros, 0), expectedBasis,
      'Unfilled escrow was credited to already delivered ammunition');
    assert(c.serverConsumeOwnedItem(p, 'ammo9', 3)); assert.equal(r.own().pending.cashBasisMicros, expectedBasis);
    r.setCapacity(100);
    assert(r.act({ action: 'claim', requestId: 'actual_partial_fill_claim' }).ok);
    assert.equal(qty(r, 'ammo9'), 1); assert.equal(goods(r, 'ammo9'), undefined);
    assert(c.serverConsumeOwnedItem(p, 'ammo9', 1));
    assert.equal(r.own().pending.cashBasisMicros, expectedBasis); assert.equal(r.own().pending.unknownQty, 1);
  } finally { partial.cleanup(); }
}

if (require.main === module) {
  freshProductionAndRestart(); unknownTransitionsAndGuards(); journalFaultsAndCopyOnWrite(); actualPurchases(); auctionPurchases();
  console.log('Server self-provision OK: actual gather adapters, complete station craft, exact 1-mark/8-round basis, paid caravan buy/rejection/mixed-trade invalidation, actual auction buyNow/two-fill partial delivery and pro-rata fee, escrow/shelf unknown, quote rejection/replay, generic paid receipt, reload/shot, real reward capture/replay, JSON restart, touched/drop/pick invalidation, unrelated/silver preservation, draft/readiness guards, accepted-book COW and real joint-journal failure/recovery once.');
}
module.exports = { runtime, production };
