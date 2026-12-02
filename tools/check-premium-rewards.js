'use strict';
const assert = require('node:assert/strict');
const market = require('../src/server/reward-market');
const premium = require('../src/server/premium-rewards');
const sin = require('../src/server/account-sin');
const { loadWorldEconomy } = require('../src/server/world-economy');
const NOW = 10000;
const cfg = market.normalizeConfig({ startingTreasury: 0, dropChance: .02, dropChanceByTier: { 5: .02 },
  minBudget: 100, budgetPerXp: 1, tierMoney: [1, 1, 1, 1, 1], gearTierMoney: [1, 1, 1, 1, 1] });
const items = [
  { id: 'gun', category: 'weapons', conditionMode: 'runtime', basePrice: 100, tier: 5, acquisition: ['craft', 'loot'] },
  { id: 'expensive', category: 'weapons', conditionMode: 'runtime', basePrice: 101, tier: 5, acquisition: ['craft'] },
  { id: 'lower', category: 'weapons', conditionMode: 'runtime', basePrice: 1, tier: 4, acquisition: ['craft'] },
  { id: 'ammo', category: 'ammo', conditionMode: 'none', basePrice: 2, tier: 1, acquisition: ['craft'] },
  { id: 'ore', category: 'materials', materialKind: 'raw', conditionMode: 'none', basePrice: 2, tier: 1, acquisition: ['resource'] },
  { id: 'metal', category: 'materials', materialKind: 'refined', conditionMode: 'none', basePrice: 5, tier: 1, acquisition: ['craft'] },
  { id: 'silver', category: 'currency', conditionMode: 'none', basePrice: 1, acquisition: ['reward'] },
  { id: 'blue', category: 'strategic', conditionMode: 'none', basePrice: 0, acquisition: ['resource'] },
  { id: 'storyKey', category: 'misc', conditionMode: 'none', basePrice: 5, acquisition: ['quest'] },
  { id: 'questTool', category: 'tools', conditionMode: 'shared', basePrice: 5, acquisition: ['quest'] }
];
const itemOf = id => items.find(item => item.id === id);
const priceOf = id => itemOf(id)?.basePrice || 0;
const create = raw => market.attachCatalog(market.normalizeState(raw, cfg, NOW), items);
const snap = value => JSON.stringify(value), clone = value => JSON.parse(snap(value));
const seed = { eventId: 'event', ownerId: 'owner', namespace: 'quantity', itemId: 'ore' };
assert.equal(premium.multiplier(), 1);
assert.equal(premium.bonusChance(.02, { lootMultiplier: 1.5 }), .01);
assert.equal(premium.bonusChance(.02, { lootMultiplier: 1.5, share: .25, participation: .5 }), .00125);
assert.equal(premium.roundedQuantity(2, seed), 2);
assert.equal(premium.bonusQuantity(8, { ...seed, lootMultiplier: 1.5, share: .25 }), 1);
assert.equal(premium.roundedQuantity(.5, seed), premium.roundedQuantity(.5, clone(seed)));
const r = premium.roll(seed);
assert.equal(premium.roundedQuantity(r, seed), 0);
assert.equal(premium.roundedQuantity(Math.min(1, r + 1e-12), seed), 1);
const a = premium.random(seed), b = premium.random(clone(seed));
assert.deepEqual(Array.from({ length: 10 }, () => a()), Array.from({ length: 10 }, () => b()));
for (const invalid of [NaN, Infinity, -.1, '1.5', null, 1.6]) assert.throws(() => premium.multiplier(invalid));
for (const invalid of [NaN, Infinity, -1, Number.MAX_SAFE_INTEGER + 1, '1'])
  assert.throws(() => premium.roundedQuantity(invalid, seed));
assert.throws(() => premium.bonusQuantity(1, { ...seed, lootMultiplier: 1.5, share: 1.1 }));
assert.throws(() => premium.bonusQuantity(1, { ...seed, lootMultiplier: 1.5, share: null }));
assert.throws(() => premium.roundedQuantity(.5, { ...seed, ownerId: '' }));
assert.deepEqual(premium.scaleLootRows([{ id: 'ore', qty: 2 }, { id: 'silver', qty: 2 }],
  { ...seed, lootMultiplier: 1.5 }, itemOf), [{ id: 'ore', qty: 3 }, { id: 'silver', qty: 2 }]);

// Invalid premium inputs cannot partially fund, pay or withdraw stock.
const input = { eventId: 'group', tier: 5, baseMarks: 10, baseXp: 100, allowGear: false, now: NOW,
  participants: [{ id: 'a', contribution: 1, lootMultiplier: 1.5 }, { id: 'b', contribution: 3, lootMultiplier: 1 }],
  supplies: [{ id: 'ammo', qty: 8 }], premiumNaturalLoot: [{ id: 'ore', qty: 8 }],
  premiumLoot: [{ id: 'gun', qty: 8 }], naturalLoot: [{ id: 'ore', qty: 8 }] };
for (const patch of [
  { participants: [{ id: 'a', contribution: 1, lootMultiplier: Infinity }] },
  { participationShare: NaN }, { participationShare: null }, { premiumNaturalLoot: [{ id: 'ore', qty: Infinity }] },
  { premiumNaturalLoot: [{ id: 'ore', qty: 1.2 }] },
  { premiumNaturalLoot: [{ id: 'ammo', qty: 8 }] }, { premiumLoot: [{ id: 'ammo', qty: 8 }] }
]) {
  const state = create(), before = snap(state);
  assert.throws(() => market.awardActivity(state, cfg, { ...input, ...patch }));
  assert.equal(snap(state), before);
}
const instance = { id: 'ui_gun_original_one', baseId: 'gun', condition: 73, loaded: 7 };
const group = create({ stock: { gun: [{ c: 73, qty: 1, record: instance }], ammo: [{ c: 100, qty: 12 }] } });
const result = market.awardActivity(group, cfg, input);
assert.deepEqual(result.supplies, [{ id: 'ammo', qty: 8 }]);
assert.equal(result.loot, null);
assert.deepEqual(result.awards[0].bonusLoot.loot.slice().sort((a, b) => a.id.localeCompare(b.id)),
  [{ id: 'ammo', qty: 1 }, { id: 'gun', qty: 1 }, { id: 'ore', qty: 1 }]);
assert.deepEqual(result.awards[0].bonusLoot.itemRuntimeRecords.gun, [instance]);
assert.deepEqual(result.awards[0].bonusLoot.itemConditions.gun, [73]);
assert.deepEqual(result.awards[1].bonusLoot, { loot: [], itemRuntimeRecords: {}, itemConditions: {} });
assert.equal(market.stockCount(group, 'gun'), 0); assert.equal(market.stockCount(group, 'ammo'), 3);
assert.equal(group.itemFlows.byItem.ore.world, 9, 'natural accounting included base or bonus twice');
assert.equal(group.metrics.issued + group.metrics.funded, result.budget);
const partial = create({ stock: { gun: [{ c: 73, qty: 1, record: instance }], ammo: [{ c: 100, qty: 12 }] } });
const partialResult = market.awardActivity(partial, cfg, { ...input, eventId: 'partial', participationShare: .25 });
assert.deepEqual(partialResult.supplies, [{ id: 'ammo', qty: 2 }]);
for (const [id, namespace] of [['ore', 'activity-natural'], ['gun', 'activity-authored']])
  assert.equal(partialResult.awards[0].bonusLoot.loot.find(row => row.id === id)?.qty || 0,
    premium.bonusQuantity(8, { eventId: 'partial', ownerId: 'a', itemId: id, namespace,
      lootMultiplier: 1.5, share: .25, participation: .25 }), 'participation was not applied exactly once');
for (const exclusion of [{ unique: true }, { kind: 'quest' }, { storyItem: true }])
  assert.deepEqual(premium.bonusLootRows([{ id: 'gun', qty: 1, ...exclusion }, { id: 'gun', qty: 1 }],
    { eventId: 'excluded', ownerId: 'a', namespace: 'authored', lootMultiplier: 1.5 }, itemOf), []);
const frozen = clone(result), beforeReplay = snap(group);
assert.equal(market.awardActivity(group, cfg, { eventId: 'group', participants: [{ lootMultiplier: NaN }] }).replay, true);
assert.equal(snap(group), beforeReplay);
const restored = create(clone(group));
assert.deepEqual(market.awardActivity(restored, cfg, { eventId: 'group' }), { ...frozen, replay: true });
const original = create({ stock: { gun: [{ c: 73, qty: 1, record: instance }], ammo: [{ c: 100, qty: 12 }] } });
const originalSnapshot = snap(original), staged = market.stageTransaction(original, ['gun', 'ammo', 'ore'], { deferReceipts: true });
const stagedResult = market.awardActivity(staged, cfg, input);
assert.equal(snap(original), originalSnapshot, 'abandoned premium draw changed origin custody or receipt');
const retry = market.stageTransaction(original, ['gun', 'ammo', 'ore'], { deferReceipts: true });
assert.deepEqual(market.awardActivity(retry, cfg, input), stagedResult);
const committed = market.commitTransaction(retry, original);
assert.equal(market.awardActivity(committed, cfg, { eventId: 'group' }).replay, true);
const baseline = create(), explicitOne = create(); let oldRng = 0, oneRng = 0;
market.bootstrap(baseline, cfg, [{ id: 'ammo', qty: 8 }], 's', NOW);
market.bootstrap(explicitOne, cfg, [{ id: 'ammo', qty: 8 }], 's', NOW);
const oldInput = { eventId: 'legacy', tier: 1, baseMarks: 10, supplies: [{ id: 'ammo', qty: 8 }],
  participants: [{ id: 'a', contribution: 1 }], random: () => { oldRng++; return .99; } };
const oldAward = market.awardActivity(baseline, cfg, oldInput);
const oneAward = market.awardActivity(explicitOne, cfg, { ...oldInput,
  participants: [{ id: 'a', contribution: 1, lootMultiplier: 1 }], random: () => { oneRng++; return .99; } });
assert.equal(oldRng, oneRng); assert.equal(oldAward.awards[0].bonusLoot, undefined);
delete oneAward.awards[0].bonusLoot; delete oneAward.awards[0].lootMultiplier;
assert.deepEqual(oneAward, oldAward);

// Personal authored rewards preserve excluded base rows and draw additional
// manufactured/refined units only from actual stock, preserving runtime IDs.
const authored = create();
market.bootstrap(authored, cfg, [{ id: 'ammo', qty: 3 }, { id: 'metal', qty: 1 }], 'seed', NOW);
const personal = market.drawAuthoredLoot(authored, cfg,
  ['ammo', 'ore', 'metal', 'silver', 'blue', 'storyKey', 'questTool', 'unknown'].map(id => ({ id, qty: 2 })),
  { eventId: 'personal', ownerId: 'a', lootMultiplier: 1.5, now: NOW });
for (const id of ['ammo', 'ore', 'metal']) assert.equal(personal.loot.find(row => row.id === id).qty, 3);
for (const id of ['silver', 'blue', 'storyKey', 'unknown']) assert.equal(personal.loot.find(row => row.id === id).qty, 2);
assert.equal(authored.itemFlows.byItem.ore.world, 3);
assert.equal(authored.itemFlows.byItem.metal.world, 2, 'refined premium bonus invented world output');
assert.equal(market.stockCount(authored, 'metal'), 0);
const empty = create();
const absent = market.awardActivity(empty, cfg, input);
assert.deepEqual(absent.awards[0].bonusLoot.loot, [{ id: 'ore', qty: 1 }]);
assert.equal(empty.orders.gun.requested, 1); assert.ok(empty.orders.ammo.requested >= 9);
assert.equal(market.stockCount(empty, 'gun'), 0); assert.equal(empty.metrics.procurementIssued, 0);

// Independent deterministic bonus draw raises a fully premium T5 cohort's
// expected ready drop2%→3%, with the exact same native tier/price gate.
const many = create();
market.bootstrap(many, cfg, [{ id: 'gun', qty: 1000 }, { id: 'expensive', qty: 1000 }, { id: 'lower', qty: 1000 }], 'sample', NOW);
let baseDrops = 0, bonusDrops = 0;
for (let index = 0; index < 10000; index++) {
  const reward = market.awardActivity(many, cfg, { eventId: `frequency_${index}`, tier: 5, baseXp: 100,
    baseMarks: 0, mode: 'peaceful', priceOf, now: NOW,
    participants: [{ id: 'premium', contribution: 1, lootMultiplier: 1.5 }], random: () => (index % 100 + .5) / 100 });
  if (reward.loot) { baseDrops++; assert.equal(reward.loot.itemId, 'gun'); }
  for (const row of reward.awards[0].bonusLoot.loot) { bonusDrops += row.qty; assert.equal(row.id, 'gun'); }
}
assert.equal(baseDrops, 200); assert.ok(bonusDrops >= 70 && bonusDrops <= 130, `unexpected deterministic1% sample: ${bonusDrops}`);
assert.equal(market.stockCount(many, 'gun'), 1000 - baseDrops - bonusDrops);
assert.equal(market.stockCount(many, 'expensive'), 1000); assert.equal(market.stockCount(many, 'lower'), 1000);
assert.equal(many.metrics.issued, 0); assert.equal(many.metrics.funded, 0);
const unique = create({ stock: { gun: [{ qty: 1, c: 73, record: instance }] } });
let uniqueEvent = '';
for (let index = 0; !uniqueEvent && index < 10000; index++) {
  const eventId = `unique_${index}`;
  if (premium.roll({ eventId, ownerId: 'premium', namespace: 'ready-gear-chance', itemId: 'gear_t5' }) < .01) uniqueEvent = eventId;
}
assert.ok(uniqueEvent);
const uniqueInput = { eventId: uniqueEvent, tier: 5, baseXp: 100, priceOf, random: () => .99,
  participants: [{ id: 'premium', contribution: 1, lootMultiplier: 1.5 }], now: NOW };
const uniqueReward = market.awardActivity(unique, cfg, uniqueInput);
assert.equal(uniqueReward.loot, null);
assert.deepEqual(uniqueReward.awards[0].bonusLoot.itemRuntimeRecords.gun, [instance]);
assert.deepEqual(uniqueReward.awards[0].bonusLoot.itemConditions.gun, [73]);
assert.equal(market.stockCount(unique, 'gun'), 0);
assert.equal(market.awardActivity(unique, cfg, uniqueInput).replay, true);
const onlyExpensive = create({ stock: { expensive: [{ qty: 1, c: 100 }] } });
const noPrice = market.awardActivity(onlyExpensive, cfg, { ...uniqueInput, priceOf: undefined });
assert.deepEqual(noPrice.awards[0].bonusLoot.loot, [], 'missing price callback bypassed actual bonus gear budget');
assert.equal(market.stockCount(onlyExpensive, 'expensive'), 1);
const accountConfig = loadWorldEconomy('data/kromka/economy.json').accountSin;
assert.equal(accountConfig.premium.lootMultiplier, 1.5);
assert.equal(sin.publicAccount({ premiumUntil: NOW + 1 }, accountConfig, NOW).lootMultiplier, 1.5);
assert.equal(sin.publicAccount({ premiumUntil: NOW }, accountConfig, NOW).lootMultiplier, 1);
console.log(JSON.stringify({ ok: true, baseDrops, bonusDrops, wholeT5Drops: baseDrops + bonusDrops,
  contributionPersonal: true, fractionalHashStable: true, actualStock: true,
  legacyReceiptReplay: true, noExtraTreasuryOrCash: true }));
