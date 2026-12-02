'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const market = require('../src/server/reward-market');
const authored = JSON.parse(fs.readFileSync('data/kromka/economy.json'));
const config = market.normalizeConfig({ ...authored.blackMarket, ...authored.rewardMarket, dropChance: 1 });
const items = require('../src/server/kromka-tiers').readTieredCatalogs('data').itemCatalog.items;
const create = raw => market.attachCatalog(market.normalizeState(raw, config, 1000), items);
const priceOf = id => items.find(i => i.id === id)?.basePrice || 0;
const state = create();
const seeded = market.bootstrapRows(items, config, 'reward');
assert.ok(seeded.length > 0);
assert.ok(market.bootstrap(state, config, seeded, 'reward', 1000));
assert.ok(Object.values(state.orders).every(row => row.samples === 0 && row.requested === 0),
  'bootstrap stock manufactured consumption before any player activity');
assert.ok(!market.bootstrap(create(JSON.parse(JSON.stringify(state))), config, seeded, 'reward', 2000));
const weapon = items.find(i => i.id === 'assaultRifle');
const record = { id: 'ui_assaultRifle_market_fixture', itemRuntimeId: 'ui_assaultRifle_market_fixture',
  baseId: weapon.id, condition: 100, loaded: 0, weaponMods: { scope: 'scope_reflex' } };
market.noteDemand(state, config, weapon.id, 8, 1000);
const quote = market.quoteSale(state, config, [{ id: weapon.id, qty: 1, records: [record], condition: 100 }], priceOf);
assert.ok(quote.ok, quote.error);
assert.ok(market.applySale(state, config, quote, priceOf, 1000).ok);
assert.ok(!market.applySale(state, config, quote, priceOf, 1000).ok, 'stale quote replay paid twice');
assert.ok(!market.quoteSale(state, config, [{ id: weapon.id, qty: 1, condition: 99.9 }], priceOf).ok);
const hub = market.availableOrder(state, config, weapon.id, priceOf(weapon.id));
const remote = market.availableOrder(state, config, weapon.id, priceOf(weapon.id), config.caravanBuy.pve);
assert.equal(hub.qty, remote.qty); assert.ok(remote.price < hub.price);
const restored = create(JSON.parse(JSON.stringify(state)));
assert.deepEqual(restored.stock[weapon.id].find(row => row.record)?.record, record, 'instance/mods lost in persistence');
const premium = market.awardActivity(state, config, { eventId: 'reward_fixture_1', tier: 2, mode: 'pvp',
  baseMarks: 100, baseXp: 100, participants: [{ id: 'a', contribution: 1 },
    { id: 'b', contribution: 1, marksMultiplier: 1.5, xpMultiplier: 1.5 }], allowGear: false });
assert.equal(premium.budget, Math.floor(100 * config.tierMoney[1] * 1.33));
assert.equal(premium.funding, Math.floor(premium.budget * .2));
assert.equal(premium.awards[1].marks, Math.floor(premium.awards[1].baseMarks * 1.5));
const before = JSON.stringify(state);
assert.ok(market.awardActivity(state, config, { eventId: 'reward_fixture_1' }).replay);
assert.equal(JSON.stringify(state), before);
const noPlayers = market.awardActivity(state, config, { eventId: 'background', baseMarks: 100, participants: [] });
assert.equal(noPlayers.funding, 0); assert.equal(state.metrics.activities, 1);
const small = create();
for (let i = 0; i < 10; i++) market.awardActivity(small, config, { eventId: `small_${i}`, baseMarks: 4,
  allowGear: false, participants: [{ id: 'solo', contribution: 1 }] });
assert.equal(small.metrics.funded, 8, 'small mutant rewards starved procurement through rounding');
const empty = create();
const missing = market.awardActivity(empty, config, { eventId: 'missing', tier: 1, baseXp: 100,
  participants: [{ id: 'solo', contribution: 1 }], priceOf, random: () => 0 });
assert.equal(missing.loot, null); assert.ok(empty.metrics.missing > 0);
assert.equal(Object.values(empty.stock).flat().length, 0, 'empty stock created equipment');
const supplies = market.bootstrapRows(items, config, 'supply');
market.bootstrap(state, config, supplies, 'supply');
const offer = market.supplyOffers(state, config, 'pvpBlack').find(i => i.id === 'medkit');
assert.ok(offer && offer.price > priceOf('medkit'));
assert.ok(offer.price > market.availableOrder(state, config, 'medkit', priceOf('medkit'), .8).price);
const buy = market.buySupplies(state, config, [{ id: 'medkit', qty: 1 }], 'pvpBlack');
assert.ok(market.applySupplyPurchase(state, config, buy).ok);
assert.ok(!market.applySupplyPurchase(state, config, buy).ok);
assert.equal(state.metrics.burned + state.supplyReserve.medkit, offer.price,
  'caravan receipts were neither burned nor retained for replacement');
const staged = market.stageTransaction(state, ['medkit']);
const originalSupply = market.stockCount(state, 'medkit');
market.applySupplyPurchase(staged, config, market.buySupplies(staged, config, [{ id: 'medkit', qty: 1 }], 'pve'));
assert.equal(market.stockCount(state, 'medkit'), originalSupply, 'failed transaction mutated original stock');
const legacy = create({ version: 1, treasury: 100, stock: { assaultRifle: [{ c: 75, t: 9 }] } });
assert.equal(legacy.stock.assaultRifle[0].c, 75); assert.equal(legacy.treasury, 100);
const expensive = create();
market.attachCatalog(expensive, [{ id: 'expensive', tier: 5, basePrice: 10000, category: 'weapons', conditionMode: 'runtime' }]);
market.noteDemand(expensive, config, 'expensive', 1, 1000);
expensive.treasury = 10000;
market.tick(expensive, config, () => 10000, 3601000);
assert.ok(market.availableOrder(expensive, config, 'expensive', 10000).qty > 0,
  'a solo player can never fund an expensive order because of the startup ceiling');
const allocationConfig = market.normalizeConfig({ priceShare: 1, rareReserve: 0 });
const allocationItems = [
  { id: 'ammo', basePrice: 1, category: 'ammo', tier: 1, conditionMode: 'none' },
  { id: 'common', basePrice: 100, category: 'weapons', tier: 1 },
  { id: 'rare', basePrice: 1000, category: 'weapons', tier: 5 }
];
const allocated = market.attachCatalog(market.normalizeState({ treasury: 1000 }, allocationConfig), allocationItems);
for (const row of allocationItems) market.noteDemand(allocated, allocationConfig, row.id, 1000, 1000);
const all = market.publicState(allocated, allocationConfig);
assert.ok(all.orders.reduce((sum, row) => sum + row.qty * row.fullPrice, 0) <= all.treasury,
  'several orders each promised the whole treasury');
assert.equal(all.orders.find(row => row.itemId === 'ammo').qty * all.orders.find(row => row.itemId === 'ammo').fullPrice, 500);
assert.equal(all.orders.find(row => row.itemId === 'common').qty, 3);
assert.equal(all.orders.find(row => row.itemId === 'rare').qty, 0);
const offeredRows = all.orders.filter(row => row.qty).map(row => ({ id: row.itemId, qty: row.qty, condition: 100 }));
const simultaneous = market.quoteSale(allocated, allocationConfig, offeredRows);
assert.ok(simultaneous.ok, simultaneous.error);
assert.ok(market.applySale(allocated, allocationConfig, simultaneous).ok, 'published orders cannot be executed together');
const onlyRare = market.attachCatalog(market.normalizeState({ treasury: 2000 }, allocationConfig), allocationItems);
market.noteDemand(onlyRare, allocationConfig, 'rare', 2);
assert.equal(market.availableOrder(onlyRare, allocationConfig, 'rare').qty, 2, 'inactive categories trapped procurement backing');
const capped = market.attachCatalog(market.normalizeState({ treasury: 1000 }, allocationConfig), allocationItems);
market.noteDemand(capped, allocationConfig, 'ammo', 1);
market.noteDemand(capped, allocationConfig, 'common', 10);
const cappedView = market.publicState(capped, allocationConfig);
assert.equal(cappedView.orders.find(row => row.itemId === 'common').qty, 9, 'filled supply target did not release its unused allocation');
for (const coefficient of Object.values(config.caravanBuy)) {
  const cheapHub = market.availableOrder(allocated, allocationConfig, 'ammo');
  const cheapCaravan = market.availableOrder(allocated, allocationConfig, 'ammo', 0, coefficient);
  assert.ok(cheapCaravan.price < cheapHub.price, 'integer rounding made remote buyback equal to the hub');
}
for (let i = 1; i <= 100; i++) {
  allocated.treasury = i * 17;
  const view = market.publicState(allocated, allocationConfig);
  assert.ok(view.orders.reduce((sum, row) => sum + row.qty * row.fullPrice, 0) <= view.treasury);
  const remoteView = market.publicState(allocated, allocationConfig, () => 0, .45);
  remoteView.orders.forEach((row, index) => assert.ok(row.qty <= view.orders[index].qty,
    'remote discount increased shared order volume'));
}
const authoredLoot = create();
market.bootstrap(authoredLoot, config, [{ id: weapon.id, qty: 1, records: [record] }], 'fixture');
const drawn = market.drawAuthoredLoot(authoredLoot, config, [{ id: weapon.id, qty: 2 }, { id: 'ore', qty: 4 }]);
assert.deepEqual(drawn.loot, [{ id: weapon.id, qty: 1 }, { id: 'ore', qty: 4 }]);
assert.deepEqual(drawn.itemRuntimeRecords[weapon.id], [record]);
assert.equal(authoredLoot.metrics.missing, 1, 'partial availability counted the supplied unit as missing');
assert.equal(authoredLoot.stock[weapon.id], undefined);
const withoutPlayers = market.drawAuthoredLoot(authoredLoot, config,
  [{ id: 'medkit', qty: 2 }, { id: 'ore', qty: 4 }], { eligible: false });
assert.deepEqual(withoutPlayers.loot, [{ id: 'ore', qty: 4 }]);
assert.equal(authoredLoot.metrics.missing, 1, 'background activity fabricated procurement demand');
const rounding = create(), recipients = new Set();
for (let i = 0; i < 1000; i++) {
  const result = market.awardActivity(rounding, config, { eventId: `round_${i}`, baseMarks: 1,
    allowGear: false, participants: Array.from({ length: 100 }, (_, j) => ({ id: `participant_${j}`, contribution: 1 })) });
  result.awards.filter(row => row.marks).forEach(row => recipients.add(row.id));
}
assert.ok(recipients.size > 80, 'integer remainders always favoured the first character IDs');
for (const count of [1, 100, 1000, 10000]) {
  const simulation = create();
  const result = market.awardActivity(simulation, config, { eventId: `crowd_${count}`, baseMarks: 100,
    baseXp: 100, allowGear: false, participants: Array.from({ length: count }, (_, i) => ({ id: `p_${i}`, contribution: 1 })) });
  assert.equal(result.awards.reduce((sum, a) => sum + a.marks, 0), 80, 'crowd multiplied budget');
  assert.equal(result.funding, 20);
  for (let i = 0; i < count; i++) market.awardActivity(simulation, config, { eventId: `solo_${i}`,
    baseMarks: 100, baseXp: 100, allowGear: false, participants: [{ id: `p_${i}`, contribution: 1 }] });
  assert.equal(simulation.metrics.funded, (count + 1) * 20);
  market.tick(simulation, config, priceOf, 3601000);
  assert.ok(simulation.treasury <= config.startingTreasury);
}
console.log('Reward market OK: jointly backed orders and supply/common/rare allocation, premium/tier/danger, conserved crowds 1–10000, stale trades, finite bootstrap, migration, supplies and no empty-stock minting.');
