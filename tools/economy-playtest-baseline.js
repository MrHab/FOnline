#!/usr/bin/env node
'use strict';

// A deterministic, authored balance baseline. This is an integrity tool,
// not a gameplay test or a whole-build/release certificate. No saves are read.
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const assert = require('node:assert/strict');
const tiers = require('../src/server/kromka-tiers');
const { loadWorldEconomy } = require('../src/server/world-economy');
const ROOT = path.resolve(__dirname, '..');
const OUTPUT = path.join(ROOT, 'docs/economy-playtest/starting-balance-v1.json');
const digest = value => crypto.createHash('sha256').update(value).digest('hex');
const jsonHash = value => digest(JSON.stringify(value));
const read = file => JSON.parse(fs.readFileSync(path.join(ROOT, file), 'utf8'));
const byId = (a, b) => a.id < b.id ? -1 : a.id > b.id ? 1 : 0;

function build() {
  const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
  const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
  const items = catalogs.itemCatalog.items.slice().sort(byId);
  const recipes = catalogs.recipeCatalog.recipes.slice().sort(byId);
  const itemIds = new Set(items.map(row => row.id));
  assert.equal(itemIds.size, items.length);
  assert.equal(new Set(recipes.map(row => row.id)).size, recipes.length);
  for (const recipe of recipes) {
    assert(itemIds.has(recipe.output.id), 'Unknown recipe output ' + recipe.id);
    for (const id of Object.keys(recipe.inputs)) assert(itemIds.has(id), 'Unknown recipe input ' + id);
  }
  const files = [
    'server.js', '.nvmrc', 'package-lock.json', 'tools/economy-playtest-baseline.js',
    'data/kromka/economy.json', 'data/kromka/items.json', 'data/kromka/tiers.json',
    'data/kromka/field-recipes.json', 'data/kromka/culinary.json', 'data/kromka/building-tiers.json',
    'data/kromka/base-building.json', 'data/kromka/clan-bases.json', 'data/kromka/onboarding.json',
    'data/kromka/apocalypse-weapons.json', 'data/kromka/danger-ecology.json',
    'data/kromka/public-events.json', 'data/kromka/quests.json', 'data/kromka/vehicles.json',
    'data/mutants.json', 'data/loot-tables.json', 'data/artifacts.json', 'data/economy-recipes.json',
    'src/server/reward-market.js', 'src/server/faction-market.js', 'src/server/city-auctions.js',
    'src/server/reward-auction-bootstrap.js', 'src/server/premium-rewards.js',
    'src/server/culinary.js', 'src/server/crafting-plots.js', 'src/server/building-tiers.js',
    'src/server/material-recycling.js', 'src/server/retired-materials-migration.js',
    'src/server/monetary-ledger.js', 'src/server/economy-observation.js',
    'src/server/reward-budget-control.js', 'src/server/reward-budget-production.js',
    'src/server/reward-budget-server-view.js', 'src/server/reward-budget-telemetry.js',
    'src/server/reward-income-attribution.js', 'src/server/self-provision-basis.js'
  ];
  // Include pure catalog/config normalizers actually loaded by this process.
  files.push(...Object.keys(require.cache).filter(file => file.startsWith(path.join(ROOT, 'src/server') + path.sep))
    .map(file => path.relative(ROOT, file).replaceAll(path.sep, '/')));
  const sourceHashes = Object.fromEntries([...new Set(files)].sort().map(file =>
    [file, digest(fs.readFileSync(path.join(ROOT, file)))]));
  const content = {
    schema: 'roa.closedEconomyBaseline.v1', id: 'closed-economy-v1', nodeMajor: 22,
    purpose: 'Fixed starting rules and authored price anchors for a closed playtest; no equilibrium or whole-build certification',
    sourceHashes, sourceSetHash: jsonHash(sourceHashes),
    catalogs: { items: items.length, recipes: recipes.length, meals: items.filter(row => row.food).length,
      itemCatalogHash: jsonHash(catalogs.itemCatalog), recipeCatalogHash: jsonHash(catalogs.recipeCatalog) },
    economy,
    tiers: catalogs.config,
    buildingTiers: read('data/kromka/building-tiers.json'),
    culinary: read('data/kromka/culinary.json'),
    priceAnchors: items.map(row => ({ id: row.id, name: row.name, authoredTier: row.tier,
      effectiveTier: Math.max(1, row.tier || 1), category: row.category, basePrice: row.basePrice,
      conditionMode: row.conditionMode })),
    recipes: recipes.map(row => ({ ...row, requiredStationTier: tiers.requiredStationTier(catalogs.config, row) })),
    qualifications: [
      'Authored basePrice is a reference anchor, not an executed market price or guaranteed procurement bid.',
      'No account, save, live market, historical runtime state or simulation result is included.',
      'Source hashes identify the named balance inputs only; geography, client build and all gameplay dependencies need their own release preparation.',
      'The tool does not change the live controller, add a currency cap, refill stock or grant starting currency.',
      'A later balance version must be reviewed explicitly; this file cannot be overwritten by changed inputs.'
    ]
  };
  return { ...content, contentHash: jsonHash(content) };
}

function main() {
  assert.equal(Number(process.versions.node.split('.')[0]), 22, 'Use Node.js 22');
  const args = process.argv.slice(2);
  assert(args.length === 1 && ['--write', '--verify'].includes(args[0]), 'Use --write or --verify');
  const bytes = JSON.stringify(build(), null, 2) + '\n';
  if (args[0] === '--write' && !fs.existsSync(OUTPUT)) {
    fs.mkdirSync(path.dirname(OUTPUT), { recursive: true }); fs.writeFileSync(OUTPUT, bytes, { flag: 'wx' });
  } else {
    assert.equal(fs.readFileSync(OUTPUT, 'utf8'), bytes,
      'Frozen balance differs: review a new version; do not silently update the playtest baseline');
  }
  const result = JSON.parse(bytes);
  console.log(JSON.stringify({ status: 'matching-baseline', id: result.id, file: path.relative(ROOT, OUTPUT),
    contentHash: result.contentHash, sources: Object.keys(result.sourceHashes).length, ...result.catalogs,
    gameplayTestsRun: false, runtimeDataRead: false }));
}
if (require.main === module) main();
