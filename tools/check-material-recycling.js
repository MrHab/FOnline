#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const recycling = require('../src/server/material-recycling');
const tiers = require('../src/server/kromka-tiers');
const plots = require('../src/server/crafting-plots');
const deathLoot = require('../src/server/kromka-death-loot');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { previewClanCraftBenefit } = require('../src/server/kromka-clan-benefits');
const buildingTiers = require('../src/server/building-tiers');
const ROOT = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));
const recipe = (id, inputs, qty = 1, extra = {}) => ({ id: `${id}craft`, inputs, output: { id, qty }, ...extra });
const simpleItems = [{ id: 'ore', basePrice: 3, materialKind: 'raw' },
  { id: 'bar', basePrice: 1000, materialKind: 'refined' },
  { id: 'gear', basePrice: 100000, category: 'armor' }, { id: 'silver', basePrice: 1, category: 'currency' }];
const simpleRecipes = [recipe('bar', { ore: 2 }, 1, { silverFee: 20000 }), recipe('gear', { bar: 2, silver: 40000 })];
const pure = recycling.createMaterialRecycling({ items: simpleItems, recipes: simpleRecipes, maxReturnRate: .5 });
assert.equal(pure.primaryValue('bar'), 3);
assert.equal(pure.primaryValue('gear'), 3, 'returns reduce the raw cost at BOTH production stages; fees/cash are not material');
const original = { itemId: 'gear', nativeChance: .95,
  outputs: [{ id: 'silver', qty: 5000 }, { id: 'ore', qty: 1 }, { id: 'ore', qty: 2 }] };
const frozen = structuredClone(original), quote = pure.quote(original);
assert.deepEqual(original, frozen);
assert.deepEqual(quote.outputs, [{ id: 'ore', qty: 3 }]);
assert.equal(quote.chance, 1 / 12);
assert.equal(quote.chance * quote.outputValue, .25 * quote.primaryValue);
assert(quote.chance < .12, 'the native minimum chance must not override a material bound');
assert.equal(pure.quote({ ...original, nativeChance: .01 }).chance, .01);
assert.equal(pure.quote({ ...original, outputs: [{ id: 'silver', qty: 9 }] }).chance, 0);
assert.equal(pure.quote({ ...original, outputs: [{ id: 'missing', qty: 1 }] }).chance, 0);
assert.equal(pure.quote({ ...original, itemId: 'missing' }).chance, 0);
for (const value of [NaN, Infinity, -.1, 1.01])
  assert.throws(() => pure.quote({ ...original, nativeChance: value }), /Invalid recycling/);
for (const qty of [.5, -1, Infinity, Number.MAX_SAFE_INTEGER + 1])
  assert.throws(() => pure.quote({ ...original, outputs: [{ id: 'ore', qty }] }), /Invalid recycling/);
const cheaper = recycling.createMaterialRecycling({ items: simpleItems,
  recipes: [...simpleRecipes, recipe('gear', { ore: 1 })], maxReturnRate: .5 });
assert.equal(cheaper.primaryValue('gear'), 1.5, 'least material cost, not highest catalog-price path');
for (const extra of [recipe('gear', { gear: 1 }), recipe('gear', { unknown: 1 })]) {
  const unproved = recycling.createMaterialRecycling({ items: simpleItems, recipes: [...simpleRecipes, extra] });
  assert.equal(unproved.quote(original).chance, 0, 'any unresolved path fails closed');
  assert.equal(unproved.basis('gear').complete, false);
}
const uncrafted = recycling.createMaterialRecycling({ items: simpleItems, recipes: [] });
assert.equal(uncrafted.quote(original).chance, 0, 'warehouse gear is never primary raw stock');
let calls = 0;
const cached = recycling.createMaterialRecycling({ items: simpleItems, recipes: simpleRecipes,
  maxOutputQty: row => { calls++; return row.output.qty; } });
cached.quote(original); const firstCalls = calls;
for (let i = 0; i < 100; i++) cached.quote(original);
assert.equal(calls, firstCalls, 'repeated actions use the cached DAG, not a full catalog rebuild');

const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const items = catalogs.itemCatalog.items, recipes = catalogs.recipeCatalog.recipes;
const byId = new Map(items.map(row => [row.id, row])), recipeById = new Map(recipes.map(row => [row.id, row]));
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const progression = read('data/kromka/character-progression.json');
const clanCatalog = read('data/kromka/clan-bases.json');
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
function fn(name) {
  const start = source.indexOf(`function ${name}(`), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start, `Missing native formula ${name}`);
  return source.slice(start, end + 2);
}
// The native output formula is executed, not reimplemented. These skill/talent
// adapters supply the same authored legal maxima as server normalization.
const context = vm.createContext({ Math, Number,
  SERVER_CRAFT_RECIPE_OUTPUTS: Object.fromEntries(recipes.map(row => [row.id, row.output])),
  serverSkillNorm: (actor, id) => (actor.skillRanks[id] - 20) / 80,
  serverTalentLevel: (actor, id) => actor.talentRanks[id] || 0 });
vm.runInContext(fn('serverCraftOutputQty'), context);
const rulesStart = source.indexOf('const SERVER_SALVAGE_RULES = {');
const rulesEnd = source.indexOf('\n};', rulesStart);
assert(rulesStart >= 0 && rulesEnd > rulesStart);
vm.runInContext(source.slice(rulesStart, rulesEnd + 3) + '\nglobalThis.salvageRules=SERVER_SALVAGE_RULES;', context);
const native = recycling.createNativeMaterialRecycling({ items, recipes, plotConfig: economy.plots, clanCatalog,
  progression, outputQty: (id, actor) => context.serverCraftOutputQty(id, actor) });
const maxActor = recycling.maximumCraftActor(progression);
assert.equal(maxActor.skillRanks.science, 100); assert.equal(maxActor.talentRanks.engineer, 2);
assert.equal(native.maxReturnRate, plots.plotReturnRate(economy.plots, '', '', true, true));
assert.equal(context.serverCraftOutputQty('ammo9craft', maxActor), recipeById.get('ammo9craft').output.qty + 6);
assert.equal(context.serverCraftOutputQty('rocketammocraft', maxActor), recipeById.get('rocketammocraft').output.qty + 2);
assert.equal(native.recipeBounds(recipeById.get('weaponpartscraft')).qty, 3);
assert.equal(native.recipeBounds(recipeById.get('reagentcraft')).qty, 5);
assert(native.recipeBounds(recipeById.get('reagentcraft')).inputs.oil < recipeById.get('reagentcraft').inputs.oil);
assert(native.recipeBounds(recipeById.get('medicinecraft')).inputs.culinaryHerbs
  < recipeById.get('medicinecraft').inputs.culinaryHerbs);
// Check the bound against actual persisted-credit previews across every
// authored territory, at credits0 and near1, ordinary/T5 workshop states.
for (const row of recipes) {
  const bounds = native.recipeBounds(row);
  const baseQty = context.serverCraftOutputQty(row.id, maxActor);
  for (const profile of clanCatalog.bases) for (const carry of [0, .9999999]) {
    const runtime = { id: 'proof', modules: { yard: 'field_workshop' }, moduleTiers: {
      yard: { id: 'proof:yard', moduleId: 'field_workshop', buildingTierVersion: 1, buildingTier: 5 }
    }, benefitCredits: Object.fromEntries([...Object.keys(row.inputs).map(id => `cost:${id}`),
      `output:${row.output.id}`].map(key => [key, carry])) };
    for (const useWorkshop of [true, false]) {
      const actual = previewClanCraftBenefit(profile, useWorkshop ? runtime : { ...runtime, modules: {} },
        row.id, row.inputs, { id: row.output.id, qty: baseQty }, { policy: buildingTiers.DEFAULT_POLICY, catalog: clanCatalog });
      assert(bounds.qty >= actual.output.qty, `${row.id}: native output maximum`);
      for (const id of Object.keys(row.inputs)) assert(bounds.inputs[id] <= (actual.requirements[id] || 0),
        `${row.id}: native input minimum ${id}`);
    }
  }
}

// Minimal native exploit witness: both recipes at the player's own leased
// ScrapTown toolbench cost no fee. Even ordinary regional returns made a
// helmet cost2.26ore while the old price-based death recovery emitted3ore.
const refine = recipeById.get('metalBarrefine'), helmet = recipeById.get('weldedhelmetcraft');
assert.deepEqual(refine.inputs, { ore: 2 }); assert.deepEqual(helmet.inputs, { metalBar: 2 });
const plot = { lessee: { characterId: 'owner' }, leaseEndsAt: 9999999999999, feePct: .3 };
for (const row of [refine, helmet]) assert.equal(plots.plotCraftFee(plot, economy.plots, 'owner', 100, row.silverFee, 1000).fee, 0);
const normalReturn = plots.plotReturnRate(economy.plots, 'scrapTown', 'tool_bench', false, false);
const priceOf = id => byId.get(id)?.basePrice || 0;
const unsafeOre = deathLoot.trashScrapQty([{ id: 'weldedHelmet', qty: 1 }], priceOf, priceOf('ore'), .25);
const expectedOre = 4 * (1 - normalReturn) ** 2;
assert(unsafeOre > expectedOre);
assert.equal(unsafeOre, 3);
assert.equal(economy.zones.blackDrop.trashValueShare, 0);
assert.equal(deathLoot.trashScrapQty([{ id: 'weldedHelmet', qty: 1 }], priceOf,
  priceOf('ore'), economy.zones.blackDrop.trashValueShare), 0);
let state = 19;
const random = () => { state ^= state << 13; state ^= state >>> 17; state ^= state << 5; return (state >>> 0) / 4294967296; };
function reproduceDeathLoop(recovery) {
  let ore = 1000, bar = 0;
  for (let i = 0; i < 1000; i++) {
    while (bar < 2 && ore >= 2) {
      ore -= 2; bar++;
      ore += plots.rollPlotReturns([{ id: 'ore', qty: 2 }], normalReturn, random)[0]?.qty || 0;
    }
    if (bar < 2) break;
    bar -= 2;
    bar += plots.rollPlotReturns([{ id: 'metalBar', qty: 2 }], normalReturn, random)[0]?.qty || 0;
    ore += recovery;
  }
  return { ore, bar };
}
const oldLoop = reproduceDeathLoop(unsafeOre);
assert(oldLoop.ore > 1000, 'native repeated return rolls reproduce the formerly positive raw-material loop');
const newLoop = reproduceDeathLoop(0);
assert(newLoop.ore + newLoop.bar * 2 < 1000, 'new destroyed gear emits no raw units');

let proved = 0, refused = 0;
const byTier = {};
for (const [id, rule] of Object.entries(context.salvageRules)) {
  const outputs = Object.entries(rule.out).map(([id, qty]) => ({ id, qty }));
  const result = native.quote({ itemId: id, outputs, nativeChance: .95 });
  assert.deepEqual(result.outputs, outputs.filter(row => row.id !== 'silver'));
  assert(result.chance >= 0 && result.chance <= .95);
  assert(result.chance * result.outputValue <= .25 * result.primaryValue + 1e-10);
  result.complete ? proved++ : refused++;
}
for (let tier = 1; tier <= 5; tier++) {
  const item = items.find(row => row.tierGroup === 'knife' && row.tier === tier);
  const result = native.quote({ itemId: item.id, outputs: [{ id: 'ore', qty: 1 }], nativeChance: .95 });
  assert(result.complete && result.chance > 0, `T${tier} remains salvageable without min1 recovery`);
  assert(result.chance * result.outputValue <= .25 * result.primaryValue + 1e-10);
  byTier[tier] = { itemId: item.id, primaryValue: result.primaryValue, chance: result.chance };
}
assert.equal(refused, 0, 'all native salvage rules have a complete primary-material production chain without ammunition components');
assert.equal(proved, Object.keys(context.salvageRules).length);
for (const id of ['pistol', 'ballisticVest']) {
  const result = native.quote({ itemId: id, outputs: [{ id: 'ore', qty: 1 }], nativeChance: .95 });
  assert(result.complete && result.chance > 0, `${id}: retired ammunition components leave a complete primary-material path`);
}
const naturalArtifact = items.find(row => row.category === 'artifacts');
assert.equal(native.basis(naturalArtifact.id).complete, false,
  'zero-price natural artifacts need their native noncraft salvage path, never an invented material price');
console.log(JSON.stringify({ ok: true, check: 'material-recycling', recipes: recipes.length,
  maxReturnRate: native.maxReturnRate, nativeGearRules: { proved, failClosed: refused }, byTier,
  formerExploit: { itemId: 'weldedHelmet', expectedOre, unsafeOre, after1000Deaths: oldLoop },
  newDestroyedRecovery: 0, scope: 'native returns/output/clan credits plus cached minimum material DAG; natural artifacts stay native' }));
