'use strict';

// Read-only exercised-world production view. Quotes are neither reservations,
// paid-cost capabilities, nor a declaration of controller coverage.
const path = require('node:path');
const plots = require('../src/server/crafting-plots');
const auction = require('../src/server/faction-market');
const cityAuctions = require('../src/server/city-auctions');
const stationPlots = require('./reward-world-station-plots');
const { createProgressionAdapter } = require('./reward-world-progression');

const ROOT = path.resolve(__dirname, '..');
const valid = value => Number.isSafeInteger(value) && value >= 0;
const identity = value => typeof value === 'string' && /^[a-zA-Z0-9_-]{1,160}$/.test(value);
const enabled = world => world.options?.plotBudgetMode === 'native';
const publicCity = row => !!row && !row.privateInstance && !['clanBase', 'personalBase', 'tutorial'].includes(row.kind);

// Shared by the opt-in core operations and maker quotes. It parses no book,
// creates no state and cannot turn a malformed resident profile into fee0.
function auctionRules(world, owner) {
  const config = world.economy?.auctions;
  if (!config?.rules || !owner) throw new TypeError('Native city auction rules and owner are required');
  const raw = owner.profile?.residentBonuses?.commonTradePricePct;
  const resident = raw === undefined ? 0 : Number(raw);
  if (!Number.isFinite(resident)) throw new TypeError('Unconfirmed resident trade profile');
  return cityAuctions.rulesForSeller(config, { premium: owner.premium === true,
    residentPct: Math.max(0, Math.min(.2, resident)) });
}

function createAdapter({ runtime, stations = stationPlots } = {}) {
  if (!runtime || typeof runtime.outputQty !== 'function' || typeof runtime.harvestXp !== 'function')
    throw new TypeError('Native station budget view requires actual runtime adapters');
  const progressionByCatalog = new WeakMap();
  function citiesFor(world) {
    const rows = stations.cityIds(world.catalogs);
    if (!Array.isArray(rows) || rows.some(row => !identity(row))) throw new TypeError('Invalid native city IDs');
    return new Set(rows);
  }
  function validateOptions(world) {
    const mode = world.options?.plotBudgetMode;
    if (mode !== undefined && !['legacy', 'native'].includes(mode)) throw new TypeError('Invalid plot budget mode');
    if (!enabled(world)) return false;
    for (const [key, required] of Object.entries({ stationAccessMode: 'native-plots', budgetMode: 'native',
      progressionMode: 'native', sourceMode: 'authored' })) if (world.options[key] !== required)
      throw new TypeError(`Native station budget view requires ${key}:${required}`);
    const hub = world.options.budgetMarketHubLocationId;
    if (!identity(hub) || !citiesFor(world).has(hub) || !publicCity(stations.budgetLocation(world, hub)))
      throw new TypeError('Native station budget view requires an explicit enabled city market hub');
    return true;
  }
  function progression(world) {
    if (!progressionByCatalog.has(world.catalogs)) progressionByCatalog.set(world.catalogs,
      createProgressionAdapter({ tierConfig: world.catalogs.config, items: world.catalogs.itemCatalog.items,
        recipes: world.catalogs.recipeCatalog.recipes, harvestXp: runtime.harvestXp }));
    return progressionByCatalog.get(world.catalogs);
  }
  function view(world, input) {
    if (!validateOptions(world)) return {};
    const hub = world.options.budgetMarketHubLocationId, enabledCities = citiesFor(world), ids = new Set([hub]);
    for (const actor of world.agents.values()) for (const ref of Object.values(actor.stationRefs || {}))
      if (identity(ref?.locationId) && enabledCities.has(ref.locationId)) ids.add(ref.locationId);
    const locations = [...ids].sort().map(id => stations.budgetLocation(world, id)).filter(publicCity);
    const locationsById = new Map(locations.map(row => [row.id, row]));
    const store = world.activities?.plots;
    const byRecipe = new Map([...world.recipes.values()].map(recipe => [recipe.id, recipe]));
    const access = progression(world);
    const actorFor = actor => {
      const key = actor?.characterId || actor?.id;
      if (key) return world.agents.get(key) || null;
      // Native buildSnapshot creates this unprivileged generic T1 maker. It
      // never inherits a modeled owner's profile, premium, XP or fee waiver.
      return actor?.characterId === '' && !actor.id ? { id: '', profile: {}, professionXp: {}, premium: false } : null;
    };
    const actualPlot = (location, station, recipe) => {
      if (locationsById.get(location?.id) !== location || !publicCity(location) || !identity(station?.id)
        || station.interactive?.clanModule || !stations.matchesStation(world.catalogs, station, recipe.station)) return null;
      const objectId = station.interactive?.plotId || station.id;
      const plot = store?.plots?.[plots.plotIdFor(location.id, objectId)];
      if (!plot || plot.id !== plots.plotIdFor(location.id, objectId) || plot.locationId !== location.id
        || plot.objectId !== objectId || plot.station !== recipe.station
        || plot.bid && plot.auctionEndsAt <= world.now) return null;
      return plot;
    };
    const allowedMaker = args => {
      const actor = actorFor(args.actor), recipe = byRecipe.get(args.recipe?.id), plot = recipe && actualPlot(args.location, args.station, recipe);
      if (!actor || recipe !== args.recipe || !plot) return null;
      // costMaker currently requests every input as physical market depth.
      // Currency-input recipes need a native monetary-input production proof;
      // do not invent silver sell orders or silently omit their obligation.
      if (recipe.inputs?.silver) return null;
      if (!actor.id && (recipe.tier || 1) > 1) return null;
      let effects;
      try { effects = plots.stationEffects(plot); }
      catch { return null; }
      if (!valid(effects?.craftMaxTier) || !access.access({ professionXp: actor.professionXp || {}, recipeId: recipe.id,
        stationCraftMaxTier: effects.craftMaxTier }).allowed) return null;
      return { actor, recipe, plot };
    };
    return {
      // One actual book, mapped exactly once. Other station cities never get
      // an alias of its depth. Geographic travel/access remains model scope.
      books: [[hub, world.auction]], cities: locations.map(row => row.id), locations, plots: store,
      requiredStationTierOf:recipe=>require('../src/server/kromka-tiers').requiredStationTier(world.catalogs.config,recipe),
      stationMatches: (station, stationId, location) => {
        if (!identity(stationId) || !locationsById.has(location?.id)) return false;
        return !!actualPlot(location, station, { station: stationId });
      },
      stationEffects: plot => plot && store?.plots?.[plot.id] === plot ? plots.stationEffects(plot) : null,
      stationFee: args => {
        const candidate = allowedMaker(args);
        if (!candidate || args.now !== world.now) return null;
        const price = world.items.get(candidate.recipe.output.id)?.basePrice, qty = candidate.recipe.output.qty;
        if (!valid(price) || !valid(qty) || !qty || !valid(price * qty)) return null;
        return plots.plotCraftFee(candidate.plot, world.economy.plots, candidate.actor.id, price * qty,
          candidate.recipe.silverFee, world.now).fee;
      },
      outputQty: (recipeId, actor) => {
        const recipe = byRecipe.get(recipeId), owner = actorFor(actor);
        return recipe && owner ? runtime.outputQty(recipe, owner.profile) : null;
      },
      professionAllowed: args => !!allowedMaker(args),
      saleFeesOf: ({ qty, unitPrice, gross, actor }) => {
        const owner = actorFor(actor);
        if (!owner || !valid(qty) || !valid(unitPrice) || !valid(gross) || !valid(qty * unitPrice) || qty * unitPrice !== gross) return null;
        let rules;
        try { rules = auctionRules(world, owner); }
        catch (error) { if (!(error instanceof TypeError)) throw error; return null; }
        return { setupFee: auction.setupFeeFor(qty, unitPrice, rules), tax: Math.floor(gross * rules.taxPct) };
      }
    };
  }
  function sourceFiles(value) {
    const catalogs = value?.catalogs || value;
    return [...new Set([module.exports.candidateSourceFile || __filename, ...stations.sourceFiles(catalogs),
      ...['tools/reward-world-runtime.js', 'tools/reward-world-progression.js', 'src/server/faction-market.js',
        'src/server/city-auctions.js', 'src/server/crafting-plots.js', 'src/server/kromka-tiers.js',
        'data/kromka/economy.json', 'data/kromka/tiers.json', 'data/kromka/items.json',
        'data/kromka/field-recipes.json', 'data/kromka/culinary.json'].map(file => path.join(ROOT, file))])].sort();
  }
  return { validateOptions, view, sourceFiles, auctionRules };
}

module.exports = { createAdapter, auctionRules, candidateSourceFile: null };
