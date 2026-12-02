'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const tiers = require('../src/server/kromka-tiers');
const culinary = require('../src/server/culinary');
const jobs = require('../src/server/base-jobs');
const residents = require('../src/server/base-residents');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const ROOT = path.resolve(__dirname, '..');
const read = relative => JSON.parse(fs.readFileSync(path.join(ROOT, relative), 'utf8'));
const retired = new Set(['water', 'scrap', 'ammoParts']);
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const { config, itemCatalog, recipeCatalog, culinaryConfig } = catalogs;
const items = new Map(itemCatalog.items.map(row => [row.id, row]));
const recipes = new Map(recipeCatalog.recipes.map(row => [row.id, row]));
const price = id => id === 'silver' ? 1 : items.get(id)?.basePrice;
const historical = read('data/kromka/material-retirement-prices.json');
const addedRemedies = { radioprotector: 'radioprotectorcraft', sorbent: 'sorbentcraft', strongAntirad: 'strongantiradcraft' };
const historicalIds = Object.keys(historical.legacyPricing);
assert.deepEqual([...items.keys()].filter(id => !historicalIds.includes(id)).sort(), Object.keys(addedRemedies).sort(),
  'Only the three authored radiation remedies were added since the immutable retirement price snapshot');
assert.deepEqual(historicalIds.filter(id => !items.has(id)).sort(), [...retired].sort(),
  'Exactly the three retired physical materials were removed from the historical catalog');
assert.equal(items.size, historicalIds.length - retired.size + Object.keys(addedRemedies).length);
assert.equal(recipes.size, 552 + Object.keys(addedRemedies).length,
  'The retirement recipe set additionally includes the three authored radiation remedy recipes');
for (const [itemId, recipeId] of Object.entries(addedRemedies)) {
  assert.equal(items.get(itemId).category, 'aid');
  assert.deepEqual(recipes.get(recipeId)?.output, { id: itemId, qty: 1 }, `${recipeId}: canonical remedy output`);
}
for (const id of retired) assert(!items.has(id), `${id} is no longer an item`);
assert(!Object.hasOwn(culinaryConfig.ingredients, 'waterQty'));

const expectedInputs = {
  napalmcraft: { oil: 2, metalBar: 1, wood: 1 },
  medkitcraft: { medicine: 4, chemicals: 1, metalBar: 1 },
  doctorbagcraft: { medicine: 5, electronics: 1, metalBar: 1 },
  medicinecraft: { chemicals: 2, culinaryHerbs: 2 },
  reagentcraft: { oil: 2, culinaryHerbs: 3 },
  weaponpartscraft: { metalBar: 3 },
  electronicscraft: { metalBar: 1, chemicals: 1 }
};
for (const [id, inputs] of Object.entries(expectedInputs)) assert.deepEqual(recipes.get(id).inputs, inputs);
assert(!recipes.has('ammopartscraft'));
assert.deepEqual(recipes.get('pistolcraft').inputs, { metalBar: 2, weaponParts: 1 });
assert.deepEqual(recipes.get('ballisticvestcraft').inputs, { clothT3: 4, metalBarT3: 3 });
assert.deepEqual(recipes.get('polygonFlareGun01craft').inputs, { metalBar: 2, weaponParts: 1 });
const npcRecipes = read('data/economy-recipes.json').recipes;
assert(!Object.hasOwn(npcRecipes, 'ammoParts'));
for (const [output, recipe] of Object.entries(npcRecipes)) {
  assert(!retired.has(output), `Retired NPC recipe output ${output}`);
  assert(Object.keys(recipe.inputs).length, `${output}: NPC reference recipe cannot become free`);
  for (const [id, qty] of Object.entries(recipe.inputs)) {
    assert(!retired.has(id), `Retired NPC recipe input ${output}/${id}`);
    assert(Number.isFinite(qty) && qty > 0, `${output}: positive NPC reference material quantity`);
  }
}
const graph = new Map();
for (const recipe of recipeCatalog.recipes) {
  assert(items.has(recipe.output.id) && !retired.has(recipe.output.id));
  assert(Number.isSafeInteger(recipe.output.qty) && recipe.output.qty > 0);
  assert(Object.keys(recipe.inputs).length, `${recipe.id}: no free material manufacturing`);
  let batch = recipe.silverFee;
  for (const [id, qty] of Object.entries(recipe.inputs)) {
    assert(items.has(id) && !retired.has(id), `${recipe.id}: unknown/retired ingredient ${id}`);
    assert(Number.isSafeInteger(qty) && qty > 0);
    batch += price(id) * qty;
    const edges = graph.get(recipe.output.id) || new Set(); edges.add(id); graph.set(recipe.output.id, edges);
  }
  const markup = items.get(recipe.output.id).conditionMode === 'none'
    ? config.pricing.recipeMarkup : config.pricing.conditionedRecipeMarkup;
  assert(price(recipe.output.id) * recipe.output.qty >= Math.ceil(batch * markup - 1e-8),
    `${recipe.id}: full material and batch-fee price floor lost`);
  // Every gear variant still needs its own tier's refined materials. The
  // retirement does not make T5 gear from T1 metal or skip profession levels.
  const output = items.get(recipe.output.id);
  if (recipe.tier && ['weapons', 'armor', 'tools'].includes(output.category) && output.tierGroup) {
    const refined = Object.keys(recipe.inputs).map(id => items.get(id)).filter(item => item.materialKind === 'refined');
    assert(refined.length, `${recipe.id}: missing physical refined materials`);
    for (const item of refined) assert.equal(item.tier, recipe.tier);
    assert.equal(recipe.level, config.tiers[recipe.tier - 1].level);
  }
}
const active = new Set(), done = new Set();
function visit(id) {
  assert(!active.has(id), `Crafting return cycle ${id}`);
  if (done.has(id)) return;
  active.add(id); for (const input of graph.get(id) || []) visit(input); active.delete(id); done.add(id);
}
for (const id of graph.keys()) visit(id);
assert.deepEqual(recipes.get('metalBarT5refine').inputs, { oreT5: 4, metalBarT4: 1 });
assert.equal(recipes.get('metalBarT5refine').silverFee, 8);
assert.equal(recipes.get('metalBarT5refine').level, 80);

const wood = config.families.find(row => row.id === 'wood');
const cooking = recipeCatalog.recipes.filter(row => row.profession === 'craftCooking');
assert.equal(cooking.length, 24);
for (const recipe of cooking) {
  const trophy = Object.keys(recipe.inputs).find(id => items.get(id).culinaryRole === 'trophy');
  assert.equal(items.get(trophy).tier, recipe.tier);
  assert.deepEqual(recipe.inputs, { [trophy]: 2, culinaryHerbs: 1, [wood.raw.ids[recipe.tier - 1]]: 1 });
  const meal = culinary.mealDefinition(culinaryConfig, recipe.output.id);
  const player = { hp: 1 }, consumed = culinary.consumeMeal(culinaryConfig, player, recipe.output.id,
    { now: 100000, maxHp: 100 });
  assert(consumed.ok && consumed.heal === meal.heal && player.hp > 1);
}

const baseCatalog = read('data/kromka/base-building.json');
const expectedJobs = {
  filters: { input: { oil: 2, culinaryHerbs: 3 }, output: { chemicals: 3 }, duration: 3600000 },
  medicine: { input: { chemicals: 2, culinaryHerbs: 2 }, output: { medicine: 3 }, duration: 5400000 },
  parts: { input: { metalBar: 3 }, output: { weaponParts: 2 }, duration: 2700000 },
  food: { input: { culinaryHerbs: 6 }, output: { food: 5 }, duration: 7200000 }
};
for (const job of baseCatalog.jobs) {
  const expected = expectedJobs[job.id]; assert(expected);
  assert.deepEqual(job.input, expected.input); assert.deepEqual(job.output, expected.output);
  assert.equal(job.durationMs, expected.duration);
  for (const id of [...Object.keys(job.input), ...Object.keys(job.output)]) assert(items.has(id) && !retired.has(id));
  assert(!Object.hasOwn(job.output, 'silver'), 'base jobs do not issue money');
  const base = { objects: [{ id: 'actual_station', typeId: job.stationTypeId, buildingTierVersion: 1, buildingTier: 1 }], jobs: [] };
  const short = jobs.startBaseJob(structuredClone(base), job.id, baseCatalog, () => 0, 1000);
  assert.equal(short.ok, false); assert.equal(base.jobs.length, 0);
  const started = jobs.startBaseJob(base, job.id, baseCatalog, id => job.input[id] || 0, 1000);
  assert(started.ok); assert.deepEqual(started.input, expected.input);
  assert.equal(jobs.claimBaseJob(base, started.record.id, baseCatalog, started.record.completesAt - 1).ok, false);
  const finished = jobs.claimBaseJob(base, started.record.id, baseCatalog, started.record.completesAt);
  assert(finished.ok); assert.deepEqual(finished.output, expected.output);
  assert.equal(jobs.claimBaseJob(base, started.record.id, baseCatalog, started.record.completesAt + 1).ok, false);
}
assert.deepEqual(jobs.adjustedJobInput(baseCatalog.jobs.find(row => row.id === 'food'), { culinaryHerbs: .15 }),
  { culinaryHerbs: 5 }, 'agronomist saves actual herbs without zeroing the input');
const residentCatalog = read('data/base-residents.json');
assert.deepEqual(residentCatalog.residents.find(row => row.id === 'platon_bolt').questRequirement,
  { itemId: 'wood', qty: 8 }, 'resident material requirement keeps its old value');
const fort = read('data/kromka/clan-bases.json').bases.find(row => row.id === 'fort14');
assert.deepEqual(fort.benefit.weeklyGrant, { wood: 20, silver: 80 });
assert.deepEqual(fort.benefitOrders[0].cost, { medicine: 6, wood: 10 });
assert.deepEqual(fort.upkeep, { silver: 230, wood: 25 });
function bonuses(id) {
  const row = residentCatalog.residents.find(row => row.id === id);
  return residents.calculateResidentBonuses({ residentStates: { [id]: { recruited: true, assigned: true, loyalty: 80 } },
    objects: row.requiredObjectTypeIds.map(typeId => ({ typeId })) }, residentCatalog);
}
assert.equal(bonuses('senya_haul').orePerHour, 2);
assert.equal(bonuses('senya_haul').scrapPerHour, undefined);
assert.equal(bonuses('gena_bast').herbInputSavingPct, .15);
assert.equal(bonuses('gena_bast').waterUsePct, undefined);
assert.equal(baseCatalog.objects.find(row => row.id === 'water_collector').water, 10,
  'base infrastructure water utility remains');

// Validate physical item references by structure. Terrain labels, model aliases,
// faction/dialogue IDs, and immutable historical snapshots are not item rows.
let checkedFiles = 0, physicalRows = 0;
function check(value, parent = '') {
  if (Array.isArray(value)) { value.forEach(row => check(row, parent)); return; }
  if (!value || typeof value !== 'object') return;
  if (typeof value.id === 'string' && ['qty', 'min', 'max'].some(key => typeof value[key] === 'number')) {
    assert(!retired.has(value.id), `Retired physical row in ${parent}`); physicalRows++;
  }
  for (const key of ['inputs', 'input', 'output', 'cost', 'upgradeCost', 'weeklyGrant', 'initialStock'])
    if (value[key] && !Array.isArray(value[key])) for (const id of Object.keys(value[key]))
      assert(!retired.has(id), `Retired physical map ${parent}.${key}.${id}`);
  if (value.oneOf) for (const id of value.oneOf) assert(!retired.has(id));
  if (value.questRequirement?.itemId) assert(!retired.has(value.questRequirement.itemId));
  if (value.rewardComponents) for (const id of value.rewardComponents) assert(!retired.has(id));
  for (const [key, child] of Object.entries(value)) check(child, `${parent}.${key}`);
}
const files = ['data/loot-tables.json', 'data/quests.json', 'data/traders.json', 'data/economy-recipes.json',
  'data/base-residents.json', 'data/kromka/base-building.json', 'data/kromka/clan-bases.json',
  'data/kromka/economy.json', 'data/kromka/world-simulation.json', 'data/kromka/open-world-alife.json',
  'data/kromka/territory.json', 'data/kromka/public-events.json', 'data/kromka/onboarding.json',
  ...['data/locations', 'data/zones/authored', 'data/kromka/site-layouts'].flatMap(dir =>
    fs.readdirSync(path.join(ROOT, dir)).filter(name => name.endsWith('.json')).map(name => `${dir}/${name}`))];
for (const file of files) { check(read(file), file); checkedFiles++; }
const lootTables = read('data/loot-tables.json');
for (const row of [lootTables.containers.wasteland[2], lootTables.containers.basic[2],
  lootTables.enemies.raider[1], lootTables.enemies.burned[1], lootTables.enemies.basic[1]]) {
  assert(row.oneOf.includes('culinaryHerbs'));
  assert.deepEqual(row.quantityMultipliers, { culinaryHerbs: 2 });
  assert.equal(row.min, 1); assert(row.max === 1 || row.max === 2);
}
const modCatalog = read('data/generated/kromka/weapon-modifications.json');
assert.deepEqual(modCatalog, read('unity-client/Assets/Resources/RealmOfAshes/weapon-modifications.json'));
assert.equal(Object.keys(modCatalog.legacyCosts).length, 23);
assert.deepEqual(modCatalog.legacyCosts.barrel_suppressor, { ore: 2, weaponParts: 2 });
assert.deepEqual(modCatalog.modifications.find(row => row.id === 'barrel_suppressor').cost, { metalBar: 1, weaponParts: 2 });
const mods = createWeaponModifications(modCatalog, itemCatalog.items);
assert.deepEqual(mods.migrate({ barrel: 'barrel_rocket_stabilizer' }, 'knife').refund, { ore: 4, weaponParts: 2 });
check(modCatalog, 'generated-modifications');

const expectedPrices = { chemicals: 14, medicine: 18, weaponParts: 27, electronics: 20,
  medkit: 75, doctorBag: 185, napalm: 6, meal_rat: 33, pistol: 92, pistolT5: 3296 };
for (const [id, expected] of Object.entries(expectedPrices)) assert.equal(price(id), expected, `${id} DAG price`);
assert.equal(historical.schema, 'kromka.materialRetirementPrices.v1'); assert.equal(historical.version, 1);
assert.equal(Object.keys(historical.legacyPricing).length, 635);
assert.equal(Object.keys(historical.referencePricing).length, 635);
for (const table of [historical.legacyPricing, historical.referencePricing])
  for (const value of Object.values(table)) assert(Number.isSafeInteger(value) && value >= 0);
assert.equal(historical.legacyPricing.medkit, 22, 'legacy liability is not repriced at either new reference price');
assert.equal(historical.referencePricing.medkit, 69);
assert.equal(historical.legacyPricing.pistolT5, 1231);
assert.equal(historical.referencePricing.pistolT5, 3303);
assert.equal(historical.legacyPricing.scrap, price('ore'));
assert.equal(historical.legacyPricing.water, 2 * price('culinaryHerbs'));
assert.equal(historical.legacyPricing.ammoParts, price('wood'));
console.log(JSON.stringify({ ok: true, check: 'retired-materials-economy', items: items.size, recipes: recipes.size,
  culinaryRecipes: cooking.length, checkedFiles, physicalRows, prices: expectedPrices,
  scope: 'authored catalogs, actual recipe DAG, tier requirements, native cooking/jobs/resident bonuses, generated mods',
  historicalSnapshotsExcluded: ['world-rebuild-identities', 'city-backups'],
  infrastructureRetained: ['terrain water', 'base water utility', 'scrapTown', 'faction/dialogue/model aliases'] }));
