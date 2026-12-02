#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const tiers = require('../src/server/kromka-tiers');
const plots = require('../src/server/crafting-plots');
const auction = require('../src/server/faction-market');
const { loadWorldEconomy } = require('../src/server/world-economy');

const ROOT = path.resolve(__dirname, '..');
const policy = Object.freeze({ recipeMarkup: 1.5, conditionedRecipeMarkup: 1.8 });
const pricingConfig = { refining: { priceMarkup: 1.15 }, pricing: policy };
const price = (items, recipes, config = pricingConfig) => tiers.priceTieredItemsFromRecipes({ items }, { recipes }, config);
const recipe = (output, inputs, qty = 1, fee = 0, extra = {}) =>
  ({ id: `${output}recipe`, inputs, silverFee: fee, output: { id: output, qty }, ...extra });
const values = result => Object.fromEntries(result.items.map(item => [item.id, item.basePrice]));

// A batch fee is divided by the batch output; a missing mode means none,
// whitespace is normalized, and the most expensive alternative owns the floor.
const input = [{ id: 'gear', basePrice: 1, conditionMode: ' runtime ', label: { keep: true } },
  { id: 'raw', basePrice: 10 }, { id: 'refined', basePrice: 1, materialKind: 'refined' },
  { id: 'plain', basePrice: 1 }, { id: 'anchor', basePrice: 500 }];
const recipes = [recipe('gear', { refined: 2 }, 1, 2), recipe('plain', { raw: 1 }),
  recipe('refined', { raw: 3 }, 2, 1), recipe('gear', { raw: 6 }), recipe('anchor', { raw: 1 })];
const before = structuredClone({ input, recipes });
const priced = price(input, recipes);
assert.deepEqual(values(priced), { gear: 108, raw: 10, refined: 24, plain: 15, anchor: 500 });
assert.deepEqual({ input, recipes }, before, 'pricing does not mutate authored arguments');
assert.deepEqual(priced.items.map(({ basePrice, ...rest }) => rest), input.map(({ basePrice, ...rest }) => rest));
assert.equal(priced.items[0].label, input[0].label, 'metadata is preserved');
assert.deepEqual(values(price(input.slice().reverse(), recipes.slice().reverse())),
  Object.fromEntries(Object.entries(values(priced)).reverse()), 'dependency and alternative order is irrelevant');
assert.equal(values(price([{ id: 'a', basePrice: 100 }, { id: 'b', basePrice: 1 }],
  [recipe('b', { a: 1 })], { ...pricingConfig, pricing: { recipeMarkup: 1.1, conditionedRecipeMarkup: 1.1 } })).b, 110,
  'decimal multiplication does not invent a rounded-up mark');

const legacyItems = [{ id: 'raw', basePrice: 2 }, { id: 'gear', basePrice: 1, tierGroup: 'gear' },
  { id: 'material', basePrice: 1, tierGroup: 'material', materialKind: 'refined' }, { id: 'plain', basePrice: 1 }];
const legacyRecipes = [recipe('gear', { raw: 3 }, 2, 2, { tier: 1 }),
  recipe('material', { raw: 10 }, 1, 1, { tier: 1 }), recipe('plain', { raw: 20 })];
const old = price(legacyItems, legacyRecipes, { refining: { priceMarkup: 1.15 } });
assert.deepEqual(values(old), { raw: 2, gear: 6, material: 1, plain: 1 }, 'legacy valuation retains its former batch-fee calculation');
assert.deepEqual(price(legacyItems, legacyRecipes, { refining: { priceMarkup: 1.15 }, pricing: null }), old);
assert.equal(values(price(legacyItems, legacyRecipes)).gear >= 6, true, 'legacy result is also a new-policy anchor');

assert.throws(() => price(input, [recipe('plain', { unknown: 1 })]), /Unknown.*input/);
assert.throws(() => price(input, [recipe('unknown', { raw: 1 })]), /Unknown.*output/);
assert.throws(() => price(input, [recipe('plain', { plain: 1 })]), /Cyclic/);
assert.throws(() => price(input, [recipe('plain', { refined: 1 }), recipe('refined', { plain: 1 })]), /Cyclic/);
for (const invalid of [-1, Infinity, Number.MAX_SAFE_INTEGER + 1, 1.1]) {
  assert.throws(() => price([{ id: 'raw', basePrice: invalid }], []), /Unsafe/);
}
assert.throws(() => price(input, [recipe('plain', { raw: 1.5 })]), /Unsafe/);
assert.throws(() => price(input, [recipe('plain', { raw: 1 }, 0)]), /Unsafe/);
assert.throws(() => price(input, [recipe('plain', { raw: 1 }, 1, NaN)]), /Unsafe/);
assert.throws(() => price([{ id: 'raw', basePrice: Number.MAX_SAFE_INTEGER }, { id: 'out', basePrice: 0 }],
  [recipe('out', { raw: 1 })]), /Unsafe.*result/);
assert.throws(() => price([{ id: 'raw', basePrice: 1, conditionMode: 'broken' }], []), /condition mode/);
assert.throws(() => price(input, [], { ...pricingConfig, pricing: { recipeMarkup: 1.5 } }), /conditionedRecipeMarkup/);

const read = name => JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka', name), 'utf8'));
const authored = { items: read('items.json'), recipes: read('field-recipes.json'), tiers: read('tiers.json'), culinary: read('culinary.json') };
const frozen = JSON.stringify(authored);
const withPolicy = { ...authored, tiers: { ...authored.tiers, pricing: policy } };
const current = tiers.buildTieredCatalogs(withPolicy);
const legacy = tiers.buildTieredCatalogs({ ...withPolicy, legacyPricing: true });
const withoutPolicy = tiers.buildTieredCatalogs({ ...authored, tiers: { ...authored.tiers, pricing: null } });
assert.deepEqual(legacy.itemCatalog, withoutPolicy.itemCatalog, 'liability reconstruction exactly bypasses new prices');
assert.deepEqual(tiers.readTieredCatalogs(path.join(ROOT, 'data'), { legacyPricing: true }).itemCatalog, legacy.itemCatalog);
assert.deepEqual(current.recipeCatalog, legacy.recipeCatalog, 'prices never change quantities, skill gates, fees, or work');
assert.deepEqual(current.itemCatalog.items.map(({ basePrice, ...rest }) => rest),
  legacy.itemCatalog.items.map(({ basePrice, ...rest }) => rest), 'catalog rows/order/metadata are unchanged');
assert.equal(JSON.stringify(authored), frozen, 'builder does not mutate authored sources');

// Execute the real repairman's API and the real crafted-condition block in a
// small VM. Skill/talent inputs are explicitly zero for a nonpremium beginner;
// no copy of either production formula, server startup, or socket is needed.
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const items = new Map(current.itemCatalog.items.map(item => [item.id, item]));
const prices = Object.fromEntries([...items].map(([id, item]) => [id, item.basePrice]));
const context = vm.createContext({ Math, Number,
  KROMKA_ITEM_INDEXES: { basePrices: prices }, serverBaseItemId: id => id,
  serverItemTierGroup: id => items.get(id)?.tierGroup || id,
  SERVER_REPAIRABLE_ITEM_IDS: new Set([...items].filter(([, item]) => item.conditionMode !== 'none').map(([id]) => id)),
  SERVER_WEAPONS: Object.fromEntries([...items].filter(([, item]) => item.category === 'weapons')),
  SERVER_ARMOR_ITEMS: Object.fromEntries([...items].filter(([, item]) => item.category === 'armor')),
  serverSkillNorm: () => 0, serverTalentLevel: () => 0,
  clamp: (n, min, max) => Math.max(min, Math.min(max, n)),
  serverSetPlayerItemCondition: (player, id, value) => { player.condition = value; }
});
const repairStart = source.indexOf('const SERVER_REPAIRMAN_PRICE_PCT = ');
const repairEnd = source.indexOf('\n}', source.indexOf('function serverRepairmanPrice(', repairStart));
assert.ok(repairStart >= 0 && repairEnd > repairStart, 'real repair API is available');
const outputStart = source.indexOf("  if (SERVER_REPAIRABLE_ITEM_IDS.has(serverBaseItemId(crafted.output?.id || ''))) {");
const outputEnd = source.indexOf('  // Опыт профессии', outputStart);
assert.ok(outputStart >= 0 && outputEnd > outputStart, 'real crafted condition is available');
vm.runInContext(source.slice(repairStart, repairEnd + 2) + `
function outputCondition(id) {
  const actor = {}, player = {}, crafted = { output: { id } }, outputGroup = serverItemTierGroup(id);
  ${source.slice(outputStart, outputEnd)}
  return player.condition ?? 100;
}`, context);
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const now = 1000, feeOwner = { lessee: { characterId: 'owner' }, leaseEndsAt: now + 1000, feePct: .3 };
const rows = current.recipeCatalog.recipes.map(recipe => {
  const item = items.get(recipe.output.id), qty = recipe.output.qty, worth = item.basePrice * qty;
  const condition = context.outputCondition(item.id), repair = context.serverRepairmanPrice(item.id, condition) * qty;
  const materials = Object.entries(recipe.inputs).reduce((sum, [id, amount]) => sum + prices[id] * amount, 0);
  const sale = worth - auction.saleTax(worth, economy.auctions.rules)
    - auction.setupFeeFor(qty, item.basePrice, economy.auctions.rules);
  const publicFee = plots.plotCraftFee(null, economy.plots, 'guest', worth, recipe.silverFee, now).fee;
  const ownerFee = plots.plotCraftFee(feeOwner, economy.plots, 'guest', worth, recipe.silverFee, now).fee;
  const rate = plots.plotReturnRate(economy.plots, '', recipe.station, false, false);
  // Currency listed as an ingredient is spent, not returned by rollPlotReturns.
  const returnable = Object.entries(recipe.inputs).filter(([id]) => id !== 'silver')
    .reduce((sum, [id, amount]) => sum + prices[id] * amount, 0);
  const publicMargin = sale - materials - publicFee - repair;
  const ownerExpected = sale - materials + returnable * rate - ownerFee - repair;
  assert.ok(publicMargin >= 0, `${recipe.id}: full materials + public fee + mandatory repair loses ${publicMargin}`);
  assert.ok(ownerExpected >= 0, `${recipe.id}: normal returns + maximum owner fee + mandatory repair loses ${ownerExpected}`);
  return { id: item.id, tier: item.tier, price: item.basePrice, condition, repair, publicFee,
    publicMargin, ownerExpected: Number(ownerExpected.toFixed(3)) };
});
assert.equal(context.outputCondition('pistol'), 82, 'unskilled crafted gear requires repair from 82%');
assert.equal(context.outputCondition('medkit'), 100, 'unconditioned consumable needs no repair');
assert.equal(context.serverRepairmanPrice('pistol', 100), 0);
console.log(JSON.stringify({ policy, items: items.size, recipes: rows.length,
  conditionedRecipes: rows.filter(row => row.condition < 100).length,
  minPublicMargin: Math.min(...rows.map(row => row.publicMargin)),
  minOwnerExpected: Math.min(...rows.map(row => row.ownerExpected)),
  samples: ['pistol', 'pistolT5', 'leather', 'metalBar', 'medkit', 'doctorBag', 'meal_rat']
    .map(id => rows.find(row => row.id === id)),
  beginnerMedkit: { basePrice: prices.medkit,
    peacefulRetail: Math.ceil(prices.medkit * economy.blackMarket.caravanSell.peaceful),
    pveRetail: Math.ceil(prices.medkit * economy.blackMarket.caravanSell.pve) }
}));
console.log('Item price policy OK: exact DAG prices, legacy liability reconstruction, unchanged recipes/metadata, and all actual crafting margins after mandatory repair.');
