#!/usr/bin/env node
'use strict';

// Analytical price/reward screening only. No cohort, server or authored writes.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const vm = require('node:vm');
const { performance } = require('node:perf_hooks');

const ROOT = path.resolve(__dirname, '..');
const DEST = path.join(ROOT, '.tmp/reward-economy-sensitivity');
const MODES = ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'];
const FOLD_MARKS = [60, 40, 30, 24];
const OLD_TIER_CURVE = [1, 1.8, 3.2, 5.8, 10.5];
const CASH_CURVES = [
  { id: 'cash-a', values: [1, 1.5, 2.2, 3.5, 5] },
  { id: 'cash-b', values: [1, 1.5, 2, 2.8, 4] }
];
const SELECTED_LOOT_COEFFICIENT = 6.02;
const PROFILE = { repairNorm: 0, scienceNorm: 0, talentRanks: {}, residentBonuses: {} };
const round = n => +n.toFixed(4);
const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const hash = file => crypto.createHash('sha256').update(fs.readFileSync(path.join(ROOT, file))).digest('hex');

function productionDefinitions(source, creatures) {
  const context = vm.createContext({ Object, String, Number, Array, Math,
    clamp: (value, min, max) => Math.min(max, Math.max(min, value)),
    KROMKA_MUTANT_BY_ID: Object.fromEntries(creatures.map(row => [row.id, row])),
    KROMKA_MUTANT_TYPE_ORDER: creatures.map(row => row.id) });
  const typeStart = source.indexOf('function serverEnemyTypeFromKromkaCreature(');
  assert.ok(typeStart >= 0);
  vm.runInContext(source.slice(typeStart, source.indexOf('\n}', typeStart) + 2), context);
  for (const [name, target, pattern] of [
    ['SERVER_WEAPONS', 'weapons', /^const SERVER_WEAPONS = \{[\s\S]*?^\};/m],
    ['SERVER_ENEMY_TYPES', 'enemies', /^const SERVER_ENEMY_TYPES = \[[\s\S]*?^\];/m]
  ]) {
    const declaration = source.match(pattern);
    assert.ok(declaration, `${name} production definition missing`);
    vm.runInContext(declaration[0] + `\nglobalThis.${target} = ${name};`, context);
  }
  return context;
}

// The same production repair function is evaluated against each actual catalog.
function repairPriceFor(source, items) {
  const start = source.indexOf('function serverRepairmanPrice(');
  assert.ok(start >= 0);
  const context = vm.createContext({ Math, Number,
    KROMKA_ITEM_INDEXES: { basePrices: Object.fromEntries([...items].map(([id, row]) => [id, row.basePrice])) },
    serverBaseItemId: id => id,
    SERVER_REPAIRMAN_PRICE_PCT: +source.match(/const SERVER_REPAIRMAN_PRICE_PCT = ([\d.]+);/)[1],
    SERVER_REPAIRMAN_MIN_PRICE: +source.match(/const SERVER_REPAIRMAN_MIN_PRICE = ([\d.]+);/)[1] });
  vm.runInContext(source.slice(start, source.indexOf('\n}', start) + 2), context);
  return context.serverRepairmanPrice;
}

function markdown(report) {
  const current = report.scenarios.filter(row => row.pricing === 'current');
  const legacy = report.scenarios.find(row => row.pricing === 'legacy' && row.foldMarks === 60);
  const lines = ['# Item prices and money: analytical screen', '',
    '30 kills, authored pistol profile; ordinary / premium net marks after the balance-module costs. These are authored cash ceilings, not active-controller or dynamic fulfillment forecasts.', '',
    'The fold60 baseline retains dustling/gari18. Candidates use dustling/gari22 across their actual allowed tiers. Spawn XP is tier-scaled and rounded before the gear budget, as on the server.', '',
    '| Species | Tier / danger | Legacy historical | ' + current.map(row => `${row.id} [${row.cashTierCurve.join(',')}]`).join(' | ') + ' |',
    '|---|---|---:|' + current.map(() => '---:').join('|') + '|'];
  const pair = (scenario, species, tier) => scenario.routes.filter(row => row.species === species && row.tier === tier)
    .map(row => round(row.net)).join(' / ');
  for (const route of current[0].routes.filter(row => !row.premium)) {
    lines.push(`| ${route.species} | T${route.tier} ${route.mode} | ${pair(legacy, route.species, route.tier)} | ${current.map(s => pair(s, route.species, route.tier)).join(' | ')} |`);
  }
  lines.push('', '## Candidate filter', '', '| Case | Positive routes / 54 | Minimum ordinary net | Minimum ordinary steady-wear net | Minimum novice15 net | Eligible T5 models on fold route | Pass analytical gates |',
    '|---:|---:|---:|---:|---:|---:|---|');
  for (const scenario of current) {
    const filter = scenario.filter, gear = scenario.gearEligibility.find(row => row.species === 'fold' && row.tier === 5);
    lines.push(`| ${scenario.id} | ${filter.positiveRoutes}/54 | ${filter.minimumOrdinaryNet} | ${filter.minimumOrdinarySteadyWearNet} | ${filter.minimumNovice15Net} | ${gear.affordable}/${gear.totalModels} | ${filter.pass} |`);
  }
  lines.push('', 'Full cost breakdowns, all 54 rows per scenario, novice15/30 assumptions, T5 item prices/costs and source hashes are in the accompanying JSON.', '');
  if (report.lootBudgetComparison) {
    lines.push('## Loot budget compatibility', '',
      `Smallest common budgetPerXp preserving every formerly eligible item ID: ${report.lootBudgetComparison.requiredCoefficient}; integer ceiling: ${report.lootBudgetComparison.integerCoefficient}. This changes only the eligibility ceiling; T5 chance stays .02.`, '',
      '| Species | Tier | Former eligible | New at2 | at3 | at4 | at5 | Required coefficient |',
      '|---|---:|---:|---:|---:|---:|---:|---:|');
    for (const row of report.lootBudgetComparison.routes) lines.push(`| ${row.species} | ${row.tier} | ${row.formerEligibleIds.length} | ${[2, 3, 4, 5].map(n => row.coefficients[n].eligible).join(' | ')} | ${row.requiredCoefficient} |`);
    lines.push('');
  }
  lines.push('## T5 reference-price recovery', '', '| Case | Ordinary fold net / 30 kills | Full loadout reference price | Recovery hours at30 kills/hour | Highest ordinary T5 net species |',
    '|---|---:|---:|---:|---|');
  for (const scenario of current) {
    const row = scenario.t5Recovery.rows.find(row => row.species === 'fold' && !row.premium);
    lines.push(`| ${scenario.id} | ${row.netPer30KillHour} | ${row.fullLoadoutReferencePrice} | ${row.fullLoadoutRecoveryHours} | ${scenario.bestRoutesByTier[4].ordinary[0].species} |`);
  }
  lines.push('', 'Recovery uses reference prices and completed route throughput; market availability, travel and actual player behavior are not proven.', '');
  return lines.join('\n');
}

function main() {
  const moneyTierMode = process.argv.includes('--money-tiers');
  const initialFiles = ['tools/analyze-item-money-balance.js', 'tools/simulate-reward-economy.js',
    'tools/check-reward-cohort-money-tiers.js', 'server.js',
    'src/server/kromka-tiers.js', 'src/server/reward-market.js', 'src/server/reward-economy-analysis.js',
    'src/server/crafting-plots.js', 'src/server/world-economy.js', 'data/mutants.json',
    'data/kromka/apocalypse-weapons.json', 'data/kromka/items.json', 'data/kromka/field-recipes.json',
    'data/kromka/tiers.json', 'data/kromka/culinary.json', 'data/kromka/economy.json'];
  const sourceHashes = Object.fromEntries(initialFiles.map(file => [file, hash(file)]));
  const tiers = require('../src/server/kromka-tiers');
  const rewards = require('../src/server/reward-market');
  const analysis = require('../src/server/reward-economy-analysis');
  const { loadWorldEconomy } = require('../src/server/world-economy');
  // Import only its already-verified production VM formulas; never call simulate.
  const model = require('./simulate-reward-economy'), production = model.production;
  const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json')));
  const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
  const current = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
  const legacy = tiers.readTieredCatalogs(path.join(ROOT, 'data'), { legacyPricing: true });
  assert.equal(current.config.pricing?.recipeMarkup, 1.5, 'Wait for the agreed authored pricing policy');
  assert.equal(current.config.pricing?.conditionedRecipeMarkup, 1.8, 'Wait for the agreed authored pricing policy');
  assert.notEqual(digest(current.itemCatalog), digest(legacy.itemCatalog), 'Legacy API must expose the actual old prices');
  assert.equal(digest(current.recipeCatalog), digest(legacy.recipeCatalog), 'Prices must preserve every recipe');
  assert.equal(rewards.dropChanceForTier(economy.blackMarket, 5), .02);
  assert.deepEqual([1, 2, 3, 4].map(tier => rewards.dropChanceForTier(economy.blackMarket, tier)), [.3, .3, .3, .3]);
  const comparisonBaseline = rewards.normalizeConfig({ ...economy.blackMarket,
    speciesMarks: { ...economy.blackMarket.speciesMarks, dustling: 18, gari: 18, fold: 60 },
    tierMoney: OLD_TIER_CURVE, gearTierMoney: OLD_TIER_CURVE, budgetPerXp: 2, minBudget: 15 });
  for (const file of Object.keys(require.cache).filter(file => file.startsWith(ROOT + path.sep))) {
    const relative = path.relative(ROOT, file).replaceAll(path.sep, '/');
    sourceHashes[relative] ||= hash(relative);
  }
  const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
  const definitions = productionDefinitions(source, JSON.parse(fs.readFileSync(path.join(ROOT, 'data/mutants.json'))).types);
  const baselineFile = '.tmp/reward-economy-sensitivity/live-control-independent-owners-24h-selected-t5-002.json';
  sourceHashes[baselineFile] = hash(baselineFile);
  const prior = JSON.parse(fs.readFileSync(path.join(ROOT, baselineFile)));
  const catalogSets = [{ id: 'legacy', catalogs: legacy }, { id: 'current', catalogs: current }];
  const report = { schema: 'roa.itemMoneyBalance.analytical.v1', status: 'in-progress',
    calibrationMode: moneyTierMode ? 'cash-tier-curves' : 'fold-candidates',
    analyticalOnly: true, dynamicCohortsRun: 0, actualNetworkClients: 0, equilibriumProven: false,
    pricingPolicy: current.config.pricing, sourceHashes,
    loadedAuthoredRewardConfig: economy.blackMarket,
    comparisonBaseline: { historicalCounterfactual: true,
      description: 'Loaded authoring with explicit former dustling/gari18,fold60,budgetPerXp2,minBudget15. It is not a newly simulated historical cohort.',
      speciesMarks: comparisonBaseline.speciesMarks, tierMoney: OLD_TIER_CURVE, gearTierMoney: OLD_TIER_CURVE,
      budgetPerXp: 2, minBudget: 15 },
    selectedCandidateLootCoefficient: SELECTED_LOOT_COEFFICIENT,
    catalogSemanticHashes: Object.fromEntries(catalogSets.map(row => [row.id, digest(row.catalogs)])),
    effectiveTierDropChances: Object.fromEntries([1, 2, 3, 4, 5].map(tier => [tier, rewards.dropChanceForTier(economy.blackMarket, tier)])),
    assumptions: [
      'All54 rewarded species/tier/ordinary-premium routes from the existing balance check. Actual huntingRoute calls production awardActivity with allowGear:false; no active money policy is attached, so cash is the authored ceiling.',
      'Pistol,75% hit rate, one medkit and one repair kit per attempted route, authored2% route mortality; guaranteed equipment/trophy income is excluded. Novice15 and30 are separate route attempts with the same fixed kit/healing assumptions.',
    'The additional steady-wear view replaces the single repair kit with shots times actual production weapon wear / actual kit restore. It is a fractional long-run consumption estimate, not a per-player carried-kit proof.',
      'Opportunity cost values gathered inputs at actual catalog prices, uses production craftCost and actual repairman price to make conditioned output sellable at100%. Mixed station cost uses the existing50% own/50% guest assumption, no focus and zero skills/talents.',
      moneyTierMode
        ? 'Cash-curve candidates explicitly use dustling/gari22,fold40,budgetPerXp6.02,minBudget15,old gearTierMoney and the two reported cash curves. Recipes, other source/sink rules,T5.02,other species and premium are unchanged.'
        : 'Legacy catalogs come from the module legacyPricing API. Candidates explicitly use dustling/gari22,fold40/30/24,budgetPerXp6.02,minBudget15. Other source/sink rules and T5.02 are unchanged.',
      'T5 affordability checks the actual price against production ready-gear budget for every canonical species route; it does not promise stock, demand, completed production or successful drops.',
      'Spawn XP uses the production rounded tier-scaled value (foldT5=102). Prior stored cohorts used unscaled XP (foldT5=82); their prices, gear eligibility, RNG path and cash-basis traces are unmatched, so historical nominal comparisons do not isolate coefficient effects.',
      'Prior .02 money cohorts retain their original prices and hashes. They diagnose previous mint/burn and are not a dynamic baseline for the new catalog.'
    ], profile: raw.rewardMarket.balanceProfile,
    priorMoneyEvidence: { file: baselineFile, sourceHashes: prior.sourceHashes,
      rows: [{ online: 100, ...prior.reused100.result }, ...prior.scenarios].map(row => ({ online: row.online,
        completion: row.completion, money: row.money, t5: row.t5 })) },
    priceChanges: [], scenarios: [], sourceChangedDuringRun: [], authoredFilesMutated: false };
  const oldItems = new Map(legacy.itemCatalog.items.map(row => [row.id, row]));
  for (const item of current.itemCatalog.items) if (item.basePrice !== oldItems.get(item.id)?.basePrice) {
    report.priceChanges.push({ id: item.id, tier: item.tier, category: item.category,
      old: oldItems.get(item.id)?.basePrice ?? null, current: item.basePrice });
  }
  for (const set of catalogSets) {
    const items = new Map(set.catalogs.itemCatalog.items.map(row => [row.id, row]));
    const recipes = new Map(set.catalogs.recipeCatalog.recipes.map(row => [row.output.id, row]));
    const repairPrice = repairPriceFor(source, items);
    function unitCost(itemId) {
      const recipe = recipes.get(itemId); if (!recipe) return null;
      const costs = ['producer', 'owner'].map(characterId => analysis.craftCost(recipe, items, economy.plots,
        { locationId: 'caravanCamp', characterId: 'producer', plot: { lessee: { characterId },
          leaseEndsAt: Number.MAX_SAFE_INTEGER, feePct: economy.plots.defaultFeePct } }).unitCost);
      const outputQty = production.craftOutputQty(recipe.id, PROFILE);
      const inputAndFee = (costs[0] + costs[1]) / 2 * recipe.output.qty / outputQty;
      const condition = production.outputCondition(itemId, PROFILE);
      const repair = items.get(itemId).conditionMode === 'none' ? 0 : repairPrice(itemId, condition);
      return { inputAndFee: round(inputAndFee), condition, repair, total: round(inputAndFee + repair) };
    }
    const variants = moneyTierMode ? [
      { id: 'historical', foldMarks: 60, values: OLD_TIER_CURVE },
      { id: 'old-cash-fold40', foldMarks: 40, values: OLD_TIER_CURVE },
      ...CASH_CURVES.map(row => ({ ...row, foldMarks: 40 }))
    ] : FOLD_MARKS.map(foldMarks => ({ id: `fold-${foldMarks}`, foldMarks, values: OLD_TIER_CURVE }));
    for (const variant of variants) {
      const { foldMarks } = variant;
      const speciesOverrides = { fold: foldMarks, ...(foldMarks === 60 ? {} : { dustling: 22, gari: 22 }) };
      const candidateOverrides = { speciesMarks: speciesOverrides, minBudget: 15,
        budgetPerXp: foldMarks === 60 ? 2 : SELECTED_LOOT_COEFFICIENT,
        tierMoney: [...variant.values], gearTierMoney: [...OLD_TIER_CURVE] };
      const config = rewards.normalizeConfig({ ...comparisonBaseline, ...candidateOverrides,
        speciesMarks: { ...comparisonBaseline.speciesMarks, ...speciesOverrides } });
      const routes = [], novice = [], adjacentStarter = [], gearEligibility = [], allModes = [];
      function routeResult(enemy, tier, premium, kills, mode = MODES[tier - 1]) {
        const result = analysis.huntingRoute(config, set.catalogs.config, items, enemy,
          definitions.weapons[raw.rewardMarket.balanceProfile.weaponId],
          { ...raw.rewardMarket.balanceProfile, tier, mode, premium, kills });
        const base = items.get(raw.rewardMarket.balanceProfile.weaponId);
        const gearId = tiers.tierVariantId(base.tierGroup || base.id, tier, base.tier || 1);
        const repairKits = result.shotsPerKill * kills * production.weaponShotWear(PROFILE)
          / production.fieldRepairRestore(PROFILE, gearId);
        const steadyRepair = repairKits * Math.ceil(items.get('repairKit').basePrice * config.caravanSell[result.mode]);
        return { ...result, costs: Object.fromEntries(Object.entries(result.costs).map(([key, value]) => [key, round(value)])),
          net: round(result.net), cashPerShot: round(result.cash / (result.shotsPerKill * kills)),
          netPerShot: round(result.net / (result.shotsPerKill * kills)),
          steadyWear: { repairKits: round(repairKits), repair: round(steadyRepair),
            net: round(result.net + result.costs.repair - steadyRepair) } };
      }
      for (const enemy of definitions.enemies) {
        const species = enemy.creatureTypeId || 'raider';
        const baseMarks = rewards.baseActivityMarks(config, { kind: species === 'raider' ? 'enemy' : 'mutant', creatureTypeId: species });
        if (!baseMarks) continue;
        for (const tier of set.catalogs.config.enemies.species[species]?.tiers || [1]) {
          for (const premium of [false, true]) routes.push(routeResult(enemy, tier, premium, 30));
          if (moneyTierMode) for (const mode of Object.keys(config.dangerMoney))
            for (const premium of [false, true]) allModes.push(routeResult(enemy, tier, premium, 30, mode));
          if (tier === 1) for (const kills of [15, 30]) novice.push(routeResult(enemy, tier, false, kills));
          if (species === 'listener' && tier === 2) for (const kills of [15, 30])
            adjacentStarter.push(routeResult(enemy, tier, false, kills));
          const baseXp = routes[routes.length - 1].baseXp;
          const budget = Math.max(config.minBudget, baseXp * config.budgetPerXp)
            * (config.gearTierMoney || config.tierMoney)[tier - 1] * config.dangerMoney[MODES[tier - 1]];
          const all = [...items.values()].filter(item => item.tier === tier && ['weapons', 'armor'].includes(item.category));
          const eligible = all.filter(item => item.basePrice <= budget);
          gearEligibility.push({ species, tier, mode: MODES[tier - 1], baseXp, budget: round(budget),
            totalModels: all.length, affordable: eligible.length,
            craftableAffordable: eligible.filter(item => recipes.has(item.id)).length,
            ...(tier === 5 ? { models: all.map(item => ({ id: item.id, price: item.basePrice,
              affordable: item.basePrice <= budget, craftable: recipes.has(item.id),
              initialBid: Math.max(config.minBuyPrice, Math.floor(item.basePrice * config.priceShare)),
              opportunityAndRepair: unitCost(item.id) })) } : {}) });
        }
      }
      assert.equal(routes.length, 54, 'Rewarded authored species/tier contract changed');
      for (let i = 0; i < routes.length; i += 2) {
        assert.ok(routes[i + 1].cash > routes[i].cash);
        assert.deepEqual(routes[i + 1].costs, routes[i].costs);
        assert.equal(routes[i + 1].funding, routes[i].funding);
      }
      const ordinary = routes.filter(row => !row.premium);
      const failed = routes.filter(row => row.net <= 0 || row.steadyWear.net <= 0);
      const failedNovice = novice.filter(row => row.net <= 0 || row.steadyWear.net <= 0);
      const failedAdjacentStarter = adjacentStarter.filter(row => row.net <= 0 || row.steadyWear.net <= 0);
      const failedAllModes = allModes.filter(row => row.net <= 0 || row.steadyWear.net <= 0);
      if (moneyTierMode) for (const species of new Set(ordinary.map(row => row.species))) {
        for (const mode of Object.keys(config.dangerMoney)) {
          const byTier = allModes.filter(row => row.species === species && !row.premium && row.mode === mode)
            .sort((a, b) => a.tier - b.tier);
          for (let i = 1; i < byTier.length; i++) {
            assert.ok(byTier[i].cash >= byTier[i - 1].cash, 'Tier cash progression regressed');
            assert.ok(byTier[i].net >= byTier[i - 1].net, 'Tier nominal route net regressed');
          }
        }
        for (const tier of new Set(ordinary.filter(row => row.species === species).map(row => row.tier))) {
          const byDanger = allModes.filter(row => row.species === species && !row.premium && row.tier === tier)
            .sort((a, b) => config.dangerMoney[a.mode] - config.dangerMoney[b.mode]);
          for (let i = 1; i < byDanger.length; i++) assert.ok(byDanger[i].cash >= byDanger[i - 1].cash, 'Danger cash progression regressed');
        }
      }
      if (moneyTierMode && variant.id !== 'historical') for (const row of allModes.filter(row => row.species === 'fold')) {
        const rival = allModes.find(other => other.species === 'rykhlyak' && other.tier === row.tier
          && other.mode === row.mode && other.premium === row.premium);
        assert.ok(row.net > rival.net && row.steadyWear.net > rival.steadyWear.net,
          'Harder fold must retain higher net per30kills than rykhlyak');
      }
      const filter = { positiveRoutes: routes.filter(row => row.net > 0).length,
        minimumOrdinaryNet: Math.min(...ordinary.map(row => row.net)),
        minimumOrdinarySteadyWearNet: Math.min(...ordinary.map(row => row.steadyWear.net)),
        minimumNovice15Net: Math.min(...novice.filter(row => row.kills === 15).map(row => row.net)),
        minimumNovice15SteadyNet: Math.min(...novice.filter(row => row.kills === 15).map(row => row.steadyWear.net)),
        listenerT2Steady15Net: adjacentStarter.find(row => row.kills === 15).steadyWear.net,
        failedRoutes: failed.map(row => ({ species: row.species, tier: row.tier, premium: row.premium,
          net: row.net, steadyNet: row.steadyWear.net })),
        failedNovice: failedNovice.map(row => ({ species: row.species, kills: row.kills, net: row.net, steadyNet: row.steadyWear.net })),
        failedAdjacentStarter,
        allModeRows: allModes.length, failedAllModes,
        minimumAllModeOrdinarySteadyNet: allModes.length ? Math.min(...allModes.filter(row => !row.premium).map(row => row.steadyWear.net)) : null,
        tierAndDangerCashProgression: true,
        tierNominalNetProgression: true,
        harderFoldNetExceedsRykhlyak: moneyTierMode && variant.id !== 'historical',
        pass: !failed.length && !failedNovice.length && !failedAdjacentStarter.length && !failedAllModes.length };
      const productionCosts = ['ammo9', 'ammo556', 'medkit', 'antibiotics', 'repairKit'].map(id => {
        const cost = unitCost(id), item = items.get(id);
        const initialBid = Math.max(config.minBuyPrice, Math.floor(item.basePrice * config.priceShare));
        const auctionNet = item.basePrice * (1 - raw.auctions.taxPct - raw.auctions.setupFeePct);
        return { id, price: item.basePrice, initialBid, opportunityAndRepair: cost,
          initialBidMargin: round(initialBid - cost.total), auctionNet: round(auctionNet),
          ordinaryAuctionMargin: round(auctionNet - cost.total) };
      });
      const bestRoutesByTier = [1, 2, 3, 4, 5].map(tier => ({ tier,
        ordinary: routes.filter(row => row.tier === tier && !row.premium).sort((a, b) => b.net - a.net)
          .map(({ species, cash, net, shotsPerKill, cashPerShot, netPerShot }) => ({ species, cash, net, shotsPerKill, cashPerShot, netPerShot })),
        premium: routes.filter(row => row.tier === tier && row.premium).sort((a, b) => b.net - a.net)
          .map(({ species, cash, net, shotsPerKill, cashPerShot, netPerShot }) => ({ species, cash, net, shotsPerKill, cashPerShot, netPerShot })) }));
      const t5Loadout = raw.rewardMarket.balanceProfile.gearIds.map(id => {
        const item = items.get(id), variantId = tiers.tierVariantId(item.tierGroup || id, 5, item.tier || 1);
        return { id: variantId, price: items.get(variantId).basePrice };
      });
      const loadoutPrice = t5Loadout.reduce((n, row) => n + row.price, 0);
      const t5Recovery = routes.filter(row => row.tier === 5).map(row => ({ species: row.species, premium: row.premium,
        fullLoadoutReferencePrice: loadoutPrice, netPer30KillHour: row.net,
        fullLoadoutRecoveryHours: row.net > 0 ? round(loadoutPrice / row.net) : null,
        steadyWearRecoveryHours: row.steadyWear.net > 0 ? round(loadoutPrice / row.steadyWear.net) : null }));
      report.scenarios.push({ id: variant.id, pricing: set.id, foldMarks, cashTierCurve: variant.values,
        gearTierCurve: OLD_TIER_CURVE, localOverrides: candidateOverrides,
        routes, allModes, novice, adjacentStarter, gearEligibility, productionCosts, filter, bestRoutesByTier,
        t5Recovery: { loadout: t5Loadout, fullLoadoutReferencePrice: loadoutPrice,
          assumption: 'One completed30-kill route per hour; no sale/drop/trophy income or opening-money credit. Reference price divided by net is a nominal acquisition-time estimate, not measured travel, market stock or a guaranteed death recovery.',
          rows: t5Recovery } });
    }
  }
  for (const pricing of ['legacy', 'current']) {
    const scenarios = report.scenarios.filter(row => row.pricing === pricing), baseline = scenarios[0];
    for (const scenario of scenarios.slice(1)) {
      const unchanged = row => !['fold', 'dustling', 'gari'].includes(row.species);
      if (!moneyTierMode) assert.deepEqual(scenario.routes.filter(unchanged), baseline.routes.filter(unchanged));
    }
    for (const scenario of scenarios.slice(2)) {
      assert.deepEqual(scenario.novice, scenarios[1].novice, 'Cash tier curve affected T1 novices');
      assert.deepEqual(scenario.gearEligibility, scenarios[1].gearEligibility, 'Fold-only differences affected gear budgets');
    }
  }
  const newItems = new Map(current.itemCatalog.items.map(row => [row.id, row]));
  const legacyGear = report.scenarios.find(row => row.pricing === 'legacy' && row.foldMarks === 60).gearEligibility;
  const lootRoutes = legacyGear.map(route => {
    const scale = comparisonBaseline.gearTierMoney[route.tier - 1] * comparisonBaseline.dangerMoney[route.mode];
    const former = [...oldItems.values()].filter(item => item.tier === route.tier
      && ['weapons', 'armor'].includes(item.category) && item.basePrice <= route.budget);
    const binding = former.map(item => ({ id: item.id, oldPrice: item.basePrice,
      newPrice: newItems.get(item.id).basePrice,
      required: newItems.get(item.id).basePrice / scale <= comparisonBaseline.minBudget ? 0
        : newItems.get(item.id).basePrice / (route.baseXp * scale) }))
      .sort((a, b) => b.required - a.required || a.id.localeCompare(b.id))[0] || null;
    return { species: route.species, tier: route.tier, mode: route.mode, baseXp: route.baseXp,
      oldBudget: route.budget, formerEligibleIds: former.map(item => item.id).sort(),
      requiredCoefficient: binding ? Math.ceil(binding.required * 1e6) / 1e6 : 0, bindingItem: binding,
      coefficients: {} };
  });
  const requiredCoefficient = Math.max(...lootRoutes.map(row => row.requiredCoefficient));
  const testedCoefficients = [...new Set([2, 3, 4, 5, requiredCoefficient, SELECTED_LOOT_COEFFICIENT])];
  for (const route of lootRoutes) for (const coefficient of testedCoefficients) {
    const lootConfig = rewards.normalizeConfig({ ...comparisonBaseline, budgetPerXp: coefficient });
    assert.equal(lootConfig.budgetPerXp, coefficient, 'Required coefficient exceeds supported production limits');
    const budget = Math.max(lootConfig.minBudget, route.baseXp * lootConfig.budgetPerXp)
      * (lootConfig.gearTierMoney || lootConfig.tierMoney)[route.tier - 1] * lootConfig.dangerMoney[route.mode];
    const all = [...newItems.values()].filter(item => item.tier === route.tier && ['weapons', 'armor'].includes(item.category));
    const eligible = all.filter(item => item.basePrice <= budget), ids = new Set(eligible.map(item => item.id));
    const lostIds = route.formerEligibleIds.filter(id => !ids.has(id));
    route.coefficients[coefficient] = { budget: round(budget), eligible: eligible.length,
      eligibleByCategory: Object.fromEntries(['weapons', 'armor'].map(category => [category,
        eligible.filter(item => item.category === category).length])),
      oldItemIdsPreserved: !lostIds.length, lostIds };
    if (coefficient === requiredCoefficient) assert.equal(lostIds.length, 0, 'Required scalar lost a formerly eligible item');
  }
  report.lootBudgetComparison = { comparisonBaselineCoefficient: comparisonBaseline.budgetPerXp,
    loadedAuthoredCoefficient: economy.blackMarket.budgetPerXp, selectedCoefficient: SELECTED_LOOT_COEFFICIENT,
    testedCoefficients, requiredCoefficient, integerCoefficient: Math.ceil(requiredCoefficient),
    bindingRoutes: lootRoutes.filter(row => row.requiredCoefficient === requiredCoefficient)
      .map(({ species, tier, mode, bindingItem }) => ({ species, tier, mode, bindingItem })),
    summary: Object.fromEntries(testedCoefficients.map(coefficient => [coefficient, {
      allFormerItemIdsPreserved: lootRoutes.every(row => row.coefficients[coefficient].oldItemIdsPreserved),
      zeroEligibleRoutes: lootRoutes.filter(row => !row.coefficients[coefficient].eligible)
        .map(({ species, tier, mode }) => ({ species, tier, mode })),
      formerItemsLost: lootRoutes.reduce((n, row) => n + row.coefficients[coefficient].lostIds.length, 0)
    }])), routes: lootRoutes,
    changesCash: false, changesChance: false, changesRecipes: false };
  report.sourceChangedDuringRun = Object.keys(sourceHashes).filter(file => sourceHashes[file] !== hash(file));
  report.status = report.sourceChangedDuringRun.length ? 'source-changed' : 'complete';
  fs.mkdirSync(DEST, { recursive: true });
  const reportStem = moneyTierMode ? 'item-money-tier-curves-analytical' : 'item-money-balance-novice22-loot-selected-analytical';
  const reportFile = path.join(DEST, reportStem + '.json');
  fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
  fs.writeFileSync(path.join(DEST, reportStem + '.md'), markdown(report));
  assert.deepEqual(report.sourceChangedDuringRun, [], 'Analytical dependencies changed during execution');
  console.log(JSON.stringify({ report: reportFile, changedPrices: report.priceChanges.length,
    candidates: report.scenarios.filter(row => row.pricing === 'current').map(row => ({ id: row.id, foldMarks: row.foldMarks, ...row.filter })),
    lootRequiredCoefficient: report.lootBudgetComparison.requiredCoefficient,
    lootBindingRoutes: report.lootBudgetComparison.bindingRoutes,
    dynamicCohortsRun: 0, sourceChangedDuringRun: report.sourceChangedDuringRun }));
  if (process.argv.includes('--cohorts')) runCandidateCohorts(model, report, reportFile, prior);
}

function runCandidateCohorts(model, analytical, analyticalFile, prior) {
  const { performance } = require('node:perf_hooks');
  const moneyTierMode = analytical.calibrationMode === 'cash-tier-curves';
  const reportFile = path.join(DEST, moneyTierMode ? 'item-money-tier-curves-24h100.json' : 'item-money-balance-24h100-candidates.json');
  assert.ok(!fs.existsSync(reportFile), 'Preserve completed cohorts; use the stored report instead of rerunning');
  const files = [...new Set([...Object.keys(analytical.sourceHashes), path.relative(ROOT, analyticalFile).replaceAll(path.sep, '/')])];
  const sourceHashes = Object.fromEntries(files.map(file => [file, hash(file)]));
  const standard = { seed: 17, premiumShare: .5, producerShare: .35, rareProducers: true,
    productionPriority: 'rotate', rewardBudgetControl: { mode: 'simulation', live: true },
    routeCashAttribution: { enabled: true, trophySales: false } };
  const old = prior.reused100.result;
  const report = { schema: 'roa.itemMoneyBalance.candidates.v1', status: 'in-progress', hours: 24, online: 100,
    sourceHashes, loadedSourceHashes: model.loadedSourceHashes, sourceChangedDuringRun: [], parameters: standard,
    pricingPolicy: analytical.pricingPolicy, analyticalFile,
    priorSelected100: { file: '.tmp/reward-economy-sensitivity/live-control-independent-owners-24h-selected-t5-002.json',
      result: old, sourceHashes: prior.reused100.sourceHashes,
      sourceDifferences: Object.keys(prior.reused100.sourceHashes).filter(file => prior.reused100.sourceHashes[file] !== sourceHashes[file]),
      matchedCashBasis: false, matchedSpawnXpAdapter: false,
      description: 'Stored .02/100 row used former item prices/rewards and unscaled XP. Nominal totals are historical; gear eligibility,RNG path,consumed lots and proof traces were not aligned or rerun.' },
    assumptions: [
      moneyTierMode
        ? 'Exactly two new active independent-owner24h100 cash-curve cohorts: dustling/gari22,fold40,budgetPerXp6.02,minBudget15,old gear curve; cash tier curves are explicit. No old-price baseline is repeated.'
        : 'Exactly two new active independent-owner24h100 cohorts, local dustling/gari22,fold30 or24,budgetPerXp6.02,minBudget15. No old-price baseline is repeated.',
      'Economic parameters match prior cohorts. Existing optional route-cash attribution is enabled observationally to split actual producer/hunter repair payments; it creates no controller credits and sells no trophies.',
      'Same five preferred species routes are retained. This does not model optimal route switching: all54 analytical routes and per-shot comparisons expose where another species pays more.',
      'Gathering, craft difficulty, finite stock, actual80/20 and premium settlement, owner FIFO bounds, unknown basis, fees, deaths and restart remain production-derived. Established opening equipment/wallets are not new-account onboarding.',
      'Actual rounded spawn XP is used before gear draws. The old stored cohort had unscaled XP and is not a matched causal baseline for prices,coefficients or consumed cash basis.',
      'Money custody is communal; independent commodity owners do not prove individual wallet solvency. Measured network clients, full-server coverage and equilibrium remain outside scope.'
    ], scenarios: [], actualNetworkClients: 0, fullServerCoverage: false, equilibriumProven: false, authoredFilesMutated: false };
  const save = () => fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
  function requireStable() {
    report.sourceChangedDuringRun = files.filter(file => sourceHashes[file] !== hash(file));
    if (report.sourceChangedDuringRun.length) { report.status = 'source-changed'; save();
      throw new Error('Candidate dependencies changed: ' + report.sourceChangedDuringRun.join(', ')); }
  }
  save(); const started = performance.now();
  for (const key of moneyTierMode ? ['cash-a', 'cash-b'] : [30, 24]) {
    requireStable();
    const screened = analytical.scenarios.find(row => row.pricing === 'current'
      && (moneyTierMode ? row.id === key : row.foldMarks === key));
    const fold = screened.foldMarks;
    assert.equal(screened.filter.pass, true, 'Route/novice analytical gate failed');
    assert.equal(analytical.lootBudgetComparison.summary[SELECTED_LOOT_COEFFICIENT].allFormerItemIdsPreserved, true);
    const at = performance.now();
    const result = model.simulate({ ...standard, online: Array(24).fill(100),
      name: `item-money-new-prices:${screened.id}:складень${fold}:100:24h`, rewardConfigOverrides: screened.localOverrides });
    requireStable();
    assert.equal(result.money.difference, 0); assert.equal(result.items.difference, 0);
    assert.equal(result.restartedWithoutReseed, true);
    assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
    const evidence = result.budgetControl.costEvidence;
    const activities = evidence.filter(row => row.tier === 5).reduce((n, row) => n + row.activities, 0);
    assert.equal(result.gear[4].wanted, Math.floor(activities * .02 + 1e-9));
    const cashAttribution = result.routeCashAttribution;
    const repairByOwner = Object.fromEntries(['hunter', 'producer', 'solo'].map(owner => [owner,
      cashAttribution.debits.filter(row => row.owner === owner && row.kind === 'repair').reduce((n, row) => n + row.amount, 0)
      + cashAttribution.expenses.filter(row => row.owner === owner).reduce((n, row) => n + row.amount, 0)]));
    assert.equal(Object.values(repairByOwner).reduce((n, value) => n + value, 0), result.conditions.repairmanBurned,
      'Attributed repair burns must reconcile to actual paid service');
    const production = result.series.reduce((out, row) => {
      for (const key of ['gatherBudget', 'gatherRemaining', 'craftWorkBudget', 'craftWorkRemaining'])
        out[key] = (out[key] || 0) + row.production[key];
      return out;
    }, {});
    production.gatherUsed = production.gatherBudget - production.gatherRemaining;
    production.workUsed = production.craftWorkBudget - production.craftWorkRemaining;
    const cashBasis = evidence.reduce((out, row) => {
      for (const key of ['usedQty', 'knownQty', 'unknownQty', 'acceptedEpisodes', 'rejectedEpisodes'])
        out[key] = (out[key] || 0) + row.cashCostBasis[key];
      return out;
    }, {});
    const summary = { id: screened.id, foldMarks: fold, speciesLabel: 'складень', milliseconds: performance.now() - at,
      parameters: result.parameters, completion: result.completedActivityFraction,
      kills: result.kills, plannedKills: result.plannedKills, money: result.money,
      netPerOnlineHour: round(result.money.netMoneyAdded / 2400),
      t5: { ...result.gear[4], completedActivities: activities,
        fulfillment: result.gear[4].wanted ? result.gear[4].received / result.gear[4].wanted : null,
        newGearCrafted: Object.entries(result.crafted).filter(([id]) => model.items.get(id)?.tier === 5
          && ['weapons', 'armor'].includes(model.items.get(id)?.category)).reduce((n, [, qty]) => n + qty, 0) },
      otherTiers: result.gear.slice(0, 4), production, conditions: result.conditions, repairByOwner,
      fallbacks: result.budgetControl.fallbacks, acceptedPlans: result.budgetControl.acceptedPlans,
      reducedActivities: result.budgetControl.reducedActivities,
      peakAdmissionTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall)),
      ownerSidecars: result.budgetControl.ownerSidecars, cashBasis,
      cashGap: result.money.difference, itemGap: result.items.difference,
      restartedWithoutReseed: result.restartedWithoutReseed,
      historicalComparison: { matchedPricesOrCashBasis: false, matchedSpawnXpAdapter: false,
        netMoneyChange: result.money.netMoneyAdded - old.money.netMoneyAdded,
        netMoneyPctChange: round(100 * (result.money.netMoneyAdded / old.money.netMoneyAdded - 1)),
        completionChange: round(result.completedActivityFraction - old.completion),
        t5ReceivedChange: result.gear[4].received - old.t5.received,
        t5ShortageChange: result.gear[4].shortage - old.t5.shortage } };
    report.scenarios.push(summary); report.milliseconds = performance.now() - started; save();
    console.log(JSON.stringify({ id: screened.id, fold, completion: summary.completion, net: summary.money.netMoneyAdded,
      netPerOnlineHour: summary.netPerOnlineHour, t5: summary.t5, repairByOwner,
      cashGap: summary.cashGap, itemGap: summary.itemGap, sourceChangedDuringRun: [] }));
  }
  requireStable(); report.status = 'complete'; save();
  console.log(JSON.stringify({ report: reportFile, status: report.status, sourceChangedDuringRun: [], actualNetworkClients: 0 }));
}

function dynamicSummary(model, result, online, boundedRepairByOwner = null) {
  const evidence = result.budgetControl.costEvidence;
  const activities = evidence.filter(row => row.tier === 5).reduce((n, row) => n + row.activities, 0);
  assert.equal(result.gear[4].wanted, Math.floor(activities * .02 + 1e-9));
  const attribution = result.routeCashAttribution;
  const repairByOwner = boundedRepairByOwner || Object.fromEntries(['hunter', 'producer', 'solo'].map(owner => [owner,
    attribution.debits.filter(row => row.owner === owner && row.kind === 'repair').reduce((n, row) => n + row.amount, 0)
    + attribution.expenses.filter(row => row.owner === owner).reduce((n, row) => n + row.amount, 0)]));
  assert.equal(Object.values(repairByOwner).reduce((n, value) => n + value, 0), result.conditions.repairmanBurned);
  assert.equal(result.money.difference, 0); assert.equal(result.items.difference, 0);
  assert.equal(result.restartedWithoutReseed, true);
  assert.equal(result.budgetControl.ownerSidecars.capacityLosses, 0);
  const production = result.series.reduce((out, row) => {
    for (const key of ['gatherBudget', 'gatherRemaining', 'craftWorkBudget', 'craftWorkRemaining'])
      out[key] = (out[key] || 0) + row.production[key];
    return out;
  }, {});
  production.gatherUsed = production.gatherBudget - production.gatherRemaining;
  production.workUsed = production.craftWorkBudget - production.craftWorkRemaining;
  const cashBasis = evidence.reduce((out, row) => {
    for (const key of ['usedQty', 'knownQty', 'unknownQty', 'acceptedEpisodes', 'rejectedEpisodes'])
      out[key] = (out[key] || 0) + row.cashCostBasis[key];
    return out;
  }, {});
  return { online, parameters: result.parameters, completion: result.completedActivityFraction,
    kills: result.kills, plannedKills: result.plannedKills, money: result.money,
    netPerOnlineHour: round(result.money.netMoneyAdded / (online * 24)),
    t5: { ...result.gear[4], completedActivities: activities,
      fulfillment: result.gear[4].wanted ? result.gear[4].received / result.gear[4].wanted : null,
      meanFractionalCarry: round(activities * .02 - result.gear[4].wanted),
      newGearCrafted: Object.entries(result.crafted).filter(([id]) => model.items.get(id)?.tier === 5
        && ['weapons', 'armor'].includes(model.items.get(id)?.category)).reduce((n, [, qty]) => n + qty, 0) },
    otherTiers: result.gear.slice(0, 4), production: { ...production,
      craftedSupply: Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, result.crafted[id] || 0])),
      endingSupply: result.series.at(-1).supplies }, conditions: result.conditions, repairByOwner,
    fallbacks: result.budgetControl.fallbacks, acceptedPlans: result.budgetControl.acceptedPlans,
    reducedActivities: result.budgetControl.reducedActivities,
    peakAdmissionTargetShortfall: Math.max(0, ...result.budgetControl.admissions.map(row => row.targetShortfall)),
    ownerSidecars: result.budgetControl.ownerSidecars, cashBasis,
    cashGap: result.money.difference, itemGap: result.items.difference,
    restartedWithoutReseed: result.restartedWithoutReseed };
}

function finalInputs(legacyPricing = false) {
  const candidateFile = '.tmp/reward-economy-sensitivity/item-money-tier-curves-24h100.json';
  const analyticalFile = '.tmp/reward-economy-sensitivity/item-money-tier-curves-analytical.json';
  const candidate = JSON.parse(fs.readFileSync(path.join(ROOT, candidateFile)));
  const analytical = JSON.parse(fs.readFileSync(path.join(ROOT, analyticalFile)));
  assert.equal(candidate.status, 'complete'); assert.deepEqual(candidate.sourceChangedDuringRun, []);
  const reused100 = candidate.scenarios.find(row => row.id === 'cash-a');
  assert.ok(reused100);
  const reward = require('../src/server/reward-market');
  const tiers = require('../src/server/kromka-tiers');
  const dataDir = path.join(ROOT, 'data');
  const currentCatalogs = tiers.readTieredCatalogs(dataDir);
  const oldCatalogs = tiers.readTieredCatalogs(dataDir, { legacyPricing: true });
  assert.equal(digest(currentCatalogs.recipeCatalog), digest(oldCatalogs.recipeCatalog));
  const stripPrices = catalogs => catalogs.itemCatalog.items.map(({ basePrice, ...item }) => item);
  assert.deepEqual(stripPrices(currentCatalogs), stripPrices(oldCatalogs), 'Legacy wrapper must change only prices');
  assert.equal(require.cache[require.resolve('./simulate-reward-economy')], undefined,
    'Final CLI must be a fresh child process before model import');
  const originalRead = tiers.readTieredCatalogs;
  const catalogReads = [];
  if (legacyPricing) tiers.readTieredCatalogs = (directory, options) => {
    assert.equal(path.resolve(directory), dataDir, 'Unexpected catalog read in isolated legacy model');
    assert.equal(options, undefined, 'Model unexpectedly selects another catalog mode');
    catalogReads.push({ directory: path.resolve(directory), legacyPricing: true });
    return originalRead(directory, { legacyPricing: true });
  };
  let model;
  try { model = require('./simulate-reward-economy'); }
  finally { tiers.readTieredCatalogs = originalRead; }
  assert.equal(digest(model.catalogs), digest(legacyPricing ? oldCatalogs : currentCatalogs));
  assert.equal(legacyPricing ? catalogReads.length : 0, legacyPricing ? 1 : 0);
  const expected = reward.normalizeConfig({ ...analytical.loadedAuthoredRewardConfig,
    ...reused100.parameters.rewardConfigOverrides,
    speciesMarks: { ...analytical.loadedAuthoredRewardConfig.speciesMarks,
      ...reused100.parameters.rewardConfigOverrides.speciesMarks } });
  assert.deepEqual(model.config, expected, 'Authored selected policy differs from the passed A100 effective config');
  const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json')));
  const reversed = structuredClone(raw);
  Object.assign(reversed.rewardMarket, { tierMoney: OLD_TIER_CURVE, budgetPerXp: 2 });
  Object.assign(reversed.rewardMarket.speciesMarks, { fold: 60, gari: 18, dustling: 18 });
  delete reversed.rewardMarket.gearTierMoney;
  assert.equal(digest(reversed), candidate.loadedSourceHashes.economySemantic,
    'Authored data changed beyond the exact selected promotion');
  assert.equal(digest(currentCatalogs), analytical.catalogSemanticHashes.current,
    'Catalog changed since the passed A100 trial');
  const literalDifferences = Object.keys(candidate.sourceHashes).filter(file => candidate.sourceHashes[file] !== hash(file));
  assert.ok(literalDifferences.every(file => ['data/kromka/economy.json', 'tools/analyze-item-money-balance.js'].includes(file)),
    'A100 dependencies changed beyond driver additions and the exact authored promotion: ' + literalDifferences.join(', '));
  const files = [...new Set([...Object.keys(candidate.sourceHashes), candidateFile, analyticalFile,
    ...Object.keys(require.cache).filter(file => file.startsWith(ROOT + path.sep))
      .map(file => path.relative(ROOT, file).replaceAll(path.sep, '/'))])];
  return { model, reward, candidate, reused100, candidateFile, analyticalFile, files, literalDifferences,
    compatibility: { normalizedEffectiveConfigEqual: true, authoredChangesOnlySelectedPromotion: true,
      actualLoadedRewardConfigSemantic: digest(model.config), selectedEffectiveConfigSemantic: digest(expected),
      actualLoadedCatalogSemantic: digest(model.catalogs), currentCatalogSemantic: digest(currentCatalogs),
      legacyCatalogSemantic: digest(oldCatalogs), legacyRecipeAndNonpriceItemSemanticsEqual: true,
      isolatedLegacyCatalogReads: catalogReads, catalogApiRestoredAfterImport: tiers.readTieredCatalogs === originalRead } };
}

function finalReportBase(input, schema) {
  const sourceHashes = Object.fromEntries(input.files.map(file => [file, hash(file)]));
  return { schema, status: 'in-progress', hours: 24, sourceHashes,
    loadedSourceHashes: input.model.loadedSourceHashes, compatibility: input.compatibility,
    reused100LiteralSourceDifferences: input.literalDifferences, sourceChangedDuringRun: [],
    actualNetworkClients: 0, fullServerCoverage: false, equilibriumProven: false, authoredFilesMutated: false,
    assumptions: [
      'Current production model and actual rounded spawn XP are used for every new row. No historical report is relabeled as a matched baseline.',
      'Independent FIFO commodity owners reconcile to communal physical inventory and cash. Individual wallet solvency, optimal route switching, geography, real clients and inflation equilibrium are not proven.',
      'Finite stock, recipe difficulty, T5.02, actual fees/repairs/deaths, premium settlement, funding carry and restart remain production-derived. Existing route-cash attribution is observational; no trophy sales or controller income credits.',
      'Established opening gear and1000marks total per modeled account are explicit endowments; solo splits500/500 between its two roles. This is not fresh-account onboarding.',
      'Gear requests are deterministic means with fractional carry, not an individual random-drop forecast. Unknown basis/fallbacks and positive soft-target shortfall remain visible.'
    ] };
}

function guardedWriter(report, reportFile) {
  const save = () => fs.writeFileSync(reportFile, JSON.stringify(report, null, 2));
  const stable = () => {
    report.sourceChangedDuringRun = Object.keys(report.sourceHashes).filter(file => report.sourceHashes[file] !== hash(file));
    if (report.sourceChangedDuringRun.length) { report.status = 'source-changed'; save();
      throw new Error('Final dependencies changed: ' + report.sourceChangedDuringRun.join(', ')); }
  };
  return { save, stable };
}

function standardFinal(online) {
  return { online: Array(24).fill(online), seed: 17, premiumShare: online === 1 ? 0 : .5,
    producerShare: .35, rareProducers: true, productionPriority: 'rotate',
    rewardBudgetControl: { mode: 'simulation', live: true }, routeCashAttribution: { enabled: true, trophySales: false } };
}

// Three totals from actual paid repair callbacks; no per-event trace storage.
function withBoundedRepairObserver(run) {
  const routeCash = require('./reward-route-cash'), originalSpend = routeCash.spend;
  const repairByOwner = { hunter: 0, producer: 0, solo: 0 };
  routeCash.spend = (state, entry) => {
    assert.ok(state == null, 'Bounded observer requires full provenance tracing disabled');
    if (entry.kind === 'repair') {
      assert.ok(Object.hasOwn(repairByOwner, entry.owner), 'Unexpected repair money owner');
      assert.ok(Number.isSafeInteger(entry.amount) && entry.amount >= 0);
      repairByOwner[entry.owner] += entry.amount;
      assert.ok(Number.isSafeInteger(repairByOwner[entry.owner]));
    }
    return originalSpend(state, entry);
  };
  try { return { result: run(), repairByOwner }; }
  finally { routeCash.spend = originalSpend; }
}

function matchedLegacyMain() {
  const reportFile = path.join(DEST, 'item-money-matched-legacy-24h100.json');
  assert.ok(!fs.existsSync(reportFile), 'Use the completed matched control; do not rerun it');
  const input = finalInputs(true), report = finalReportBase(input, 'roa.itemMoneyBalance.matchedLegacy.v1');
  const overrides = { speciesMarks: { dustling: 18, gari: 18, fold: 60 }, tierMoney: OLD_TIER_CURVE,
    gearTierMoney: OLD_TIER_CURVE, budgetPerXp: 2, minBudget: 15,
    dropChance: .3, dropChanceByTier: { 5: .02 } };
  const expectedOld = input.reward.normalizeConfig({ ...input.model.config, ...overrides,
    speciesMarks: { ...input.model.config.speciesMarks, ...overrides.speciesMarks } });
  report.offlineCatalogMode = 'legacyPricing:true before model import; real API, then restored';
  report.effectiveRewardConfig = expectedOld; report.effectiveRewardConfigSemantic = digest(expectedOld);
  report.currentProductionVersions = true; report.historicalRuntimeRecreated = false;
  const io = guardedWriter(report, reportFile); io.stable(); io.save();
  const at = performance.now();
  const result = input.model.simulate({ ...standardFinal(100), name: 'matched-current-adapter-legacy-prices:100:24h',
    rewardConfigOverrides: overrides });
  io.stable(); report.result = dynamicSummary(input.model, result, 100);
  const selected = input.reused100;
  report.comparisonToSelectedA100 = { matchedCorrectedModel: true, sameNativeSourceVersions: true,
    driverLiteralHashDiffers: true, intendedDifferences: ['Legacy versus new catalog prices.',
      'Explicit former cash18/fold60/oldtiers and loot budget2 versus selected22/fold40/cashA/loot6.02; gear curve staysold.'],
    selectedNet: selected.money.netMoneyAdded, legacyNet: result.money.netMoneyAdded,
    netReduction: result.money.netMoneyAdded - selected.money.netMoneyAdded,
    netReductionPct: round(100 * (1 - selected.money.netMoneyAdded / result.money.netMoneyAdded)),
    selectedCompletion: selected.completion, legacyCompletion: result.completedActivityFraction,
    selectedT5: selected.t5, legacyT5: report.result.t5 };
  report.milliseconds = performance.now() - at; report.status = 'complete'; io.save();
  console.log(JSON.stringify({ report: reportFile, result: { completion: report.result.completion,
    money: report.result.money, t5: report.result.t5 }, comparison: report.comparisonToSelectedA100,
    sourceChangedDuringRun: [] }));
}

function selectedMain() {
  const reportFile = path.join(DEST, 'item-money-selected-cash-a-24h.json');
  assert.ok(!fs.existsSync(reportFile), 'Use completed selected rows; do not rerun them');
  const input = finalInputs(false);
  const legacyFile = '.tmp/reward-economy-sensitivity/item-money-matched-legacy-24h100.json';
  const legacy = JSON.parse(fs.readFileSync(path.join(ROOT, legacyFile)));
  assert.equal(legacy.status, 'complete'); assert.deepEqual(legacy.sourceChangedDuringRun, []);
  input.files.push(legacyFile);
  const report = finalReportBase(input, 'roa.itemMoneyBalance.selectedCashA.v1');
  report.effectiveRewardConfig = input.model.config;
  report.reused100 = { file: input.candidateFile, result: input.reused100,
    exactEffectiveConfigEqual: true, literalSourceDifferences: input.literalDifferences,
    originalSourceHashes: input.candidate.sourceHashes };
  report.matchedLegacy100 = { file: legacyFile, comparison: legacy.comparisonToSelectedA100 };
  report.repairObserver = { fullTraceOnlineAtMost: 100, boundedCounterOnlineAbove: 100,
    actualPaidCallbacksOnly: true, nativeBurnEqualityRequired: true };
  report.assumptions.push('For online>100 the driver starts with full optional attribution disabled and three actual paid repair counters. The post-measurement CLI fix does not alter saved historical driver hashes.');
  report.scenarios = [];
  const io = guardedWriter(report, reportFile); io.stable(); io.save();
  const started = performance.now();
  for (const online of [1, 1000, 10000]) {
    io.stable(); const at = performance.now();
    const options = { ...standardFinal(online), name: `selected-authored-cash-a:${online}:24h` };
    if (online > 100) delete options.routeCashAttribution;
    const observed = online > 100 ? withBoundedRepairObserver(() => input.model.simulate(options)) : null;
    const result = observed ? observed.result : input.model.simulate(options);
    io.stable(); assert.deepEqual(result.parameters.rewardConfigOverrides, {});
    const summary = dynamicSummary(input.model, result, online, observed?.repairByOwner);
    report.scenarios.push({ milliseconds: performance.now() - at, ...summary });
    report.milliseconds = performance.now() - started; io.save();
    console.log(JSON.stringify({ online, completion: summary.completion, net: summary.money.netMoneyAdded,
      netPerOnlineHour: summary.netPerOnlineHour, t5: summary.t5, repairByOwner: summary.repairByOwner,
      cashGap: summary.cashGap, itemGap: summary.itemGap, restarted: summary.restartedWithoutReseed,
      capacityLosses: summary.ownerSidecars.capacityLosses, sourceChangedDuringRun: [] }));
  }
  io.stable(); report.status = 'complete'; io.save();
  console.log(JSON.stringify({ report: reportFile, status: report.status, sourceChangedDuringRun: [], actualNetworkClients: 0 }));
}

function resumedSelectedMain() {
  const reportFile = path.join(DEST, 'item-money-selected-cash-a-24h-completed.json');
  let initialObserverAttempt = null;
  if (fs.existsSync(reportFile)) {
    const attempt = JSON.parse(fs.readFileSync(reportFile));
    assert.equal(attempt.status, 'in-progress'); assert.deepEqual(attempt.scenarios, []);
    initialObserverAttempt = { sourceHashes: attempt.sourceHashes, completedRows: [],
      failure: 'Initial observer guard required null; disabled native tracing is undefined. Stopped at first callback before a completed cohort; guard now accepts either absent value.' };
  }
  const input = finalInputs(false);
  const partialFile = '.tmp/reward-economy-sensitivity/item-money-selected-cash-a-24h.json';
  const legacyFile = '.tmp/reward-economy-sensitivity/item-money-matched-legacy-24h100.json';
  const partial = JSON.parse(fs.readFileSync(path.join(ROOT, partialFile)));
  const legacy = JSON.parse(fs.readFileSync(path.join(ROOT, legacyFile)));
  assert.equal(partial.status, 'in-progress'); assert.equal(legacy.status, 'complete');
  assert.deepEqual(partial.scenarios.map(row => row.online), [1], 'Resume only the two unfinished cohorts');
  assert.deepEqual(partial.sourceChangedDuringRun, []);
  assert.deepEqual(partial.effectiveRewardConfig, input.model.config);
  const partialSourceDifferences = Object.keys(partial.sourceHashes).filter(file => partial.sourceHashes[file] !== hash(file));
  assert.deepEqual(partialSourceDifferences, ['tools/analyze-item-money-balance.js']);
  input.files.push(partialFile, legacyFile);
  const report = finalReportBase(input, 'roa.itemMoneyBalance.selectedCashA.v2');
  report.effectiveRewardConfig = input.model.config;
  report.reused100 = { file: input.candidateFile, result: input.reused100,
    exactEffectiveConfigEqual: true, literalSourceDifferences: input.literalDifferences,
    originalSourceHashes: input.candidate.sourceHashes };
  report.reused1 = { file: partialFile, result: partial.scenarios[0], originalSourceHashes: partial.sourceHashes,
    literalSourceDifferences: partialSourceDifferences, exactEffectiveConfigEqual: true };
  report.matchedLegacy100 = { file: legacyFile, comparison: legacy.comparisonToSelectedA100 };
  report.resumeBoundary = { priorFile: partialFile, completedRowsPreserved: [1, 100],
    failedIncompleteRow: 1000, unstartedRow: 10000,
    failure: 'Optional route-cash full attribution exceeded its bounded debits analysis limit; no valid1000 result was produced.',
    productionBug: false, sourceChangedDuringFailedRun: [],
    change: 'Disable optional full attribution only. Keep independent production FIFO sidecars and observe actual repair cash through three bounded counters.',
    observationalContract: 'Existing tools/check-reward-route-cash.js paired model contract; passing checks not rerun.' };
  report.repairObserver = { boundedOwners: ['hunter', 'producer', 'solo'], source: 'Actual routeCash.spend callback metadata kind=repair when full attribution is disabled.',
    storesPerEventRecords: false, changesMoneyOrInventory: false, nativeBurnEqualityRequired: true };
  if (initialObserverAttempt) report.initialObserverAttempt = initialObserverAttempt;
  report.assumptions.push('The1/100 rows retain full optional attribution; unfinished1k/10k use the bounded repair observer. Optional tracing is observational and creates no policy credits. Its analysis storage limit was not raised.');
  report.scenarios = [];
  const io = guardedWriter(report, reportFile); io.stable(); io.save();
  const started = performance.now();
  for (const online of [1000, 10000]) {
      io.stable(); const at = performance.now();
      const options = standardFinal(online); delete options.routeCashAttribution;
      const observed = withBoundedRepairObserver(() => input.model.simulate({ ...options,
        name: `selected-authored-cash-a:${online}:24h:bounded-observer` }));
      const result = observed.result;
      io.stable(); assert.deepEqual(result.parameters.rewardConfigOverrides, {});
      assert.equal(result.routeCashAttribution, undefined);
      const summary = dynamicSummary(input.model, result, online, observed.repairByOwner);
      report.scenarios.push({ milliseconds: performance.now() - at, ...summary });
      report.milliseconds = performance.now() - started; io.save();
      console.log(JSON.stringify({ online, completion: summary.completion, net: summary.money.netMoneyAdded,
        netPerOnlineHour: summary.netPerOnlineHour, t5: summary.t5, repairByOwner: summary.repairByOwner,
        cashGap: summary.cashGap, itemGap: summary.itemGap, restarted: summary.restartedWithoutReseed,
        capacityLosses: summary.ownerSidecars.capacityLosses, sourceChangedDuringRun: [] }));
  }
  io.stable(); report.status = 'complete'; io.save();
  console.log(JSON.stringify({ report: reportFile, status: report.status, sourceChangedDuringRun: [], actualNetworkClients: 0 }));
}

if (require.main === module) {
  if (process.argv.includes('--matched-legacy-baseline')) matchedLegacyMain();
  else if (process.argv.includes('--resume-selected-policy')) resumedSelectedMain();
  else if (process.argv.includes('--selected-policy')) selectedMain();
  else main();
}
module.exports = { main, productionDefinitions, repairPriceFor, withBoundedRepairObserver };
