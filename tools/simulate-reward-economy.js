'use strict';

// Deterministic economic cohorts, not a combat or Socket.IO load generator.
// Actual book/auction mutators own money and goods. Only identical reward
// events, production returns and actor time budgets are aggregated; see report.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const { performance } = require('node:perf_hooks');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const bootstrap = require('../src/server/reward-auction-bootstrap');
const tiers = require('../src/server/kromka-tiers');
const plots = require('../src/server/crafting-plots');
const flows = require('../src/server/economic-item-flows');
const culinary = require('../src/server/culinary');
const analysis = require('../src/server/reward-economy-analysis');
const budgetControl = require('../src/server/reward-budget-control');
const budgetTelemetry = require('../src/server/reward-budget-telemetry');
const budgetProduction = require('../src/server/reward-budget-production');
const budgetServerView = require('../src/server/reward-budget-server-view');
const cohortBasis = require('./reward-cohort-cost-basis');
const monetaryLedger = require('../src/server/monetary-ledger');
const economyObservation = require('../src/server/economy-observation');
const routeCash = require('./reward-route-cash');
const t5Trace = require('./reward-t5-procurement-trace');
const premiumRewards = require('../src/server/premium-rewards');
const death = require('../src/server/kromka-death-loot');
const bags = require('../src/server/loot-bags');
const { loadWorldEconomy, zoneDeathWear } = require('../src/server/world-economy');

const ROOT = path.resolve(__dirname, '..');
const HOUR = 3600000, START = 1780000000000;
const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json'), 'utf8'));
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const config = economy.blackMarket;
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const items = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
const recipes = new Map(catalogs.recipeCatalog.recipes.map(row => [row.output.id, row]));
const creatures = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/mutants.json'), 'utf8')).types;
const quotePrice = id => items.get(id)?.basePrice || 0;
const sum = xs => xs.reduce((n, x) => n + x, 0);
const clone = x => JSON.parse(JSON.stringify(x));
const round = n => +n.toFixed(4);
const quantity = (bag, id) => bag.get(id) || 0;
function change(bag, id, delta) {
  const next = quantity(bag, id) + delta;
  assert.ok(Number.isSafeInteger(next) && next >= 0, `negative/unsafe ${id} inventory: ${next}`);
  if (next) bag.set(id, next); else bag.delete(id);
}
function newInventory(attribution = false) {
  const bag = new Map(); bag.conditions = new Map(); return attribution ? routeCash.track(bag) : bag;
}
function snapshotInventory(bag) { return { items: [...bag], conditions: [...bag.conditions],
  ...(bag.provenance ? { provenance: [...bag.provenance] } : {}) }; }
function restoreInventory(snapshot) {
  const bag = new Map(clone(snapshot.items)); bag.conditions = new Map(clone(snapshot.conditions));
  if (snapshot.provenance) bag.provenance = new Map(clone(snapshot.provenance));
  routeCash.assertInventory(bag); return bag;
}
function conditioned(id) { return items.get(id)?.conditionMode !== 'none'; }
function addGoods(bag, id, qty, condition = 100, provenance) {
  if (!qty) return;
  change(bag, id, qty);
  routeCash.received(bag, id, qty, conditioned(id) ? +condition.toFixed(2) : 100, provenance);
  if (!conditioned(id)) return;
  const lots = bag.conditions.get(id) || [];
  const c = +condition.toFixed(2), previous = lots.find(row => row.c === c);
  if (previous) previous.qty += qty; else lots.push({ c, qty });
  bag.conditions.set(id, lots);
}
function takeGoods(bag, id, qty, minCondition = 0) {
  if (!qty) return [];
  change(bag, id, -qty);
  if (!conditioned(id)) return [{ id, qty, c: 100,
    ...(bag.provenance ? { provenance: routeCash.taken(bag, id, qty, 100) } : {}) }];
  const lots = bag.conditions.get(id) || [], out = [];
  let remaining = qty;
  while (remaining) {
    const index = lots.findIndex(row => row.c >= minCondition), lot = lots[index];
    assert.ok(lot, `${id}: missing condition custody`);
    const n = Math.min(remaining, lot.qty);
    out.push({ id, qty: n, c: lot.c,
      ...(bag.provenance ? { provenance: routeCash.taken(bag, id, n, lot.c) } : {}) }); lot.qty -= n; remaining -= n;
    if (!lot.qty) lots.splice(index, 1);
  }
  if (!lots.length) bag.conditions.delete(id);
  return out;
}
function moveGoods(from, to, id, qty, recovered = false) {
  for (const row of takeGoods(from, id, qty)) addGoods(to, id, row.qty, row.c,
    recovered ? row.provenance?.map(origin => ({ ...origin, recoveryCount: origin.recoveryCount + 1 })) : row.provenance);
}
function changeAttributed(bag, id, delta, metadata) {
  if (!bag.provenance) return change(bag, id, delta);
  if (delta > 0) addGoods(bag, id, delta, 100, metadata);
  else if (delta < 0) takeGoods(bag, id, -delta);
}
const routeIdOf = route => `T${route.tier}:${route.species}:${route.mode}`;
const attributionOwner = (model, owner) => model.solo ? 'solo' : owner;
const provenance = (model, origin, route = null) => model.routeCashState
  ? { origin, routeId: route ? routeIdOf(route) : null, acquiredAt: model.now, recoveryCount: 0 } : undefined;
function acquired(model, owner, itemId, qty, condition, origin, route = null) {
  routeCash.acquire(model.routeCashState, { owner: attributionOwner(model, owner), itemId, qty, condition,
    ...provenance(model, origin, route) });
}
function spentCash(model, owner, amount, kind) {
  routeCash.spend(model.routeCashState, { owner: attributionOwner(model, owner), amount,
    at: model.now, routeId: owner === 'producer' && !model.solo ? null
      : model.activeAttributionRoute || (model.solo ? routeIdOf(model.routes[0]) : null), kind });
}
function recordFlows(model, input, now = model.now) {
  const config = model.rewardConfig;
  if (!model.flowBatch) return reward.recordItemFlow(model.book, config, input, now);
  for (const [field, rows] of Object.entries(input)) {
    const totals = model.flowBatch[field] ||= new Map();
    for (const row of rows) totals.set(row.id, (totals.get(row.id) || 0) + row.qty);
  }
}
function flushFlows(model) {
  if (!model.flowBatch) return;
  const batch = model.flowBatch; model.flowBatch = null;
  reward.recordItemFlow(model.book, model.rewardConfig, Object.fromEntries(Object.entries(batch)
    .map(([field, rows]) => [field, [...rows].map(([id, qty]) => ({ id, qty }))])), model.now);
}
function rng(seed) {
  let state = seed >>> 0;
  return () => { state ^= state << 13; state ^= state >>> 17; state ^= state << 5; return (state >>> 0) / 4294967296; };
}
function newBook(now = START, rewardConfig = config) { return reward.attachCatalog(reward.normalizeState({}, rewardConfig, now), catalogs.itemCatalog.items); }
function restarted(book, now, rewardConfig = config) { return reward.attachCatalog(reward.normalizeState(clone(book), rewardConfig, now), catalogs.itemCatalog.items); }
function walletFunds(model) { return sum(Object.values(model.wallets)); }
function auctionFunds(book) {
  return sum(Object.values(book.orders).filter(row => row.side === 'buy').map(row => row.escrow))
    + sum(Object.values(book.shelves).map(row => row.silver));
}
function heldFunds(book) { return sum(Object.values(book.supplyReserve)); }

// Read production combat definitions, as the existing balance tool does. The
// VM only evaluates these declarations; it does not start the game server.
const source = fs.readFileSync(path.join(ROOT, 'server.js'), 'utf8');
const context = vm.createContext({ Object, String, Number, Array, Math,
  clamp: (n, a, b) => Math.min(b, Math.max(a, n)),
  KROMKA_MUTANT_BY_ID: Object.fromEntries(creatures.map(row => [row.id, row])),
  KROMKA_MUTANT_TYPE_ORDER: creatures.map(row => row.id) });
const typeStart = source.indexOf('function serverEnemyTypeFromKromkaCreature(');
assert.ok(typeStart >= 0, 'production creature definition unavailable');
vm.runInContext(source.slice(typeStart, source.indexOf('\n}', typeStart) + 2), context);
const weaponDeclaration = source.match(/^const SERVER_WEAPONS = \{[\s\S]*?^\};/m);
assert.ok(weaponDeclaration, 'production weapon definition unavailable');
vm.runInContext(weaponDeclaration[0] + '\nglobalThis.weapons = SERVER_WEAPONS;', context);

// Execute the production formulas, rather than creating new price/condition
// coefficients for this model. Profile skills/talents and resident bonuses
// remain explicit scenario inputs; no combat is started by this VM.
function productionFunction(name) {
  const start = source.indexOf(`function ${name}(`);
  assert.ok(start >= 0, `production ${name} unavailable`);
  const end = source.indexOf('\n}', start);
  assert.ok(end >= 0);
  return source.slice(start, end + 2);
}
Object.assign(context, {
  KROMKA_ITEM_INDEXES: { byId: Object.fromEntries(items),
    basePrices: Object.fromEntries([...items].map(([id, row]) => [id, row.basePrice])) },
  KROMKA_ITEM_CATALOG: catalogs.itemCatalog, KROMKA_TIER_CONFIG: catalogs.config, kromkaTiers: tiers,
  authoredApocalypseWeapons: JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/apocalypse-weapons.json'))).weapons,
  SERVER_CRAFT_RECIPE_OUTPUTS: Object.fromEntries([...recipes.values()].map(row => [row.id,
    { id: row.output.id, qty: row.output.qty }])),
  SERVER_REPAIRABLE_ITEM_IDS: new Set([...items].filter(([, row]) => row.conditionMode !== 'none').map(([id]) => id)),
  serverBaseItemId: id => id,
  serverItemTierGroup: id => items.get(id)?.tierGroup || id,
  serverSkillPercent: (actor, id) => 20 + 80 * (actor[`${id}Norm`] || 0),
  serverTalentRankFrom: (ranks, id) => ranks[id] || 0,
  serverSetPlayerItemCondition: (player, id, value) => { player.condition = value; },
  serverCachedResidentBonuses: actor => actor.residentBonuses || {},
  SERVER_REPAIRMAN_PRICE_PCT: +source.match(/const SERVER_REPAIRMAN_PRICE_PCT = ([\d.]+);/)[1],
  SERVER_REPAIRMAN_MIN_PRICE: +source.match(/const SERVER_REPAIRMAN_MIN_PRICE = ([\d.]+);/)[1]
});
const weaponAugmentStart = source.indexOf('for (const row of KROMKA_APOCALYPSE_WEAPONS) {', source.indexOf(weaponDeclaration[0]));
vm.runInContext(productionFunction('serverExpandApocalypseWeaponRows')
  + '\nconst KROMKA_APOCALYPSE_WEAPONS = serverExpandApocalypseWeaponRows(authoredApocalypseWeapons, KROMKA_ITEM_CATALOG);\n'
  + source.slice(weaponAugmentStart, source.indexOf('const SERVER_WEAPON_MODIFICATION_DATA', weaponAugmentStart)), context);
const armorDeclaration = source.match(/^const SERVER_ARMOR_ITEMS = \{[\s\S]*?^\};/m)[0];
const armorStart = source.indexOf(armorDeclaration);
vm.runInContext(source.slice(armorStart, source.indexOf('const SERVER_SPECIAL_KEYS', armorStart)), context);
vm.runInContext(productionFunction('serverSkillNorm') + '\n' + productionFunction('serverTalentLevel')
  + '\n' + productionFunction('serverRepairmanPrice') + '\n' + productionFunction('serverCraftOutputQty'), context);
const outputStart = source.indexOf("  if (SERVER_REPAIRABLE_ITEM_IDS.has(serverBaseItemId(crafted.output?.id || ''))) {");
const outputEnd = source.indexOf('  // Опыт профессии', outputStart);
const outputBody = source.slice(outputStart, outputEnd);
const fieldBody = source.match(/    restored = 40 \+ Math.round\(serverSkillNorm\(player, 'repair'\) \* 40\)[\s\S]*?;\r?\n    mode = 'repairKit';/)[0];
const residentRepair = source.match(/^  restored = Math.round\(restored .*residentBonuses\.repairCostPct.*;$/m)[0];
const armorLike = source.match(/  const armorLike = \['leather'[\s\S]*?\.includes\(id\);/)[0];
const shotWear = source.match(/    const wear = Math.max\(0.25, 0.55[\s\S]*?;\r?\n    entry.row.condition/)[0]
  .split(/\r?\n    entry.row.condition/)[0];
vm.runInContext(`
function outputCondition(id, actor) {
  const player = {}, crafted = {output:{id}}, outputGroup = serverItemTierGroup(id);
  ${outputBody}
  return player.condition ?? 100;
}
function fieldRepairRestore(player, id) {
  const weaponOrTool = !!SERVER_WEAPONS[id]; ${armorLike}
  let restored = 0, mode = ''; ${fieldBody}
  const residentBonuses = player.residentBonuses || {}; ${residentRepair}
  return restored;
}
function weaponShotWear(p) { ${shotWear} return wear; }
`, context);
const DEFAULT_PROFILE = Object.freeze({ repairNorm: 0, scienceNorm: 0, talentRanks: Object.freeze({}), residentBonuses: Object.freeze({}) });
const feeKinds = ['own', 'guest', 'unleased', 'site'];
function scenarioOptions(options) {
  const stationOwnership = options.stationOwnership || { own: .5, guest: .5, unleased: 0, site: 0 };
  assert.ok(feeKinds.every(id => Number.isFinite(stationOwnership[id] || 0) && (stationOwnership[id] || 0) >= 0));
  assert.ok(Math.abs(sum(feeKinds.map(id => stationOwnership[id] || 0)) - 1) < 1e-9);
  const profile = { ...DEFAULT_PROFILE, ...options.craftProfile, talentRanks: { ...options.craftProfile?.talentRanks },
    residentBonuses: { ...options.craftProfile?.residentBonuses } };
  assert.ok(profile.repairNorm >= 0 && profile.repairNorm <= 1);
  assert.ok(profile.scienceNorm >= 0 && profile.scienceNorm <= 1);
  assert.ok(Object.values(profile.talentRanks).every(n => Number.isInteger(n) && n >= 0 && n <= 3));
  assert.ok(Object.values(profile.residentBonuses).every(n => Number.isFinite(n)));
  const recoveryShare = options.bagRecoveryShare ?? .5, resaleShare = options.rewardResaleShare ?? .5;
  assert.ok([recoveryShare, resaleShare].every(n => Number.isFinite(n) && n >= 0 && n <= 1));
  assert.ok((options.deathProbability ?? raw.rewardMarket.balanceProfile.deathProbability) >= 0
    && (options.deathProbability ?? raw.rewardMarket.balanceProfile.deathProbability) <= 1);
  const productionPriority = options.productionPriority || 'rotate';
  assert.ok(['rotate', 'supply-cover', 'profit-per-work'].includes(productionPriority),
    `unsupported modeled production priority: ${productionPriority}`);
  const attribution = options.routeCashAttribution;
  if (attribution !== undefined) assert.ok(attribution && attribution.enabled === true
    && (attribution.trophySales === undefined || typeof attribution.trophySales === 'boolean'),
  'route cash attribution must be explicitly enabled');
  assert.ok(options.t5Diagnostics === undefined || typeof options.t5Diagnostics === 'boolean', 't5Diagnostics must be boolean');
  const premiumLootMultiplier = options.premiumLootMultiplier ?? 1.5;
  premiumRewards.multiplier(premiumLootMultiplier);
  return { ...options, stationOwnership, craftProfile: profile, bagRecoveryShare: recoveryShare,
    rewardResaleShare: resaleShare, productionPriority, premiumLootMultiplier,
    ownerFeePct: options.ownerFeePct ?? economy.plots.defaultFeePct,
    deathProbability: options.deathProbability ?? raw.rewardMarket.balanceProfile.deathProbability };
}
function localRewardConfig(overrides = {}) {
  const allowed = new Set(['activityMarks', 'speciesMarks', 'dropChance', 'dropChanceByTier', 'minBudget', 'budgetPerXp',
    'procurementShares', 'fundingCoverageHours', 'tierMoney', 'gearTierMoney', 'treasuryShareByTier', 'procurementReservations']);
  assert.ok(overrides && typeof overrides === 'object' && !Array.isArray(overrides));
  for (const key of Object.keys(overrides)) assert.ok(allowed.has(key), `unsupported offline override: ${key}`);
  if (!Object.keys(overrides).length) return config;
  const merged = { ...config, ...overrides };
  for (const key of ['tierMoney', 'gearTierMoney']) if (Object.hasOwn(overrides, key)) {
    if (key === 'gearTierMoney' && overrides[key] === undefined) continue;
    assert.ok(Array.isArray(overrides[key]) && overrides[key].length === 5
      && overrides[key].every(value => Number.isFinite(value) && value >= .1 && value <= 100),
    `${key} override requires five finite production-range multipliers`);
    merged[key] = [...overrides[key]];
  }
  for (const key of ['activityMarks', 'speciesMarks', 'procurementShares', 'dropChanceByTier'])
    merged[key] = { ...config[key], ...overrides[key] };
  if (Object.hasOwn(overrides, 'treasuryShareByTier')) {
    assert.ok(Array.isArray(overrides.treasuryShareByTier) && overrides.treasuryShareByTier.length === 5
      && overrides.treasuryShareByTier.every(value => Number.isFinite(value) && value >= 0 && value <= 1),
    'treasuryShareByTier override requires five finite shares between zero and one');
    merged.treasuryShareByTier = [...overrides.treasuryShareByTier];
  }
  if (Object.hasOwn(overrides, 'procurementReservations')) {
    const value = overrides.procurementReservations;
    assert.ok(value === null || (value && typeof value.enabled === 'boolean'
      && (value.ttlMinutes === undefined || (Number.isFinite(value.ttlMinutes) && value.ttlMinutes >= 1 && value.ttlMinutes <= 1440))
      && (value.maxUnitsPerSku === undefined || (Number.isSafeInteger(value.maxUnitsPerSku) && value.maxUnitsPerSku >= 1
        && value.maxUnitsPerSku <= 1000))), 'procurementReservations override must be null or bounded explicit terms');
    merged.procurementReservations = value === null ? null : { ...value };
  }
  return reward.normalizeConfig(merged);
}

function stationQuote(model, recipe, offset = 0) {
  const cursor = ((model.craftCounter + offset) * 617 % 1000) / 1000;
  let upper = 0, kind = 'unleased';
  for (const key of feeKinds) { upper += model.stationOwnership[key] || 0; if (cursor < upper) { kind = key; break; } }
  const plot = ['own', 'guest'].includes(kind) ? { lessee: { characterId: kind === 'own' ? 'producer' : 'owner' },
      leaseEndsAt: Number.MAX_SAFE_INTEGER, feePct: model.ownerFeePct } : null;
  const worth = quotePrice(recipe.output.id) * recipe.output.qty;
  const quote = kind === 'site' ? { fee: Math.floor(recipe.silverFee), payee: 'site' }
    : plots.plotCraftFee(plot, economy.plots, 'producer', worth, recipe.silverFee, model.now);
  return { ...quote, kind };
}
function payCraftFee(model, quote) {
  model.craftCounter++;
  model.wallets.producer -= quote.fee;
  spentCash(model, 'producer', quote.fee, 'craft-fee');
  model.feeFlows[quote.kind] += quote.fee;
  if (quote.kind === 'guest') plots.creditPayout(model.plotStore, 'owner', quote.fee);
  else if (quote.kind === 'site') model.siteStockpile += quote.fee;
  else if (quote.kind === 'unleased') plots.recordUnleasedCraftFee(model.plotStore, quote.fee);
}

const modes = ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'];
const preferredSpecies = ['dustling', 'listener', 'rykhlyak', 'fold', 'fold'];
const routeProfiles = [1, 2, 3, 4, 5].map(tier => {
  const species = preferredSpecies[tier - 1];
  assert.ok(catalogs.config.enemies.species[species].tiers.includes(tier));
  const enemy = context.serverEnemyTypeFromKromkaCreature(species);
  const route = analysis.huntingRoute(config, catalogs.config, items, enemy,
    context.weapons[raw.rewardMarket.balanceProfile.weaponId], {
      ...raw.rewardMarket.balanceProfile, tier, mode: modes[tier - 1], premium: false });
  return { ...route, enemy, gearId: tier === 1 ? 'pistol' : `pistolT${tier}` };
});

// Normalization/funding have finite decimal input. Repeat the exact fractional
// funding cycle, including each premium rounding, then compare against 10000
// individual production awardActivity calls below. No group budget is multiplied.
function fundingCycle(share) {
  const scale = 1000000, numerator = Math.round(share * scale);
  function gcd(a, b) { while (b) [a, b] = [b, a % b]; return a; }
  assert.ok(Math.abs(numerator / scale - share) < 1e-12, 'unsupported procurement fraction');
  const period = scale / gcd(numerator, scale);
  assert.ok(period <= 10000, 'funding period too long for a faithful cohort');
  return period;
}
function awardCohort(book, route, count, premium, now, config = economy.blackMarket, moneyBudget = null) {
  if (!count) return 0;
  const baseline = Math.floor(route.baseMarks * config.tierMoney[route.tier - 1] * config.dangerMoney[route.mode]);
  const money = moneyBudget === null ? baseline : moneyBudget;
  assert.ok(Number.isSafeInteger(money) && money >= 0 && money <= baseline);
  const period = fundingCycle(reward.treasuryShareForTier(config, route.tier));
  const carry = book.fundingRemainder || 0;
  const scratch = { treasury: 0, metrics: { funded: 0 }, fundingRemainder: carry };
  const cycle = [];
  for (let i = 0; i < Math.min(period, count); i++) {
    const personal = reward.fund(scratch, config, money, route.tier);
    cycle.push({ personal, paid: Math.floor(personal * (premium ? 1.5 : 1)) });
  }
  let paid = sum(cycle.map(row => row.paid)), base = sum(cycle.map(row => row.personal));
  if (count > period && scratch.fundingRemainder === carry) {
    // Skip only a bit-for-bit closed production carry cycle. Decimal shares
    // may drift in binary arithmetic; those cases expand exact fund calls.
    const cycles = Math.floor(count / period), tail = count % period;
    paid *= cycles; base *= cycles; scratch.treasury *= cycles; scratch.metrics.funded *= cycles;
    for (let i = 0; i < tail; i++) {
      const personal = reward.fund(scratch, config, money, route.tier);
      base += personal; paid += Math.floor(personal * (premium ? 1.5 : 1));
    }
  } else for (let i = cycle.length; i < count; i++) {
    const personal = reward.fund(scratch, config, money, route.tier);
    base += personal; paid += Math.floor(personal * (premium ? 1.5 : 1));
  }
  book.treasury += scratch.treasury; book.metrics.funded += scratch.metrics.funded;
  book.fundingRemainder = scratch.fundingRemainder;
  book.metrics.issued += paid; book.metrics.premium += paid - base; book.metrics.activities += count;
  book.revision++;
  return paid;
}

function conservation(model) {
  cohortBasis.audit(model);
  const config = model.rewardConfig;
  flushFlows(model);
  const book = model.book;
  const emitted = book.metrics.issued + book.metrics.procurementIssued;
  const burned = book.metrics.burned + model.plotStore.metrics.burned + model.repairBurned
    + model.auctionFees + model.auctionTax + model.auction.systemBurned;
  const plotPayouts = sum(Object.values(model.plotStore.payouts));
  const money = walletFunds(model) + heldFunds(book) + auctionFunds(model.auction) + plotPayouts + model.siteStockpile;
  assert.equal(model.openingMarks + emitted - burned, money, `${model.name}: monetary conservation`);
  assert.equal(config.startingTreasury + book.metrics.funded - book.metrics.procurementIssued
    - book.metrics.retiredFunding, book.treasury, `${model.name}: virtual backing conservation`);
  assert.equal(book.metrics.paid, book.metrics.procurementIssued + book.metrics.procurementTransferred,
    `${model.name}: procurement emission vs transfer`);
  const otherItems = new Map();
  for (const actor of model.equipment.flat()) for (const row of actor.gear)
    otherItems.set(row.id, (otherItems.get(row.id) || 0) + 1);
  for (const bag of model.deathBags) for (const [id, qty] of bag.inventory)
    otherItems.set(id, (otherItems.get(id) || 0) + qty);
  const auctionItems = new Map();
  for (const order of Object.values(model.auction.orders)) if (order.side === 'sell')
    auctionItems.set(order.itemId, (auctionItems.get(order.itemId) || 0) + order.qty);
  for (const shelf of Object.values(model.auction.shelves)) for (const row of shelf.items)
    auctionItems.set(row.itemId, (auctionItems.get(row.itemId) || 0) + row.qty);
  for (const [id, row] of Object.entries(book.itemFlows.byItem)) {
    const created = row.opening + row.world + row.crafted + row.recycled;
    const used = row.consumed + row.destroyed + row.systemConsumed;
    const owned = quantity(model.producer, id) + quantity(model.hunter, id) + (otherItems.get(id) || 0)
      + reward.stockCount(book, id) + (auctionItems.get(id) || 0);
    assert.equal(created - used, owned, `${model.name}: ${id} source/stock conservation`);
  }
  for (const bag of [model.producer, model.hunter, ...model.deathBags.map(row => row.inventory)])
    for (const [id, lots] of bag.conditions) assert.equal(sum(lots.map(row => row.qty)), quantity(bag, id),
      `${model.name}: ${id} condition custody`);
  if (model.routeCashState) {
    for (const bag of [model.producer, model.hunter, ...model.deathBags.map(row => row.inventory)]) routeCash.assertInventory(bag);
    for (const actor of model.equipment.flat()) for (const row of actor.gear)
      assert.equal(sum((row.provenance || []).map(origin => origin.qty)), 1, 'equipped provenance custody');
    routeCash.assertCash(model.routeCashState, model.solo ? { solo: walletFunds(model) } : model.wallets);
  }
  const allocated = reward.backedOrders(book, config, quotePrice);
  const commitments = sum([...allocated.values()].map(row => row.qty * row.fullPrice));
  assert.ok(commitments <= book.treasury + heldFunds(book), `${model.name}: unsecured order book`);
  return { opening: model.openingMarks, issuedPersonal: book.metrics.issued,
    premiumPersonal: book.metrics.premium, issuedProcurement: book.metrics.procurementIssued,
    transferredProcurement: book.metrics.procurementTransferred, burned, outstandingMoney: money,
    netMoneyAdded: emitted - burned, fundingRetired: book.metrics.retiredFunding,
    fundingAvailable: book.treasury, heldReplacement: heldFunds(book),
    custody: { wallets: walletFunds(model), supplyReserve: heldFunds(book), auction: auctionFunds(model.auction),
      plotPayouts, siteStockpile: model.siteStockpile },
    sinks: { caravanMargin: book.metrics.burned, unleasedCraft: model.plotStore.metrics.burned,
      repairman: model.repairBurned, auctionSetup: model.auctionFees, auctionTax: model.auctionTax,
      bootstrapAuction: model.auction.systemBurned }, transfers: { craftToPlotOwner: model.feeFlows.guest,
      craftToSite: model.feeFlows.site, procurementRecycledRevenue: book.metrics.procurementTransferred,
      rewardGearResale: model.rewardsResoldMarks }, difference: 0 };
}

function claimAuction(model, owner) {
  const shelf = auction.shelfFor(model.auction, owner);
  model.wallets.producer += shelf.silver;
  assert.equal(shelf.items.length, 0, 'producer shelf contains unexpected inventory');
  auction.commitShelfClaim(model.auction, owner, { silver: shelf.silver });
}

function modelGatherable(item) {
  return item && item.acquisition.some(origin => ['resource', 'loot'].includes(origin))
    && !['weapons', 'armor', 'tools', 'ammo', 'aid'].includes(item.category)
    && item.materialKind !== 'refined' && item.materialKind !== 'cooked';
}

function craft(model, id, batches, depth = 0) {
  const recipe = recipes.get(id), now = model.now;
  if (!recipe || !batches || depth > 12) return t5Trace.craftFailure(model, id, 'unavailable-recipe');
  // A recipe action pays the same fee as a real player action. Multiplying
  // per-action fees avoids the floor discount of one enormous invented craft.
  let quotes = Array.from({ length: batches }, (_, i) => stationQuote(model, recipe, i));
  if (model.wallets.producer < sum(quotes.map(row => row.fee))) return t5Trace.craftFailure(model, id, 'craft-fee-cash');
  if (model.work < recipe.workSeconds * batches) return t5Trace.craftFailure(model, id, 'craft-work');
  for (const [input, q] of Object.entries(recipe.inputs)) {
    const need = q * batches - quantity(model.producer, input);
    if (need <= 0) continue;
    const next = recipes.get(input);
    if (next) {
      if (!craft(model, input, Math.ceil(need / context.serverCraftOutputQty(next.id, model.craftProfile)), depth + 1))
        return t5Trace.craftFailure(model, id, model.lastCraftFailureReason || 'recipe-input-shortage');
    } else {
      const item = items.get(input);
      // naturalInput is procurement eligibility, not world-origin eligibility:
      // water is authored as a miscellaneous gathered item, for example.
      if (!modelGatherable(item)) return t5Trace.craftFailure(model, id, 'unavailable-source');
      // This includes scavenged components as well as gathered raw resources.
      // Higher tier travel/gather effort is an explicit stress assumption.
      const work = need * (1 + .5 * Math.max(0, (item.tier || 1) - 1));
      if (model.gather < work) return t5Trace.craftFailure(model, id, 'gather-budget');
      const basisBefore = model.solo ? cohortBasis.begin(model) : null;
      model.gather -= work; changeAttributed(model.producer, input, need, provenance(model, 'gathered'));
      cohortBasis.end(model, basisBefore, { kind: 'gather', outputs: [{ id: input, qty: need, slot: 'producer' }] });
      acquired(model, 'producer', input, need, 100, 'gathered');
      recordFlows(model, { world: [{ id: input, qty: need }] }, now);
    }
  }
  // Recursive refinement may have spent fees/time. Revalidate before consuming.
  quotes = Array.from({ length: batches }, (_, i) => stationQuote(model, recipe, i));
  if (model.wallets.producer < sum(quotes.map(row => row.fee))) return t5Trace.craftFailure(model, id, 'craft-fee-cash');
  if (model.work < recipe.workSeconds * batches) return t5Trace.craftFailure(model, id, 'craft-work');
  const inputs = Object.entries(recipe.inputs).map(([input, q]) => ({ id: input, qty: q * batches }));
  // Refining a later ingredient can consume an earlier ingredient. The live
  // server validates the final full requirement set before a craft transaction.
  if (inputs.some(row => quantity(model.producer, row.id) < row.qty)) return t5Trace.craftFailure(model, id, 'recipe-input-shortage');
  const returns = new Map();
  for (const quote of quotes) {
    const rate = quote.kind === 'site' ? 0 : plots.plotReturnRate(economy.plots, 'caravanCamp', recipe.station, false);
    for (const row of plots.rollPlotReturns(Object.entries(recipe.inputs).map(([input, q]) => ({ id: input, qty: q })), rate, model.random))
      returns.set(row.id, (returns.get(row.id) || 0) + row.qty);
  }
  const returned = [...returns].map(([input, qty]) => ({ id: input, qty }));
  const basisBefore = model.solo ? cohortBasis.begin(model) : null;
  const inputOrigins = model.routeCashState ? new Map() : null;
  for (const row of inputs) {
    if (inputOrigins) inputOrigins.set(row.id, takeGoods(model.producer, row.id, row.qty).flatMap(lot => lot.provenance));
    else change(model.producer, row.id, -row.qty);
  }
  for (const row of returned) {
    if (inputOrigins) addGoods(model.producer, row.id, row.qty, 100,
      routeCash.firstQuantity(inputOrigins.get(row.id), row.qty));
    else change(model.producer, row.id, row.qty);
  }
  const outputQty = context.serverCraftOutputQty(recipe.id, model.craftProfile) * batches;
  addGoods(model.producer, id, outputQty, context.outputCondition(id, model.craftProfile), provenance(model, 'crafted'));
  acquired(model, 'producer', id, outputQty, context.outputCondition(id, model.craftProfile), 'crafted');
  for (const quote of quotes) payCraftFee(model, quote);
  cohortBasis.end(model, basisBefore, { kind: 'craft',
    inputs: flows.netConsumed(inputs, returned).map(row => ({ ...row, slot: 'producer' })),
    output: { id, qty: outputQty, slot: 'producer' },
    cashFeeMicros: sum(quotes.map(row => row.fee)) * 1000000 });
  model.work -= recipe.workSeconds * batches;
  model.crafted[id] = (model.crafted[id] || 0) + outputQty;
  t5Trace.add(model, id, 'manufactured', outputQty);
  for (const row of flows.netConsumed(inputs, returned)) t5Trace.add(model, row.id, 'craftInputConsumed', row.qty);
  recordFlows(model, { consumed: flows.netConsumed(inputs, returned),
    crafted: [{ id, qty: outputQty }] }, now);
  return true;
}


function modeledUnitCost(model, id) {
  const recipe = recipes.get(id); if (!recipe) return Infinity;
  let expected = 0;
  for (const kind of feeKinds) {
    const share = model.stationOwnership[kind] || 0; if (!share) continue;
    const plot = ['own', 'guest'].includes(kind) ? { lessee: { characterId: kind === 'own' ? 'producer' : 'owner' },
      leaseEndsAt: Number.MAX_SAFE_INTEGER, feePct: model.ownerFeePct } : null;
    const calculated = analysis.craftCost(recipe, items, economy.plots, { locationId: 'caravanCamp',
      plot, characterId: 'producer' });
    // Site crafting uses the recipe fee and has no plot material return.
    const siteCost = (sum(Object.entries(recipe.inputs).map(([input, q]) => quotePrice(input) * q))
      + recipe.silverFee) / recipe.output.qty;
    expected += share * (kind === 'site' ? siteCost : calculated.unitCost);
  }
  const outputQty = context.serverCraftOutputQty(recipe.id, model.craftProfile);
  if (outputQty !== recipe.output.qty) expected *= recipe.output.qty / outputQty;
  return expected + (conditioned(id) ? context.serverRepairmanPrice(id, context.outputCondition(id, model.craftProfile)) : 0);
}

function repairStock(model, owner, id, maxQty = Infinity, attributionSale = null) {
  if (!conditioned(id)) return Math.min(quantity(model[owner], id), maxQty);
  const lots = model[owner].conditions.get(id) || [];
  let ready = 0;
  // Monetary repair service restores exactly 100%, unlike an assumed free
  // full repair or an invented sale of damaged newly crafted equipment.
  for (const lot of [...lots]) {
    const n = Math.min(lot.qty, maxQty - ready); if (n <= 0) break;
    const price = context.serverRepairmanPrice(id, lot.c);
    const repaired = price ? Math.min(n, Math.floor(model.wallets[owner] / price)) : n;
    if (!repaired) continue;
    const originalCondition = lot.c;
    const originChunks = routeCash.peek(model[owner], id, repaired, originalCondition);
    model.wallets[owner] -= repaired * price; model.repairBurned += repaired * price;
    if (attributionSale) routeCash.repairExpense(model.routeCashState, { owner: attributionOwner(model, owner),
      itemId: id, chunks: originChunks, unitCost: price, at: model.now, attempt: attributionSale.attempt });
    else spentCash(model, owner, repaired * price, 'repair');
    model.repairs[owner] += price ? repaired : 0;
    if (lot.c < 100) {
      routeCash.recondition(model[owner], id, repaired, originalCondition, 100);
      if (repaired === lot.qty) lot.c = 100;
      else { lot.qty -= repaired; lots.push({ c: 100, qty: repaired }); }
    }
    ready += repaired;
  }
  return ready;
}

function sellInventoryToBook(model, owner, id, limit = Infinity, requireProfit = true) {
  const config = model.rewardConfig;
  reward.maintenanceProcurement(model.book, config, quotePrice, model.now);
  t5Trace.observe(model);
  let owned = Math.min(quantity(model[owner], id), limit), totalPaid = 0, totalQty = 0;
  if (owned > 0) { t5Trace.add(model, id, `${owner}AttemptCalls`); t5Trace.add(model, id, `${owner}AttemptUnits`, owned); }
  const cost = owner === 'producer' ? modeledUnitCost(model, id) : 0;
  while (owned > 0) {
    const offer = reward.availableOrder(model.book, config, id, quotePrice(id));
    if (!offer.qty) {
      if (model.t5Trace?.byItem[id]) t5Trace.decline(model, id, owner,
        !model.book.orders[id] ? 'no-order'
          : reward.procurementDiagnostics(model.book, config, quotePrice, model.now).byItem[id]?.reason || 'no-order', owned);
      break;
    }
    if (requireProfit && offer.price < cost) { t5Trace.decline(model, id, owner, 'below-repaired-opportunity-cost', owned); break; }
    const attempt = model.routeCashState ? ++model.routeCashState.attemptSequence : 0;
    const expenseStart = model.routeCashState?.expenses.length || 0;
    const issuedBefore = model.book.metrics.procurementIssued, transferredBefore = model.book.metrics.procurementTransferred;
    let acceptedQty = 0, paid = 0, chunks = [];
    try {
      const n = Math.min(512, owned, offer.qty), qty = Math.min(n, repairStock(model, owner, id, n,
        model.routeCashState ? { attempt } : null));
      if (!qty) { t5Trace.decline(model, id, owner, 'repair-cash-unavailable', n); break; }
      t5Trace.add(model, id, `${owner}Submitted`, qty);
      const quote = reward.quoteSale(model.book, config, [{ id, qty, condition: 100 }], quotePrice, () => true, { now: model.now });
      assert.ok(quote.ok, quote.error);
      const result = reward.applySale(model.book, config, quote, quotePrice, model.now);
      assert.ok(result.ok, result.error);
      const sold = takeGoods(model[owner], id, qty, 100);
      model.wallets[owner] += result.paid; acceptedQty = qty; paid = result.paid;
      chunks = sold.flatMap(row => row.provenance || []);
      totalPaid += result.paid; totalQty += qty; owned -= qty;
      t5Trace.add(model, id, `${owner}Accepted`, qty);
    } finally {
      routeCash.settleSale(model.routeCashState, { owner: attributionOwner(model, owner), itemId: id,
        at: model.now, attempt, expenseStart, qty: acceptedQty, paid,
        issued: model.book.metrics.procurementIssued - issuedBefore,
        transferred: model.book.metrics.procurementTransferred - transferredBefore, chunks });
    }
  }
  return { qty: totalQty, paid: totalPaid };
}

function deliver(model, id) {
  return sellInventoryToBook(model, 'producer', id);
}

function buyFromProducer(model, id, wanted, mode) {
  let remaining = Math.min(wanted, quantity(model.producer, id));
  if (model.solo) {
    const basisBefore = cohortBasis.begin(model);
    moveGoods(model.producer, model.hunter, id, remaining);
    if (remaining) cohortBasis.end(model, basisBefore, { kind: 'transfer', id, qty: remaining,
      fromSlot: 'producer', toSlot: 'hunter' });
    t5Trace.add(model, id, 'personalPurchased', remaining);
    return remaining;
  }
  let bought = 0;
  const cost = modeledUnitCost(model, id);
  // Auction spot prices are inputs to the population model, not invented
  // server enforcement. Producers never knowingly sell below modeled costs.
  const minimum = Math.ceil(cost / (1 - model.rules.taxPct - model.rules.setupFeePct));
  const price = Math.max(minimum, Math.ceil(quotePrice(id) * .95));
  while (remaining > 0) {
    const offered = Math.min(model.rules.maxQtyPerOrder, remaining, items.get(id)?.ammoType ? 1 : Infinity,
      Math.floor(model.wallets.hunter / price));
    const qty = Math.min(offered, repairStock(model, 'producer', id, offered));
    if (!qty) break;
    const seller = `producer_${model.tradeCounter++ % Math.max(1, Math.min(16, model.activeProducers))}`;
    const setup = auction.setupFeeFor(qty, price, model.rules);
    if (model.wallets.producer < setup) break;
    const placed = auction.placeSellOrder(model.auction, { ownerCharacterId: seller, itemId: id,
      qty, price, category: items.get(id).category, taxPct: model.rules.taxPct,
      records: items.get(id)?.ammoType ? [{ id: `ui_model_${model.tradeCounter}_unit`, baseId: id, condition: 100,
        loaded: 0, weaponMods: {} }] : [] }, model.rules, model.now);
    assert.ok(placed.ok && placed.order, placed.error);
    model.wallets.producer -= placed.setupFee; model.auctionFees += placed.setupFee;
    spentCash(model, 'producer', placed.setupFee, 'auction-setup');
    takeGoods(model.producer, id, qty, 100);
    const taken = auction.takeSellOrder(model.auction, placed.order.id,
      `hunter_${model.tradeCounter % Math.max(1, Math.min(16, model.activeHunters))}`, qty, model.rules, model.now);
    assert.ok(taken.ok, taken.error);
    const basisBefore = cohortBasis.begin(model);
    model.wallets.hunter -= taken.cost; model.auctionTax += taken.tax;
    spentCash(model, 'hunter', taken.cost, 'player-auction-purchase');
    claimAuction(model, seller); addGoods(model.hunter, id, taken.qty, 100, provenance(model, 'purchased'));
    acquired(model, 'hunter', id, taken.qty, 100, 'purchased');
    cohortBasis.end(model, basisBefore, { kind: 'purchase', cashCostMicros: taken.cost * 1000000,
      outputs: [{ id, qty: taken.qty, slot: 'hunter', totalCostMicros: taken.cost * 1000000 }] });
    remaining -= taken.qty; bought += taken.qty;
    t5Trace.add(model, id, 'personalPurchased', taken.qty);
  }
  return bought;
}

function buySupplies(model, id, wanted, mode) {
  const config = model.rewardConfig;
  let left = Math.max(0, wanted - quantity(model.hunter, id));
  if (!left) return;
  if (model.solo) {
    left -= buyFromProducer(model, id, left, mode);
  }
  const offer = reward.supplyOffers(model.book, config, mode, item => model.auction.referenceTrades[item] || [], model.now)
    .find(row => row.id === id);
  const qty = offer ? Math.min(left, offer.qty, Math.floor(model.wallets.hunter / offer.price)) : 0;
  if (qty) {
    const quote = reward.buySupplies(model.book, config, [{ id, qty }], mode,
      item => model.auction.referenceTrades[item] || [], model.now);
    assert.ok(quote.ok, quote.error);
    const taken = reward.applySupplyPurchase(model.book, config, quote, model.now);
    assert.ok(taken.ok, taken.error);
    const basisBefore = cohortBasis.begin(model);
    model.wallets.hunter -= taken.total; spentCash(model, 'hunter', taken.total, 'supply-purchase');
    changeAttributed(model.hunter, id, qty, provenance(model, 'purchased')); left -= qty;
    acquired(model, 'hunter', id, qty, 100, 'purchased');
    cohortBasis.end(model, basisBefore, { kind: 'purchase', cashCostMicros: taken.total * 1000000,
      outputs: [{ id, qty, slot: 'hunter', totalCostMicros: taken.total * 1000000 }] });
  }
  if (left && !model.solo) buyFromProducer(model, id, left, mode);
}

function consume(model, id, qty) {
  if (!qty) return;
  changeAttributed(model.hunter, id, -qty);
  recordFlows(model, { consumed: [{ id, qty }] });
}

function buySeededAuction(model, id, wanted) {
  let bought = 0;
  for (const order of Object.values(model.auction.orders).filter(row => row.side === 'sell' && row.itemId === id)) {
    const qty = Math.min(wanted - bought, order.qty, Math.floor(model.wallets.hunter / order.price));
    if (qty <= 0) continue;
    const taken = auction.takeSellOrder(model.auction, order.id, 'hunter_seed', qty, model.rules, model.now);
    assert.ok(taken.ok, taken.error);
    const basisBefore = cohortBasis.begin(model);
    model.wallets.hunter -= taken.cost; model.auctionTax += taken.tax;
    spentCash(model, 'hunter', taken.cost, 'seed-auction-purchase');
    addGoods(model.hunter, id, taken.qty, 100, provenance(model, 'purchased')); bought += taken.qty;
    acquired(model, 'hunter', id, taken.qty, 100, 'purchased');
    cohortBasis.end(model, basisBefore, { kind: 'purchase', cashCostMicros: taken.cost * 1000000,
      outputs: [{ id, qty: taken.qty, slot: 'hunter', totalCostMicros: taken.cost * 1000000 }] });
    if (bought === wanted) break;
  }
  return bought;
}

function equipActor(model, actor) {
  for (const id of actor.loadout) {
    if (actor.gear.some(row => row.id === id)) continue;
    let newlyPurchased = 0;
    if (!quantity(model.hunter, id)) {
      newlyPurchased = buyFromProducer(model, id, 1); if (!quantity(model.hunter, id)) buySeededAuction(model, id, 1);
    }
    if (quantity(model.hunter, id)) {
      const row = takeGoods(model.hunter, id, 1)[0];
      actor.gear.push({ id, c: row.c, ...(row.provenance ? { provenance: row.provenance } : {}) });
      if (newlyPurchased) t5Trace.add(model, id, 'personalEquippedFromProducer');
    }
  }
  return actor.gear.find(row => row.id === actor.loadout[0]);
}

function runRoute(model, actor, route, kills) {
  cohortBasis.selectActor(model, actor);
  const weapon = equipActor(model, actor);
  if (!weapon || !quantity(model.hunter, 'medkit')) return 0;
  const basisBefore = cohortBasis.begin(model);
  const useBefore = Object.fromEntries(['ammo9', 'medkit', 'repairKit'].map(id => [id, quantity(model.hunter, id)]));
  const shotsWanted = kills * route.shotsPerKill, wear = context.weaponShotWear(model.craftProfile);
  const broken = economy.zones.brokenBelowCondition;
  let shots = 0;
  // Run in chunks between real repair thresholds; every accepted shot has
  // the production condition cost, but the model does not roll hit animations.
  while (shots < shotsWanted && quantity(model.hunter, 'ammo9')) {
    if (weapon.c < broken) {
      if (!quantity(model.hunter, 'repairKit')) break;
      consume(model, 'repairKit', 1); model.fieldRepairs++;
      weapon.c = Math.min(100, weapon.c + context.fieldRepairRestore(model.craftProfile, weapon.id));
    }
    const safeShots = Math.floor((weapon.c - broken + 1e-9) / wear) + 1;
    const n = Math.min(shotsWanted - shots, safeShots, quantity(model.hunter, 'ammo9'));
    consume(model, 'ammo9', n); shots += n; weapon.c = Math.max(1, weapon.c - n * wear);
  }
  if (shots) consume(model, 'medkit', 1);
  model.acceptedShots += shots;
  const used = Object.entries(useBefore).map(([id, n]) => ({ id, qty: n - quantity(model.hunter, id), slot: 'hunter' }))
    .filter(row => row.qty);
  if (used.length) cohortBasis.end(model, basisBefore, { kind: 'use', items: used });
  return Math.floor(shots / route.shotsPerKill);
}

function drawRewardGear(model, route, kills, premiumKills = Math.floor(kills * model.premiumShare)) {
  const config = model.rewardConfig;
  assert.ok(Number.isSafeInteger(premiumKills) && premiumKills >= 0 && premiumKills <= kills);
  const chance = reward.dropChanceForTier(config, route.tier);
  const budget = Math.max(config.minBudget, route.baseXp * config.budgetPerXp)
    * (config.gearTierMoney || config.tierMoney)[route.tier - 1] * config.dangerMoney[route.mode];
  const affordable = (model.book._rewards.get(route.tier) || []).filter(row => quotePrice(row.id) <= budget);
  const bonusChance = premiumRewards.bonusChance(chance, { lootMultiplier: model.premiumLootMultiplier });
  for (const [kind, count, eventChance, fractions, random] of [
    ['base', kills, chance, model.gearFractions, model.random],
    ['bonus', premiumKills, bonusChance, model.premiumGearFractions, model.premiumRandom]
  ]) {
    const exact = fractions[route.tier - 1] + count * eventChance;
    const requests = Math.floor(exact + 1e-9); fractions[route.tier - 1] = exact - requests;
    const eligibleItem = kind === 'bonus' ? id => premiumRewards.eligibleItem(items.get(id)) : undefined;
    const candidates = eligibleItem ? affordable.filter(row => eligibleItem(row.id)) : affordable;
    if (!candidates.length) continue;
    model.gearWanted[route.tier - 1] += requests;
    model.premiumLoot.gear[kind].wanted[route.tier - 1] += requests;
    let remaining = requests;
    while (remaining && candidates.some(row => reward.stockCount(model.book, row.id))) {
      const drawn = reward.takeLoot(model.book, config, budget, quotePrice, { tier: route.tier, now: model.now, random, eligibleItem });
      assert.ok(drawn, 'eligible stock was not issued');
      addGoods(model.hunter, drawn.itemId, 1, drawn.condition, provenance(model, 'reward', route));
      acquired(model, 'hunter', drawn.itemId, 1, drawn.condition, 'reward', route);
      model.gearReceived[route.tier - 1]++; model.premiumLoot.gear[kind].received[route.tier - 1]++;
      model.rewardModels[drawn.itemId] = (model.rewardModels[drawn.itemId] || 0) + 1;
      remaining--;
    }
    if (remaining) {
      // Empty-stock mean demand creates neither a physical item nor cash.
      const start = Math.floor(random() * candidates.length);
      for (let i = 0; i < candidates.length; i++) {
        const n = Math.floor(remaining / candidates.length) + (i < remaining % candidates.length ? 1 : 0);
        if (n) reward.noteDemand(model.book, config, candidates[(start + i) % candidates.length].id, n, model.now, true);
      }
      model.book.revision++;
    }
  }
}

function meanCount(qty, share, random) {
  const exact = qty * share; return Math.floor(exact) + (random() < exact - Math.floor(exact) ? 1 : 0);
}

function dropActorInventory(model, actor, route) {
  model.deaths[route.tier - 1]++;
  const policy = death.deathLootPolicy(route.mode), wear = zoneDeathWear(economy, route.mode);
  for (const row of actor.gear) {
    const amount = items.get(row.id)?.ammoType ? wear : wear * tiers.tierWearMultiplier(catalogs.config, route.tier);
    row.c = Math.max(1, row.c - amount);
  }
  if (policy.loss === 'none') return;
  const inventory = newInventory(!!model.routeCashState);
  // Inventory liquidity remains pooled. A victim carries its mean share of
  // the bag (seeded rounding), not every member's entire combined inventory.
  const victimRows = [...model.hunter].map(([id, qty]) => ({ id,
    qty: meanCount(qty, 1 / Math.max(1, model.activeHunters), model.random) })).filter(row => row.qty);
  const selected = death.selectBagDropRows(victimRows, { isProtected: id => id === 'silver' });
  for (const row of selected.drops) moveGoods(model.hunter, inventory, row.id, row.qty);
  if (policy.loss === 'all') {
    for (const row of actor.gear) addGoods(inventory, row.id, 1, row.c, row.provenance);
    actor.gear = [];
    const black = economy.zones.blackDrop;
    const split = death.splitTrashRows([...inventory].map(([id, qty]) => ({ id, qty })), black.trashChance, model.random);
    for (const row of split.trashed) takeGoods(inventory, row.id, row.qty);
    const scrap = death.trashScrapQty(split.trashed, quotePrice, quotePrice(black.trashItemId), black.trashValueShare);
    if (scrap) addGoods(inventory, black.trashItemId, scrap, 100, provenance(model, 'recycled'));
    recordFlows(model, { destroyed: split.trashed,
      recycled: scrap ? [{ id: black.trashItemId, qty: scrap }] : [] }, model.now);
    model.deathFlows.trashed += sum(split.trashed.map(row => row.qty)); model.deathFlows.scrap += scrap;
    for (const [id, lots] of inventory.conditions) {
      // Server drops carry weapon runtime condition; ordinary bag rows do
      // not persist a separate armor condition field.
      for (const lot of lots) {
        const previous = lot.c;
        lot.c = items.get(id)?.ammoType
          ? +Math.max(1, lot.c - black.droppedWearMin - model.random() * (black.droppedWearMax - black.droppedWearMin)).toFixed(2) : 100;
        routeCash.recondition(inventory, id, lot.qty, previous, lot.c);
      }
    }
  }
  if (!inventory.size) return;
  const container = bags.buildLootBag({ id: `model_bag_${model.bagCounter++}`, kind: 'backpack',
    rows: [...inventory].map(([id, qty]) => ({ id, qty })), now: model.now, isItem: id => items.has(id) });
  model.deathFlows.dropped += sum([...inventory.values()]);
  model.deathBags.push({ container, inventory });
}

function recoverAndExpireBags(model, now) {
  const keep = [];
  for (const bag of model.deathBags) {
    if (!bag.recoveryAttempted && now < bag.container.expiresAt) {
      for (const [id, qty] of [...bag.inventory]) {
        const recovered = meanCount(qty, model.bagRecoveryShare, model.random);
        moveGoods(bag.inventory, model.hunter, id, recovered, true); model.deathFlows.recovered += recovered;
      }
      bag.recoveryAttempted = true;
    }
    if (now >= bag.container.expiresAt) {
      const destroyed = [...bag.inventory].map(([id, qty]) => ({ id, qty }));
      recordFlows(model, { destroyed }, now);
      model.deathFlows.expired += sum(destroyed.map(row => row.qty));
    } else if (bag.inventory.size) keep.push(bag);
  }
  model.deathBags = keep;
}

function recycleRewards(model) {
  for (const [id, qty] of [...model.hunter]) {
    if (!['weapons', 'armor'].includes(items.get(id)?.category)) continue;
    const offered = Math.floor(qty * model.rewardResaleShare);
    const result = sellInventoryToBook(model, 'hunter', id, offered, false);
    model.rewardsResold += result.qty; model.rewardsResoldMarks += result.paid;
  }
}
function sellTrophies(model) {
  if (!model.routeCashAttribution?.trophySales) return;
  for (const [id, qty] of [...model.hunter]) if (items.get(id)?.materialKind === 'trophy')
    sellInventoryToBook(model, 'hunter', id, qty, false);
}
function receiveTrophies(model, route, actualKills, premiumKills = Math.floor(actualKills * model.premiumShare)) {
  const trophies = culinary.trophyLoot(catalogs.culinaryConfig, route.species, route.tier, 1);
  const bonus = new Map();
  // Native per-event deterministic whole quantities, not a second multiplier
  // on the shared base stack. This cohort's events have full participation.
  if (model.premiumLootMultiplier > 1) for (let i = 0; i < premiumKills; i++) {
    const rows = premiumRewards.bonusLootRows(trophies, { lootMultiplier: model.premiumLootMultiplier,
      eventId: `cohort_h${model.hour}_t${route.tier}_k${i}`, ownerId: `premium_t${route.tier}`,
      namespace: 'activity-natural', participation: 1, share: 1 }, id => items.get(id));
    for (const row of rows) bonus.set(row.id, (bonus.get(row.id) || 0) + row.qty);
  }
  for (const row of trophies) {
    const base = row.qty * actualKills, extra = bonus.get(row.id) || 0, qty = base + extra;
    const counter = model.premiumLoot.natural[row.id] ||= { base: 0, bonus: 0 };
    counter.base += base; counter.bonus += extra;
    changeAttributed(model.hunter, row.id, qty, provenance(model, 'world-trophy', route));
    acquired(model, 'hunter', row.id, qty, 100, 'world-trophy', route);
    recordFlows(model, { world: [{ id: row.id, qty }] });
  }
}

// Ranking forecast, not additional capacity. Gross recursive effort does not
// predict future random returns; actual crafts pay every input/fee/work second.
function productionUnitEffort(model, id, seen = new Set()) {
  if (seen.has(id)) return { craftSeconds: Infinity, gatherUnits: Infinity };
  const recipe = recipes.get(id);
  if (!recipe) {
    const item = items.get(id);
    return { craftSeconds: 0, gatherUnits: modelGatherable(item) ? 1 + .5 * Math.max(0, (item.tier || 1) - 1) : Infinity };
  }
  const next = new Set(seen); next.add(id);
  const outputQty = context.serverCraftOutputQty(recipe.id, model.craftProfile);
  let craftSeconds = recipe.workSeconds, gatherUnits = 0;
  for (const [input, qty] of Object.entries(recipe.inputs)) {
    const effort = productionUnitEffort(model, input, next);
    craftSeconds += effort.craftSeconds * qty; gatherUnits += effort.gatherUnits * qty;
  }
  return { craftSeconds: craftSeconds / outputQty, gatherUnits: gatherUnits / outputQty };
}

function productionProfitQuote(model, id, allocation, allowAuction = false) {
  const cost = modeledUnitCost(model, id), effort = productionUnitEffort(model, id);
  const offer = reward.availableOrder(model.book, model.rewardConfig, id, quotePrice(id), 1, allocation);
  const recipe = recipes.get(id), outputQty = recipe ? context.serverCraftOutputQty(recipe.id, model.craftProfile) : 0;
  const rules = model.rules || auction.normalizeMarketRules({ ...raw.auctions,
    taxPct: raw.auctions.taxPct * (1 - model.premiumShare) + raw.auctions.premiumTaxPct * model.premiumShare });
  const price = Math.max(Math.ceil(cost / (1 - rules.taxPct - rules.setupFeePct)), Math.ceil(quotePrice(id) * .95));
  const auctionQty = allowAuction ? Math.min(outputQty, Math.floor(model.wallets.hunter / price)) : 0;
  const setup = auction.setupFeeFor(auctionQty, price, rules);
  const auctionNet = auctionQty > 0 && model.wallets.producer >= setup
    ? (auctionQty * price - setup - Math.floor(auctionQty * price * rules.taxPct)) / auctionQty : null;
  const procurementNet = offer.qty > 0 ? offer.price : null;
  const revenues = [auctionNet, procurementNet].filter(value => value !== null);
  const revenue = revenues.length ? Math.max(...revenues) : null;
  // 10sec/input is a stated ranking proxy from the modeled900sec/90input hourly
  // budgets, not extra capacity or measured game gathering speed. Actual craft
  // and gathering budgets remain separate and can both stop a chosen recipe.
  const effortSeconds = effort.craftSeconds + effort.gatherUnits * 10;
  return { id, condition: context.outputCondition(id, model.craftProfile), unitCost: cost,
    ...effort, effortSeconds, fullBid: offer.fullPrice, backedQty: offer.qty,
    procurementNet, assumedAuctionQty: auctionQty, assumedAuctionNet: auctionNet,
    revenue, margin: revenue === null ? null : revenue - cost,
    profitPerEffortSecond: revenue === null || !Number.isFinite(effortSeconds)
      ? -Infinity : (revenue - cost) / Math.max(1, effortSeconds) };
}

function productionPlan(model, targets) {
  const config = model.rewardConfig;
  reward.maintenanceProcurement(model.book, config, quotePrice, model.now);
  t5Trace.observe(model);
  const wanted = new Map(targets);
  for (const actor of model.equipment.flat()) for (const id of actor.loadout)
    if (!actor.gear.some(row => row.id === id)) {
      wanted.set(id, (wanted.get(id) || 0) + 1); t5Trace.add(model, id, 'personalDemandObservations');
    }
  // All authored craftable reward models/tiers can compete for the same real
  // work and material budget. No artificial T5-only specialist throughput.
  const allocation = reward.backedOrders(model.book, config, quotePrice);
  for (const [id, row] of model.book._catalog) {
    if (!['weapons', 'armor'].includes(row.category) || !recipes.has(id)
      || (model.rareProducers === false && row.tier >= 4)) continue;
    const offer = reward.availableOrder(model.book, config, id, quotePrice(id), 1, allocation);
    const profitable = offer.price >= modeledUnitCost(model, id);
    const hasDemand = model.book.orders[id] && reward.targetStock(model.book.orders[id], config)
      > reward.stockCount(model.book, id, { minCondition: 100 });
    t5Trace.add(model, id, !hasDemand ? 'noDemandObservations' : profitable
      ? offer.qty ? 'fundedProfitableObservations' : 'unfundedProfitableObservations' : 'unprofitableObservations');
    if (offer.qty && profitable) wanted.set(id, Math.max(wanted.get(id) || 0, offer.qty));
  }
  if (model.surplus) wanted.set('pistol', Math.max(wanted.get('pistol') || 0, model.activeProducers * 3));
  const entries = [...wanted], rotate = entries.length ? model.hour % entries.length : 0;
  const ordered = [...entries.slice(rotate), ...entries.slice(0, rotate)];
  const supplyIds = new Set(targets.map(([id]) => id));
  let phases = [ordered];
  if (model.productionPriority === 'supply-cover') {
    phases = [entries.filter(([id]) => supplyIds.has(id)), ordered.filter(([id]) => !supplyIds.has(id))];
  } else if (model.productionPriority === 'profit-per-work') {
    const margins = new Map(entries.map(([id]) => [id, productionProfitQuote(model, id, allocation, supplyIds.has(id))]));
    phases = [ordered.slice().sort(([a], [b]) => margins.get(b).profitPerEffortSecond - margins.get(a).profitPerEffortSecond)];
  }
  model.flowBatch = {};
  for (const phase of phases) {
    let progressed = true;
    while (progressed && model.work > 0 && model.gather > 0) {
      progressed = false;
      for (const [id, needed] of phase) {
        const recipe = recipes.get(id), left = needed - quantity(model.producer, id); if (!recipe || left <= 0) continue;
        const batch = Math.min(8, Math.ceil(left / context.serverCraftOutputQty(recipe.id, model.craftProfile)));
        if (craft(model, id, batch) || (batch > 1 && craft(model, id, 1))) progressed = true;
      }
    }
  }
  flushFlows(model);
  // Only actual orders can turn this inventory into procurement revenue.
  for (const [id] of ordered) if (!model.solo) deliver(model, id);
}

function cohortMoneyHeads(model) {
  return {
    'reward-market': { issued: model.book.metrics.issued + model.book.metrics.procurementIssued,
      burned: model.book.metrics.burned,
      transferred: model.book.metrics.procurementTransferred + model.book.metrics.supplyReserved },
    'crafting-plots': { burned: model.plotStore.metrics.burned, transferred: model.feeFlows.guest },
    'site-crafting': { transferred: model.feeFlows.site },
    'repair-service': { burned: model.repairBurned },
    auction: { burned: model.auctionFees + model.auctionTax + model.auction.systemBurned,
      transferred: model.auction.metrics?.transferred || 0 }
  };
}
function cohortMoneyCustody(model) {
  const amounts = { accountMarks: walletFunds(model), supplyReserve: heldFunds(model.book),
    marketEscrow: sum(Object.values(model.auction.orders).filter(row => row.side === 'buy').map(row => row.escrow)),
    marketShelves: sum(Object.values(model.auction.shelves).map(row => row.silver)),
    plotPayouts: sum(Object.values(model.plotStore.payouts)), siteStockpiles: model.siteStockpile };
  const total = sum(Object.values(amounts));
  return { total, circulating: total, frozen: 0, pending: 0, unresolved: [],
    byCustody: Object.fromEntries(Object.entries(amounts).map(([id, amount]) =>
      [id, { total: amount, circulating: amount, frozen: 0 }])) };
}
function updateCohortControl(model, viability, now) {
  const r = model.budgetControlRuntime;
  if (!r) return;
  const custody = cohortMoneyCustody(model);
  r.ledger = monetaryLedger.syncCumulative(r.ledger, cohortMoneyHeads(model), now);
  r.ledger = monetaryLedger.audit(r.ledger, custody, now);
  assert.equal(r.ledger.lastAudit.gap, 0);
  assert.equal(r.ledger.lastAudit.coverageComplete, false, 'cohort equality became a full-server coverage claim');
  r.observation = economyObservation.sample(r.observation, r.ledger, economyObservation.normalizeConfig(r.config), now);
  const view = economyObservation.publicState(r.observation, r.ledger, economyObservation.normalizeConfig(r.config), now);
  if (r.live) {
    const result = budgetControl.recommendLive({ controlState: r.state, ledger: r.ledger, observation: r.observation,
      custody, config: r.config, now, commitments: { pendingPersonal: model.book.metrics.pendingIssued,
        futureProcurement: model.book.treasury }, coverageAssessment: { complete: true, scope: 'exercised-cohorts',
        manifestHash: r.manifestHash, sourceSetHash: budgetControl.sourceSetHash(r.ledger), from: START, through: now, unresolved: [] } });
    r.state = result.controlState; r.decision = result.decision;
    r.decisions.push(clone(result.decision)); model.book.budgetControl = r.state;
    return;
  }
  r.viabilitySamples.push({ at: now, routes: clone(viability) });
  r.viabilitySamples = r.viabilitySamples.filter(row => row.at > view.from);
  const merged = new Map();
  for (const sample of r.viabilitySamples) for (const row of sample.routes) {
    const prior = merged.get(row.tier);
    if (!prior) merged.set(row.tier, clone(row));
    else {
      prior.activityCount += row.activityCount; prior.premiumCount += row.premiumCount;
      prior.otherCashCost = (prior.otherCashCost || 0) + (row.otherCashCost || 0);
      for (let i = 0; i < prior.supplies.length; i++) {
        prior.supplies[i].requiredQty += row.supplies[i].requiredQty;
        prior.supplies[i].availableQty += row.supplies[i].availableQty;
      }
    }
  }
  r.decision = budgetControl.evaluate({ state: r.state, ledger: r.ledger, observation: r.observation,
    custody, viability: { at: now, routes: [...merged.values()] }, config: r.config, now,
    commitments: { pendingPersonal: model.book.metrics.pendingIssued, futureProcurement: model.book.treasury },
    coverage: { scope: 'exercised-cohorts', complete: true, from: START, through: now,
      sourceSetHash: budgetControl.sourceSetHash(r.ledger) } });
  r.state = r.decision.state;
  r.decisions.push({ at: now, status: r.decision.status, automaticChanges: r.decision.automaticChanges,
    appliedFactorBps: r.decision.appliedFactorBps, reasons: r.decision.reasons,
    money: r.decision.money, proofScope: r.decision.proofScope, viabilityPolicy: r.decision.viabilityPolicy });
}

// Exact pooled cost episodes and money previews. Aggregation preserves the
// individual reward/funding arithmetic, but does not prove each human fight's
// allocation. Unknown lots require the same strict current supply view as the
// server. An owned item never creates an invented replacement ask or profit.
function liveContext(route) {
  return budgetProduction.routeContext({ family: 'mutant', species: route.species, tier: route.tier,
    mode: route.mode, knownFamilies: ['mutant'], knownSpecies: creatures.map(row => row.id) });
}
function liveMonotoneFloor(model, route) {
  const context = liveContext(route), cfg = model.rewardConfig;
  const grid = Object.entries(cfg.dangerMoney).flatMap(([mode, dangerMultiplier]) => cfg.tierMoney
    .map((tierMultiplier, index) => ({ familyKey: context.familyKey, tier: index + 1, mode,
      tierMultiplier, dangerMultiplier, authoredBudget: reward.activityMoneyBudget(cfg,
        { baseMarks: route.baseMarks, tier: index + 1, mode }) })));
  return budgetProduction.monotoneMinimumBudget({ ...context, grid });
}
function previewCohortMoney(model, route, count, premiumCount, moneyBudget, carry = model.book.fundingRemainder,
  ownerKey = cohortBasis.OWNER) {
  const scratch = newBook(model.now, model.rewardConfig); scratch.fundingRemainder = carry;
  const standard = awardCohort(scratch, route, count - premiumCount, false, model.now, model.rewardConfig, moneyBudget);
  const premium = awardCohort(scratch, route, premiumCount, true, model.now, model.rewardConfig, moneyBudget);
  return { actualPersonal: standard + premium, funding: scratch.metrics.funded,
    awards: [{ id: ownerKey, marks: standard + premium }], fundingRemainder: scratch.fundingRemainder };
}
function previewOwnerMoney(model, route, row, moneyBudget, standardCarry, premiumCarry) {
  const ordinary = previewCohortMoney(model, route, row.count - row.premiumCount, 0, moneyBudget, standardCarry, row.ownerKey);
  const premium = previewCohortMoney(model, route, row.premiumCount, row.premiumCount, moneyBudget, premiumCarry, row.ownerKey);
  const paid = ordinary.actualPersonal + premium.actualPersonal;
  return { actualPersonal: paid, funding: ordinary.funding + premium.funding,
    awards: [{ id: row.ownerKey, marks: paid }] };
}
function liveSupplySnapshot(model, route, proof) {
  const runtime = model.budgetControlRuntime, ctx = liveContext(route);
  return budgetServerView.buildSnapshot({ context: ctx, proof, now: model.now,
    participants: proof.current.map(row => ({ id: row.ownerKey, contribution: 1 })), book: model.book,
    config: { profileHash: runtime.telemetryConfig.profileHash,
      maxQuoteAgeMs: runtime.config.maxQuoteAgeMinutes * 60000 },
    books: [['model-city', model.auction]], cities: ['model-city'],
    // No persistent geographic station exists in these pooled cohorts. When
    // actual lot basis is missing, external maker evidence remains unknown.
    locations: [], recipes, stationEffects: plots.stationEffects,
    actorOf: ownerKey => ({ characterId: ownerKey,
      inventory: [...(model.cohortCostBasis.owners?.get(ownerKey)?.bag || model.hunter)]
        .map(([id, qty]) => ({ id, qty, condition: 100 })) }) });
}
function liveOwnerCohortBudget(model, route, count, premiumCount, actual) {
  const r = model.budgetControlRuntime, cfg = model.rewardConfig, ctx = liveContext(route);
  const period = fundingCycle(reward.treasuryShareForTier(cfg, route.tier));
  const baseline = reward.activityMoneyBudget(cfg, { baseMarks: route.baseMarks, tier: route.tier, mode: route.mode });
  const eventId = `owner_cohort_${model.hour}_${route.tier}`;
  let ordinaryRemaining = count - premiumCount;
  const owners = actual.actorCompletions.map(row => {
    const ordinary = Math.min(ordinaryRemaining, row.count); ordinaryRemaining -= ordinary;
    const episode = cohortBasis.episode(model, eventId, row.ownerKey);
    return { ...row, premiumCount: row.count - ordinary, episode };
  });
  assert.equal(ordinaryRemaining, 0);
  for (const row of owners) r.telemetry = budgetTelemetry.recordUse(r.telemetry, { ownerKey: row.ownerKey, at: model.now,
    acceptedOperationId: `${eventId}:${row.ownerKey}`, items: Object.entries(row.episode.resources || {})
      .map(([id, qty]) => ({ id, qty })), wearLiabilityMicros: row.episode.wearLiabilityMicros || 0 }, r.telemetryConfig);
  const capture = budgetTelemetry.captureActivity(r.telemetry, { ownerKeys: owners.map(row => row.ownerKey), eventId,
    routeKey: ctx.routeKey, profileKey: ctx.profileKey, now: model.now }, r.telemetryConfig);
  const byOwner = new Map(owners.map(row => [row.ownerKey, row]));
  for (const current of capture.proof.current) {
    const row = byOwner.get(current.ownerKey); Object.assign(current, row.episode);
    row.current = current;
  }
  r.telemetry = capture.state; model.book.budgetTelemetry = r.telemetry;
  const evidence = budgetControl.activityCostEvidence(capture.proof), lattice = liveMonotoneFloor(model, route);
  const grouped = new Map();
  for (const row of owners) {
    const own = evidence.owners.get(row.ownerKey);
    const signature = JSON.stringify([model.individualOwnerPolicyProbes ? row.ownerKey : null,
      row.count, row.premiumCount, own.accepted, own.resources,
      row.current.cashServiceCost, row.current.wearLiabilityMicros]);
    let group = grouped.get(signature);
    if (!group) { group = { representative: row, rows: [], count: 0 }; grouped.set(signature, group); }
    group.rows.push(row); group.count += row.count;
  }
  const summaries = [];
  for (const group of grouped.values()) {
    const row = group.representative;
    const proof = { ...capture.proof, current: [row.current] };
    const snapshot = liveSupplySnapshot(model, route, proof);
    snapshot.monotoneMinimumBudget = lattice.moneyBudget || 0;
    let chosen = 0, failed = lattice.ok ? null : lattice.reason;
    const ordinary = row.count - row.premiumCount;
    const standardPhases = ordinary ? Array.from({ length: period }, (_, i) => i / period) : [0];
    const premiumPhases = row.premiumCount ? Array.from({ length: period }, (_, i) => i / period) : [0];
    for (const standardCarry of standardPhases) for (const premiumCarry of premiumPhases) {
      const input = { eventId, tier: route.tier, mode: route.mode, baseMarks: route.baseMarks, now: model.now,
        authoredBudget: baseline, economyContext: ctx,
        participants: [{ id: row.ownerKey, contribution: row.count, marksMultiplier: 1 }] };
      const plan = budgetControl.planActivity({ controlState: r.state, telemetryState: r.telemetry,
        decision: r.decision, event: input, config: r.config, viabilitySnapshot: snapshot,
        previewMoney: money => previewOwnerMoney(model, route, row, money, standardCarry, premiumCarry) });
      if (plan.meta.status === 'authored-fallback') failed ||= plan.meta.reason;
      else chosen = Math.max(chosen, plan.moneyBudget);
    }
    for (const member of group.rows) { member.moneyBudget = failed ? null : chosen; member.status = failed || 'active'; }
    if (failed) r.fallbacks[failed] = (r.fallbacks[failed] || 0) + group.count;
    summaries.push({ representativeOwner: row.ownerKey, owners: group.rows.length, activities: group.count,
      moneyBudget: failed ? baseline : chosen, fallback: failed, externalQuotes: snapshot.supplies.length,
      unresolvedItems: snapshot.unresolvedItems });
  }
  const resources = new Map();
  for (const row of capture.proof.current) for (const [id, qty] of Object.entries(row.resources))
    resources.set(id, (resources.get(id) || 0) + qty);
  r.costEvidence.push({ hour: model.hour, tier: route.tier, activities: count, baseline,
    owners: owners.length, equivalentCostGroups: grouped.size, cashCostBasis: evidence.summary,
    resources: [...resources].map(([id, qty]) => ({ id, qty })), attemptedResources: actual.resources,
    monotoneMinimumBudget: lattice.moneyBudget || 0, groups: summaries, quotes: [] });
  return { baseline, count, allocations: owners.map(({ ownerKey, count, premiumCount, moneyBudget, status }) =>
    ({ ownerKey, count, premiumCount, moneyBudget, status })), cashCostBasis: evidence.summary,
    monotoneMinimumBudget: lattice.moneyBudget || 0 };
}
function liveCohortBudget(model, route, count, premiumCount, actual) {
  if (!model.solo) return liveOwnerCohortBudget(model, route, count, premiumCount, actual);
  const r = model.budgetControlRuntime, cfg = model.rewardConfig;
  const baseline = Math.floor(route.baseMarks * cfg.tierMoney[route.tier - 1] * cfg.dangerMoney[route.mode]);
  const ctx = liveContext(route), routeKey = ctx.routeKey, ownerKey = cohortBasis.OWNER;
  const eventId = `cohort_${model.hour}_${route.tier}`;
  const resources = actual.resources.filter(row => row.qty);
  r.telemetry = budgetTelemetry.recordUse(r.telemetry, { ownerKey, at: model.now,
    acceptedOperationId: eventId, items: resources, wearLiabilityMicros: actual.wearLiabilityMicros }, r.telemetryConfig);
  const capture = budgetTelemetry.captureActivity(r.telemetry, { ownerKeys: [ownerKey], eventId,
    routeKey, profileKey: ctx.profileKey, now: model.now }, r.telemetryConfig);
  Object.assign(capture.proof.current[0], cohortBasis.episode(model, eventId));
  r.telemetry = capture.state; model.book.budgetTelemetry = r.telemetry;
  const snapshot = liveSupplySnapshot(model, route, capture.proof), lattice = liveMonotoneFloor(model, route);
  const evidence = budgetControl.activityCostEvidence(capture.proof).summary;
  snapshot.monotoneMinimumBudget = lattice.moneyBudget || 0;
  r.costEvidence.push({ hour: model.hour, tier: route.tier, activities: count, baseline,
    wearLiabilityMicros: actual.wearLiabilityMicros, resources: clone(resources),
    cashCostBasis: evidence, monotoneMinimumBudget: snapshot.monotoneMinimumBudget,
    quotes: clone(snapshot.supplies), unresolvedItems: clone(snapshot.unresolvedItems) });
  let chosen = 0, failed = null;
  // Check actual full episode cost against each present premium class and all
  // tier-specific funding phases. No episode quantity or cash basis is averaged away.
  // Nonpremium coverage is conservative for a mixed pooled cohort.
  const unique = [...(count > premiumCount ? [false] : []), ...(premiumCount ? [true] : [])];
  const share = reward.treasuryShareForTier(cfg, route.tier), period = fundingCycle(share);
  for (const premium of unique) for (let i = 0; i < period; i++) {
    const carry = (model.book.fundingRemainder + i * share) % 1;
    const input = { eventId, tier: route.tier, mode: route.mode, baseMarks: route.baseMarks,
      now: model.now, allowGear: false, participants: [{ id: ownerKey, contribution: count, marksMultiplier: premium ? 1.5 : 1 }] };
    const plan = budgetControl.planActivity({ controlState: r.state, telemetryState: r.telemetry, decision: r.decision,
      event: { ...input, authoredBudget: baseline, economyContext: ctx },
      config: r.config, previewMoney: money => previewCohortMoney(model, route, count, premium ? count : 0, money, carry),
      viabilitySnapshot: snapshot });
    if (!lattice.ok || plan.meta.status === 'authored-fallback') failed ||= lattice.reason || plan.meta.reason;
    else chosen = Math.max(chosen, plan.moneyBudget);
  }
  if (failed || !unique.length) {
    const why = failed || 'participants-unconfirmed'; r.fallbacks[why] = (r.fallbacks[why] || 0) + count;
    return { moneyBudget: null, baseline, count, status: why };
  }
  return { moneyBudget: chosen, baseline, count, cashCostBasis: evidence,
    monotoneMinimumBudget: snapshot.monotoneMinimumBudget,
    status: chosen < baseline ? 'active' : 'active-viability-limited' };
}
function settleOwnerCohort(model, route, plan) {
  const r = model.budgetControlRuntime, cfg = model.rewardConfig;
  const groups = new Map();
  for (const row of plan.allocations) {
    const key = JSON.stringify([row.moneyBudget, row.status]);
    let group = groups.get(key);
    if (!group) { group = { moneyBudget: row.moneyBudget, status: row.status, ordinary: 0, premium: 0,
      paid: 0, funded: 0, authoredUpper: 0 }; groups.set(key, group); }
    group.ordinary += row.count - row.premiumCount; group.premium += row.premiumCount;
  }
  // Explicit event order: all ordinary cost groups, then all premium cost
  // groups. Each group expands into individual events with the same budget.
  // Independent owner previews covered every possible phase for each class.
  for (const premium of [false, true]) for (const group of groups.values()) {
    const count = group[premium ? 'premium' : 'ordinary']; if (!count) continue;
    const original = previewCohortMoney(model, route, count, premium ? count : 0, plan.baseline);
    const before = { issued: model.book.metrics.issued, funded: model.book.metrics.funded };
    model.wallets.hunter += awardCohort(model.book, route, count, premium, model.now, cfg, group.moneyBudget);
    if (group.moneyBudget !== null) {
      group.paid += model.book.metrics.issued - before.issued;
      group.funded += model.book.metrics.funded - before.funded;
      group.authoredUpper += original.actualPersonal + original.funding;
    }
  }
  const window = { ...r.state.window };
  let accepted = 0;
  for (const group of groups.values()) if (group.moneyBudget !== null) {
    const count = group.ordinary + group.premium;
    window.reserved += group.paid + group.funded;
    window.authoredAdmissionUpper += group.authoredUpper;
    window.mandatoryPersonalReserved += group.paid; window.fundingPermissionReserved += group.funded;
    accepted += count; r.acceptedPlans += count;
    if (group.moneyBudget < plan.baseline) r.reducedActivities += count;
    r.admissions.push({ hour: model.hour, tier: route.tier, activities: count, premiumCount: group.premium,
      authoredBudget: plan.baseline, moneyBudget: group.moneyBudget, actualPersonal: group.paid,
      futureFunding: group.funded, targetShortfall: Math.max(0, window.reserved - window.targetAllowance),
      targetIsSoft: true, independentOwnerCosts: true, monotoneMinimumBudget: plan.monotoneMinimumBudget,
      cashCostBasis: plan.cashCostBasis });
  }
  if (!accepted) return;
  window.allowance = Math.max(window.allowance, window.reserved);
  window.targetShortfall = Math.max(0, window.reserved - window.targetAllowance);
  assert.ok(window.reserved <= window.authoredAdmissionUpper, 'Owner aggregate exceeded actual authored admissions');
  r.state = { ...r.state, revision: r.state.revision + 1, window }; model.book.budgetControl = r.state;
}
function settleLiveCohort(model, route, count, premiumCount, plan) {
  if (plan.allocations) return settleOwnerCohort(model, route, plan);
  const r = model.budgetControlRuntime, before = { personal: model.book.metrics.issued, funding: model.book.metrics.funded };
  const original = newBook(model.now, model.rewardConfig); original.fundingRemainder = model.book.fundingRemainder;
  awardCohort(original, route, count - premiumCount, false, model.now, model.rewardConfig);
  awardCohort(original, route, premiumCount, true, model.now, model.rewardConfig);
  model.wallets.hunter += awardCohort(model.book, route, count - premiumCount, false, model.now, model.rewardConfig, plan.moneyBudget);
  model.wallets.hunter += awardCohort(model.book, route, premiumCount, true, model.now, model.rewardConfig, plan.moneyBudget);
  if (plan.moneyBudget === null) return;
  const paid = model.book.metrics.issued - before.personal, funding = model.book.metrics.funded - before.funding;
  const window = { ...r.state.window };
  window.reserved += paid + funding; window.allowance = Math.max(window.allowance, window.reserved);
  window.authoredAdmissionUpper += original.metrics.issued + original.metrics.funded;
  window.mandatoryPersonalReserved += paid; window.fundingPermissionReserved += funding;
  window.targetShortfall = Math.max(0, window.reserved - window.targetAllowance);
  assert.ok(window.reserved <= window.authoredAdmissionUpper, 'Cohort actual reserve exceeded authored admissions');
  r.state = { ...r.state, revision: r.state.revision + 1, window }; model.book.budgetControl = r.state;
  r.acceptedPlans += count;
  if (plan.moneyBudget < plan.baseline) r.reducedActivities += count;
  r.admissions.push({ hour: model.hour, tier: route.tier, activities: count, premiumCount,
    authoredBudget: plan.baseline, moneyBudget: plan.moneyBudget, actualPersonal: paid, futureFunding: funding,
    targetShortfall: window.targetShortfall, targetIsSoft: true, cashOnlyPooledCost: true,
    monotoneMinimumBudget: plan.monotoneMinimumBudget, cashCostBasis: plan.cashCostBasis });
}

function cohortSupplyProof(model, id, requiredQty) {
  const cost = modeledUnitCost(model, id), recipe = recipes.get(id);
  const minimum = Math.ceil(cost / (1 - model.rules.taxPct - model.rules.setupFeePct));
  const price = Math.max(minimum, Math.ceil(quotePrice(id) * .95));
  const qty = context.serverCraftOutputQty(recipe.id, model.craftProfile);
  const net = (qty * price - auction.setupFeeFor(qty, price, model.rules)
    - Math.floor(qty * price * model.rules.taxPct)) / qty;
  // Only the solo cohort can self-provision. Its actual outgoing craft/service
  // cash is supplied separately, rather than charging an invented item price.
  return { requiredQty, availableQty: requiredQty,
    unitPrice: model.solo ? 0 : price,
    makerUnitCostMicros: model.solo ? 0 : Math.ceil(cost * 1e6),
    makerNetUnitPriceMicros: model.solo ? 0 : Math.floor(net * 1e6),
    selfProvisioned: model.solo,
    recipeOpportunityCostMicros: Math.ceil(cost * 1e6) };
}

function step(model, online) {
  const config = model.rewardConfig, routes = model.routes;
  const producers = model.solo ? 1 : Math.max(0, Math.floor(online * model.producerShare));
  const hunters = model.solo ? 1 : online - producers;
  model.activeProducers = producers; model.activeHunters = hunters;
  model.gather = producers * (model.solo ? 45 : 90) * (1 + .5 * model.premiumShare);
  model.work = producers * (model.solo ? 600 : 900);
  model.rules = auction.normalizeMarketRules({ ...raw.auctions,
    taxPct: raw.auctions.taxPct * (1 - model.premiumShare) + raw.auctions.premiumTaxPct * model.premiumShare,
    maxOrders: raw.auctions.maxOrders, maxOrdersPerTrader: raw.auctions.maxOrdersPerTrader });
  // Producers conservatively do not use focus; its finite daily 10000 budget
  // is profiled separately instead of granting infinite focus to a cohort.
  const split = model.solo ? [1, 0, 0, 0, 0] : [.5, .25, .15, .08, .02];
  let assigned = 0;
  const counts = split.map((share, i) => {
    const count = i === split.length - 1 ? hunters - assigned : Math.floor(hunters * share);
    assigned += count; return count;
  });
  const killsPerRoute = model.solo ? 15 : 30;
  const ammoNeeded = sum(counts.map((count, i) => count * killsPerRoute * routes[i].shotsPerKill));
  const medNeeded = hunters;
  const repairNeeded = sum(counts.map((count, i) => count * Math.ceil(killsPerRoute * routes[i].shotsPerKill
    * context.weaponShotWear(model.craftProfile) / context.fieldRepairRestore(model.craftProfile, routes[i].gearId))));
  // Supply planning is an upper replenishment estimate. Kits are only consumed
  // by actual repairs, never automatically removed once per imaginary route.
  const targets = [['ammo9', ammoNeeded], ['medkit', medNeeded], ['repairKit', repairNeeded]];
  const controlCashBefore = model.budgetControlRuntime ? model.book.metrics.supplyReceived
    + model.feeFlows.guest + model.feeFlows.unleased + model.feeFlows.site + model.repairBurned
    + model.auctionFees + model.auctionTax : 0;
  const controlRoutes = [];
  recoverAndExpireBags(model, model.now);
  productionPlan(model, targets);
  model.flowBatch = {};
  let kills = 0, plannedKills = hunters * killsPerRoute;
  for (let i = 0; i < counts.length; i++) {
    const route = routes[i], count = counts[i];
    if (!count) continue;
    model.activeAttributionRoute = model.routeCashState ? routeIdOf(route) : null;
    const ammunition = killsPerRoute * route.shotsPerKill;
    cohortBasis.setRoute(model, model.equipment[i].slice(0, count), { ammo9: ammunition, medkit: 1,
      repairKit: Math.ceil(ammunition * context.weaponShotWear(model.craftProfile)
        / context.fieldRepairRestore(model.craftProfile, route.gearId)) });
    buySupplies(model, 'ammo9', count * ammunition, route.mode);
    buySupplies(model, 'medkit', count, route.mode);
    buySupplies(model, 'repairKit', count * Math.ceil(ammunition * context.weaponShotWear(model.craftProfile)
      / context.fieldRepairRestore(model.craftProfile, route.gearId)), route.mode);
    const shotsBefore = model.acceptedShots, repairsBefore = model.fieldRepairs;
    const medBefore = model.flowBatch?.consumed?.get('medkit') || 0;
    let actualKills = 0, wearLiability = 0; const actorCompletions = [];
    for (const actor of model.equipment[i].slice(0, count)) {
      const before = model.budgetControlRuntime?.live ? sum(actor.gear.map(row => context.serverRepairmanPrice(row.id, row.c))) : 0;
      const earnedKills = runRoute(model, actor, route, killsPerRoute); actualKills += earnedKills;
      if (model.budgetControlRuntime?.live) {
        const liability = Math.max(0, sum(actor.gear.map(row => context.serverRepairmanPrice(row.id, row.c))) - before);
        wearLiability += liability; cohortBasis.recordWear(model, actor, liability * 1000000);
        if (earnedKills) actorCompletions.push({ ownerKey: actor.basisOwnerKey, count: earnedKills });
      }
      if (earnedKills && model.random() < model.deathProbability) dropActorInventory(model, actor, route);
    }
    const premiumKills = Math.floor(actualKills * model.premiumShare);
    const baselineBudget = Math.floor(route.baseMarks * config.tierMoney[route.tier - 1] * config.dangerMoney[route.mode]);
    let moneyBudget = null;
    let livePlan;
    if (model.budgetControlRuntime?.live && actualKills) {
      livePlan = liveCohortBudget(model, route, actualKills, premiumKills, {
        resources: [{ id: 'ammo9', qty: model.acceptedShots - shotsBefore },
          { id: 'medkit', qty: (model.flowBatch?.consumed?.get('medkit') || 0) - medBefore },
          { id: 'repairKit', qty: model.fieldRepairs - repairsBefore }],
        wearLiabilityMicros: wearLiability * 1000000, actorCompletions });
    } else if (model.budgetControlRuntime?.live) {
      // Failed attempts still consumed actual goods; do not attach those lots
      // to a later route completion with different measured resource totals.
      if (model.solo) cohortBasis.episode(model, `uncompleted_${model.hour}_${route.tier}`);
    } else if (model.budgetControlRuntime && actualKills) {
      const r = model.budgetControlRuntime;
      const fundingShareBps = reward.treasuryShareForTier(config, route.tier) * 10000;
      assert.ok(Number.isSafeInteger(fundingShareBps), 'Bounded proof requires an exact basis-point funding share');
      if (r.decision?.automaticChanges) {
        const planned = budgetControl.planNewBudget(r.state, r.decision, { baselineBudget,
          activityCount: actualKills, premiumCount: premiumKills, fundingShareBps, expectedRevision: r.state.revision, at: model.now });
        if (planned.ok) { r.state = planned.state; moneyBudget = planned.proof.perActivityBudget; r.acceptedPlans++; }
        else r.fallbacks[planned.status] = (r.fallbacks[planned.status] || 0) + 1;
      }
      controlRoutes.push({ tier: route.tier, baselineBudget, activityCount: actualKills, premiumCount: premiumKills, fundingShareBps,
        supplies: [cohortSupplyProof(model, 'ammo9', model.acceptedShots - shotsBefore),
          cohortSupplyProof(model, 'medkit', (model.flowBatch?.consumed?.get('medkit') || 0) - medBefore),
          cohortSupplyProof(model, 'repairKit', model.fieldRepairs - repairsBefore)] });
    }
    const fundingBefore = model.t5Trace ? { ...model.book.metrics } : null;
    if (livePlan) settleLiveCohort(model, route, actualKills, premiumKills, livePlan);
    else {
      model.wallets.hunter += awardCohort(model.book, route, actualKills - premiumKills, false, model.now, config, moneyBudget);
      model.wallets.hunter += awardCohort(model.book, route, premiumKills, true, model.now, config, moneyBudget);
    }
    t5Trace.funding(model, route.tier, actualKills, fundingBefore);
    receiveTrophies(model, route, actualKills, premiumKills);
    drawRewardGear(model, route, actualKills, premiumKills);
    kills += actualKills;
  }
  model.activeAttributionRoute = null;
  // Fill missing equipment first. Remaining reward gear may be repaired and
  // resold into a funded order, physically returning it to the reward stock.
  for (let i = 0; i < counts.length; i++) for (const actor of model.equipment[i].slice(0, counts[i])) equipActor(model, actor);
  recoverAndExpireBags(model, model.now);
  flushFlows(model);
  recycleRewards(model);
  sellTrophies(model);
  // The solo cohort owns both pools. Internal moves do not emit or burn money.
  if (model.solo) { model.wallets.producer += model.wallets.hunter; model.wallets.hunter = 0;
    model.wallets.hunter = model.wallets.producer; model.wallets.producer = 0;
    // Allocate the unified wallet back to craft before the next hour.
    model.wallets.producer = Math.floor(model.wallets.hunter / 2); model.wallets.hunter -= model.wallets.producer; }
  recoverAndExpireBags(model, model.now + HOUR);
  reward.tick(model.book, config, quotePrice, model.now + HOUR);
  t5Trace.observe(model);
  const cash = conservation(model);
  if (model.budgetControlRuntime) {
    if (model.solo && controlRoutes.length) controlRoutes[0].otherCashCost = Math.max(0,
      model.book.metrics.supplyReceived + model.feeFlows.guest + model.feeFlows.unleased + model.feeFlows.site
      + model.repairBurned + model.auctionFees + model.auctionTax - controlCashBefore);
    updateCohortControl(model, controlRoutes, model.now + HOUR);
  }
  model.series.push({ hour: model.hour, online, kills, plannedKills,
    stoppedRoutes: hunters - kills / killsPerRoute,
    production: { producers, gatherBudget: producers * (model.solo ? 45 : 90) * (1 + .5 * model.premiumShare),
      gatherRemaining: model.gather, craftWorkBudget: producers * (model.solo ? 600 : 900), craftWorkRemaining: model.work },
    supplies: Object.fromEntries(targets.map(([id]) => [id, { warehouse: reward.stockCount(model.book, id),
      producer: quantity(model.producer, id), hunter: quantity(model.hunter, id),
      bid: reward.availableOrder(model.book, config, id, quotePrice(id)).price }])),
    money: cash.outstandingMoney, netMoneyAdded: cash.netMoneyAdded, funding: cash.fundingAvailable });
  model.kills += kills; model.plannedKills += plannedKills;
  // Persist/normalize at the 24h checkpoint; attempting bootstrap again
  // must neither reseed sold goods nor reset monetary counters/real reserves.
  if (model.hour === 23) {
    const before = clone(cash), countsBefore = Object.fromEntries([...items.keys()].map(id => [id, reward.stockCount(model.book, id)]));
    model.book = restarted(model.book, model.now + HOUR, config);
    model.auction = auction.normalizeMarketStore(clone(model.auction));
    model.plotStore = plots.normalizeCraftingPlotState(clone(model.plotStore), economy.plots);
    model.equipment = clone(model.equipment);
    model.deathBags = model.deathBags.map(row => ({ ...clone({ container: row.container, recoveryAttempted: row.recoveryAttempted }),
      inventory: restoreInventory(snapshotInventory(row.inventory)) }));
    model.producer = restoreInventory(snapshotInventory(model.producer));
    model.hunter = restoreInventory(snapshotInventory(model.hunter));
    if (model.routeCashState) model.routeCashState = clone(model.routeCashState);
    if (model.t5Trace) model.t5Trace = clone(model.t5Trace);
    model.premiumLoot = clone(model.premiumLoot);
    model.gearFractions = clone(model.gearFractions);
    model.premiumGearFractions = clone(model.premiumGearFractions);
    assert.equal(reward.bootstrap(model.book, config, reward.bootstrapRows(catalogs.itemCatalog.items, config, 'supply'),
      'supply', model.now + HOUR), false);
    assert.equal(bootstrap.seedAuction(model.auction, catalogs.itemCatalog.items, config, 'settlement',
      (baseId, id) => ({ id, baseId, condition: 100, weaponMods: {} }), model.now + HOUR), false);
    assert.deepEqual(conservation(model), before);
    for (const [id, qty] of Object.entries(countsBefore)) assert.equal(reward.stockCount(model.book, id), qty);
    model.restartVerified = true;
    if (model.budgetControlRuntime) {
      const r = model.budgetControlRuntime;
      r.state = budgetControl.normalizeState(clone(r.state), model.now + HOUR);
      r.ledger = monetaryLedger.normalize(clone(r.ledger));
      r.observation = economyObservation.normalize(clone(r.observation));
      r.viabilitySamples = clone(r.viabilitySamples); r.decision = clone(r.decision);
      if (r.live) r.telemetry = budgetTelemetry.normalizeState(clone(r.telemetry), r.telemetryConfig);
      if (r.live) cohortBasis.restart(model);
    }
  }
  model.hour++; model.now += HOUR;
}

function createModel(input) {
  const options = scenarioOptions(input);
  const config = localRewardConfig(options.rewardConfigOverrides);
  const peak = Math.max(...options.online), solo = peak === 1 && options.producerShare > 0;
  const producers = solo ? 1 : Math.floor(peak * options.producerShare);
  const hunters = solo ? 1 : peak - producers;
  const routes = routeProfiles.map(route => ({ ...route, baseMarks: reward.baseActivityMarks(config,
    { kind: route.enemy.classification === 'human' ? 'enemy' : 'mutant', creatureTypeId: route.species }) }));
  const model = { ...options, solo, rewardConfig: config, routes, book: newBook(START, config), auction: auction.normalizeMarketStore(),
    now: START, hour: 0, producer: newInventory(!!options.routeCashAttribution), hunter: newInventory(!!options.routeCashAttribution), openingMarks: peak * 1000,
    wallets: { producer: solo ? 500 : producers * 1000, hunter: solo ? 500 : hunters * 1000 },
    plotStore: plots.normalizeCraftingPlotState({}, economy.plots), siteStockpile: 0, repairBurned: 0,
    feeFlows: { own: 0, guest: 0, unleased: 0, site: 0 }, craftCounter: 0, repairs: { producer: 0, hunter: 0 },
    deathBags: [], deaths: [0, 0, 0, 0, 0], deathFlows: { dropped: 0, recovered: 0, expired: 0, trashed: 0, scrap: 0 },
    bagCounter: 0, acceptedShots: 0, fieldRepairs: 0, rewardsResold: 0, rewardsResoldMarks: 0,
    equipment: [[], [], [], [], []], gearFractions: [0, 0, 0, 0, 0], premiumGearFractions: [0, 0, 0, 0, 0],
    premiumLoot: { gear: Object.fromEntries(['base', 'bonus'].map(kind => [kind,
      { wanted: [0, 0, 0, 0, 0], received: [0, 0, 0, 0, 0] }])), natural: {} }, rewardModels: {},
    auctionFees: 0, auctionTax: 0, tradeCounter: 0,
    crafted: {}, gearWanted: [0, 0, 0, 0, 0], gearReceived: [0, 0, 0, 0, 0], series: [],
    kills: 0, plannedKills: 0, random: rng(options.seed || 17),
    premiumRandom: rng((options.seed || 17) ^ 0x5a3c71e9), restartVerified: false };
  if (options.t5Diagnostics) model.t5Trace = t5Trace.create(items);
  if (options.routeCashAttribution) model.routeCashState = routeCash.create(model.solo
    ? { solo: walletFunds(model) } : model.wallets);
  reward.bootstrap(model.book, config, reward.bootstrapRows(catalogs.itemCatalog.items, config, 'reward'), 'reward', START);
  reward.bootstrap(model.book, config, reward.bootstrapRows(catalogs.itemCatalog.items, config, 'supply'), 'supply', START);
  bootstrap.seedAuction(model.auction, catalogs.itemCatalog.items, config, 'settlement',
    (baseId, id) => ({ id, baseId, condition: 100, weaponMods: {} }), START);
  reward.recordItemFlow(model.book, config, { opening: Object.values(model.auction.orders)
    .map(row => ({ id: row.itemId, qty: row.qty })) }, START);
  // These are established, equipped characters, not brand-new accounts which
  // somehow attack with weapons absent from their opening inventory.
  let placed = 0;
  const shares = solo ? [1, 0, 0, 0, 0] : [.5, .25, .15, .08, .02];
  const equipment = shares.flatMap((share, i) => {
    const qty = i === 4 ? hunters - placed : Math.floor(hunters * share); placed += qty;
    const loadout = [routeProfiles[i].gearId,
      ...['leather', 'boots'].map(id => [...items.values()].find(row => row.tierGroup === id && row.tier === i + 1)?.id || id)];
    model.equipment[i] = Array.from({ length: qty }, (_, index) => ({ loadout,
      basisOwnerKey: solo ? cohortBasis.OWNER : `hunter_t${i + 1}_${index}`,
      gear: loadout.map(id => ({ id, c: 100, ...(model.routeCashState
        ? { provenance: [{ ...provenance(model, 'opening'), qty: 1, c: 100 }] } : {}) })) }));
    for (const id of loadout) acquired(model, 'hunter', id, qty, 100, 'opening');
    return loadout.map(id => ({ id, qty }));
  }).filter(row => row.qty);
  const tools = ['pickaxe', 'axe', 'handPump', 'sickle', 'skinningKnife']
    .map(id => ({ id, qty: producers })).filter(row => row.qty);
  for (const row of tools) {
    addGoods(model.producer, row.id, row.qty, 100, provenance(model, 'opening'));
    acquired(model, 'producer', row.id, row.qty, 100, 'opening');
  }
  reward.recordItemFlow(model.book, config, { opening: [...equipment, ...tools] }, START);
  conservation(model);
  if (options.rewardBudgetControl) {
    const ctrlConfig = budgetControl.normalizeConfig(options.rewardBudgetControl);
    const opening = cohortMoneyCustody(model);
    const ledger = monetaryLedger.audit(monetaryLedger.initialize(opening, cohortMoneyHeads(model), START), opening, START);
    model.budgetControlRuntime = { config: ctrlConfig, ledger,
      observation: economyObservation.sample(null, ledger, economyObservation.normalizeConfig(ctrlConfig), START),
      state: null, decision: null, decisions: [], viabilitySamples: [], acceptedPlans: 0, fallbacks: {} };
    if (options.rewardBudgetControl.live === true) {
      assert.equal(ctrlConfig.mode, 'simulation', 'Offline live adapter requires explicit simulation scope');
      const r = model.budgetControlRuntime;
      r.live = true; r.reducedActivities = 0; r.admissions = []; r.costEvidence = [];
      const authoredProfile = budgetProduction.buildCombatProfile({ items: [...items.values()] });
      r.telemetryConfig = budgetTelemetry.normalizeConfig({ bucketMinutes: 60, minCompletions: 2,
        minObservationMinutes: 60, profiles: { [authoredProfile.profileKey]: authoredProfile.profile } });
      model.cohortCostBasis = cohortBasis.create(model);
      r.manifestHash = crypto.createHash('sha256').update(JSON.stringify({ version: 1, scope: 'exercised-cohorts',
        sources: Object.keys(cohortMoneyHeads(model)).sort(), owners: Object.keys(opening.byCustody).sort(),
        profileHash: r.telemetryConfig.profileHash })).digest('hex');
    }
    updateCohortControl(model, [], START);
  }
  return model;
}

function simulate(options) {
  const model = createModel(options), solo = model.solo;
  for (const online of options.online) step(model, online);
  const current = conservation(model);
  return { name: model.name, parameters: { activeUsers: options.online,
    premiumShare: model.premiumShare, producerShare: model.producerShare, soloDualRole: solo,
    premiumLootMultiplier: model.premiumLootMultiplier,
    productionPriority: model.productionPriority,
    advancedRecipes: model.rareProducers, openingMarks: model.openingMarks,
    stationOwnership: model.stationOwnership, ownerFeePct: model.ownerFeePct, craftProfile: model.craftProfile,
    bagRecoveryShare: model.bagRecoveryShare, rewardResaleShare: model.rewardResaleShare,
    deathProbability: model.deathProbability, rewardConfigOverrides: options.rewardConfigOverrides || {},
    ...(model.routeCashState ? { routeCashAttribution: { enabled: true, trophySales: !!model.routeCashAttribution.trophySales } } : {}) },
    money: current, items: { difference: 0, checkedEveryHour: true }, kills: model.kills, plannedKills: model.plannedKills,
    completedActivityFraction: round(model.plannedKills ? model.kills / model.plannedKills : 0),
    restartedWithoutReseed: model.restartVerified, crafted: model.crafted,
    conditions: { fieldRepairs: model.fieldRepairs, acceptedShots: model.acceptedShots,
      repairmanItems: model.repairs, repairmanBurned: model.repairBurned },
    deaths: { byTier: model.deaths, ...model.deathFlows, bagsRemaining: model.deathBags.length },
    recycling: { rewardModels: model.rewardModels, resoldUnits: model.rewardsResold, resoldMarks: model.rewardsResoldMarks },
    premiumLoot: { ...clone(model.premiumLoot), gearFractions: { base: [...model.gearFractions],
      bonus: [...model.premiumGearFractions] }, suppliesExercised: false, authoredLootExercised: false,
      naturalScope: 'Existing culinary trophy subset with qty1 per kill in both arms; no extra species trophyQty or disabled random loot tables are added.',
      gearScope: 'Base and bonus request mean have independent fractional carry; native helper defines probability, native takeLoot owns actual finite stock/demand. Model groups SKU/condition, not per-instance runtime records.' },
    craftFeeFlows: model.feeFlows,
    ...(model.t5Trace ? { t5Procurement: t5Trace.report(model, id => modeledUnitCost(model, id)) } : {}),
    gear: model.gearWanted.map((wanted, i) => ({ tier: i + 1, wanted,
      received: model.gearReceived[i], shortage: wanted - model.gearReceived[i] })),
    endingStock: Object.fromEntries([...new Set([...model.producer.keys(), ...model.hunter.keys(), ...Object.keys(model.book.stock)])]
      .sort().map(id => [id, { producer: quantity(model.producer, id), hunter: quantity(model.hunter, id),
        warehouse: reward.stockCount(model.book, id), origin: model.book.itemFlows.byItem[id] }])),
    series: model.series,
    ...(model.routeCashState ? { routeCashAttribution: { ...routeCash.summary(model.routeCashState),
      trophySales: !!model.routeCashAttribution.trophySales,
      assumptions: ['Only confirmed net receipts from actual reward/world-trophy origins can create attributed cash credits; unsold/unbacked goods create none.',
        'Cash is allocated once in actual execution order. Sale proceeds after route expenses cannot finance those earlier expenses; unspent prior receipts may finance later routes.',
        'Opening draw uses only initial currency, never opening item valuation. Acquired seed purchases, crafted/purchased goods and recovered opening goods retain their origin and cannot masquerade as PvE income.',
        'Net-personal-need is a retrospective cash-source diagnostic under pooled cohort liquidity, not guaranteed next-window income or an automatic controller credit.',
        'Trophy selling is disabled unless explicitly enabled, and even then uses existing funded orders without fabricating demand or backing.'] } } : {}),
    ...(model.budgetControlRuntime ? { budgetControl: { mode: model.budgetControlRuntime.config.mode,
      livePolicy: model.budgetControlRuntime.live === true,
      scope: 'exercised-cohorts', fullServerCoverage: false,
      sourceSetHash: budgetControl.sourceSetHash(model.budgetControlRuntime.ledger),
      coveredSources: Object.keys(model.budgetControlRuntime.ledger.sources).sort(),
      acceptedPlans: model.budgetControlRuntime.acceptedPlans, fallbacks: model.budgetControlRuntime.fallbacks,
      decisions: model.budgetControlRuntime.decisions,
      ...(model.budgetControlRuntime.live ? { reducedActivities: model.budgetControlRuntime.reducedActivities,
        admissions: model.budgetControlRuntime.admissions,
        costEvidence: model.budgetControlRuntime.costEvidence,
        selfProvisionOperations: clone(model.cohortCostBasis.operations),
        selfProvisionFaults: clone(model.cohortCostBasis.faults),
        ownerSidecars: cohortBasis.summary(model),
        modelPolicyAssumptions: ['Live pressure uses the exact scoped monetary ledger, not online count or NPC wallets.',
          'Actual actors have independent bounded commodity FIFO sidecars. Receipts are allocated before use; summed private quantities equal the physical communal inventory. Borrowing/loss/recovery is unknown, never a synthetic purchase.',
          'Each owner full completed-route episode is checked. Identical cost/premium/count signatures share one exact policy computation; all owner episodes are validated independently. Zero-kill attempts remain pending for the same owner next completion.',
          'Exact aggregate settlement preserves individual per-event premium rounding. Standard/premium segments cover the current tier-specific funding phases independently, including separated mixed-premium owner payouts.',
          'Same-family authored tier/danger lattice sets the production monotone floor. Current production profile, self-provision, quote and control modules are exercised.',
          'External supplies pass the production read-only server view. No geographic model station or external material asks are invented; missing maker evidence stays unconfirmed.',
          'Actual solo gathering/crafting fees and purchases create FIFO cash basis. Own consumption does not require fictional replacement supply; resale/opening cash credits are not deducted.',
          'Accepted reductions may still exceed the soft monetary target; targetShortfall is reported, not called equilibrium.'] } : {}),
      assumptions: model.budgetControlRuntime.live ? [
        'Completed-route cost is actual owner consumed-lot basis plus positive per-actor repair-quote liability before death. Commodity custody and receipts are explicit; individual wallet solvency, full player simulation and future supply are not proven.',
        'No resale/opening cash is credited to reduce the admission floor. Money from actual sales remains in actual custody and conservation.',
        'A missing cost/coverage/supply proof falls back to authored reward and is reported. Monotone floors and soft target shortfall remain visible; full-server coverage is false.'
      ] : ['Viability is a cash-only policy using the actual cohort premium fraction. It excludes realized gear sales/opening liquidity because route provenance and net sale costs are not attributed; this is not a necessary economic floor for all income routes.',
        'Mandatory personal emission is separate from reserving configured future procurement permission. An unfilled order is not cash issuance; full-reservation-policy infeasibility is not an actual monetary impossibility.',
        'Actual spare gear sales replenish the pooled hunter wallet after current route expenses; main population trophies remain physical inventory and are not sold. No unfilled offer or unsold reward is credited as cash.',
        'Supply availability for the next interval assumes the preceding actual fulfilled throughput; not guaranteed future stock or full-server proof.',
        'Trade floor uses the modeled cheapest producer spot quote with actual fee/repair/material-cost formulas. Solo DIY uses actual outgoing craft/service cash, not a fictitious self-payment.',
        'No action occurs under an infeasible/stale/incomplete proof. Rejected reservations explicitly fall back to the authored reward and remain reported; this does not claim the monetary target was met.'] } } : {}) };
}

function individualBenchmark() {
  const real = newBook(), aggregate = newBook(), route = routeProfiles[2];
  const count = 10000, start = performance.now();
  for (let i = 0; i < count; i++) reward.awardActivity(real, config, { eventId: `individual_${i}`,
    tier: route.tier, mode: route.mode, baseMarks: route.baseMarks, baseXp: route.baseXp,
    allowGear: false, participants: [{ id: `player_${i}`, contribution: 1, marksMultiplier: i >= count / 2 ? 1.5 : 1 }],
    now: START });
  const milliseconds = performance.now() - start;
  awardCohort(aggregate, route, count / 2, false, START); awardCohort(aggregate, route, count / 2, true, START);
  for (const id of ['issued', 'premium', 'funded', 'activities']) assert.equal(real.metrics[id], aggregate.metrics[id]);
  assert.equal(real.treasury, aggregate.treasury);
  assert.ok(Math.abs(real.fundingRemainder - aggregate.fundingRemainder) < 1e-7,
    'cohort funding fraction differs beyond floating-point accumulation');
  const first = reward.awardActivity(real, config, { eventId: 'individual_0', participants: [], now: START });
  assert.equal(first.replay, true, 'individual settlement replay changed meaning');
  const serializedAt = performance.now(), serialized = JSON.stringify(real);
  const serializeMilliseconds = performance.now() - serializedAt;
  const normalizedAt = performance.now();
  const reload = reward.attachCatalog(reward.normalizeState(JSON.parse(serialized), config, START + HOUR), catalogs.itemCatalog.items);
  const normalizeMilliseconds = performance.now() - normalizedAt;
  assert.equal(reward.awardActivity(reload, config, { eventId: 'individual_0', now: START + HOUR }).replay, true);
  return { count, milliseconds: round(milliseconds), eventsPerSecond: Math.floor(count * 1000 / milliseconds),
    serializedBytes: Buffer.byteLength(serialized), serializeMilliseconds: round(serializeMilliseconds),
    normalizeMilliseconds: round(normalizeMilliseconds), receipts: real.receiptOrder.length,
    aggregationMatchesExactPersonalAwards: true, replayAndRestartVerified: true,
    scope: '10000 synchronous module settlements, not 10000 network clients or a server tick budget' };
}

function loopAndPriceScenarios() {
  const book = newBook(), itemId = 'medkit', base = quotePrice(itemId), now = START + HOUR;
  const ignored = Array.from({ length: 20 }, (_, i) => ({ at: now, price: base * 4, qty: 1,
    buyer: 'same_account', seller: 'same_account', system: false }))
    .concat(Array.from({ length: 20 }, (_, i) => ({ at: now, price: base * 4, qty: 1,
      buyer: `p${i}`, seller: 'system_bootstrap', system: true })))
    .concat(Array.from({ length: 20 }, (_, i) => ({ at: now, price: base * 100, qty: 1,
      buyer: `p${i}`, seller: `q${i}`, system: false })));
  assert.equal(reward.referencePrice(book, config, itemId, ignored, now), base);
  const honest = Array.from({ length: 12 }, (_, i) => ({ at: now, price: base, qty: 100,
    buyer: `honest${i % 4}`, seller: `maker${i % 4}`, system: false }));
  const minority = honest.concat(Array.from({ length: 3 }, (_, i) => ({ at: now, price: base * 4,
    qty: 1, buyer: `fake${i}`, seller: `other${i}`, system: false })));
  assert.equal(reward.referencePrice(book, config, itemId, minority, now), base);
  // Reproduce the former receipt-count median attack. Negligible physical
  // volume must not outweigh a thousand honest units by splitting receipts.
  const lowVolumeWash = honest.concat(Array.from({ length: 13 }, (_, i) => ({ at: now, price: base * 4, qty: 1,
    buyer: `ring${i % 4}`, seller: `ring${(i + 1) % 4}`, system: false })));
  const lowVolumePrice = reward.referencePrice(book, config, itemId, lowVolumeWash, now + HOUR);
  assert.equal(lowVolumePrice, base, '13 one-unit wash receipts overpowered 1200 honest units');
  // A colluding majority of economically meaningful volume remains possible.
  // Account caps do not identify shared ownership of separate accounts.
  const collusion = honest.concat(lowVolumeWash.slice(honest.length).map(row => ({ ...row, qty: 100 })));
  const drift = reward.referencePrice(book, config, itemId, collusion, now + 2 * HOUR);
  assert.ok(drift <= base * (1 + config.reference.maxChangePerHour));
  const afterSecond = reward.referencePrice(book, config, itemId, collusion.map(row => ({ ...row, at: now + 3 * HOUR })), now + 3 * HOUR);
  assert.ok(afterSecond <= drift * (1 + config.reference.maxChangePerHour));
  const roundTrips = [];
  for (const mode of Object.keys(config.caravanSell)) {
    const trial = newBook();
    reward.bootstrap(trial, config, [{ id: itemId, qty: 1 }], 'loop', START);
    const quote = reward.buySupplies(trial, config, [{ id: itemId, qty: 1 }], mode, () => [], START);
    assert.ok(quote.ok); assert.ok(reward.applySupplyPurchase(trial, config, quote, START).ok);
    const sale = reward.quoteSale(trial, config, [{ id: itemId, qty: 1 }], quotePrice,
      () => true, { coefficient: config.caravanBuy[mode] });
    assert.ok(sale.ok);
    const paid = reward.applySale(trial, config, sale, quotePrice, START).paid;
    assert.ok(paid < quote.total, `${mode}: profitable caravan round trip`);
    const before = clone(trial);
    assert.equal(reward.applySale(trial, config, sale, quotePrice, START).ok, false);
    assert.deepEqual(clone(trial), before, 'replayed sale changed book');
    roundTrips.push({ mode, paid: quote.total, recovered: paid, loss: quote.total - paid });
    const hub = newBook();
    reward.bootstrap(hub, config, [{ id: itemId, qty: 1 }], 'hub-loop', START);
    const bought = reward.buySupplies(hub, config, [{ id: itemId, qty: 1 }], mode, () => [], START);
    assert.ok(reward.applySupplyPurchase(hub, config, bought, START).ok);
    const returned = reward.quoteSale(hub, config, [{ id: itemId, qty: 1 }], quotePrice);
    assert.ok(returned.ok);
    const recovered = reward.applySale(hub, config, returned, quotePrice, START).paid;
    assert.ok(recovered < bought.total, `${mode}: profitable caravan-to-hub round trip`);
    roundTrips.push({ mode, destination: 'blackMarketHub', paid: bought.total,
      recovered, loss: bought.total - recovered });
  }
  // One finite bootstrap auction is fully bought and expired/reloaded; neither
  // auction nor reward warehouse creates replacement units on restart.
  const seedBook = auction.normalizeMarketStore();
  bootstrap.seedAuction(seedBook, catalogs.itemCatalog.items, config, 'settlement',
    (baseId, id) => ({ id, baseId, condition: 100 }), START);
  const seeded = sum(Object.values(seedBook.orders).map(row => row.qty)); let purchased = 0, spent = 0;
  const rules = auction.normalizeMarketRules(raw.auctions);
  for (const order of [...Object.values(seedBook.orders)]) {
    const taken = auction.takeSellOrder(seedBook, order.id, 'actual_buyer', order.qty, rules, START);
    assert.ok(taken.ok); purchased += taken.qty; spent += taken.cost;
    for (const record of taken.records) assert.match(record.id, /^ui_[a-zA-Z0-9]+_[a-z0-9]+_[a-z0-9]+$/);
  }
  assert.equal(purchased, seeded); assert.equal(seedBook.systemBurned, spent);
  const seedReload = auction.normalizeMarketStore(clone(seedBook));
  assert.equal(bootstrap.seedAuction(seedReload, catalogs.itemCatalog.items, config, 'settlement', () => null, START + 31 * 24 * HOUR), false);
  assert.equal(Object.keys(seedReload.orders).length, 0);
  return { rejectedTrades: { self: 20, system: 20, outsideAuthoredBand: 20 }, minorityDoesNotMoveMedian: true,
    lowVolumeWash: { accounts: 4, honestQuantity: 1200, washQuantity: 13,
      washVolumeShare: round(13 / 1213), unitQuantity: 1, base, reference: lowVolumePrice,
      finding: 'quantity weighting and concentration caps reject the former receipt-count attack' },
    colludingMajority: { accounts: 4, honestQuantity: 1200, washQuantity: 1300,
      washVolumeShare: round(1300 / 2500), unitQuantity: 100, base, afterOneEligibleHour: drift,
      afterTwoEligibleHours: afterSecond, finding: 'a majority of meaningful executed volume across separate colluding accounts can still move the reference within the hourly step limit' },
    roundTrips, auctionSeed: { units: seeded, sold: purchased, currencyBurned: spent, emptyAfterRestart: true } };
}

function culinaryAndCosts() {
  const costs = [];
  for (const recipe of catalogs.recipeCatalog.recipes.filter(row => row.station === catalogs.culinaryConfig.station)) {
    const item = items.get(recipe.output.id), species = item.culinarySpecies;
    const allowed = catalogs.config.enemies.species[species]?.tiers || [1];
    assert.ok(allowed.includes(recipe.tier), `unobtainable culinary tier: ${recipe.id}`);
    const normal = analysis.craftCost(recipe, items, economy.plots, { locationId: 'settlement' });
    const focus = analysis.craftCost(recipe, items, economy.plots, { locationId: 'settlement', focus: true });
    const bid = Math.max(config.minBuyPrice, Math.floor(item.basePrice * config.priceShare));
    costs.push({ id: recipe.output.id, species, tier: recipe.tier, opportunityCost: round(normal.unitCost),
      focusedOpportunityCost: round(focus.unitCost), systemBid: bid,
      producerMarginAtInitialBid: round(bid - normal.unitCost),
      auctionNet: round(item.basePrice * (1 - raw.auctions.taxPct - raw.auctions.setupFeePct)) });
  }
  const stationRows = ['ammo9', 'ammo556', 'medkit', 'antibiotics', 'repairKit'].map(id => {
    const recipe = recipes.get(id), normal = analysis.craftCost(recipe, items, economy.plots, { locationId: 'caravanCamp' });
    const focused = analysis.craftCost(recipe, items, economy.plots, { locationId: 'caravanCamp', focus: true });
    return { id, output: recipe.output.qty, inputs: recipe.inputs, fee: normal.fee, returnRate: round(normal.returnRate),
      opportunityCost: round(normal.unitCost), focusedOpportunityCost: round(focused.unitCost),
      focusCostPerAction: Math.max(economy.accountSin.focus.minCost,
        Math.floor(items.get(id).basePrice * recipe.output.qty * economy.accountSin.focus.costPerValue)) };
  });
  return { meals: costs, consumables: stationRows, finiteFocus: economy.accountSin.focus,
    note: 'Opportunity costs include found ingredients; current population model conservatively spends no focus.' };
}

function naturalAndCulinaryContracts() {
  const natural = newBook(), id = items.has('trophy_listenerT5') ? 'trophy_listenerT5' : 'trophy_gari';
  reward.recordItemFlow(natural, config, { world: [{ id, qty: 10000 }], consumed: [{ id, qty: 1000 }] }, START);
  const requested = natural.orders[id].requested;
  assert.equal(requested, Math.floor(1000 * config.naturalProcurementShare));
  reward.tick(natural, config, quotePrice, START + HOUR);
  assert.ok(natural.orders[id].multiplier < 1, 'overproduced natural input did not lower multiplier');
  const requestAtSale = natural.orders[id].requested;
  const offer = reward.availableOrder(natural, config, id, quotePrice(id));
  assert.ok(offer.qty > 0 && offer.qty <= requested);
  const quote = reward.quoteSale(natural, config, [{ id, qty: offer.qty }], quotePrice);
  assert.ok(quote.ok); const result = reward.applySale(natural, config, quote, quotePrice, START + HOUR);
  assert.ok(result.ok); assert.equal(result.destroyed, offer.qty);
  assert.equal(natural.orders[id].requested, requestAtSale - offer.qty,
    'system disposal recreated its own procurement demand');
  assert.equal(natural.itemFlows.byItem[id].systemConsumed, offer.qty);
  const afterSale = natural.metrics.procurementIssued;
  const restored = restarted(natural, START + HOUR);
  assert.equal(restored.metrics.procurementIssued, afterSale);
  assert.equal(restored.orders[id].requested, requestAtSale - offer.qty);
  reward.tick(restored, config, quotePrice, START + 8 * HOUR);
  assert.equal(reward.availableOrder(restored, config, id, quotePrice(id)).qty, 0,
    'idle natural demand became an endless buy order');
  const dishes = [];
  for (const recipe of catalogs.recipeCatalog.recipes.filter(row => row.station === catalogs.culinaryConfig.station)) {
    const book = newBook(), input = Object.entries(recipe.inputs).map(([inputId, qty]) => ({ id: inputId, qty }));
    reward.recordItemFlow(book, config, { world: input }, START);
    reward.recordItemFlow(book, config, { consumed: input, crafted: [{ id: recipe.output.id, qty: recipe.output.qty }] }, START);
    const player = { hp: 50, dead: false };
    const consumed = culinary.consumeMeal(catalogs.culinaryConfig, player, recipe.output.id,
      { now: START, maxHp: 100 });
    assert.ok(consumed.ok && consumed.heal > 0 && Object.keys(consumed.effects).length,
      `${recipe.id}: dish has no actual heal/effect`);
    reward.recordItemFlow(book, config, { consumed: [{ id: recipe.output.id, qty: 1 }] }, START);
    const row = book.itemFlows.byItem[recipe.output.id];
    assert.equal(row.crafted, recipe.output.qty); assert.equal(row.consumed, 1);
    assert.equal(book.metrics.issued + book.metrics.procurementIssued, 0,
      'gathering/cooking/food consumption emitted money');
    const reload = restarted(book, START + HOUR);
    assert.deepEqual(reload.itemFlows.byItem[recipe.output.id], row);
    const before = clone(player);
    assert.equal(culinary.consumeMeal(catalogs.culinaryConfig, player, recipe.output.id,
      { now: START + 1, maxHp: 100 }).ok, false);
    assert.deepEqual(player, before, 'meal cooldown rejection changed state');
    dishes.push({ id: recipe.output.id, tier: recipe.tier, heal: consumed.heal, effects: consumed.effects });
  }
  return { naturalInput: id, generated: 10000, consumed: 1000, requested,
    procured: offer.qty, emittedAtSale: afterSale, systemConsumptionDoesNotRecreateDemand: true,
    excessSupplyLowersMultiplier: true, idleDemandExpires: true, dishes };
}

function findings(report) {
  const rows = [];
  for (const scenario of report.scenarios) {
    if (scenario.completedActivityFraction < .9) rows.push({ severity: 'supply-shortage', scenario: scenario.name,
      activityFraction: scenario.completedActivityFraction,
      detail: 'Modeled ammo/healing/repair availability prevents the intended route throughput; conservation does not make the route viable.' });
    if (scenario.money.netMoneyAdded > 0) rows.push({ severity: 'positive-net-emission', scenario: scenario.name,
      marks: scenario.money.netMoneyAdded,
      perCompletedKill: round(scenario.kills ? scenario.money.netMoneyAdded / scenario.kills : 0),
      perActiveUserHour: round(scenario.money.netMoneyAdded / sum(scenario.parameters.activeUsers)),
      detail: 'Money stock grows under the explicit assumptions. This is not a measured price-inflation percentage; additional sinks or emission tuning require real telemetry.',
      proposal: 'For a constant nominal money stock in this exact scenario, additional sinks would need the reported marks per active user hour. Tune a bounded reward coefficient from issuance, actual burns, prices and available supplies; do not blindly remove profitable solo activity.' });
    const rare = scenario.gear.find(row => row.tier === 5);
    if (rare.wanted && rare.shortage / rare.wanted > .8) rows.push({ severity: 'rare-gear-shortage', scenario: scenario.name,
      requested: rare.wanted, delivered: rare.received, detail: 'Finite T5 reward stock cannot serve repeated activity demand without advanced production.' });
    const t1 = scenario.endingStock.pistol;
    if (t1?.producer > 0) rows.push({ severity: 'unsold-T1-stock', scenario: scenario.name,
      units: t1.producer, detail: 'Producer stock remains unsold; the finite procurement book does not absorb all manufactured T1 goods.' });
  }
  if (report.prices.colludingMajority.afterOneEligibleHour > report.prices.colludingMajority.base)
    rows.push({ severity: 'reference-manipulation', detail: report.prices.colludingMajority.finding,
      proposal: 'Require economically meaningful executed volume and paid fees, independent account clusters and a wider clean baseline before increasing procurement prices; retain authored limits and finite backing.' });
  const underwater = report.production.meals.filter(row => row.producerMarginAtInitialBid < 0);
  if (underwater.length) rows.push({ severity: 'food-procurement-below-opportunity-cost', recipes: underwater,
    proposal: 'Keep player auction as the primary food outlet; test recipe yield/fees against opportunity costs before increasing the system share.' });
  return rows;
}

function main() {
  const benchmark = individualBenchmark(), prices = loopAndPriceScenarios(), natural = naturalAndCulinaryContracts();
  const hours = 48, flat = n => Array(hours).fill(n);
  const scenarios = [1, 100, 1000, 10000].map(n => ({ name: `baseline-${n}`, online: flat(n),
    premiumShare: n === 1 ? 0 : .5, producerShare: .35, rareProducers: true, seed: 17 }));
  scenarios.push({ name: 'no-producers-finite-seed', online: flat(100), premiumShare: 0, producerShare: 0, rareProducers: false, seed: 17 },
    { name: 'premium-0', online: flat(1000), premiumShare: 0, producerShare: .35, rareProducers: true, seed: 17 },
    { name: 'premium-100pct', online: flat(1000), premiumShare: 1, producerShare: .35, rareProducers: true, seed: 17 },
    { name: 'producers-15pct', online: flat(1000), premiumShare: .5, producerShare: .15, rareProducers: true, seed: 17 },
    { name: 'producers-70pct', online: flat(1000), premiumShare: .5, producerShare: .7, rareProducers: true, seed: 17 },
    { name: 'T1-surplus-T5-no-specialists', online: flat(1000), premiumShare: .5, producerShare: .7, rareProducers: false, surplus: true, seed: 17 },
    { name: 'online-drop-rise', online: [...Array(12).fill(10000), ...Array(12).fill(100), ...Array(24).fill(10000)],
      premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17 });
  for (const kind of feeKinds) scenarios.push({ name: `station-${kind}`, online: flat(100),
    premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17,
    stationOwnership: { [kind]: 1 } });
  for (const [key, values] of [['bagRecoveryShare', [0, 1]], ['rewardResaleShare', [0, 1]]])
    for (const value of values) scenarios.push({ name: `${key}-${value}`, online: flat(100),
      premiumShare: .5, producerShare: .35, rareProducers: true, seed: 17, [key]: value });
  const start = performance.now();
  const results = scenarios.map(options => {
    const result = simulate(options);
    console.error(`Economic model completed: ${options.name}`);
    return result;
  });
  const report = { schema: 'roa.rewardEconomyDynamics.v2', economicModel: true, concurrentNetworkTest: false,
    reproducibility: { start: START, randomSeed: 17, hours, node: process.versions.node,
      dataSHA256: crypto.createHash('sha256').update(JSON.stringify({ raw, catalogs })).digest('hex'),
      codeSHA256: crypto.createHash('sha256').update(source).update(fs.readFileSync(__filename))
        .update(['reward-market', 'faction-market', 'crafting-plots', 'kromka-death-loot', 'loot-bags',
          'economic-item-flows', 'reward-economy-analysis', 'kromka-tiers', 'world-economy', 'culinary', 'reward-auction-bootstrap']
          .map(id => fs.readFileSync(path.join(ROOT, 'src/server', `${id}.js`))).join('\n')).digest('hex') },
    assumptions: { openingMarksPerExistingAccount: 1000,
      shockPopulation: 'The peak population already owns its opening wallets; going offline does not erase their currency.',
      activeHour: '30 kills per hunter; solo combines 15 kills with 45 weighted gathered inputs and 600 craft seconds.',
      producerHour: '90 weighted net-new gathered/scavenged inputs and 900 crafting seconds; premium gathers 1.5x at full coverage. Default productionPriority rotates the full supply/gear list; supply-cover/profit-per-work are explicit cohort policies, not production game restrictions. Profit ranking uses gross recursive effort and a10sec/weighted-input proxy; actual resource/work budgets remain separate.',
      combat: 'Actual weapon/species/tier damage with authored 75% accuracy; one medkit per attempted route is an assumption. Accepted shots wear the weapon by the production formula; a kit restores the actual skill/talent amount only when needed. Broken/missing weapon, ammo, kits or healing limits completed kills. This is not measured fight telemetry.',
      pooling: 'Perfect cash/inventory liquidity inside each hunter/producer cohort; no geographic travel, individual carry or order contention. Optimistic compared with real player logistics.',
      establishedAccounts: 'Existing characters already have their tier pistol/leather/boots, gathering tools and unlocked station/profession access. Opening goods are accounted; construction/training investment and fresh-account onboarding are outside this model.',
      premiums: 'Personal cash uses exact 1.5 rounding; base group budget/funding unchanged. Native bonusChance defines separate premium mean gear requests with fractional carry; natural trophy extras use native deterministic per-event whole quantities. Gather capacity already includes 1.5 at full premium and is applied once. Auction tax is cohort weighted; finite focus is profiled but not spent.',
      stationOwnership: 'Baseline 50% owned, 50% guest plot actions, authored default owner fee; sensitivity cases use 100% own/guest/unleased/site. These proportions are scenario inputs, not measured users. Guest fees remain in actual plot payouts; site fees remain in site stock; only unleased plot fees burn.',
      condition: 'Craft condition and repairman price execute production server formulas. Baseline repair skill normalization/talents/resident bonuses are zero. Monetary repair restores 100% before a funded market or auction sale; field kits restore only their actual amount. Armor condition remains per bag lot; individual nonweapon shared-base condition interactions are not simulated.',
      productionReturns: 'Actual rollPlotReturns per recipe action with seeded RNG; no plot returns for a site. Commodity inputs and outputs remain grouped, without individual carry constraints.',
      rewardAggregation: 'Tier-specific production funding calls; a bit-for-bit closed carry cycle may be skipped, otherwise individual rounding is expanded exactly. Receipts are omitted only from population cohorts.',
      gear: 'Separate base/premium mean drop chance with independent fractional carry; this is not event-hash variance. Actual takeLoot rolls affordable same-tier models/substitutes while stock exists; empty-stock uniform demand is aggregated without creating items. Base batch precedes bonus batch per route-hour. SKU and condition custody are grouped; individual runtime instance records are outside this cohort. All craftable weapon/armor recipes T1–T5 share real material/time/currency constraints, and production priority rotates. Fixed pistol loadouts do not claim every reward is equipped.',
      recycling: 'After replacing lost equipment, baseline 50% of spare weapons/armor is offered to funded real orders; sensitivity 0/100%. Each accepted sale repairs condition, debits player custody and returns physical stock. These gear sales issue procurement cash under existing backing; actual supply-reserve transfers are restricted to their own supply SKU. Sale totals are gross pooled receipts without PvE route/origin attribution; trophies are produced but not sold in the main populations.',
      death: 'Authored balance-profile mortality per attempted route; actual red inventory transfer and black trash/scrap/weapon wear rules, account marks protected. Baseline 50% bag recovery, sensitivities 0/100%; a victim carries its rounded mean share of pooled inventory. Unrecovered goods expire at the actual backpack TTL. Death frequency, recovery and pickup behavior are assumptions, not measured PvP.',
      scope: 'The model covers only its exercised monetary and item sources/owners/sinks. Quests, rent/construction, onboarding, private NPC wallet issuance, other services, geographic constraints, resource-node contention, tool wear and armor incoming-hit wear are outside these cohorts. Conservation is checked every hour and at restart; positive net issuance is not a measured inflation rate or a 100-player online proof.' },
    routeProfiles: routeProfiles.map(({ enemy, ...row }) => row), benchmark, prices, natural,
    production: culinaryAndCosts(), scenarios: results, milliseconds: round(performance.now() - start) };
  report.findings = findings(report);
  const destination = path.join(ROOT, '.tmp/reward-economy-dynamics');
  fs.mkdirSync(destination, { recursive: true });
  fs.writeFileSync(path.join(destination, 'report.json'), JSON.stringify(report, null, 2) + '\n');
  const lines = ['# Dynamic reward economy scenario report', '',
    'Economic cohorts using production modules and authored catalogs; not a 10000-connection load test.', '',
    '| Scenario | Completed route demand | Net new marks | T5 gear delivered/requested |',
    '| --- | ---: | ---: | ---: |',
    ...results.map(row => `| ${row.name} | ${(row.completedActivityFraction * 100).toFixed(2)}% | ${row.money.netMoneyAdded} | ${row.gear[4].received}/${row.gear[4].wanted} |`), '',
    `10000 individual settlements: ${benchmark.milliseconds} ms; ${benchmark.serializedBytes} serialized bytes; aggregation/replay/restart verified.`, '',
    '## Findings', '', ...report.findings.map(row => `- **${row.severity}** ${row.scenario || ''}: ${row.detail || row.proposal}`), '',
    '## Limits and assumptions', '', ...Object.entries(report.assumptions).map(([id, value]) => `- **${id}**: ${value}`), ''];
  fs.writeFileSync(path.join(destination, 'report.md'), lines.join('\n'));
  console.log(JSON.stringify({ report: path.join(destination, 'report.json'),
    benchmark, scenarios: results.map(row => ({ name: row.name, completed: row.completedActivityFraction,
      netMarks: row.money.netMoneyAdded, t5Shortage: row.gear[4].shortage })),
    findings: report.findings.map(row => ({ severity: row.severity, scenario: row.scenario })),
    milliseconds: report.milliseconds }));
}

if (require.main === module) {
  if (process.argv.includes('--contracts')) console.log(JSON.stringify(naturalAndCulinaryContracts()));
  else if (process.argv.includes('--prices')) console.log(JSON.stringify(loopAndPriceScenarios()));
  else main();
}
module.exports = { simulate, createModel, step, awardCohort, conservation, individualBenchmark, naturalAndCulinaryContracts,
  loadedSourceHashes: { serverCombatSnapshot: crypto.createHash('sha256').update(source).digest('hex'),
    economySemantic: crypto.createHash('sha256').update(JSON.stringify(raw)).digest('hex'),
    catalogSemantic: crypto.createHash('sha256').update(JSON.stringify(catalogs)).digest('hex') },
  craft, deliver, repairStock, runRoute, dropActorInventory, recoverAndExpireBags, recycleRewards, productionPlan, modeledUnitCost,
  addGoods, takeGoods, moveGoods, newInventory, snapshotInventory, restoreInventory, drawRewardGear,
  sellInventoryToBook, sellTrophies, receiveTrophies, buySupplies, spentCash, routeIdOf, attributionSummary: routeCash.summary,
  liveCohortBudget, settleLiveCohort, settleOwnerCohort, liveSupplySnapshot, liveMonotoneFloor, liveContext,
  previewCohortMoney, previewOwnerMoney,
  productionUnitEffort, productionProfitQuote,
  production: { outputCondition: context.outputCondition, repairmanPrice: context.serverRepairmanPrice,
    fieldRepairRestore: context.fieldRepairRestore, weaponShotWear: context.weaponShotWear, craftOutputQty: context.serverCraftOutputQty },
  catalogs, config, economy, routeProfiles, items, recipes, START, HOUR };
