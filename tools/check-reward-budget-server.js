#!/usr/bin/env node
'use strict';

// Exercise the production policy binding and accepted audit cache. Authored
// setup/transport are fixtures; reward allocation, physical supply evidence,
// custody/audits and the joint file journal are the real implementations.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const rewardMarket = require('../src/server/reward-market');
const rewardBudgetControl = require('../src/server/reward-budget-control');
const rewardBudgetTelemetry = require('../src/server/reward-budget-telemetry');
const rewardBudgetProduction = require('../src/server/reward-budget-production');
const rewardBudgetServerView = require('../src/server/reward-budget-server-view');
const selfProvisionBasis = require('../src/server/self-provision-basis');
const rewardIncomeAttribution = require('../src/server/reward-income-attribution');
const monetaryLedger = require('../src/server/monetary-ledger');
const auction = require('../src/server/faction-market');
const cityAuctions = require('../src/server/city-auctions');
const plots = require('../src/server/crafting-plots');
const tiers = require('../src/server/kromka-tiers');
const items = require('../src/server/kromka-items');
const { premiumActive } = require('../src/server/account-sin');
const { locationObjectTags } = require('../src/server/location-collision');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const ROOT = path.join(__dirname, '..'), HOUR = 3600000;
const START = Math.ceil(Date.now() / HOUR) * HOUR;
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const recipeIndexes = items.fieldRecipeCatalogIndexes(catalogs.recipeCatalog);
const itemIndexes = items.itemCatalogIndexes(catalogs.itemCatalog);
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
function production(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing production function ${name}`);
  return source.slice(start, end + 2);
}

function fixture({ medkitPrice = null } = {}) {
  const r = createRuntime(), c = r.context;
  let now = START;
  class Clock extends Date { static now() { return now; } }
  const city = auction.normalizeMarketStore();
  const rules = cityAuctions.rulesForSeller(economy.auctions);
  const rawAsks = new Map([['ammo9', 2], ['ore', 1], ['wood', 1], ['medicine', 1], ['chemicals', 1], ['metalBar', 1]]);
  const recipe = recipeIndexes.byId.medkitcraft, produced = recipe.output.qty;
  const inputs = Object.entries(recipe.inputs).reduce((sum, [id, qty]) => {
    assert(rawAsks.has(id), `Missing physical medkit input offer: ${id}`);
    return sum + qty * rawAsks.get(id);
  }, 0);
  const stationFee = plots.plotCraftFee(null, economy.plots, 'maker_medkit',
    itemIndexes.basePrices.medkit * produced, recipe.silverFee, START).fee;
  const batchCost = inputs + stationFee;
  const viableMedkitPrice = Math.ceil(batchCost / produced / (1 - rules.taxPct - rules.setupFeePct)) + 1;
  const gross = produced * viableMedkitPrice;
  assert(gross - auction.setupFeeFor(produced, viableMedkitPrice, rules) - Math.floor(gross * rules.taxPct) > batchCost,
    'The supplied medkit quote must pay actual public production and ordinary sale fees with positive margin');
  assert(2 * viableMedkitPrice < 100 * (1 - economy.blackMarket.treasuryShare),
    'Two patients must remain affordable within the activity personal cash budget');
  for (const [itemId, price] of [...rawAsks, ['medkit', medkitPrice ?? viableMedkitPrice]]) {
    const result = auction.placeSellOrder(city, { ownerCharacterId: `maker_${itemId}`, itemId,
      qty: 500, price, category: 'materials' }, rules, START);
    assert(result.ok, result.error);
  }
  Object.assign(c, { Date: Clock, path, WORLD_ECONOMY: economy, rewardBudgetTelemetry,
    rewardBudgetProduction, rewardBudgetServerView, selfProvisionBasis, rewardIncomeAttribution, kromkaTiers: tiers,
    KROMKA_TIER_CONFIG: catalogs.config, KROMKA_ITEM_CATALOG: catalogs.itemCatalog,
    KROMKA_FIELD_RECIPE_INDEXES: recipeIndexes, SERVER_CRAFT_RECIPE_OUTPUTS: recipeIndexes.outputs,
    SERVER_ITEM_BASE_PRICES: itemIndexes.basePrices, SERVER_WEAPONS: {},
    SERVER_ITEM_IDS: new Set(catalogs.itemCatalog.items.map(item => item.id)),
    BLACK_MARKET_VERSION: rewardMarket.VERSION, normalizeBlackMarketState: rewardMarket.normalizeState,
    SERVER_REWARD_TELEMETRY_CONFIGS: new WeakMap(), SERVER_REWARD_TELEMETRY_ACTORS: new Map(),
    SERVER_REWARD_BUDGET_AUDITS: new WeakMap(), SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
    serverRewardBudgetPolicyReady: true, serverBlackMarketDirty: false,
    GLOBAL_MAP: { sitePlacement: 'unity-authored' },
    ZONE_RUNTIME: { cities: () => [{ locationId: 'settlement' }] },
    LOCATIONS: { settlement: { id: 'settlement', kind: 'settlement', objects: [
      { id: 'ammo_station', model: 'craftStationAmmo', station: 'ammo_bench' },
      { id: 'chem_station', model: 'craftStationChem', station: 'chem_station' }
    ] } },
    plotCraftFee: plots.plotCraftFee, stationEffects: plots.stationEffects, marketSetupFee: auction.setupFeeFor,
    cityAuctionRulesForSeller: cityAuctions.rulesForSeller, sinPremiumActive: premiumActive,
    normalizeLocationId: value => String(value || ''), locationObjectTags,
    scheduleServerPublicEventPersist: () => {}, serverKromkaQuestById: () => null,
    // These actors have no weapons, talents, learned skill or resident bonus.
    serverEnsureCombatState: p => p.serverCombat || { weapons: {} },
    serverEquippedWeaponRuntimeEntries: () => [], serverSkillNorm: () => 0,
    serverTalentLevel: () => 0, serverResidentTradePct: () => 0
  });
  const constantsStart = source.indexOf('const SERVER_CRAFT_STATION_TOKENS =');
  const constantsEnd = source.indexOf('function serverCraftStationFeeForRecipe(', constantsStart);
  vm.runInContext(source.slice(constantsStart, constantsEnd), c);
  const modelKeysStart = source.indexOf('const SERVER_CRAFT_STATION_MODEL_KEYS =');
  const modelKeysEnd = source.indexOf('function serverCraftingObjectMatchesStation(', modelKeysStart);
  vm.runInContext(source.slice(modelKeysStart, modelKeysEnd), c);
  for (const name of ['serverRewardTelemetryConfig', 'serverPublishRewardTelemetry', 'serverRecordRewardTelemetry', 'serverBlackMarketStore',
    'serverCaptureItemBasis', 'serverItemBasisOwner', 'serverStoreItemBasisOwner',
    'serverRewardBudgetContext', 'serverRewardBudgetActor', 'serverRewardBudgetStationFee',
    'serverRewardBudgetSnapshot', 'serverPlanActivityMoneyBudget', 'serverRewardBudgetLoadedSnapshot',
    'serverCanonicalWeaponInventoryPresentation', 'serverRuntimeItemKey', 'serverCraftStationFeeForRecipe',
    'serverCraftOutputQty', 'serverCraftingObjectStationIds', 'serverCraftingObjectText',
    'serverCraftingObjectMatchesStation', 'serverPlayerProfessionXp', 'serverProfessionXpOf',
    'serverProfessionTierRefusal', 'serverPlayerHasPremium', 'serverAuctionRulesFor',
    'serverPlotsActive', 'serverLocationHasPlots', 'serverMarkBlackMarketDirty'])
    vm.runInContext(production(name), c);
  r.savesDb.markets = { books: { settlement: city } };
  r.savesDb.craftingPlots = plots.normalizeCraftingPlotState({}, economy.plots);
  r.savesDb.sinExchange = { metrics: { issued: 0, burned: 0, transferred: 0 } };
  r.savesDb.accounts[r.player.userId].premiumUntil = START + 24 * HOUR;
  for (const p of [r.player, r.second]) {
    p.inventory.push({ id: 'ammo9', qty: 100 }, { id: 'medkit', qty: 100 });
    p.professionXp = {}; p.skillRanks = {}; p.talentRanks = {};
  }
  // Invoke the real normalization + policy attachment, then capture a complete
  // opening after all fixture stores exist. No audit object is fabricated.
  c.serverBlackMarketStore(START);
  r.world.rewardBudgetEvents = 0;
  r.savesDb.monetaryLedger = monetaryLedger.initialize(c.serverMonetaryCustody(), c.serverMonetaryCounterSources(), START);
  delete r.savesDb.economyObservation;
  c.serverMonetaryAuditAt = 0;
  c.persistSaves({ audit: true });
  assert.equal(r.savesDb.monetaryLedger.lastAudit.coverageComplete, true,
    JSON.stringify(r.savesDb.monetaryLedger.lastAudit));
  assert.equal(r.savesDb.monetaryLedger.lastAudit.reconciled, true);
  const participants = () => [r.player, r.second].map(p => ({ id: p.characterId, contribution: 1,
    marksMultiplier: c.serverPlayerHasPremium(p) ? 1.5 : 1,
    xpMultiplier: c.serverPlayerHasPremium(p) ? 1.5 : 1 }));
  function activity(eventId, resource = 'ammo9', overrides = {}) {
    return { eventId, now, kind: 'enemy', tier: 1, mode: 'peaceful', baseMarks: 100,
      baseXp: 37, allowGear: false, participants: participants(), ...overrides };
  }
  function use(key, resource = 'ammo9') {
    for (const p of [r.player, r.second]) {
      const before = c.serverInventoryQty(p.inventory, resource);
      assert(before > 0);
      c.serverInventoryRemove(p, resource, 1);
      assert.equal(c.serverInventoryQty(p.inventory, resource), before - 1);
      assert(c.serverRecordRewardTelemetry(p, 'recordUse', {
        acceptedOperationId: `${key}_${p.characterId}`, items: [{ id: resource, qty: 1 }] }, now));
    }
  }
  function award(input) {
    return c.serverRunWorldEconomicMutation([r.player, r.second], () => {
      const current = c.serverBlackMarketStore(), staged = rewardMarket.stageTransaction(current, [], { deferReceipts: true });
      const result = rewardMarket.awardActivity(staged, economy.blackMarket, input);
      if (!result.replay) {
        for (const row of result.awards) {
          const p = [r.player, r.second].find(p => p.characterId === row.id);
          c.serverInventoryAdd(p, 'silver', row.marks);
          p.xp = (p.xp || 0) + row.xp;
          c.persistActivePlayerState(p);
        }
        r.savesDb.blackMarket = rewardMarket.commitTransaction(staged, current);
        c.SERVER_BLACK_MARKET_NORMALIZED.add(staged);
        r.world.rewardBudgetEvents++;
        r.sim.save(true);
        c.persistSaves();
      }
      return result;
    });
  }
  function setTime(value) {
    now = value;
    c.persistSaves({ audit: true });
  }
  function warm() {
    let last;
    for (let n = 0; n <= 10; n++) {
      setTime(START + n * HOUR / 10);
      use(`warm_${n}`);
      last = award(activity(`warm_${n}`));
      assert.equal(r.savesDb.monetaryLedger.lastAudit.reconciled, true);
    }
    assert(last.budget < 100, JSON.stringify(last.budgetPolicy));
    return last;
  }
  return Object.assign(r, { city, c, use, award, activity, warm, setTime, now: () => now,
    medkitQuote: { price: medkitPrice ?? viableMedkitPrice, inputs, stationFee, produced, batchCost } });
}

// The former8-mark fixture cannot finance the repriced public station. Keep
// this conservative rejection before restoring a viable quote in fresh runs.
{
  const r = fixture({ medkitPrice: 8 });
  try {
    r.warm(); const reserved = r.savesDb.blackMarket.budgetControl.window.reserved;
    r.use('medkit_unprofitable', 'medkit');
    const unsupported = r.award(r.activity('medkit_unprofitable', 'medkit'));
    assert.equal(unsupported.budget, 100);
    assert.equal(unsupported.budgetPolicy.status, 'authored-fallback');
    assert(unsupported.budgetPolicy.unresolvedItems.some(row => row.id === 'medkit'
      && row.reason === 'maker-production-unconfirmed'), JSON.stringify(unsupported.budgetPolicy));
    assert.equal(r.savesDb.blackMarket.budgetControl.window.reserved, reserved,
      'An unprofitable supply quote reserved new control promises');
  } finally { r.cleanup(); }
}

// Accepted monetary history drives the production binding below author100.
// The actual profile/route, output quantity, physical station and fee adapters
// all participate; XP and the original cash/premium allocation stay exact.
{
  const r = fixture();
  try {
    const reward = r.warm(), book = r.savesDb.blackMarket;
    assert.equal(reward.authoredBudget, 100);
    assert.equal(reward.budget, 97);
    assert.equal(reward.budgetPolicy.factorBps, 9750);
    assert.equal(reward.budgetPolicy.incomeAttributionUsed, false);
    assert.equal(reward.funding, 19);
    assert.equal(reward.awards.reduce((n, a) => n + a.baseMarks, 0), 78);
    for (const row of reward.awards) {
      const premium = row.id === r.player.characterId;
      assert.equal(row.marks, Math.floor(row.baseMarks * (premium ? 1.5 : 1)));
      assert.equal(row.xp, Math.floor(row.baseXp * (premium ? 1.5 : 1)));
    }
    const baseline = rewardMarket.awardActivity(rewardMarket.normalizeState({}, economy.blackMarket, START),
      economy.blackMarket, r.activity('warm_10'));
    assert.deepEqual(reward.awards.map(a => [a.id, a.xp]), baseline.awards.map(a => [a.id, a.xp]));
    const profile = rewardBudgetProduction.buildCombatProfile({ items: catalogs.itemCatalog.items });
    const declaredProfile = r.c.serverRewardTelemetryConfig().profiles[profile.profileKey];
    assert.deepEqual(declaredProfile,
      rewardBudgetTelemetry.normalizeConfig(economy.blackMarket.budgetTelemetry).profiles[profile.profileKey]);
    for (const id of profile.profile.resources) assert(declaredProfile.resources.includes(id),
      `Native combat consumption is absent from the authored profile: ${id}`);
    for (const id of declaredProfile.resources) assert(itemIndexes.byId[id], `Profile references a retired/unknown item: ${id}`);
    assert.equal(reward.budgetPolicy.profileHash, r.c.serverRewardTelemetryConfig().profileHash);
    assert.match(reward.budgetPolicy.routeKey, /peaceful/);
    assert.equal(book.budgetControl.window.reserved,
      reward.awards.reduce((n, row) => n + row.marks, 0) + reward.funding);
    assert.equal(book.metrics.procurementIssued, 0);
    assert.equal(r.savesDb.monetaryLedger.lastAudit.gap, 0);
    assert.equal(r.read('world').rewardBudgetEvents, 11);
    const before = clone(book), wallets = [r.player, r.second].map(p => clone(p.inventory));
    const replay = r.award(r.activity('warm_10'));
    assert.equal(replay.replay, true);
    assert.deepEqual(clone(r.savesDb.blackMarket), before);
    assert.deepEqual([r.player, r.second].map(p => clone(p.inventory)), wallets);

    // Read the exact production quote view. Generic empty plots charge15% of
    // the authored batch value: ceil(8*2*.15)=3; two actual raw inputs cost2.
    // An absent physical station cannot be replaced by that plot/recipe data.
    r.use('inspect_physical_quote');
    const quoteBook = r.savesDb.blackMarket;
    const input = r.activity('inspect_physical_quote'), context = r.c.serverRewardBudgetContext(input);
    const captured = rewardBudgetTelemetry.captureActivity(quoteBook.budgetTelemetry, {
      ownerKeys: input.participants.map(p => p.id), eventId: input.eventId,
      routeKey: context.routeKey, profileKey: context.profileKey, now: r.now()
    }, r.c.serverRewardTelemetryConfig());
    assert.equal(captured.proof.complete, true);
    const quoteBefore = clone({ book: quoteBook, city: r.city, actors: [r.player, r.second], plots: r.savesDb.craftingPlots });
    const snapshot = r.c.serverRewardBudgetSnapshot(quoteBook, input, context, captured.proof, r.now());
    assert.equal(snapshot.unresolvedItems.length, 0);
    assert.equal(snapshot.allocations[0].makerProduced, 8);
    assert.equal(snapshot.allocations[0].makerTotalCost, 5);
    assert.equal(snapshot.supplies[0].makerUnitCostMicros, 625000);
    assert.equal(snapshot.supplies[0].makerNetPriceMicros, 2000000);
    assert.deepEqual(clone({ book: quoteBook, city: r.city, actors: [r.player, r.second], plots: r.savesDb.craftingPlots }), quoteBefore);
    const objects = r.c.LOCATIONS.settlement.objects;
    r.c.LOCATIONS.settlement.objects = objects.filter(row => row.station !== 'ammo_bench');
    const absent = r.c.serverRewardBudgetSnapshot(quoteBook, input, context, captured.proof, r.now());
    assert.equal(absent.supplies.length, 0);
    assert.equal(absent.unresolvedItems[0].reason, 'maker-production-unconfirmed');
    r.c.LOCATIONS.settlement.objects = objects;
    assert(r.award(input).budget < 100);

    // A raw-material shortage disables this route admission. A supported aid
    // route continues under the same global pressure and physical city view.
    const reservedBeforeMissing = r.savesDb.blackMarket.budgetControl.window.reserved;
    for (const [id, order] of Object.entries(r.city.orders)) if (order.itemId === 'ore') delete r.city.orders[id];
    r.use('missing_ore');
    const missing = r.award(r.activity('missing_ore'));
    assert.equal(missing.budget, 100);
    assert.equal(missing.budgetPolicy.status, 'authored-fallback');
    assert(missing.budgetPolicy.unresolvedItems.some(row => row.id === 'ammo9'));
    const reserved = r.savesDb.blackMarket.budgetControl.window.reserved;
    assert.equal(reserved, reservedBeforeMissing, 'Local fallback reserved new control promises');
    r.use('medkit_ok', 'medkit');
    const supplied = r.award(r.activity('medkit_ok', 'medkit'));
    assert(supplied.budget < 100, JSON.stringify(supplied.budgetPolicy));

    // A source absent from the reviewed manifest freezes all routes, even
    // though its money is fully present and the arithmetic audit reconciles.
    r.c.serverInventoryAdd(r.player, 'silver', 7);
    r.c.serverRecordMonetaryFlow('unreviewed-test-source', { issued: 7 }, r.now());
    r.c.persistActivePlayerState(r.player);
    r.c.persistSaves({ audit: true });
    assert.equal(r.savesDb.monetaryLedger.lastAudit.reconciled, true);
    assert.equal(r.savesDb.monetaryLedger.lastAudit.coverageComplete, false);
    r.use('global_freeze', 'medkit');
    const frozen = r.award(r.activity('global_freeze', 'medkit'));
    assert.equal(frozen.budget, 100);
    assert.equal(frozen.budgetPolicy.reason, 'coverage-incomplete');
  } finally { r.cleanup(); }
}

// An audit restored after a rejected save can be older than the staged policy.
// The live binding preserves the authored reward until a coherent audit lands.
{
  const r = fixture();
  try {
    r.warm();
    const acceptedLedger = r.savesDb.monetaryLedger;
    r.setTime(START + HOUR + 60000);
    r.use('advance_control'); r.award(r.activity('advance_control'));
    r.savesDb.monetaryLedger = acceptedLedger;
    r.use('audit_behind');
    const result = r.award(r.activity('audit_behind'));
    assert.equal(result.budget, 100);
    assert.equal(result.budgetPolicy.reason, 'audit-behind-control');
    assert.equal(r.savesDb.monetaryLedger.lastAudit.reconciled, true);
  } finally { r.cleanup(); }
}

// A warming decision retains the first sample/evaluatedAt of the hour, while
// its continuity check advances. A restored accepted audit must cover that
// latest check too; malformed control remains forensic state, never a reset.
{
  const r = fixture();
  try {
    r.use('cold_first');
    const first = r.award(r.activity('cold_first'));
    assert.equal(first.budgetPolicy.reason, 'warming-up');
    const acceptedLedger = r.savesDb.monetaryLedger;
    r.setTime(START + 30000);
    r.use('cold_newer');
    const newer = r.award(r.activity('cold_newer'));
    assert.equal(newer.budgetPolicy.reason, 'warming-up');
    const control = r.savesDb.blackMarket.budgetControl;
    assert.equal(control.evaluatedAt, START);
    assert.deepEqual(control.samples.map(row => row.at), [START]);
    assert.equal(control.custodyContinuity.checkedAt, START + 30000);
    assert.equal(control.custodyContinuity.lastValidAt, START + 30000);

    function acceptedFallback(eventId, reason, overrides = {}) {
      r.use(eventId);
      const beforeControl = clone(r.savesDb.blackMarket.budgetControl);
      const beforeIssued = r.savesDb.blackMarket.metrics.issued;
      const wallets = new Map([r.player, r.second].map(p => [p.characterId, r.savesDb.accounts[p.userId].marks]));
      const input = r.activity(eventId, 'ammo9', overrides);
      const expected = rewardMarket.previewActivityMoney(r.savesDb.blackMarket, economy.blackMarket, input, 100);
      const result = r.award(input);
      assert.equal(result.budget, 100);
      assert.equal(result.budgetPolicy.reason, reason);
      assert.equal(result.budgetPolicy.noNewControlReservation, true);
      assert.deepEqual(clone(r.savesDb.blackMarket.budgetControl), beforeControl,
        'Fallback must not advance or reset control samples, continuity or reservations');
      assert.equal(result.funding, expected.funding);
      assert.equal(r.savesDb.blackMarket.metrics.issued - beforeIssued, expected.actualPersonal);
      assert.deepEqual(result.awards.map(row => [row.id, row.marks]), expected.awards.map(row => [row.id, row.marks]));
      for (const player of [r.player, r.second]) {
        const award = result.awards.find(row => row.id === player.characterId);
        assert.equal(r.savesDb.accounts[player.userId].marks, wallets.get(player.characterId) + award.marks);
      }
      assert(r.savesDb.blackMarket.receipts[eventId], 'The normal authored award still commits its receipt');
    }

    r.savesDb.monetaryLedger = acceptedLedger;
    acceptedFallback('cold_audit_behind', 'audit-behind-control');
    r.savesDb.monetaryLedger = acceptedLedger;
    acceptedFallback('cold_historical', 'historical-budget-preserved', { now: START + 10000 });
    r.setTime(START + 30000);
    r.savesDb.blackMarket.budgetControl = { ...r.savesDb.blackMarket.budgetControl,
      custodyContinuity: { ...r.savesDb.blackMarket.budgetControl.custodyContinuity, scopeKey: 'malformed' } };
    acceptedFallback('cold_malformed_continuity', 'control-state-unconfirmed');

    // Reject an unbounded saved history before extracting/spreading its time
    // heads. The native schema cap is338; malformed forensic state must remain
    // unchanged while an ordinary authored award still commits normally.
    const oversizedControl = count => ({ ...clone(control), samples: Array.from({ length: count }, (_, index) => ({
      ...clone(control.samples[0]), at: START - count + index + 1
    })) });
    r.savesDb.blackMarket.budgetControl = oversizedControl(400);
    acceptedFallback('cold_oversized_history', 'control-state-unconfirmed');

    // A much larger raw history used to overflow Math.max(...rawTimes) before
    // reaching native validation. Execute the real binding directly to avoid
    // journaling this deliberately invalid200k-row fixture to disk.
    const directControl = oversizedControl(200000);
    const directState = { ...r.savesDb.blackMarket, budgetControl: directControl };
    const directInput = r.activity('cold_unbounded_direct');
    const directSamples = directControl.samples, beforeIssued = directState.metrics.issued;
    const direct = r.c.serverPlanActivityMoneyBudget({ state: directState, input: directInput,
      eventId: directInput.eventId, authoredBudget: 100,
      previewMoney: budget => rewardMarket.previewActivityMoney(directState, economy.blackMarket, directInput, budget) });
    assert.equal(direct.moneyBudget, 100);
    assert.equal(direct.meta.reason, 'control-state-unconfirmed');
    assert.equal(direct.meta.noNewControlReservation, true);
    assert.equal(directState.budgetControl, directControl);
    assert.equal(directControl.samples, directSamples);
    assert.equal(directSamples.length, 200000);
    assert.equal(directState.metrics.issued, beforeIssued, 'Planning alone must not issue an award');
  } finally {
    // Remove only this fixture's named files; retain any unexpected evidence.
    for (const file of Object.values(r.files)) for (const candidate of [file, `${file}.tmp`])
      if (fs.existsSync(candidate)) fs.unlinkSync(candidate);
    fs.rmdirSync(path.dirname(r.files.saves));
  }
}

// Reject before prepare, or accept a journal whose world component cannot yet
// publish. Retry/recovery/restart preserve one reward, one cost head and one
// reservation together with the owning wallets and actual world snapshot.
for (const stage of ['before-journal', 'before-world']) {
  const r = fixture();
  try {
    r.warm();
    r.setTime(START + HOUR + 60000);
    r.use(`fault_${stage}`);
    const input = r.activity(`fault_${stage}`), savedBefore = r.read('saves');
    const events = r.read('world').rewardBudgetEvents;
    r.fault(stage, true);
    if (stage === 'before-journal') assert.throws(() => r.award(input), /before-journal/);
    else {
      assert.doesNotThrow(() => r.award(input));
      assert.equal(r.store.needsRecovery(), true);
    }
    const staged = clone(r.savesDb.blackMarket), wallets = [r.player, r.second].map(p => clone(p.inventory));
    assert(staged.receipts[input.eventId].budget < 100);
    assert.equal(r.read('world').rewardBudgetEvents, events);
    assert.equal(r.read('saves').blackMarket.metrics.issued, savedBefore.blackMarket.metrics.issued);
    r.clearFault();
    if (stage === 'before-journal') {
      r.c.persistSaves({ audit: true });
      assert.equal(r.award(input).replay, true);
    } else {
      const restartedStore = createKromkaStateStore({ fs, journalFile: r.files.journal,
        usersFile: r.files.users, savesFile: r.files.saves, worldFile: r.files.world, durableIntent: true,
        writeJsonAtomic(file, value) {
          fs.writeFileSync(`${file}.tmp`, JSON.stringify(value)); fs.renameSync(`${file}.tmp`, file);
        } });
      assert.equal(restartedStore.recover(), true);
    }
    const saved = r.read('saves');
    assert.equal(r.read('world').rewardBudgetEvents, events + 1);
    assert.deepEqual(saved.blackMarket.budgetControl, staged.budgetControl);
    assert.deepEqual(saved.blackMarket.budgetTelemetry, staged.budgetTelemetry);
    assert.deepEqual([r.player, r.second].map(p => clone(p.inventory)), wallets);
    for (const p of [r.player, r.second]) assert.equal(saved.accounts[p.userId].marks,
      r.c.serverInventoryQty(p.inventory, 'silver'));
    assert.equal(saved.monetaryLedger.lastAudit.reconciled, true);
    assert.equal(saved.monetaryLedger.lastAudit.gap, 0);
    // Start the production book binding from JSON, with the process audit cache
    // empty. The durable receipt must bypass policy and accepted-use capture.
    Object.assign(r.savesDb, saved);
    r.c.SERVER_REWARD_BUDGET_AUDITS = new WeakMap();
    r.c.SERVER_BLACK_MARKET_NORMALIZED = new WeakSet();
    const restarted = r.c.serverBlackMarketStore(r.now());
    assert.equal(typeof restarted._moneyBudgetPolicy, 'function');
    const before = clone(restarted);
    const replay = rewardMarket.awardActivity(restarted, economy.blackMarket, input);
    assert.equal(replay.replay, true);
    assert.equal(replay.budget, staged.receipts[input.eventId].budget);
    assert.deepEqual(clone(restarted), before);
  } finally { r.cleanup(); }
}
console.log('Production server reward budgets OK: real store/policy/audit cache, accepted60-minute telemetry and money history, city books + physical stations/output/fees, repriced viable medkit quote and unprofitable8-mark rejection, author100→97, XP/80:20/premium, local raw-input fallback, unknown-source global freeze, audit-behind guard and joint-journal fault/retry/restart replay without double permission.');
