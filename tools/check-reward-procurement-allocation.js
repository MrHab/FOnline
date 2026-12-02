'use strict';

// Real procurement mutators: group backing is permission to issue, while
// supply reserves are already issued cash owned by their particular SKU.
const assert = require('node:assert/strict');
const { performance } = require('node:perf_hooks');
const market = require('../src/server/reward-market');
const tiers = require('../src/server/kromka-tiers');
const model = require('./simulate-reward-economy');
const clone = value => JSON.parse(JSON.stringify(value));
const sum = rows => rows.reduce((total, value) => total + value, 0);
const NOW = model.START;
const item = (id, tier, price, category = 'weapons') =>
  ({ id, tier, basePrice: price, category, conditionMode: 'none' });
const config = extra => market.normalizeConfig({ startingTreasury: 0, priceShare: 1,
  rareReserve: 1, ...extra });
function fixture(catalog, treasury = 0, extra = {}) {
  const cfg = config(extra), book = market.attachCatalog(market.normalizeState({ treasury }, cfg, NOW), catalog);
  for (const row of catalog) market.noteDemand(book, cfg, row.id, 1, NOW);
  const price = id => catalog.find(row => row.id === id)?.basePrice || 0;
  return { book, cfg, price };
}
function offers(f) { return market.backedOrders(f.book, f.cfg, f.price); }
function commitment(f) {
  return sum([...offers(f)].map(([id, row]) => Math.max(0, row.qty * row.fullPrice
    - (f.book._catalog.get(id).purpose === 'supply' ? f.book.supplyReserve[id] || 0 : 0))));
}
function sell(f, id, coefficient = 1) {
  const quote = market.quoteSale(f.book, f.cfg, [{ id, qty: 1, condition: 100 }], f.price,
    () => true, { coefficient });
  assert.equal(quote.ok, true, quote.error);
  const result = market.applySale(f.book, f.cfg, quote, f.price, NOW);
  assert.equal(result.ok, true, result.error);
  return { quote, result };
}

// One affordable expensive unit must survive many tiny fractional shares.
{
  const f = fixture([item('costly', 5, 732)], 1110);
  assert.equal(offers(f).get('costly').qty, 1);
  const before = clone(f.book);
  for (let i = 0; i < 30; i++) {
    offers(f); market.availableOrder(f.book, f.cfg, 'costly', 732);
    market.publicState(f.book, f.cfg, f.price);
    market.quoteSale(f.book, f.cfg, [{ id: 'costly', qty: 1 }], f.price);
  }
  assert.deepEqual(clone(f.book), before, 'read-only quotes changed fairness/history/custody');
  const { quote, result } = sell(f, 'costly');
  assert.equal(result.paid, 732); assert.equal(f.book.metrics.procurementIssued, 732);
  assert.equal(f.book.treasury, 378); assert.equal(f.book.procurementSequence, 1);
  const settled = clone(f.book);
  assert.equal(market.applySale(f.book, f.cfg, quote, f.price, NOW).ok, false);
  assert.deepEqual(clone(f.book), settled, 'stale quote advanced actual-fill history');
  assert.equal(market.stockCount(f.book, 'costly'), 1);
}

// Actual production catalog: eligible T4/T5 models compete for tiny fractional
// shares. Real activities fund one current-price T5 knife; all group caps stay
// saturated. The synthetic historical732 regression above remains independent.
let mixedEvidence;
{
  const cfg = model.config, book = market.attachCatalog(market.normalizeState({}, cfg, NOW), model.catalogs.itemCatalog.items);
  const price = id => model.items.get(id)?.basePrice || 0;
  for (const tier of [4, 5]) {
    const route = model.routeProfiles[tier - 1];
    assert.equal(route.baseXp, Math.max(0, Math.round(route.enemy.xp
      * tiers.enemyTierScale(model.catalogs.config, route.species, tier).xp)), 'Eligibility used unscaled spawn XP');
  }
  const rare = [...book._catalog.values()].filter(row => {
    if (row.tier < 4 || !['weapons', 'armor'].includes(row.category)) return false;
    const route = model.routeProfiles[row.tier - 1];
    return row.price <= Math.max(cfg.minBudget, route.baseXp * cfg.budgetPerXp)
      * cfg.gearTierMoney[row.tier - 1] * cfg.dangerMoney[route.mode];
  });
  const counts = Object.fromEntries([4, 5].map(tier => [tier, rare.filter(row => row.tier === tier).length]));
  assert.ok(counts[4] >= 32 && counts[5] >= 32, 'The actual catalog no longer exercises many tiny rare shares');
  assert.ok(rare.some(row => row.id === 'knifeT5'), 'The current gear curve cannot request the actual T5 knife');
  for (const row of rare) market.noteDemand(book, cfg, row.id, 10, NOW, true);
  // One additional real request gives this known affordable model priority
  // over equal-tier/equal-deficit peers, without editing allocator history.
  market.noteDemand(book, cfg, 'knifeT5', 1, NOW, true);
  market.noteDemand(book, cfg, 'pistol', 10000, NOW, true);
  market.noteDemand(book, cfg, 'ammo9', 10000, NOW, true);
  market.tick(book, cfg, price, NOW + model.HOUR);
  const knifePrice = market.itemPrice(book, cfg, 'knifeT5', price('knifeT5'));
  const groups = ['supply', 'common', 'rare'], totalShare = sum(groups.map(group => cfg.procurementShares[group]));
  const quota = group => Math.floor(book.treasury * cfg.procurementShares[group] / totalShare);
  const route = model.routeProfiles[0], fundingRate = market.activityMoneyBudget(cfg, {
    tier: route.tier, mode: route.mode, baseMarks: route.baseMarks }) * cfg.treasuryShare;
  assert.ok(fundingRate > 0, 'Actual activities must finance this allocation scenario');
  let personal = 0, activities = 0;
  while (quota('rare') < knifePrice) {
    const reward = market.awardActivity(book, cfg, { eventId: `allocation_${activities++}`,
      tier: route.tier, mode: route.mode, baseMarks: route.baseMarks, baseXp: route.baseXp,
      allowGear: false, participants: [{ id: 'fixture', contribution: 1 }], now: NOW + model.HOUR });
    personal += reward.awards[0].marks;
    assert.ok(activities <= Math.ceil(knifePrice * totalShare / cfg.procurementShares.rare / fundingRate) + 1,
      'Real reward funding failed to reach an affordable rare unit');
  }
  assert.equal(book.treasury, cfg.startingTreasury + book.metrics.funded);
  const quotas = Object.fromEntries(groups.map(group => [group, quota(group)]));
  assert.ok(quotas.rare < 2 * knifePrice, 'Fixture must finance only one whole T5 knife');
  const groupOf = id => { const row = book._catalog.get(id);
    return row.purpose === 'supply' ? 'supply' : row.tier >= 4 ? 'rare' : 'common'; };
  for (const group of groups) {
    const cap = sum(Object.entries(book.orders).filter(([id]) => groupOf(id) === group)
      .map(([id, order]) => market.targetStock(order, cfg) * market.itemPrice(book, cfg, id, price(id))));
    assert.ok(cap > book.treasury * cfg.procurementShares[group] / totalShare,
      `${group} demand did not saturate its configured group quota`);
  }
  const rareWeight = sum(rare.map(row => Math.max(1, book.orders[row.id].rate
    * market.itemPrice(book, cfg, row.id, price(row.id)))));
  assert.ok(rare.every(row => quotas.rare * Math.max(1, book.orders[row.id].rate
    * market.itemPrice(book, cfg, row.id, price(row.id))) / rareWeight
      < market.itemPrice(book, cfg, row.id, price(row.id))), 'A bulk fractional share already financed a rare unit');
  const f = { book, cfg, price }, allocation = offers(f);
  const committed = group => sum([...allocation].filter(([id]) => groupOf(id) === group)
    .map(([, row]) => row.qty * row.fullPrice));
  for (const group of groups) assert.ok(committed(group) <= quotas[group], `${group} overspent its integer quota`);
  assert.equal(allocation.get('knifeT5').fullPrice, knifePrice);
  assert.equal(allocation.get('knifeT5').qty, 1);
  assert.ok(committed('rare') > 0, 'all affordable rare offers still round to zero');
  assert.ok(commitment(f) <= book.treasury);
  mixedEvidence = { treasury: book.treasury, activities, quotas, rareCommitted: committed('rare'),
    T4Models: counts[4], T5Models: counts[5], T5KnifePrice: knifePrice, T5KnifeQty: allocation.get('knifeT5').qty };
  assert.equal(book.metrics.issued, personal); assert.equal(book.metrics.procurementIssued, 0);
  const treasury = book.treasury, settled = sell(f, 'knifeT5').result;
  assert.equal(settled.paid, knifePrice); assert.equal(book.metrics.procurementIssued, knifePrice);
  assert.equal(book.treasury, treasury - knifePrice); assert.equal(market.stockCount(book, 'knifeT5'), 1);
  assert.equal(personal + settled.paid, book.metrics.issued + book.metrics.procurementIssued,
    'Actual-price allocation lost personal or procurement cash');
  assert.equal(book.treasury + book.metrics.procurementIssued, cfg.startingTreasury + book.metrics.funded,
    'Actual-price sale spent more than accepted funding permission');
}

// Scarce whole-unit priority rotates only through accepted fills, and remains
// identical after persistence. Each activity adds real author-style issuance
// and its existing future procurement permission; no opening balance is reset.
{
  const catalog = [item('a', 4, 10), item('b', 5, 10), item('c', 5, 10)];
  let f = fixture(catalog);
  let personal = 0, producer = 0;
  const filled = [];
  for (let i = 0; i < 6; i++) {
    const reward = market.awardActivity(f.book, f.cfg, { eventId: `fair_${i}`, tier: 1,
      mode: 'peaceful', baseMarks: 50, allowGear: false,
      participants: [{ id: 'fixture', contribution: 1 }], now: NOW });
    personal += reward.awards[0].marks;
    const first = [...offers(f)].find(([, row]) => row.qty > 0)[0];
    for (let j = 0; j < 5; j++) assert.equal([...offers(f)].find(([, row]) => row.qty > 0)[0], first);
    const previousSequence = f.book.procurementSequence;
    const result = sell(f, first).result; producer += result.paid; filled.push(first);
    assert.equal(f.book.procurementSequence, previousSequence + 1);
    assert.equal(f.book.orders[first].lastProcurementSequence, f.book.procurementSequence);
    assert.equal(personal + producer, f.book.metrics.issued + f.book.metrics.procurementIssued);
    market.takeStock(f.book, first, 1); // Physical rewarded gear leaves the book.
    market.noteDemand(f.book, f.cfg, first, 1, NOW);
    const expected = [...offers(f)];
    f = { ...f, book: market.attachCatalog(market.normalizeState(clone(f.book), f.cfg, NOW), catalog) };
    assert.deepEqual([...offers(f)], expected, 'restart changed scarcity allocation');
  }
  assert.deepEqual(filled, ['b', 'c', 'a', 'b', 'c', 'a']);
}

// Stock deficit outranks tier; observed demand pressure breaks equal deficits.
{
  const f = fixture([item('a', 5, 10), item('b', 4, 10)], 10, { rareReserve: 2 });
  market.bootstrap(f.book, f.cfg, [{ id: 'a', qty: 1 }], 'test', NOW);
  assert.equal(offers(f).get('b').qty, 1);
  market.takeStock(f.book, 'a', 1);
  f.book.orders.a.rate = .1; f.book.orders.b.rate = .2;
  assert.equal(offers(f).get('b').qty, 1);
  f.book.orders.b.lastProcurementSequence = 1; f.book.procurementSequence = 1;
  assert.equal(offers(f).get('a').qty, 1, 'recently filled demand jumped the queue');
}

// Specific replacement reserves cannot fund other supplies or gear. A partial
// reserve may be topped up by treasury for its own whole unit, and the accepted
// caravan sale preserves transferred vs newly issued cash at its lower price.
{
  const f = fixture([item('ammoA', 1, 10, 'ammo'), item('ammoB', 1, 10, 'ammo'), item('gear', 5, 10)], 0);
  f.book.supplyReserve = { ammoA: 9, ammoB: 10, gear: 9000, unknown: 9000 };
  let allocation = offers(f);
  assert.equal(allocation.get('ammoA').qty, 0); assert.equal(allocation.get('ammoB').qty, 1);
  assert.equal(allocation.get('gear').qty, 0);
  f.book.treasury = 2; // Existing group quotas leave one whole mark for supply.
  allocation = offers(f);
  assert.equal(allocation.get('ammoA').qty, 1); assert.equal(allocation.get('ammoB').qty, 1);
  assert.equal(allocation.get('gear').qty, 0); assert.equal(commitment(f), 1);
  const before = f.book.supplyReserve.ammoA;
  const result = sell(f, 'ammoA', .55).result;
  assert.equal(result.paid, 5); assert.equal(f.book.metrics.procurementTransferred, 5);
  assert.equal(f.book.metrics.procurementIssued, 0); assert.equal(f.book.treasury, 2);
  assert.equal(f.book.supplyReserve.ammoA + result.paid, before);
  assert.equal(f.book.supplyReserve.ammoB, 10); assert.equal(market.stockCount(f.book, 'ammoA'), 1);
}

// Abandoned COW sales must leave the entire live book intact, including an
// ordinal overflow re-rank of rows that were not part of the staged sale.
{
  const f = fixture([item('a', 5, 10), item('b', 5, 10), item('c', 5, 10)], 10);
  f.book.procurementSequence = Number.MAX_SAFE_INTEGER;
  f.book.orders.a.lastProcurementSequence = 0;
  f.book.orders.b.lastProcurementSequence = Number.MAX_SAFE_INTEGER - 1;
  f.book.orders.c.lastProcurementSequence = Number.MAX_SAFE_INTEGER;
  const before = clone(f.book), staged = market.stageTransaction(f.book, ['a']);
  const stagedFixture = { ...f, book: staged }; sell(stagedFixture, 'a');
  assert.deepEqual(clone(f.book), before, 'staged fill mutated original history/cash/stock');
  assert.equal(staged.orders.a.lastProcurementSequence, 3);
  assert.equal(staged.orders.b.lastProcurementSequence, 1);
  assert.equal(staged.orders.c.lastProcurementSequence, 2);
  assert.equal(staged.procurementSequence, 3);
  const committed = market.commitTransaction(staged, f.book);
  assert.equal(committed.orders.a.lastProcurementSequence, 3);
  const restored = market.attachCatalog(market.normalizeState(clone(committed), f.cfg, NOW),
    [...f.book._catalog.values()].map(row => item(row.id, row.tier, row.price)));
  assert.deepEqual([...market.backedOrders(restored, f.cfg, f.price)], [...offers(stagedFixture)]);
}

// Allocation complexity depends on SKU count, never the number of promised
// units. The large-quantity fixture uses safe products and a strict time bound;
// unsafe authored/current products fail without changing the live book.
let largeMilliseconds;
{
  const f = fixture([item('large', 5, 2)], 2e12, { maxOrderPerItem: 1e12 });
  f.book.orders.large.requested = 1e12;
  const start = performance.now();
  for (let i = 0; i < 100; i++) assert.equal(offers(f).get('large').qty, 1e12);
  largeMilliseconds = performance.now() - start;
  assert.ok(largeMilliseconds < 1000, `allocator iterated per quantity: ${largeMilliseconds} ms`);
  f.book.reference.large = { value: 1e12, at: NOW }; f.book._catalog.get('large').price = 1e12;
  f.price = () => 1e12;
  const before = clone(f.book);
  assert.throws(() => offers(f), /safe integer product/);
  assert.throws(() => market.quoteSale(f.book, f.cfg, [{ id: 'large', qty: 1 }], () => 1e12), /safe integer product/);
  assert.deepEqual(clone(f.book), before, 'unsafe quantity product mutated market state');
}

console.log(JSON.stringify({ mixed: mixedEvidence, largeQuantity: 1e12, iterations: 100,
  milliseconds: +largeMilliseconds.toFixed(3), monetaryConservation: true, readonlyAndRestart: true,
  ordinalCOWCompaction: true }));
console.log('Reward procurement allocation OK: whole-unit quotas, actual-fill fairness, SKU reserves, read-only quotes/replay, safe products, bulk complexity and conserved issuance/transfers.');
