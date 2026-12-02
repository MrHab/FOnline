'use strict';

// Read-only view of current authoritative world stores. It never normalizes a
// market, creates a plot, repairs an item or rewrites a cached reference price.
const production = require('./reward-budget-production');
const { activityCostEvidence } = require('./reward-budget-control');
const valid = n => Number.isSafeInteger(n) && n >= 0;
const id = n => typeof n === 'string' && n.length > 0 && n.length <= 160;
const entries = value => value instanceof Map ? [...value] : Array.isArray(value) ? value : Object.entries(value || {});
const citySet = value => value instanceof Set ? value : new Set((Array.isArray(value) ? value : Object.keys(value || {}))
  .map(row => typeof row === 'string' ? row : row?.id).filter(id));
const add = (a, b) => { const n = BigInt(a) + BigInt(b); if (n > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Reward view quantity exceeds safe range'); return Number(n); };
const multiply = (a, b) => { const n = BigInt(a) * BigInt(b); if (n > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Reward view quantity exceeds safe range'); return Number(n); };
function demanded(proof) {
  const rows = activityCostEvidence(proof).externalDemand;
  if (rows.length > production.MAX_RESOURCES) throw new Error('Reward view resources exceed bound');
  if (rows.some(row => !id(row.id))) throw new TypeError('Invalid authoritative reward use quantity');
  return rows;
}
function ownedRows(actors, needs, block) {
  const result = [];
  for (const actor of actors) {
    const inventory = Array.isArray(actor.inventory) ? actor.inventory : [];
    for (const row of inventory) if (needs.has(row?.id) && valid(row.qty) && (row.condition ?? 100) === 100)
      result.push({ id: row.id, qty: row.qty, condition: 100 });
    // There is one magazine ledger. Public weaponInventoryRuntime and .reserve
    // fields are display mirrors and are deliberately never added again.
    const raw = new Set(inventory.filter(row => valid(row?.qty) && row.qty > 0).map(row => row.id));
    for (const key of Object.values(actor.equipmentRuntime || actor.equipment || {})) if (id(key)) raw.add(key);
    const loaded = Array.isArray(actor.rewardBudgetLoaded) ? actor.rewardBudgetLoaded
      : Object.entries(actor.serverCombat?.weapons || {}).filter(([runtimeId]) => raw.has(runtimeId))
        .map(([runtimeId, row]) => ({ runtimeId, id: row.ammoType, qty: row.loaded }));
    const seen = new Map();
    for (const row of loaded) if (id(row?.runtimeId) && needs.has(row.id) && valid(row.qty)) {
      const previous = seen.get(row.runtimeId);
      if (previous && (previous.id !== row.id || previous.qty !== row.qty)) {
        block(previous.id, 'loaded-ammo-ambiguous'); block(row.id, 'loaded-ammo-ambiguous');
      } else if (!previous) seen.set(row.runtimeId, row);
    }
    for (const row of seen.values()) result.push({ id: row.id, qty: row.qty, condition: 100 });
  }
  return result;
}
function currentOrders(books, allowedCities, neededIds, participantIds, now, ttl, block) {
  const rows = new Map();
  for (const [cityId, book] of entries(books)) {
    if (!allowedCities.has(cityId)) continue;
    for (const order of Object.values(book?.orders || {})) {
      const sku = order?.itemId;
      if (!neededIds.has(sku) || order.side !== 'sell' || participantIds.has(order.ownerCharacterId)
        || !id(order.id) || !id(order.ownerCharacterId) || !valid(order.qty) || !order.qty
        || !valid(order.price) || !order.price || !valid(order.createdAt) || order.createdAt > now
        || !valid(order.expiresAt) || order.expiresAt <= now || (order.condition ?? 100) !== 100) continue;
      const records = Array.isArray(order.records) ? order.records : [];
      if (records.length && (records.length !== order.qty || records.some(row => row.condition !== 100))) continue;
      const sourceRevision = Math.max(valid(book.revision) ? book.revision : valid(book.counter) ? book.counter : 0,
        valid(order.updatedAt) ? order.updatedAt : order.createdAt);
      if (sourceRevision > now) continue;
      const row = { id: sku, qty: order.qty, unitAsk: order.price, kind: 'auction',
        sourceId: `city:${cityId}:order:${order.id}`, sourceRevision, quoteAt: now,
        quoteExpiresAt: Math.min(order.expiresAt, now + ttl), condition: 100, executable: true };
      if (!id(row.sourceId)) { block(sku, 'quote-source-id-unconfirmed'); continue; }
      const list = rows.get(sku) || []; list.push(row); rows.set(sku, list);
    }
  }
  const result = [];
  for (const [sku, list] of [...rows].sort(([a], [b]) => a.localeCompare(b))) {
    const distinct = new Map();
    for (const row of list) {
      const previous = distinct.get(row.sourceId);
      if (previous && JSON.stringify(previous) !== JSON.stringify(row)) block(sku, 'quote-source-conflict');
      else distinct.set(row.sourceId, row);
    }
    const candidates = [...distinct.values()].sort((a, b) => a.unitAsk - b.unitAsk || a.sourceId.localeCompare(b.sourceId));
    // The bounded cheapest prefix is usable evidence when it covers the whole
    // requested quantity. More expensive orders outside that prefix cannot
    // invalidate it. quoteSupplies still rejects insufficient retained depth;
    // it never assumes supply from the omitted orders.
    result.push(...candidates.slice(0, Math.min(32, 4096 - result.length)));
  }
  return result.slice(0, 4096);
}
function locationRows(locations, allowedCities) {
  const rows = locations instanceof Map ? [...locations.values()] : Array.isArray(locations)
    ? locations : Object.values(locations || {});
  return rows.filter(loc => allowedCities.has(loc?.id)).sort((a, b) => a.id.localeCompare(b.id));
}
function executable(row, now, ttl) {
  return row?.executable === true && id(row.sourceId) && ['auction', 'caravan'].includes(row.kind)
    && valid(row.sourceRevision) && valid(row.quoteAt) && row.quoteAt <= now && now - row.quoteAt <= ttl
    && valid(row.quoteExpiresAt) && row.quoteExpiresAt > now && valid(row.qty) && row.qty > 0
    && valid(row.unitAsk) && row.unitAsk > 0 && (row.condition ?? 100) === 100;
}
function marginalAsk(rows, sku, needed) {
  let remaining = needed, ask = 0;
  const distinct = new Map(rows.filter(row => row.id === sku).map(row => [row.sourceId, row]));
  for (const row of [...distinct.values()].sort((a, b) => a.unitAsk - b.unitAsk || a.sourceId.localeCompare(b.sourceId))) {
    if (!ask) ask = row.unitAsk;
    if (remaining) { remaining -= Math.min(remaining, row.qty); ask = row.unitAsk; }
  }
  return remaining ? 0 : ask;
}
function buildSnapshot({ context, proof, participants = [], book, config = {}, now,
  books = [], cities = [], locations = [], plots, recipes = [], unresolvedItems = [],
  actorOf, stationMatches, stationFee, stationEffects, requiredStationTierOf, outputQty, professionAllowed, saleFeesOf, caravanOffers = [], scopedIncomeCredits }) {
  if (!valid(now)) throw new TypeError('Invalid authoritative reward view time');
  const demand = demanded(proof), needIds = new Set(demand.map(row => row.id)), blocked = new Map();
  const block = (id, reason) => { if (!blocked.has(id)) blocked.set(id, reason); };
  for (const row of unresolvedItems) {
    const sku = typeof row === 'string' ? row : row?.id;
    if (id(sku)) block(sku, typeof row === 'string' ? 'source-unconfirmed' : row.reason || 'source-unconfirmed');
  }
  const actors = [], actorIds = new Set(), participantIds = new Set();
  for (const p of participants) {
    participantIds.add(p.id); if (p.ownerKey) participantIds.add(p.ownerKey);
    const actor = typeof actorOf === 'function' ? actorOf(p.id) : null;
    if (!actor) {
      const cost = proof?.current?.find(row => row.ownerKey === (p.ownerKey || p.id));
      for (const sku of Object.keys(cost?.resources || {})) block(sku, 'participant-state-unconfirmed');
      continue;
    }
    const key = actor.characterId || p.ownerKey || p.id;
    participantIds.add(key);
    if (!actorIds.has(key)) { actorIds.add(key); actors.push(actor); }
  }
  const owned = ownedRows(actors, needIds, block), allowedCities = citySet(cities);
  const recipesByOutput = new Map(), recipeRows = recipes instanceof Map ? [...recipes.values()]
    : Array.isArray(recipes) ? recipes : Object.values(recipes || {});
  const candidateIds = new Set(needIds);
  for (const recipe of recipeRows) if (needIds.has(recipe?.output?.id)) {
    const list = recipesByOutput.get(recipe.output.id) || []; list.push(recipe); recipesByOutput.set(recipe.output.id, list);
    for (const sku of Object.keys(recipe.inputs || {})) candidateIds.add(sku);
  }
  const ttl = valid(config.maxQuoteAgeMs) && config.maxQuoteAgeMs > 0 ? Math.min(3600000, config.maxQuoteAgeMs) : 120000;
  const market = currentOrders(books, allowedCities, candidateIds, participantIds, now, ttl, block);
  // Caravan rows are already actual root quotes on its staged book. The view
  // never calls referencePrice/supplyOffers, both of which can update an EMA.
  if (!Array.isArray(caravanOffers)) throw new TypeError('Caravan supply evidence must be prepared readonly rows');
  const prepared = caravanOffers.filter(row => candidateIds.has(row?.id) && executable(row, now, ttl));
  const groupedOffers = new Map();
  for (const row of market.concat(prepared)) {
    const list = groupedOffers.get(row.id) || []; list.push(row); groupedOffers.set(row.id, list);
  }
  const allOffers = [];
  for (const [sku, rows] of [...groupedOffers].sort(([a], [b]) => a.localeCompare(b))) {
    if (allOffers.length + rows.length > 4096) { block(sku, 'quote-total-truncated'); continue; }
    allOffers.push(...rows);
  }
  const finished = allOffers.filter(row => needIds.has(row.id));
  const makers = [], places = locationRows(locations, allowedCities);
  const genericActor = Object.freeze({ characterId: '', professionXp: Object.freeze({}), skillRanks: Object.freeze({}), talentRanks: Object.freeze({}) });
  for (const { id: sku, qty } of demand) {
    const list = recipesByOutput.get(sku) || [];
    if (list.length !== 1) { block(sku, list.length ? 'maker-recipe-ambiguous' : 'maker-recipe-unsupported'); continue; }
    const recipe = list[0]; let best = null;
    const ownedQty = owned.filter(row => row.id === sku).reduce((n, row) => add(n, row.qty), 0);
    const unitPrice = marginalAsk(finished, sku, Math.max(0, qty - ownedQty));
    if (!unitPrice) continue;
    if ([stationMatches, stationFee, outputQty, professionAllowed, saleFeesOf].some(fn => typeof fn !== 'function')) {
      block(sku, 'maker-adapter-unconfirmed'); continue;
    }
    const owners = actors.concat(Number(recipe.tier || 0) <= 1 ? [genericActor] : []);
    for (const location of places) for (const station of location.objects || []) {
      if (!id(station?.id) || !stationMatches(station, recipe.station, location)) continue;
      const plotId = station.interactive?.plotId || station.id;
      const rawPlot = plots?.plots?.[`${location.id}__${plotId}`] || plots?.[`${location.id}__${plotId}`];
      let effects;
      try { effects = typeof stationEffects === 'function' ? stationEffects(rawPlot || { station: recipe.station }) : null; }
      catch { continue; }
      const buildingTier = rawPlot?.buildingTierVersion === 1 ? rawPlot.buildingTier : 5;
      // Production requires the actual plot's tier. Missing adapters cannot
      // certify an upper-tier recipe; older T1 fixtures remain conservative.
      const craftMaxTier = effects?.craftMaxTier ?? 1;
      const required=typeof requiredStationTierOf==='function'?requiredStationTierOf(recipe):Number(recipe.tier||1);
      if (!valid(craftMaxTier) || !valid(required) || required<1 || required>5 || required>craftMaxTier) continue;
      for (const actor of owners) {
        const args = { actor, recipe, station, location, plots, now };
        if (professionAllowed(args) !== true) continue;
        const fee = stationFee(args), produced = outputQty(recipe.id, actor);
        if (!valid(fee) || !valid(produced) || !produced) continue;
        const revision = Math.max(valid(rawPlot?.leaseStartsAt) ? rawPlot.leaseStartsAt : 0,
          valid(rawPlot?.leaseEndsAt) ? rawPlot.leaseEndsAt : 0, valid(rawPlot?.buildingTierUpdatedAt) ? rawPlot.buildingTierUpdatedAt : 0,
          valid(location.revision) ? location.revision : 0);
        const candidate = { id: sku, recipe, outputQty: produced,
          stationQuote: { sourceId: `station:${location.id}:${station.id}:t${buildingTier}:m${craftMaxTier}`, sourceRevision: revision,
            quoteAt: now, quoteExpiresAt: now + ttl, accessible: true, fee,
            plotId, buildingTier, craftMaxTier },
          saleFeesOf: row => saleFeesOf({ ...row, actor, cityId: location.id, now }) };
        const cost = production.makerCostFor({ maker: candidate, qty, unitPrice, inputOffers: allOffers, now, maxQuoteAgeMs: ttl });
        // Ineligible expensive candidates cannot hide a confirmed cheaper real
        // station/owner. Final quoteSupplies verifies at actual marginal ask.
        if (cost.ok && (!best || cost.unitCostMicros < best.cost || (cost.unitCostMicros === best.cost
          && candidate.stationQuote.sourceId < best.maker.stationQuote.sourceId))) best = { cost: cost.unitCostMicros, maker: candidate };
      }
    }
    if (best) makers.push(best.maker); else block(sku, 'maker-production-unconfirmed');
  }
  const finishedSources = new Set(finished.map(row => row.sourceId));
  const result = production.quoteSupplies({ demand, owned, offers: finished,
    inputOffers: allOffers.filter(row => !finishedSources.has(row.sourceId)), makers,
    unresolvedItems: [...blocked].map(([id, reason]) => ({ id, reason })), now, maxQuoteAgeMs: ttl });
  const profileHash = config.profileHash || '';
  const validContext = context?.ok === true && context.routeKey === proof?.routeKey && context.profileKey === proof?.profileKey
    && /^[a-f0-9]{64}$/.test(profileHash);
  return { proof: validContext ? proof : { ...proof, complete: false,
    reasons: [...new Set([...(proof?.reasons || []), 'production-context-unconfirmed'])] }, profileHash,
    supplies: result.supplies, unresolvedItems: result.unresolvedItems, allocations: result.allocations,
    stationProofs: makers.map(maker => ({ recipeId: maker.recipe.id, ...maker.stationQuote })),
    incomeAttributionComplete: false, scopedIncomeCredits: validContext ? scopedIncomeCredits : undefined };
}
module.exports = { buildSnapshot };
