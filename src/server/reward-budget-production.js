'use strict';

// Authoritative evidence adapters only: no wallet, book, inventory, price EMA
// or recipe mutation. A quote is not a reservation and never moves money.
const crypto = require('node:crypto');
const MICRO = 1000000, MAX_RESOURCES = 64, MAX_QUOTES = 4096;
const whole = (value, label = 'quantity') => {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid reward production ${label}`);
  return value;
};
const checked = value => {
  if (value < 0n || value > BigInt(Number.MAX_SAFE_INTEGER)) throw new RangeError('Reward production exceeds safe integer range');
  return Number(value);
};
const add = (a, b) => checked(BigInt(whole(a)) + BigInt(whole(b)));
const mul = (a, b) => checked(BigInt(whole(a)) * BigInt(whole(b)));
const ceil = (a, b) => checked((BigInt(whole(a)) + BigInt(whole(b)) - 1n) / BigInt(b));
const ratioCeil = (a, multiplier, divisor) => checked((BigInt(whole(a)) * BigInt(whole(multiplier))
  + BigInt(whole(divisor)) - 1n) / BigInt(divisor));
const ratioFloor = (a, multiplier, divisor) => checked(BigInt(whole(a)) * BigInt(whole(multiplier)) / BigInt(whole(divisor)));
const identifier = value => typeof value === 'string' && value.length > 0 && value.length <= 160
  && !/[\u0000-\u001f\u007f]/u.test(value);
const valid = value => Number.isSafeInteger(value) && value >= 0;
const known = (rows, key) => rows instanceof Set ? rows.has(key) : Array.isArray(rows)
  ? rows.includes(key) : !!rows && Object.hasOwn(rows, key);

function buildCombatProfile({ items, version = 'combat-v1' }) {
  if (!Array.isArray(items) || !identifier(version)) throw new TypeError('Invalid authored combat catalog');
  const selected = items.filter(item => item && (['ammo', 'aid'].includes(item.category)
    || item.materialKind === 'cooked' || ['repairKit', 'weaponParts', 'food'].includes(item.id)));
  if (selected.some(row => !identifier(row.id))) throw new TypeError('Invalid authored combat resource');
  const resources = [...new Set(selected.map(row => row.id))].sort();
  if (resources.length > MAX_RESOURCES) throw new Error('Authored combat profile resources exceed bound');
  return { profileKey: 'combat-v1', profile: { version, resources, minimumQtyMicros: {}, allowNoUse: false },
    unresolvedItems: [] };
}

function routeContext({ family, species, questId, tier, mode, knownFamilies, knownSpecies, knownQuestIds,
  modes = ['peaceful', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack', 'pvpEvent'] }) {
  if (!identifier(family) || !known(knownFamilies, family)) return { ok: false, reason: 'activity-family-unregistered' };
  if (!Number.isInteger(tier) || tier < 1 || tier > 5 || !known(modes, mode)) return { ok: false, reason: 'activity-grid-unregistered' };
  if (species !== undefined && (!identifier(species) || !known(knownSpecies, species)))
    return { ok: false, reason: 'activity-species-unregistered' };
  if (['quest', 'worldTask'].includes(family) && (!identifier(questId) || !known(knownQuestIds, questId)))
    return { ok: false, reason: 'activity-quest-unregistered' };
  if (questId !== undefined && (!identifier(questId) || !known(knownQuestIds, questId)))
    return { ok: false, reason: 'activity-quest-unregistered' };
  // JSON tuples preserve source identity and cannot collide by concatenation.
  const familyKey = `${family}:${crypto.createHash('sha256').update(JSON.stringify([species || '', questId || ''])).digest('hex')}`;
  if (familyKey.length > 110) return { ok: false, reason: 'activity-family-unregistered' };
  return { ok: true, familyKey, routeKey: JSON.stringify([familyKey, tier, mode]),
    tier, mode, profileKey: 'combat-v1' };
}

function validQuote(row, now, maxQuoteAgeMs) {
  return !!row && identifier(row.sourceId) && valid(row.sourceRevision) && valid(row.quoteAt)
    && row.quoteAt <= now && now - row.quoteAt <= maxQuoteAgeMs && valid(row.quoteExpiresAt) && row.quoteExpiresAt > now;
}
function poolOf(rows, now, maxQuoteAgeMs) {
  if (!Array.isArray(rows) || rows.length > MAX_QUOTES) throw new Error('Reward quote pool exceeds bound');
  const sources = new Map(), conflicts = new Set();
  for (const row of rows) {
    if (!identifier(row?.id) || !validQuote(row, now, maxQuoteAgeMs) || row.executable !== true
      || !['auction', 'caravan'].includes(row.kind) || !valid(row.qty) || !row.qty
      || !valid(row.unitAsk) || !row.unitAsk || (row.condition !== undefined && row.condition !== 100)) continue;
    const key = row.sourceId, previous = sources.get(key);
    const fresh = { id: row.id, qty: row.qty, unitAsk: row.unitAsk, kind: row.kind,
      sourceId: row.sourceId, sourceRevision: row.sourceRevision, quoteAt: row.quoteAt,
      quoteExpiresAt: row.quoteExpiresAt };
    if (previous && JSON.stringify(previous) !== JSON.stringify(fresh)) {
      conflicts.add(previous.id); conflicts.add(row.id); sources.delete(key);
    } else if (!previous && !conflicts.has(row.id)) sources.set(key, fresh);
  }
  const pool = [...sources.values()].filter(row => !conflicts.has(row.id));
  pool.sort((a, b) => a.unitAsk - b.unitAsk || a.sourceId.localeCompare(b.sourceId));
  return { pool, conflicts };
}
const clonePool = pool => pool.map(row => ({ ...row }));
function take(pool, id, qty) {
  let left = whole(qty), total = 0; const rows = [];
  for (const row of pool) if (left && row.id === id && row.qty) {
    const n = Math.min(left, row.qty); row.qty -= n; left -= n;
    total = add(total, mul(n, row.unitAsk)); rows.push({ ...row, qty: n });
  }
  return { ok: left === 0, total, rows };
}
function costMaker({ maker, qty, unitPrice, pool, now, maxQuoteAgeMs }) {
  if (!maker || !maker.recipe || maker.id !== maker.recipe.output?.id || !identifier(maker.recipe.id)
    || !valid(maker.outputQty) || !maker.outputQty || !validQuote(maker.stationQuote, now, maxQuoteAgeMs)
    || maker.stationQuote.accessible !== true || !valid(maker.stationQuote.fee))
    return { ok: false, reason: 'maker-station-unconfirmed' };
  const inputs = Object.entries(maker.recipe.inputs || {});
  if (!inputs.length || inputs.length > MAX_RESOURCES || inputs.some(([id, n]) => !identifier(id) || !valid(n) || !n))
    return { ok: false, reason: 'maker-input-unconfirmed' };
  const batches = ceil(qty, maker.outputQty), produced = mul(batches, maker.outputQty);
  const next = clonePool(pool), inputAllocations = []; let inputCost = 0;
  for (const [id, n] of inputs.sort(([a], [b]) => a.localeCompare(b))) {
    const taken = take(next, id, mul(n, batches));
    if (!taken.ok) return { ok: false, reason: 'maker-input-unavailable', inputId: id };
    inputCost = add(inputCost, taken.total); inputAllocations.push(...taken.rows);
  }
  const gross = mul(produced, unitPrice);
  const fees = typeof maker.saleFeesOf === 'function' ? maker.saleFeesOf({ id: maker.id, qty: produced, unitPrice, gross }) : null;
  if (!fees || !valid(fees.setupFee) || !valid(fees.tax) || add(fees.setupFee, fees.tax) > gross)
    return { ok: false, reason: 'maker-sale-fees-unconfirmed' };
  const totalCost = add(inputCost, mul(batches, maker.stationQuote.fee)), net = gross - fees.setupFee - fees.tax;
  const unitCostMicros = ratioCeil(totalCost, MICRO, produced), netPriceMicros = ratioFloor(net, MICRO, produced);
  if (netPriceMicros < unitCostMicros) return { ok: false, reason: 'maker-unprofitable', unitCostMicros, netPriceMicros };
  return { ok: true, batches, produced, totalCost, inputCost, unitCostMicros, netPriceMicros,
    inputAllocations, pool: next };
}

function makerCostFor({ maker, qty = 1, unitPrice, inputOffers, now, maxQuoteAgeMs = 120000 }) {
  whole(now, 'time'); whole(qty); whole(unitPrice); whole(maxQuoteAgeMs);
  if (!qty || !unitPrice) return { ok: false, reason: 'maker-demand-unconfirmed' };
  const { pool, conflicts } = poolOf(inputOffers || [], now, maxQuoteAgeMs);
  if (Object.keys(maker?.recipe?.inputs || {}).some(id => conflicts.has(id)))
    return { ok: false, reason: 'maker-input-source-conflict' };
  const result = costMaker({ maker, qty, unitPrice, pool, now, maxQuoteAgeMs });
  if (result.ok) delete result.pool;
  return result;
}

function quoteSupplies({ demand, owned = [], offers = [], inputOffers = [], makers = [],
  unresolvedItems = [], now, maxQuoteAgeMs = 120000 }) {
  whole(now, 'time'); whole(maxQuoteAgeMs);
  if (!Array.isArray(demand) || demand.length > MAX_RESOURCES || owned.length > 4096 || makers.length > MAX_RESOURCES)
    throw new Error('Reward supply evidence exceeds bound');
  const needs = new Map(), own = new Map(), blocked = new Map(), supplies = [], allocations = [];
  for (const row of demand) {
    if (!identifier(row.id)) throw new TypeError('Invalid demanded resource');
    needs.set(row.id, add(needs.get(row.id) || 0, whole(row.qty)));
  }
  for (const row of owned) if (identifier(row?.id) && valid(row.qty) && row.condition === 100)
    own.set(row.id, add(own.get(row.id) || 0, row.qty));
  for (const row of unresolvedItems) {
    const id = typeof row === 'string' ? row : row?.id;
    if (identifier(id)) blocked.set(id, typeof row === 'string' ? 'source-unconfirmed' : row.reason || 'source-unconfirmed');
  }
  const market = poolOf([...offers, ...inputOffers], now, maxQuoteAgeMs);
  for (const id of market.conflicts) blocked.set(id, 'quote-source-conflict');
  let pool = market.pool;
  const visible = new Set(offers.filter(row => validQuote(row, now, maxQuoteAgeMs)).map(row => row.sourceId));
  const makerById = new Map();
  for (const maker of makers) {
    if (makerById.has(maker.id)) blocked.set(maker.id, 'maker-ambiguous');
    else makerById.set(maker.id, maker);
  }
  for (const [id, qty] of [...needs].sort(([a], [b]) => a.localeCompare(b))) {
    if (!qty) continue;
    if (blocked.has(id)) continue;
    const maker = makerById.get(id);
    if (Object.keys(maker?.recipe?.inputs || {}).some(input => blocked.has(input))) {
      blocked.set(id, 'maker-input-source-unconfirmed'); continue;
    }
    const eligible = pool.filter(row => row.id === id && visible.has(row.sourceId) && row.qty);
    const ownedQty = own.get(id) || 0, needed = Math.max(0, qty - ownedQty);
    let left = needed, unitAsk = 0;
    for (const row of eligible) {
      if (!unitAsk) unitAsk = row.unitAsk;
      if (left) { const n = Math.min(left, row.qty); left -= n; unitAsk = row.unitAsk; }
    }
    if (left) { blocked.set(id, 'supply-unavailable'); continue; }
    if (!unitAsk) { blocked.set(id, 'supply-quote-unconfirmed'); continue; }
    const usable = eligible.filter(row => row.unitAsk <= unitAsk), offerQty = usable.reduce((n, row) => add(n, row.qty), 0);
    // Reserve the actually needed finished offer quantity in this local proof.
    // The same market order cannot simultaneously be another recipe's input.
    const candidate = clonePool(pool), visibleSources = new Set(eligible.map(row => row.sourceId));
    const finished = take(candidate.filter(row => visibleSources.has(row.sourceId)), id, needed);
    const cost = costMaker({ maker, qty, unitPrice: unitAsk, pool: candidate, now, maxQuoteAgeMs });
    if (!cost.ok) { blocked.set(id, cost.reason); continue; }
    pool = cost.pool;
    const proofRows = [...usable, ...cost.inputAllocations, maker.stationQuote];
    const fingerprint = crypto.createHash('sha256').update(JSON.stringify([maker.recipe.id, maker.outputQty,
      maker.stationQuote.fee, cost.batches, cost.totalCost, cost.netPriceMicros,
      proofRows.map(row => [row.sourceId, row.sourceRevision, row.quoteAt, row.quoteExpiresAt, row.qty, row.unitAsk])])).digest('hex');
    supplies.push({ id, ownedQty, offerQty, unitAsk,
      makerUnitCostMicros: cost.unitCostMicros, makerNetPriceMicros: cost.netPriceMicros,
      sourceId: `verified:${fingerprint}`, sourceRevision: 0,
      quoteAt: Math.min(...proofRows.map(row => row.quoteAt)), quoteExpiresAt: Math.min(...proofRows.map(row => row.quoteExpiresAt)) });
    allocations.push({ id, demandQty: qty, finishedOffers: finished.rows,
      makerBatches: cost.batches, makerProduced: cost.produced, inputs: cost.inputAllocations,
      makerTotalCost: cost.totalCost });
  }
  return { supplies, unresolvedItems: [...needs.keys()].filter(id => blocked.has(id)).map(id => ({ id, reason: blocked.get(id) })), allocations };
}

function monotoneMinimumBudget({ familyKey, tier, mode, grid }) {
  if (!identifier(familyKey) || !Number.isInteger(tier) || tier < 1 || tier > 5 || !Array.isArray(grid) || grid.length > 512)
    throw new TypeError('Invalid authored reward lattice');
  const current = grid.filter(row => row.familyKey === familyKey && row.tier === tier && row.mode === mode);
  if (current.length !== 1) return { ok: false, reason: 'activity-lattice-unregistered' };
  const target = current[0];
  const validRow = row => Number.isInteger(row.tier) && row.tier >= 1 && row.tier <= 5
    && valid(row.authoredBudget) && Number.isFinite(row.tierMultiplier) && row.tierMultiplier > 0
    && Number.isFinite(row.dangerMultiplier) && row.dangerMultiplier > 0;
  const rows = grid.filter(row => row.familyKey === familyKey);
  if (!rows.every(validRow)) return { ok: false, reason: 'activity-lattice-invalid' };
  // Product order, with multiplier ties deliberately incomparable. A stricter
  // tier/danger row can never pay below ANY possible lower authored payout.
  const lower = rows.filter(row => row.tierMultiplier <= target.tierMultiplier && row.dangerMultiplier <= target.dangerMultiplier
    && row.tierMultiplier * row.dangerMultiplier < target.tierMultiplier * target.dangerMultiplier);
  const floor = Math.max(0, ...lower.map(row => row.authoredBudget));
  if (floor > target.authoredBudget) return { ok: false, reason: 'activity-lattice-inverted' };
  return { ok: true, moneyBudget: floor, authoredBudget: target.authoredBudget,
    lowerRows: lower.length, familyKey, tier, mode };
}

module.exports = { MAX_RESOURCES, buildCombatProfile, routeContext, makerCostFor, quoteSupplies, monotoneMinimumBudget };
