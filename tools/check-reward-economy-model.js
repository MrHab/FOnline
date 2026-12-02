'use strict';

// Behavioral contracts of the cohort model. This runs the real market, plot,
// death/bag modules and server formulas; it is not a network/load benchmark.
const assert = require('node:assert/strict');
const model = require('./simulate-reward-economy');
const reward = require('../src/server/reward-market');
const plots = require('../src/server/crafting-plots');
const bags = require('../src/server/loot-bags');
const clone = value => JSON.parse(JSON.stringify(value));
const sum = rows => rows.reduce((n, row) => n + row, 0);
const options = { name: 'contract', online: [100], premiumShare: .5, producerShare: .35,
  rareProducers: true, seed: 17 };
function fixture(extra = {}) { return model.createModel({ ...options, ...extra }); }
function worldItems(state, owner, rows, condition = 100) {
  for (const row of rows) model.addGoods(state[owner], row.id, row.qty, condition);
  reward.recordItemFlow(state.book, model.config, { world: rows }, state.now);
}
function currency(state) { return model.conservation(state).outstandingMoney; }

// Overrides are owned by each model. Interleaving their phases cannot swap a
// module-global config underneath another book, and protected rules stay fixed.
{
  const canon = clone(model.config);
  const a = fixture({ rewardConfigOverrides: { speciesMarks: { dustling: 9 }, dropChance: .1 } });
  const b = fixture();
  assert.equal(a.routes[0].baseMarks, 9); assert.equal(b.routes[0].baseMarks, model.config.speciesMarks.dustling);
  assert.equal(a.rewardConfig.treasuryShare, .2);
  assert.deepEqual(a.rewardConfig.tierMoney, model.config.tierMoney);
  assert.deepEqual(a.rewardConfig.dangerMoney, model.config.dangerMoney);
  model.step(a, 100); model.step(b, 100);
  const baseline = model.simulate(options);
  assert.deepEqual(model.conservation(b), baseline.money);
  assert.ok(a.book.metrics.issued < b.book.metrics.issued);
  assert.deepEqual(clone(model.config), canon);
  assert.throws(() => fixture({ rewardConfigOverrides: { treasuryShare: .5 } }), /unsupported offline override/);
}

// The late Polygon/tier expansions and recipe skill/talent output formulas
// must be evaluated too. Baseline zero-skill quantities/condition are exactly
// unchanged, so this optional skilled-profile adapter does not retune the
// already completed 48h population report.
{
  const baseline = fixture().craftProfile;
  for (const recipe of model.recipes.values()) {
    assert.equal(model.production.craftOutputQty(recipe.id, baseline), recipe.output.qty);
    const item = model.items.get(recipe.output.id);
    assert.equal(model.production.outputCondition(item.id, baseline), item.conditionMode === 'none' ? 100 : 82);
  }
  const state = fixture({ stationOwnership: { own: 1 }, craftProfile: { repairNorm: .5, scienceNorm: .5,
    talentRanks: { weaponSmith: 1, armorTraining: 1, engineer: 1 }, residentBonuses: { repairCostPct: -.25 } } });
  assert.equal(model.production.outputCondition('polygonFlareGun01', state.craftProfile), 94);
  assert.equal(model.production.outputCondition('polygonFlareGun01T5', state.craftProfile), 94);
  assert.equal(model.production.outputCondition('leatherT5', state.craftProfile), 92);
  assert.equal(model.production.outputCondition('boots', state.craftProfile), 87, 'armor membership was guessed from category');
  assert.equal(model.production.fieldRepairRestore(state.craftProfile, 'polygonFlareGun01'), 85);
  const qty = model.production.craftOutputQty('ammo9craft', state.craftProfile);
  assert.equal(qty, model.recipes.get('ammo9').output.qty + 3);
  state.work = 100; state.gather = 100;
  assert.equal(model.craft(state, 'ammo9', 1), true); assert.equal(state.producer.get('ammo9'), qty);
  model.conservation(state);
}

// Existing station coefficients are quotes from production. Transfer fees
// retain an actual owner, and must not masquerade as an anti-inflation sink.
for (const kind of ['own', 'guest', 'unleased', 'site']) {
  const state = fixture({ stationOwnership: { [kind]: 1 } });
  const before = model.conservation(state), wallet = state.wallets.producer;
  state.work = 100; state.gather = 100; assert.equal(model.craft(state, 'ammo9', 1), true);
  const charged = wallet - state.wallets.producer, after = model.conservation(state);
  assert.equal(state.book.metrics.issued, 0); assert.equal(state.book.metrics.procurementIssued, 0);
  if (kind === 'own') assert.equal(charged, 0);
  if (kind === 'guest') assert.equal(state.plotStore.payouts.owner, charged);
  if (kind === 'site') assert.equal(state.siteStockpile, charged);
  assert.equal(after.burned - before.burned, kind === 'unleased' ? charged : 0);
  assert.equal(after.outstandingMoney, before.outstandingMoney - (kind === 'unleased' ? charged : 0));
  const reloaded = plots.normalizeCraftingPlotState(clone(state.plotStore), model.economy.plots);
  assert.deepEqual(reloaded.payouts, state.plotStore.payouts);
  state.plotStore = reloaded; model.conservation(state);
}

// Actual repairable craft condition is not assumed to be a market-ready 100%.
{
  const state = fixture({ stationOwnership: { own: 1 } });
  state.work = 1000; state.gather = 1000;
  assert.equal(model.craft(state, 'pistol', 1), true);
  const condition = model.production.outputCondition('pistol', state.craftProfile);
  assert.equal(state.producer.conditions.get('pistol')[0].c, condition); assert.ok(condition < 100);
  reward.noteDemand(state.book, model.config, 'pistol', 10, state.now);
  const damaged = reward.quoteSale(state.book, model.config, [{ id: 'pistol', qty: 1, condition }],
    id => model.items.get(id).basePrice);
  assert.equal(damaged.ok, false, 'damaged newly crafted weapon became saleable');
  const savedWallet = state.wallets.producer;
  state.wallets.hunter += savedWallet; state.wallets.producer = 0;
  const snapshot = clone(model.snapshotInventory(state.producer));
  assert.equal(model.repairStock(state, 'producer', 'pistol', 1), 0);
  assert.deepEqual(model.snapshotInventory(state.producer), snapshot, 'unfunded repair altered condition');
  model.conservation(state);
  state.wallets.hunter -= savedWallet; state.wallets.producer = savedWallet;
  const before = currency(state), price = model.production.repairmanPrice('pistol', condition);
  assert.equal(model.repairStock(state, 'producer', 'pistol', 1), 1);
  assert.equal(currency(state), before - price);
  const quote = reward.quoteSale(state.book, model.config, [{ id: 'pistol', qty: 1, condition: 100 }],
    id => model.items.get(id).basePrice);
  assert.equal(quote.ok, true);
  const result = reward.applySale(state.book, model.config, quote, id => model.items.get(id).basePrice, state.now);
  assert.equal(result.ok, true); model.takeGoods(state.producer, 'pistol', 1, 100);
  state.wallets.producer += result.paid; model.conservation(state);
  const settled = clone(state.book);
  assert.equal(reward.applySale(state.book, model.config, quote, id => model.items.get(id).basePrice, state.now).ok, false);
  assert.deepEqual(clone(state.book), settled, 'replayed market resale paid twice');
  const reloaded = reward.attachCatalog(reward.normalizeState(clone(state.book), model.config, state.now), model.catalogs.itemCatalog.items);
  state.book = reloaded; model.conservation(state);
}

// Accepted shots, break threshold and field-kit restoration use the real
// formulas. There is no mandatory invented kit deletion per completed route.
{
  const state = fixture(); const actor = state.equipment[0][0], route = model.routeProfiles[0];
  worldItems(state, 'hunter', [{ id: 'ammo9', qty: 240 }, { id: 'medkit', qty: 2 }]);
  const money = currency(state), initial = actor.gear[0].c;
  assert.equal(model.runRoute(state, actor, route, 30), 30);
  const shots = 30 * route.shotsPerKill;
  assert.ok(Math.abs(actor.gear[0].c - (initial - shots * model.production.weaponShotWear(state.craftProfile))) < 1e-8);
  assert.equal(state.fieldRepairs, 0);
  assert.ok(model.runRoute(state, actor, route, 30) < 30, 'broken weapon continued an unbounded route');
  assert.ok(actor.gear[0].c < model.economy.zones.brokenBelowCondition);
  worldItems(state, 'hunter', [{ id: 'ammo9', qty: 120 }, { id: 'medkit', qty: 1 }, { id: 'repairKit', qty: 1 }]);
  assert.ok(model.runRoute(state, actor, route, 30) > 0); assert.equal(state.fieldRepairs, 1);
  assert.equal(state.hunter.get('repairKit') || 0, 0); assert.equal(currency(state), money);
}

// A red death transfers inventory to the bag. Only its unclaimed expiration
// destroys items, and account currency is unaffected by either path.
for (const recovery of [0, 1]) {
  const state = fixture({ bagRecoveryShare: recovery }); state.activeHunters = 1;
  const actor = state.equipment[3][0], route = model.routeProfiles[3];
  worldItems(state, 'hunter', [{ id: 'medkit', qty: 3 }, { id: 'scrap', qty: 4 }]);
  const before = currency(state), gear = actor.gear.length;
  model.dropActorInventory(state, actor, route); assert.equal(actor.gear.length, gear);
  assert.equal(state.deathBags.length, 1); assert.equal(state.book.itemFlows.byItem.medkit.destroyed, 0);
  assert.equal(currency(state), before);
  const bag = state.deathBags[0];
  const persisted = bags.persistedLootBag(bag.container);
  bag.container = bags.restoreLootBag(clone(persisted), { now: state.now + 1 });
  bag.inventory = model.restoreInventory(clone(model.snapshotInventory(bag.inventory)));
  assert.ok(bag.container); model.conservation(state);
  model.recoverAndExpireBags(state, state.now + 1);
  assert.equal(state.deathFlows.recovered, recovery * 7);
  model.conservation(state);
  model.recoverAndExpireBags(state, state.now + model.HOUR);
  assert.equal(state.deathFlows.expired, (1 - recovery) * 7);
  assert.equal(state.deathBags.length, 0); assert.equal(currency(state), before);
}

// Black trash destroys the original goods and creates only the authored scrap
// conversion. Surviving runtime weapons keep the actual dropped wear.
for (const randomValue of [0, .99]) {
  const state = fixture({ bagRecoveryShare: 1 }); state.activeHunters = 1; state.random = () => randomValue;
  const actor = state.equipment[4][0], route = model.routeProfiles[4], before = currency(state);
  const dropped = actor.gear.length;
  model.dropActorInventory(state, actor, route); assert.equal(actor.gear.length, 0);
  if (!randomValue) {
    assert.equal(state.deathFlows.trashed, dropped); assert.ok(state.deathFlows.scrap > 0);
    assert.ok(state.book.itemFlows.byItem.pistolT5.destroyed > 0);
    assert.equal(state.book.itemFlows.byItem.scrap.recycled, state.deathFlows.scrap);
  } else {
    assert.equal(state.deathFlows.trashed, 0);
    const c = state.deathBags[0].inventory.conditions.get('pistolT5')[0].c;
    assert.ok(c >= 60 && c <= 80, 'black weapon failed to retain dropped condition');
  }
  model.recoverAndExpireBags(state, state.now + 1); assert.equal(currency(state), before);
}

// Every tier supports different actual models when a worker has sufficient
// finite time/material budgets and the fixture's existing opening cash. A
// scarce 24h cohort need not manufacture several distinct T5 models.
for (const tier of [1, 2, 3, 4, 5]) {
  const state = fixture(); state.work = 100000; state.gather = 100000;
  for (const group of ['knife', 'pistol']) {
    const id = [...model.items.values()].find(row => row.tierGroup === group && row.tier === tier).id;
    assert.equal(model.craft(state, id, 1), true, `T${tier}: ${group} cannot be manufactured with sufficient budgets`);
    assert.equal(state.crafted[id], 1);
    assert.equal(state.producer.get(id), 1);
    assert.equal(state.producer.conditions.get(id)[0].c, model.production.outputCondition(id, state.craftProfile));
    model.conservation(state);
  }
}

// End-to-end constrained evolution exercises all tiers, physical recycling
// and halfway restart. Model variety is checked independently above.
const scenario = model.simulate({ ...options, online: Array(24).fill(100), name: 'contracts-24h' });
assert.equal(scenario.money.difference, 0); assert.equal(scenario.restartedWithoutReseed, true);
for (const tier of [1, 2, 3, 4, 5]) {
  const produced = Object.keys(scenario.crafted).filter(id => model.items.get(id).tier === tier
    && ['weapons', 'armor'].includes(model.items.get(id).category));
  assert.ok(produced.length >= 1, `T${tier}: constrained cohort never exercised this tier's production`);
}
assert.ok(Object.keys(scenario.recycling.rewardModels).length > 5);
assert.ok(scenario.recycling.resoldUnits > 0); assert.ok(scenario.money.transfers.rewardGearResale > 0);
assert.ok(sum(scenario.deaths.byTier) > 0); assert.ok(scenario.deaths.recovered > 0); assert.ok(scenario.deaths.expired > 0);
assert.ok(scenario.conditions.fieldRepairs > 0); assert.ok(scenario.conditions.repairmanBurned > 0);
assert.equal(scenario.money.sinks.unleasedCraft, 0, 'baseline guest/own fees were burned');
console.log(JSON.stringify({ evidence: 'deterministic cohort contracts; not real online/load verification',
  fees: 'own/guest/unleased/site', repairedSales: true, deaths: scenario.deaths,
  distinctRewardModels: Object.keys(scenario.recycling.rewardModels).length, recycledUnits: scenario.recycling.resoldUnits,
  conservation: scenario.money.difference, restart: scenario.restartedWithoutReseed }));
console.log('Reward economy model OK: actual fee owners, conditioned sales/repair/break thresholds, red transfer/expiry, black trash/scrap, T1–T5 diversity, funded reward recycling, exact money/items and restart.');
