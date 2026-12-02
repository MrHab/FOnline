'use strict';

// One authoritative procurement book for PvE rewards and caravan supplies.
// All mutators are synchronous. Callers commit the book and player together.
const VERSION = 3;
const itemFlows = require('./economic-item-flows');
const economyObservation = require('./economy-observation');
const reservationBook = require('./procurement-reservations');
const premiumRewards = require('./premium-rewards');
const HOUR = 3600000;
const clone = value => JSON.parse(JSON.stringify(value));
const number = (value, fallback = 0, min = 0, max = 1e12) =>
  Number.isFinite(Number(value)) ? Math.min(max, Math.max(min, Number(value))) : fallback;
const whole = value => Math.floor(number(value));
const moneyWhole = value => Math.floor(number(value, 0, 0, Number.MAX_SAFE_INTEGER));
const clean = value => String(value || '').replace(/[^a-zA-Z0-9_-]/g, '').slice(0, 128);
const modes = ['peaceful', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack', 'pvpEvent'];
const modeMap = (input, fallback) => Object.fromEntries(modes.map((mode, i) =>
  [mode, number(input?.[mode], fallback[i], .01, 20)]));

function normalizeConfig(input = {}) {
  const tierMoney = [1, 1.8, 3.2, 5.8, 10.5].map((v, i) => number(input.tierMoney?.[i], v, .1, 100));
  const gearTierMoney = tierMoney.map((v, i) => number(
    Array.isArray(input.gearTierMoney) ? input.gearTierMoney[i] : undefined, v, .1, 100));
  const treasuryShare = number(input.treasuryShare, .2, 0, 1);
  const treasuryShareByTier = Array.from({ length: 5 }, (_, i) => number(
    Array.isArray(input.treasuryShareByTier) ? input.treasuryShareByTier[i] : undefined, treasuryShare, 0, 1));
  const reservationInput = input.procurementReservations;
  const procurementReservations = reservationInput?.enabled === true ? Object.freeze({ enabled: true,
    ttlMinutes: number(reservationInput.ttlMinutes, 120, 1, 1440),
    maxUnitsPerSku: Math.max(1, whole(reservationInput.maxUnitsPerSku ?? 2)) }) : null;
  const dropChanceByTier = Object.freeze(Object.fromEntries(Object.entries(
    input.dropChanceByTier && typeof input.dropChanceByTier === 'object' && !Array.isArray(input.dropChanceByTier)
      ? input.dropChanceByTier : {}).filter(([tier, chance]) => /^[1-5]$/.test(tier)
        && Number.isFinite(Number(chance))).map(([tier, chance]) => [tier, number(chance, 0, 0, 1)])));
  return Object.freeze({
    service: 'blackMarket', hubLocationId: clean(input.hubLocationId || 'settlement'),
    categories: (input.categories || ['weapons', 'armor', 'tools', 'ammo', 'aid', 'materials', 'misc']).map(clean),
    minCondition: 100, startingTreasury: whole(input.startingTreasury ?? 3000),
    treasuryShare, treasuryShareByTier,
    ...(procurementReservations ? { procurementReservations } : {}),
    monetaryObservation: economyObservation.normalizeConfig(input.monetaryObservation),
    ...(input.budgetControl === undefined ? {} : { budgetControl: clone(input.budgetControl) }),
    ...(input.budgetTelemetry === undefined ? {} : { budgetTelemetry: clone(input.budgetTelemetry) }),
    reinvestSupplies: input.reinvestSupplies !== false,
    naturalProcurementShare: number(input.naturalProcurementShare, .1, 0, .25),
    priceShare: number(input.priceShare, .65, .01, 2),
    minBuyPrice: Math.max(2, whole(input.minBuyPrice ?? 2)),
    minMultiplier: number(input.minMultiplier, .5, .05, 1),
    maxMultiplier: number(input.maxMultiplier, 2.5, 1, 5),
    coverageHours: number(input.coverageHours, 2, .25, 24),
    smoothingHours: number(input.smoothingHours, 2, .25, 24),
    priceStepPerHour: number(input.priceStepPerHour, .12, .01, 1),
    rareReserve: whole(input.rareReserve ?? 2),
    maxOrderPerItem: whole(input.maxOrderPerItem ?? 50000000),
    fundingCoverageHours: number(input.fundingCoverageHours, 4, 1, 48),
    procurementShares: Object.fromEntries(Object.entries({ supply: .5, common: .35, rare: .15,
      ...(procurementReservations ? { t5: .1 } : {}) })
      .map(([group, fallback]) => [group, number(input.procurementShares?.[group], fallback, .01, 1)])),
    procurementSinks: Object.fromEntries(Object.entries(input.procurementSinks || {})
      .map(([id, row]) => [clean(id), { demandPerUnit: number(row.demandPerUnit, 1, 0, 1),
        maxPerActivity: whole(row.maxPerActivity ?? 3) }])),
    dropChance: number(input.dropChance, .3, 0, 1),
    ...(Object.keys(dropChanceByTier).length ? { dropChanceByTier } : {}),
    budgetPerXp: number(input.budgetPerXp, 2, .1, 100),
    minBudget: number(input.minBudget, 15),
    activityMarks: Object.fromEntries(Object.entries({ enemy: 24, mutant: 18, boss: 50, lair: 25, caravan: 20 })
      .map(([id, fallback]) => [id, number(input.activityMarks?.[id], fallback, 0, 10000)])),
    speciesMarks: Object.fromEntries(Object.entries(input.speciesMarks || { lantern: 0, rat: 0 })
      .map(([id, marks]) => [clean(id), number(marks, 0, 0, 10000)])),
    activityXp: Object.fromEntries(Object.entries({ lair: 25, caravan: 30 })
      .map(([id, fallback]) => [id, number(input.activityXp?.[id], fallback, 0, 10000)])),
    // Retained only for callers of the former module; broad bands don't price orders.
    bands: [{ id: 'all', maxValue: 1e12 }], npcResaleCapShare: 0,
    fatigue: { windowMinutes: 20, freeKills: 1e9, perKill: 0, minFactor: 1 },
    tierMoney, gearTierMoney,
    tierXp: [1, 2, 4, 8, 16].map((v, i) => number(input.tierXp?.[i], v, .1, 100)),
    dangerMoney: modeMap(input.dangerMoney, [1, 1.25, 1.33, 2.25, 2.6, 1]),
    dangerXp: modeMap(input.dangerXp, [1, 1.1, 1.2, 1.35, 1.5, 1]),
    caravanBuy: Object.fromEntries(Object.entries(modeMap(input.caravanBuy, [.45, .55, .65, .75, .8, .55]))
      .map(([mode, value]) => [mode, Math.min(.95, value)])),
    caravanSell: Object.fromEntries(Object.entries(modeMap(input.caravanSell, [1.1, 1.2, 1.35, 1.5, 1.65, 1.2]))
      .map(([mode, value]) => [mode, Math.max(1.01, value)])),
    bootstrap: clone(input.bootstrap || {}),
    reference: { minTrades: whole(input.reference?.minTrades ?? 10),
      minParticipants: whole(input.reference?.minParticipants ?? 4),
      minVolume: Math.max(1, whole(input.reference?.minVolume ?? 20)),
      maxParticipantShare: number(input.reference?.maxParticipantShare, .25, .05, .5),
      maxPairShare: number(input.reference?.maxPairShare, .25, .05, .5),
      hours: number(input.reference?.hours, 168, 1, 672),
      maxChangePerHour: number(input.reference?.maxChangePerHour, .05, .001, .25) }
  });
}

function dropChanceForTier(config, tier) {
  const key = Math.max(1, Math.min(5, whole(tier || 1)));
  return Object.hasOwn(config.dropChanceByTier || {}, key) ? config.dropChanceByTier[key] : config.dropChance;
}

function normalizeState(raw = {}, config = normalizeConfig(), now = Date.now()) {
  const stock = {}, orders = {};
  // Do not trim migrated stock: all old units remain owned by the book.
  for (const [key, rows] of Object.entries(raw.stock || {})) {
    if (!clean(key) || !Array.isArray(rows)) continue;
    const lots = stock[clean(key)] = [];
    for (const row of rows.filter(Boolean)) {
      const qty = whole(row.qty ?? 1);
      if (!qty) continue;
      if (row.record && qty !== 1) throw new Error('Reward market instance lot must contain exactly one item');
      appendLot(lots, { c: number(row.c ?? row.condition, 100, 1, 100), qty,
        t: moneyWhole(row.t ?? row.createdAt), ...(row.record ? { record: clone(row.record) } : {}),
        source: clean(row.source || 'legacy') });
    }
  }
  for (const [key, row] of Object.entries(raw.orders || {})) {
    if (!clean(key) || !row || typeof row !== 'object') continue;
    orders[clean(key)] = { requested: whole(row.requested), rate: number(row.rate),
      sold: whole(row.sold), unmet: whole(row.unmet), issued: whole(row.issued),
      lastProcurementSequence: moneyWhole(row.lastProcurementSequence),
      multiplier: number(row.multiplier, 1, config.minMultiplier, config.maxMultiplier),
      lastAt: Math.min(now, moneyWhole(row.lastAt || now)), sampledAt: Math.min(now, moneyWhole(row.sampledAt || now)),
      demandAt: Math.min(now, moneyWhole(row.demandAt || row.lastAt || now)),
      samples: whole(row.samples), purpose: config.procurementSinks[clean(key)] ? 'sink'
        : row.purpose === 'naturalSink' ? 'naturalSink' : row.purpose === 'supply' ? 'supply' : 'reward' };
  }
  return { version: VERSION, revision: whole(raw.revision),
    procurementSequence: Object.values(orders).reduce((last, row) => Math.max(last, row.lastProcurementSequence),
      moneyWhole(raw.procurementSequence)),
    fundingRemainder: number(raw.fundingRemainder, 0, 0, .999999999999),
    treasury: moneyWhole(raw.treasury ?? config.startingTreasury), stock, orders,
    supplyReserve: Object.fromEntries(Object.entries(raw.supplyReserve || {})
      .filter(([id]) => clean(id)).map(([id, amount]) => [clean(id), moneyWhole(amount)])),
    bootstrap: clone(raw.bootstrap || {}), receipts: clone(raw.receipts || {}),
    ...(raw.budgetControl === undefined ? {} : { budgetControl: clone(raw.budgetControl) }),
    ...(raw.budgetTelemetry === undefined ? {} : { budgetTelemetry: clone(raw.budgetTelemetry) }),
    ...(raw.itemFlowBlockers === undefined ? {} : { itemFlowBlockers: clone(raw.itemFlowBlockers) }),
    ...(raw.procurementRefusals === undefined ? {} : { procurementRefusals: Object.fromEntries(
      Object.entries(raw.procurementRefusals || {}).filter(([id]) => clean(id) === id).map(([id, row]) => [id,
        { counts: Object.fromEntries(Object.entries(row?.counts || {}).filter(([reason]) => refusalReasons.has(reason))
          .map(([reason, count]) => [reason, moneyWhole(count)])),
        lastReason: refusalReasons.has(row?.lastReason) ? row.lastReason : 'order-unfunded',
        lastAt: moneyWhole(row?.lastAt) }])) }),
    itemFlows: itemFlows.normalize(raw.itemFlows || { byItem: Object.fromEntries(Object.entries(stock)
      .map(([id, rows]) => [id, { opening: rows.reduce((sum, row) => sum + row.qty, 0) }])) }, now),
    receiptOrder: (raw.receiptOrder || []).map(clean).filter(Boolean).slice(-100000),
    metrics: { issued: moneyWhole(raw.metrics?.issued), funded: moneyWhole(raw.metrics?.funded),
      paid: moneyWhole(raw.metrics?.paid), premium: moneyWhole(raw.metrics?.premium),
      procurementIssued: moneyWhole(raw.metrics?.procurementIssued
        ?? Math.max(0, moneyWhole(raw.metrics?.paid) - moneyWhole(raw.metrics?.procurementTransferred))),
      procurementTransferred: moneyWhole(raw.metrics?.procurementTransferred),
      supplyReceived: moneyWhole(raw.metrics?.supplyReceived), supplyReserved: moneyWhole(raw.metrics?.supplyReserved),
      pendingIssued: moneyWhole(raw.metrics?.pendingIssued), pendingPremium: moneyWhole(raw.metrics?.pendingPremium),
      burned: moneyWhole(raw.metrics?.burned), retiredFunding: moneyWhole(raw.metrics?.retiredFunding),
      consumed: whole(raw.metrics?.consumed), consumedByItem: clone(raw.metrics?.consumedByItem || {}),
      activities: whole(raw.metrics?.activities), missing: whole(raw.metrics?.missing),
      hours: clone(raw.metrics?.hours || {}) },
    ...(raw.procurementReservations === undefined ? {} : { procurementReservations:
      reservationBook.normalize(raw.procurementReservations, moneyWhole(raw.treasury ?? config.startingTreasury)) }),
    reference: Object.fromEntries(Object.entries(raw.reference || {}).flatMap(([key, row]) => {
      const id = clean(key), value = Number(row?.value), at = Number(row?.at);
      return id && Number.isFinite(value) && value >= 1 && value <= Number.MAX_SAFE_INTEGER
        && Number.isSafeInteger(at) && at > 0
        ? [[id, { value, at: Math.min(now, at) }]] : [];
    })), dropped: whole(raw.dropped), destroyed: whole(raw.destroyed),
    lastDecayAt: Math.min(now, moneyWhole(raw.lastDecayAt || now)) };
}

function attachCatalog(state, items) {
  const catalog = new Map(), rewards = new Map(), flowCatalog = new Map();
  for (const item of items || []) {
    const id = clean(item.id);
    if (id && item.category !== 'currency' && item.id !== 'fists') flowCatalog.set(id, item);
    if (!id || !item.basePrice || item.id === 'fists') continue;
    const row = { id, tier: Math.max(1, Math.min(5, whole(item.tier || 1))),
      price: Math.max(1, whole(item.basePrice)), category: item.category,
      condition: item.conditionMode !== 'none',
      purpose: ['ammo', 'aid'].includes(item.category) || item.id === 'repairKit' || item.materialKind === 'cooked'
        ? 'supply' : itemFlows.naturalInput(item) ? 'naturalSink' : 'reward' };
    catalog.set(id, row);
    if (row.purpose === 'naturalSink' && state.orders[id] && state.orders[id].purpose !== 'sink')
      state.orders[id].purpose = 'naturalSink';
    if (['weapons', 'armor'].includes(row.category)) {
      const candidates = rewards.get(row.tier) || [];
      candidates.push(row); rewards.set(row.tier, candidates);
    }
  }
  Object.defineProperty(state, '_catalog', { value: catalog, configurable: true });
  Object.defineProperty(state, '_rewards', { value: rewards, configurable: true });
  Object.defineProperty(state, '_flowCatalog', { value: flowCatalog, configurable: true });
  return state;
}

function attachMoneyBudgetPolicy(state, policy) {
  if (policy !== null && typeof policy !== 'function') throw new TypeError('Money budget policy must be synchronous');
  if (policy === null) delete state._moneyBudgetPolicy;
  else Object.defineProperty(state, '_moneyBudgetPolicy', { value: policy, configurable: true });
  return state;
}

function stageTransaction(state, itemIds, options = {}) {
  const staged = { ...state, metrics: { ...state.metrics }, stock: { ...state.stock },
    orders: { ...state.orders }, reference: { ...state.reference }, supplyReserve: { ...state.supplyReserve } };
  if (state.procurementReservations) staged.procurementReservations = reservationBook.copy(state.procurementReservations);
  for (const id of new Set(itemIds)) {
    if (state.stock[id]) staged.stock[id] = state.stock[id].slice();
    if (state.orders[id]) staged.orders[id] = { ...state.orders[id] };
  }
  Object.defineProperty(staged, '_catalog', { value: state._catalog, configurable: true });
  Object.defineProperty(staged, '_rewards', { value: state._rewards, configurable: true });
  Object.defineProperty(staged, '_flowCatalog', { value: state._flowCatalog, configurable: true });
  if (state._moneyBudgetPolicy) attachMoneyBudgetPolicy(staged, state._moneyBudgetPolicy);
  Object.defineProperty(staged, '_receiptOrigin', { value: {
    receipts: state.receipts, order: state.receiptOrder
  }, configurable: true });
  if (options.deferReceipts) {
    Object.defineProperty(staged, '_pendingReceipts', { value: new Map(), configurable: true });
    Object.defineProperty(staged, '_origin', { value: state, configurable: true });
    Object.defineProperty(staged, '_originRevision', { value: state.revision, configurable: true });
  }
  return staged;
}

function commitTransaction(staged, current = staged._origin) {
  if (staged._origin && (current !== staged._origin || current.revision !== staged._originRevision))
    throw new Error('Reward transaction changed before commit');
  const pending = staged._pendingReceipts;
  delete staged._pendingReceipts; delete staged._origin; delete staged._originRevision;
  if (pending) for (const [id, result] of pending) remember(staged, id, result);
  delete staged._receiptOrigin;
  return staged;
}

function stockCount(state, id, options = {}) {
  return (state.stock[id] || []).reduce((sum, row) => sum + (options.minCondition > 0
    && (row.c < options.minCondition || (row.record?.condition ?? row.c) < options.minCondition)
    ? 0 : whole(row.qty ?? 1)), 0);
}

function appendLot(lots, input) {
  const row = { ...input, qty: whole(input.qty ?? 1) };
  if (!row.qty) return;
  if (row.record && row.qty !== 1) throw new Error('Reward market instance lot must contain exactly one item');
  const previous = lots[lots.length - 1];
  if (previous && !previous.record && !row.record && previous.c === row.c && previous.source === row.source)
    lots[lots.length - 1] = { ...previous, qty: whole(previous.qty ?? 1) + row.qty,
      t: Math.min(previous.t, row.t) };
  else lots.push(row);
}

function takeStock(state, id, quantity, options = {}) {
  const lots = state.stock[id] || [], taken = [];
  if (options.minCondition > 0) {
    const remainingLots = [];
    let remaining = whole(quantity);
    for (const lot of lots) {
      if (remaining <= 0 || lot.c < options.minCondition || (lot.record?.condition ?? lot.c) < options.minCondition) {
        remainingLots.push(lot); continue;
      }
      const qty = Math.min(remaining, whole(lot.qty ?? 1));
      taken.push({ ...lot, qty }); remaining -= qty;
      if (qty < whole(lot.qty ?? 1)) remainingLots.push({ ...lot, qty: whole(lot.qty ?? 1) - qty });
    }
    if (remainingLots.length) state.stock[id] = remainingLots;
    else delete state.stock[id];
    return taken;
  }
  let remaining = whole(quantity), used = 0;
  while (remaining > 0 && used < lots.length) {
    const lot = lots[used], qty = Math.min(remaining, whole(lot.qty ?? 1));
    taken.push({ ...lot, qty }); remaining -= qty;
    if (qty === whole(lot.qty ?? 1)) used++;
    else { lots[used] = { ...lot, qty: whole(lot.qty ?? 1) - qty }; break; }
  }
  if (used) lots.splice(0, used);
  if (!lots.length) delete state.stock[id];
  return taken;
}

function orderFor(state, config, id, now = Date.now()) {
  const item = state._catalog?.get(id);
  if (!item) return null;
  return state.orders[id] ||= { requested: 0, rate: 0, sold: 0, unmet: 0, issued: 0,
    lastProcurementSequence: 0,
    multiplier: 1, lastAt: now, sampledAt: now, demandAt: now, samples: 0,
    purpose: config.procurementSinks[id] ? 'sink' : item.purpose };
}

function remember(state, id, result) {
  if (!id) return;
  if (state._pendingReceipts) { state._pendingReceipts.set(id, clone(result)); return; }
  if (state._receiptOrigin) {
    if (state.receipts === state._receiptOrigin.receipts) state.receipts = { ...state.receipts };
    if (state.receiptOrder === state._receiptOrigin.order) state.receiptOrder = state.receiptOrder.slice();
    delete state._receiptOrigin;
  }
  state.receipts[id] = clone(result); state.receiptOrder.push(id);
  while (state.receiptOrder.length > 100000) delete state.receipts[state.receiptOrder.shift()];
}

function noteDemand(state, config, id, quantity = 1, now = Date.now(), missing = false) {
  const order = orderFor(state, config, id, now);
  if (!order) return;
  const qty = Math.max(1, whole(quantity));
  order.samples += qty;
  order.demandAt = now;
  order.requested = Math.min(config.maxOrderPerItem, order.requested + qty);
  const missed = missing === true ? qty : Math.min(qty, whole(missing));
  if (missed) { order.unmet += missed; state.metrics.missing += missed; }
}

function targetStock(order, config) {
  if (['sink', 'naturalSink'].includes(order.purpose)) return Math.min(config.maxOrderPerItem, order.requested);
  return Math.min(config.maxOrderPerItem,
    Math.max(config.rareReserve, Math.ceil(order.rate * config.coverageHours), order.requested));
}

function itemPrice(state, config, id, fallback = 0) {
  const item = state._catalog?.get(id);
  const base = Math.max(0, number(fallback || item?.price));
  if (!base) return 0;
  const reference = state.reference[id]?.value || base;
  return Math.max(config.minBuyPrice, Math.floor(Math.min(base * config.maxMultiplier,
    reference * config.priceShare * (state.orders[id]?.multiplier || 1))));
}

// Capped weighted allocation: saturated rows release their share to the rest.
// Keep fractional backing until quantity is rounded, so rounding cannot promise
// more money than exists. Sorting saturation thresholds bounds work at O(n log n).
function allocateBacking(entries, budget) {
  const sorted = entries.slice().sort((a, b) => a.cap / a.weight - b.cap / b.weight
    || String(a.id).localeCompare(String(b.id)));
  let remaining = Math.max(0, budget), weight = sorted.reduce((sum, row) => sum + row.weight, 0);
  const allocation = new Map();
  for (let i = 0; i < sorted.length; i++) {
    const row = sorted[i], share = weight > 0 ? remaining * row.weight / weight : 0;
    if (row.cap <= share) {
      allocation.set(row.id, row.cap); remaining -= row.cap; weight -= row.weight;
    } else {
      for (const pending of sorted.slice(i))
        allocation.set(pending.id, Math.min(pending.cap, remaining * pending.weight / weight));
      break;
    }
  }
  return allocation;
}

function reservedSupplyFunds(state, id) {
  return state._catalog?.get(id)?.purpose === 'supply' && state.orders[id]?.purpose !== 'sink'
    ? moneyWhole(state.supplyReserve?.[id]) : 0;
}

function procurementCost(qty, price) {
  const cost = qty * price;
  if (!Number.isSafeInteger(qty) || qty < 0 || !Number.isSafeInteger(price) || price < 1
    || !Number.isSafeInteger(cost) || cost < 0)
    throw new RangeError('Procurement quantity and full price must have a safe integer product');
  return cost;
}

// Preserve weighted bulk shares, then place their uncommitted remainder in
// whole goods. There is at most one bulk step per SKU, never a loop per unit.
// Priority advances only on accepted fills; quoting cannot move the queue.
function integerSkuBacking(rows, budget, fractions) {
  let remaining = moneyWhole(budget);
  const quantities = new Map();
  for (const row of rows) {
    const backing = Math.min(moneyWhole(fractions.get(row.id)), remaining, row.cap);
    const qty = Math.min(row.wanted, Math.floor((row.reserved + backing) / row.price));
    const spent = Math.max(0, procurementCost(qty, row.price) - row.reserved);
    quantities.set(row.id, qty); remaining -= spent;
  }
  const priority = rows.slice().sort((a, b) => a.lastSequence - b.lastSequence
    || b.deficit - a.deficit || b.pressure - a.pressure || b.tier - a.tier
    || (a.id < b.id ? -1 : a.id > b.id ? 1 : 0));
  for (const row of priority) {
    const qty = quantities.get(row.id), spent = Math.max(0, procurementCost(qty, row.price) - row.reserved);
    // Bound the addition before summing: both real reserve and treasury may
    // individually be large, but a promised SKU total must remain safe.
    const base = row.reserved + spent;
    const backing = base + Math.min(row.fullCap - base, remaining);
    const next = Math.min(row.wanted, Math.floor(backing / row.price));
    const extra = Math.max(0, procurementCost(next, row.price) - row.reserved) - spent;
    if (extra > remaining || extra < 0) throw new RangeError('Procurement whole-unit allocation exceeds its group');
    quantities.set(row.id, next); remaining -= extra;
  }
  return quantities;
}

function noteProcurementFills(state, lines) {
  let sequence = moneyWhole(state.procurementSequence);
  if (sequence > Number.MAX_SAFE_INTEGER - lines.length) {
    const distinct = [...new Set(Object.values(state.orders).map(row => moneyWhole(row.lastProcurementSequence))
      .filter(Boolean))].sort((a, b) => a - b);
    const rank = new Map(distinct.map((value, i) => [value, i + 1]));
    // Untouched rows may still belong to a transaction's origin. Re-ranking
    // copies them, so abandoning the staged sale also abandons its progress.
    state.orders = Object.fromEntries(Object.entries(state.orders).map(([id, row]) => [id,
      { ...row, lastProcurementSequence: rank.get(moneyWhole(row.lastProcurementSequence)) || 0 }]));
    sequence = distinct.length;
  }
  for (const line of lines) if (line.qty > 0) state.orders[line.id].lastProcurementSequence = ++sequence;
  state.procurementSequence = sequence;
}

const reservedGear = item => item?.tier === 5 && ['weapons', 'armor'].includes(item.category);
const cappedSum = rows => rows.reduce((sum, value) => sum + Math.min(value, Number.MAX_SAFE_INTEGER - sum), 0);

// Existing holds always keep their backing, including after a configuration
// change. Only authoritative maintenance can expire or create their terms.
function procurementRows(state, config, priceOf, includeNewReservations = false) {
  const groups = new Map(), offers = new Map();
  const holds = state.procurementReservations;
  for (const [id, order] of Object.entries(state.orders)) {
    const item = state._catalog?.get(id);
    const held = holds?.byItem[id];
    if (held) {
      offers.set(id, { itemId: id, qty: held.expiresAt > holds.asOf ? held.remaining : 0,
        fullPrice: held.fullPrice, referencePrice: held.referencePrice, purpose: order.purpose,
        reservationId: held.id, expiresAt: held.expiresAt });
      continue;
    }
    const price = itemPrice(state, config, id, priceOf(id));
    offers.set(id, { itemId: id, qty: 0, fullPrice: price, purpose: order.purpose });
    if (!item || !price || !config.categories.includes(item.category)) continue;
    const target = targetStock(order, config);
    const wanted = Math.max(0, target
      - (['sink', 'naturalSink'].includes(order.purpose) ? 0 : stockCount(state, id, { minCondition: 100 })));
    if (!wanted) continue;
    const reservable = !!config.procurementReservations && reservedGear(item);
    if (reservable && !includeNewReservations) continue;
    const group = reservable ? 't5' : item.purpose === 'supply' ? 'supply' : item.tier >= 4 ? 'rare' : 'common';
    const rows = groups.get(group) || [];
    const fullCap = procurementCost(wanted, price);
    const reserved = Math.min(fullCap, reservedSupplyFunds(state, id));
    rows.push({ id, cap: fullCap - reserved, fullCap, wanted,
      weight: Math.max(1, order.rate * price), price, reserved,
      lastSequence: moneyWhole(order.lastProcurementSequence),
      deficit: target > 0 ? wanted / target : 0, pressure: order.rate, tier: item.tier });
    groups.set(group, rows);
  }
  return { groups, offers };
}

function groupPools(groups, config) {
  return [...groups].map(([id, rows]) => ({ id, cap: cappedSum(rows.map(row => row.cap)),
    weight: config.procurementShares[id] || .1 }));
}

function backedOrders(state, config, priceOf = () => 0) {
  const { groups, offers } = procurementRows(state, config, priceOf);
  const free = moneyWhole(state.treasury) - reservationBook.total(state.procurementReservations);
  if (free < 0) throw new RangeError('Procurement reservations exceed existing treasury');
  const budgets = allocateBacking(groupPools(groups, config), free);
  for (const [group, rows] of groups) {
    const allocations = allocateBacking(rows, budgets.get(group) || 0);
    const quantities = integerSkuBacking(rows, budgets.get(group) || 0, allocations);
    for (const row of rows) offers.get(row.id).qty = quantities.get(row.id);
  }
  return offers;
}

function maintenanceProcurement(state, config, priceOf = () => 0, now = Date.now()) {
  if (!config.procurementReservations && !state.procurementReservations) return { changed: false, backing: 0 };
  if (!Number.isSafeInteger(now) || now < (state.procurementReservations?.asOf || 0))
    throw new RangeError('Procurement maintenance clock cannot move backwards');
  const previous = state.procurementReservations;
  const next = reservationBook.expired(previous, now);
  const view = { ...state, procurementReservations: next };
  Object.defineProperty(view, '_catalog', { value: state._catalog });
  const held = reservationBook.total(next);
  if (held > state.treasury) throw new RangeError('Procurement reservations exceed existing treasury');
  if (config.procurementReservations) {
    const { groups } = procurementRows(view, config, priceOf, true);
    const candidates = (groups.get('t5') || []).map(row => {
      const wanted = Math.min(row.wanted, config.procurementReservations.maxUnitsPerSku);
      const cap = procurementCost(wanted, row.price);
      return { ...row, wanted, cap, fullCap: cap, reserved: 0 };
    });
    groups.set('t5', candidates);
    const pools = groupPools(groups, config);
    const t5 = pools.find(row => row.id === 't5');
    t5.cap = cappedSum([t5.cap, held]);
    // Recompute the total T5 entitlement against the SAME treasury each time.
    // Subtract existing holds before adding any new ones, so repeated ticks
    // cannot ratchet a ten-percent share into all producer liquidity.
    const budget = Math.max(0, (allocateBacking(pools, state.treasury).get('t5') || 0) - held);
    const quantities = integerSkuBacking(candidates, budget, allocateBacking(candidates, budget));
    for (const row of candidates) {
      const qty = quantities.get(row.id);
      if (qty) reservationBook.add(next, row.id, qty, row.price,
        state.reference[row.id]?.value || state._catalog.get(row.id).price, now,
        Math.round(config.procurementReservations.ttlMinutes * 60000));
    }
  }
  const backing = reservationBook.total(next);
  if (backing > state.treasury) throw new RangeError('Procurement reservations exceed existing treasury');
  const changed = !previous || previous.sequence !== next.sequence
    || Object.keys(previous.byItem).length !== Object.keys(next.byItem).length;
  state.procurementReservations = next;
  if (changed) state.revision++;
  return { changed, backing };
}

function availableOrder(state, config, id, fallback = 0, coefficient = 1, allocation = null) {
  const order = state.orders[id];
  if (!order) return { itemId: id, qty: 0, price: 0, fullPrice: 0 };
  const offer = (allocation || backedOrders(state, config,
    itemId => itemId === id ? fallback : 0)).get(id);
  const fullPrice = offer?.fullPrice || 0;
  const reference = offer?.referencePrice || state.reference[id]?.value || state._catalog?.get(id)?.price || fallback;
  const price = fullPrice ? Math.floor((coefficient < 1 ? Math.min(fullPrice, reference) : fullPrice) * coefficient) : 0;
  return { ...offer, itemId: id, qty: price > 0 ? offer?.qty || 0 : 0, price, fullPrice, purpose: order.purpose };
}

const refusalReasons = new Set(['item-not-accepted', 'condition-required', 'order-unfunded',
  'awaiting-maintenance', 'reservation-expired', 'stale-quote', 'no-demand', 'stock-covered',
  'category-disabled', 'below-whole-unit', 'no-treasury']);

function procurementReason(state, config, id, offer, now = state.procurementReservations?.asOf || 0) {
  const item = state._catalog?.get(id), order = state.orders[id];
  if (!item || !order) return 'item-not-accepted';
  if (offer?.expiresAt && offer.expiresAt <= now) return 'reservation-expired';
  if (offer?.qty > 0) return 'covered';
  if (!config.categories.includes(item.category)) return 'category-disabled';
  const target = targetStock(order, config);
  if (!target) return 'no-demand';
  if (!['sink', 'naturalSink'].includes(order.purpose) && stockCount(state, id, { minCondition: 100 }) >= target)
    return 'stock-covered';
  if (!state.treasury && !reservedSupplyFunds(state, id)) return 'no-treasury';
  if (config.procurementReservations && reservedGear(item))
    return state.procurementReservations ? 'order-unfunded' : 'awaiting-maintenance';
  return 'below-whole-unit';
}

// A failed authoritative sale may record its returned reason explicitly. Pure
// quote/diagnostic reads never add counters or mutate the procurement queue.
function recordProcurementRefusal(state, config, input = {}, now = Date.now()) {
  const id = clean(input.itemId), reason = input.reason;
  if (!id || !state._catalog?.has(id) || !refusalReasons.has(reason)) return false;
  const previous = state.procurementRefusals?.[id];
  const qty = Math.max(1, moneyWhole(input.qty ?? 1));
  const count = (previous?.counts?.[reason] || 0) + qty;
  if (!Number.isSafeInteger(count)) throw new RangeError('Procurement refusal counter exceeds safe range');
  state.procurementRefusals = { ...state.procurementRefusals, [id]: {
    counts: { ...previous?.counts, [reason]: count }, lastReason: reason, lastAt: moneyWhole(now) } };
  state.revision++;
  return true;
}

function procurementDiagnostics(state, config, priceOf = () => 0, now = state.procurementReservations?.asOf || 0) {
  const offers = backedOrders(state, config, priceOf), byItem = {}, byTier = {};
  const ids = new Set([...Object.keys(state.orders), ...Object.keys(state.itemFlows.byItem)]);
  for (const id of [...ids].sort()) {
    const item = state._catalog?.get(id);
    if (!item) continue;
    const order = state.orders[id], offer = offers.get(id), flow = state.itemFlows.byItem[id];
    const expired = offer?.expiresAt && offer.expiresAt <= now;
    const row = byItem[id] = { tier: item.tier, requested: order?.requested || 0,
      target: order ? targetStock(order, config) : 0, offered: expired ? 0 : offer?.qty || 0,
      accepted: order?.sold || 0, warehouse: stockCount(state, id, { minCondition: 100 }),
      fullPrice: offer?.fullPrice || 0, reservedBacking: state.procurementReservations?.byItem[id]
        ? procurementCost(state.procurementReservations.byItem[id].remaining,
          state.procurementReservations.byItem[id].fullPrice) : 0,
      crafted: flow?.crafted || 0, consumed: flow?.consumed || 0, systemConsumed: flow?.systemConsumed || 0,
      reason: procurementReason(state, config, id, offer, now),
      ...(offer?.reservationId ? { reservationId: offer.reservationId, expiresAt: offer.expiresAt } : {}),
      ...(state.procurementRefusals?.[id] ? { refusals: clone(state.procurementRefusals[id]) } : {}) };
    const tier = byTier[item.tier] ||= { requested: 0, offered: 0, accepted: 0,
      warehouse: 0, reservedBacking: 0, crafted: 0, consumed: 0, systemConsumed: 0,
      unofferedReasons: {}, refusalReasons: {} };
    for (const field of ['requested', 'offered', 'accepted', 'warehouse', 'reservedBacking', 'crafted', 'consumed', 'systemConsumed'])
      tier[field] += row[field];
    if (row.reason !== 'covered') tier.unofferedReasons[row.reason] = (tier.unofferedReasons[row.reason] || 0) + 1;
    for (const [reason, count] of Object.entries(row.refusals?.counts || {}))
      tier.refusalReasons[reason] = (tier.refusalReasons[reason] || 0) + count;
  }
  return { asOf: now, reservedBacking: reservationBook.total(state.procurementReservations), byItem, byTier };
}

function quoteSale(state, config, rows = [], priceOf = () => 0, accepts = () => true, options = {}) {
  const coefficient = number(options.coefficient, 1, .01, 1), totals = new Map();
  const allocation = backedOrders(state, config, priceOf);
  const lines = [];
  let total = 0, backing = 0;
  for (const row of rows) {
    const id = clean(row.id), qty = whole(row.qty);
    if (!id || !qty || !accepts(id) || !state._catalog?.has(id))
      return { ok: false, reason: 'item-not-accepted', itemId: id, error: 'Предмет не принимается общим рынком.' };
    const conditions = Array.from({ length: qty }, (_, i) => number(row.conditions?.[i] ?? row.condition, 100, 0, 100));
    if (state._catalog.get(id).condition && conditions.some(c => c < 100))
      return { ok: false, reason: 'condition-required', itemId: id, error: 'Перед продажей отремонтируйте предмет до 100%.' };
    const order = availableOrder(state, config, id, priceOf(id), coefficient, allocation);
    if (order.expiresAt && order.expiresAt <= (options.now ?? state.procurementReservations?.asOf ?? 0))
      return { ok: false, reason: 'reservation-expired', itemId: id, error: 'Срок закупочного предложения истёк.' };
    const used = (totals.get(id) || 0) + qty; totals.set(id, used);
    if (used > order.qty || !order.price) return { ok: false, reason: procurementReason(state, config, id, order) === 'covered'
      ? 'order-unfunded' : procurementReason(state, config, id, order),
    error: 'Общий ордер заполнен или пока не обеспечен.', itemId: id };
    backing += procurementCost(qty, order.fullPrice); total += procurementCost(qty, order.price);
    if (!Number.isSafeInteger(backing) || !Number.isSafeInteger(total)) throw new RangeError('Procurement quote exceeds safe range');
    lines.push({ id, qty, conditions, records: clone(row.records || []),
      ...(order.reservationId ? { reservationId: order.reservationId, expiresAt: order.expiresAt } : {}),
      units: Array(qty).fill(order.price), fullPrice: order.fullPrice, total: order.price * qty });
  }
  const treasuryBacking = [...totals].reduce((sum, [id, qty]) => sum + Math.max(0,
    qty * allocation.get(id).fullPrice - reservedSupplyFunds(state, id)), 0);
  if (!lines.length || treasuryBacking > state.treasury) return { ok: false, reason: 'no-treasury', error: 'Недостаточно обеспечения общего ордера.' };
  return { ok: true, revision: state.revision, total, backing, treasuryBacking, lines, coefficient };
}

function applySale(state, config, quote, priceOf = () => 0, now = Date.now()) {
  if (!quote?.ok || quote.revision !== state.revision) return { ok: false, reason: 'stale-quote', error: 'Ордер изменился. Обновите цены.' };
  const fresh = quoteSale(state, config, quote.lines, priceOf, () => true, { coefficient: quote.coefficient, now });
  if (!fresh.ok && fresh.reason === 'reservation-expired') return fresh;
  if (!fresh.ok || fresh.total !== quote.total || fresh.backing !== quote.backing
    || fresh.treasuryBacking !== quote.treasuryBacking || fresh.lines.some((line, i) =>
      line.reservationId !== quote.lines[i].reservationId))
    return { ok: false, reason: 'stale-quote', error: 'Ордер изменился. Обновите цены.' };
  quote = fresh;
  let reservations = state.procurementReservations;
  for (const line of quote.lines) if (line.reservationId)
    reservations = reservationBook.consume(reservations, line.id, line.qty, line.reservationId, now);
  let transferred = 0;
  for (const line of quote.lines) {
    const reused = Math.min(line.total, reservedSupplyFunds(state, line.id));
    if (reused > 0) state.supplyReserve[line.id] -= reused;
    transferred += reused;
  }
  const issued = quote.total - transferred;
  if (reservationBook.total(reservations) > state.treasury - issued)
    throw new RangeError('Sale would spend another procurement reservation');
  if (reservations) state.procurementReservations = reservations;
  state.treasury -= issued; state.metrics.paid += quote.total;
  state.metrics.procurementIssued += issued; state.metrics.procurementTransferred += transferred;
  let consumed = 0;
  for (const line of quote.lines) {
    const order = state.orders[line.id];
    if (order.purpose === 'naturalSink' || order.purpose === 'sink' && config.procurementSinks[line.id]) {
      consumed += line.qty;
      state.metrics.consumedByItem = { ...state.metrics.consumedByItem,
        [line.id]: whole(state.metrics.consumedByItem[line.id]) + line.qty };
    } else {
      const stock = state.stock[line.id] ||= [];
      for (let i = 0; i < line.qty; i++) appendLot(stock, { c: line.conditions[i], t: now,
        ...(line.records[i] ? { record: clone(line.records[i]) } : {}), source: 'player', qty: 1 });
    }
    order.sold += line.qty; order.requested = Math.max(0, order.requested - line.qty);
  }
  noteProcurementFills(state, quote.lines);
  state.revision++;
  state.metrics.consumed += consumed; state.destroyed += consumed;
  if (consumed) recordItemFlow(state, config, { systemConsumed: quote.lines
    .filter(line => ['sink', 'naturalSink'].includes(state.orders[line.id].purpose)) }, now);
  return { ok: true, paid: quote.total, destroyed: consumed };
}

function recordItemFlow(state, config, input = {}, now = Date.now()) {
  const result = itemFlows.record(state.itemFlows, state._flowCatalog || new Map(), input, now);
  if (!result.changed) return false;
  state.itemFlows = result.state;
  state.orders = { ...state.orders };
  for (const row of result.consumed) {
    if (!itemFlows.naturalInput(state._flowCatalog.get(row.id)) || config.procurementSinks[row.id]) continue;
    if (state.orders[row.id]) state.orders[row.id] = { ...state.orders[row.id] };
    const fraction = (state.itemFlows.remainder[row.id] || 0) + row.qty * config.naturalProcurementShare;
    const qty = Math.floor(fraction + 1e-9);
    state.itemFlows.remainder[row.id] = Math.max(0, fraction - qty);
    if (qty > 0) noteDemand(state, config, row.id, qty, now);
  }
  state.revision++;
  return true;
}

function treasuryShareForTier(config, tier) {
  if (tier === undefined || tier === null) return config.treasuryShare;
  return config.treasuryShareByTier?.[Math.max(1, Math.min(5, whole(tier || 1))) - 1] ?? config.treasuryShare;
}

function fund(state, config, marks = 0, tier) {
  const total = whole(marks), exact = total * treasuryShareForTier(config, tier) + (state.fundingRemainder || 0);
  // A saved carry can be arbitrarily close to one. An epsilon would turn a
  // zero budget into a funded mark and a negative personal award.
  const share = Math.floor(exact);
  state.fundingRemainder = Math.max(0, exact - share);
  state.treasury += share; state.metrics.funded += share;
  return total - share;
}

function baseActivityMarks(config, input = {}) {
  if (input.authoredMarks !== undefined) return number(input.authoredMarks, 0, 0, 10000);
  if (input.kind === 'cache') return number(input.cacheMarks, 0, 0, 10000);
  if (Object.hasOwn(config.speciesMarks, input.creatureTypeId)) return config.speciesMarks[input.creatureTypeId];
  return config.activityMarks[input.kind] || 0;
}

function takeLoot(state, config, budget = 0, priceOf = () => 0, options = {}) {
  const tier = Math.max(1, Math.min(5, whole(options.tier || 1)));
  const rng = options.random || Math.random;
  const candidates = (state._rewards?.get(tier) || []).filter(row => priceOf(row.id) <= budget
    && (!options.eligibleItem || options.eligibleItem(row.id)));
  if (!candidates.length) return null;
  const requested = candidates[Math.min(candidates.length - 1, Math.floor(rng() * candidates.length))];
  // Prefer the rolled model, then a same-tier affordable substitute. No lower
  // tier fallback and no creation of a new instance on an empty warehouse.
  const eligible = [requested, ...candidates.filter(row => row.id !== requested.id)];
  const chosen = eligible.find(row => stockCount(state, row.id));
  noteDemand(state, config, requested.id, 1, options.now || Date.now(), !stockCount(state, requested.id));
  if (!chosen) { state.revision++; return null; }
  if (chosen.id !== requested.id) noteDemand(state, config, chosen.id, 1, options.now || Date.now());
  const row = takeStock(state, chosen.id, 1)[0];
  state.orders[chosen.id].issued++; state.dropped++; state.revision++;
  return { itemId: chosen.id, condition: row.c, ...(row.record ? { record: clone(row.record) } : {}) };
}

function activityMoneyBudget(config, input = {}) {
  const tier = Math.max(1, Math.min(5, whole(input.tier || 1))), mode = input.mode || 'peaceful';
  return whole(number(input.baseMarks) * number(input.participationShare, 1, 0, 1)
    * config.tierMoney[tier - 1] * (config.dangerMoney[mode] || 1));
}

function activityParticipants(input) {
  return [...new Map((input.participants || []).filter(p => clean(p.id) && number(p.contribution) > 0)
    .map(p => [clean(p.id), p])).values()].sort((a, b) => String(a.id).localeCompare(String(b.id)));
}

function allocateActivityShares(participants, eventId, total) {
  const weights = participants.reduce((sum, p) => sum + number(p.contribution), 0);
  let eventHash = 2166136261;
  for (const char of eventId) eventHash = Math.imul(eventHash ^ char.charCodeAt(0), 16777619) >>> 0;
  const firstRemainder = participants.length ? eventHash % participants.length : 0;
  const rows = participants.map((p, i) => ({ i, value: total * number(p.contribution) / weights }));
  const shares = rows.map(p => Math.floor(p.value));
  let rest = total - shares.reduce((sum, n) => sum + n, 0);
  rows.sort((a, b) => (b.value - Math.floor(b.value)) - (a.value - Math.floor(a.value))
    || (a.i - firstRemainder + participants.length) % participants.length
      - (b.i - firstRemainder + participants.length) % participants.length);
  for (const row of rows) if (rest-- > 0) shares[row.i]++;
  return shares;
}

// Exact production split, without writes, RNG, XP changes or a new receipt.
function previewActivityMoney(state, config, input = {}, budget = activityMoneyBudget(config, input)) {
  if (!Number.isSafeInteger(budget) || budget < 0 || budget > activityMoneyBudget(config, input))
    throw new RangeError('Money budget must stay within its authored activity');
  const participants = activityParticipants(input);
  if (!participants.length) return { budget: 0, funding: 0, actualPersonal: 0, awards: [],
    nextFundingRemainder: state.fundingRemainder || 0 };
  const exact = budget * treasuryShareForTier(config, input.tier || 1) + (state.fundingRemainder || 0);
  const funding = Math.floor(exact), shares = allocateActivityShares(participants, clean(input.eventId), budget - funding);
  const awards = participants.map((p, i) => ({ id: clean(p.id), baseMarks: shares[i],
    marks: Math.floor(shares[i] * number(p.marksMultiplier, 1, 1, 1.5)) }));
  return { budget, funding, nextFundingRemainder: Math.max(0, exact - funding), awards,
    actualPersonal: awards.reduce((sum, row) => sum + row.marks, 0) };
}

function awardActivity(state, config, input = {}) {
  const eventId = clean(input.eventId);
  if (!eventId) throw new Error('Reward activity requires a server-generated event ID');
  const previous = state._pendingReceipts?.get(eventId) || state.receipts[eventId];
  if (previous) return { ...clone(previous), replay: true };
  for (const participant of input.participants || []) premiumRewards.multiplier(participant.lootMultiplier);
  const tier = Math.max(1, Math.min(5, whole(input.tier || 1))), mode = input.mode || 'peaceful';
  const participation = number(input.participationShare, 1, 0, 1);
  const authoredBudget = activityMoneyBudget(config, input), participants = activityParticipants(input);
  if (!participants.length) return { awards: [], funding: 0, loot: null, replay: false };
  const premium = preparePremiumActivity(state, config, input, participants, eventId);
  const plan = state._moneyBudgetPolicy ? state._moneyBudgetPolicy({ state, input: { ...input, participants }, eventId, authoredBudget,
    previewMoney: budget => previewActivityMoney(state, config, input, budget) }) : null;
  const money = plan ? plan.moneyBudget : authoredBudget;
  if (!Number.isSafeInteger(money) || money < 0 || money > authoredBudget)
    throw new RangeError('Money budget policy exceeded its authored activity');
  const policyMeta = plan?.meta === undefined ? undefined : clone(plan.meta);
  const funding = money - fund(state, config, money, tier);
  const cash = money - funding;
  const xp = whole(number(input.baseXp) * participation * config.tierXp[tier - 1] * (config.dangerXp[mode] || 1));
  const cashShares = allocateActivityShares(participants, eventId, cash);
  const xpShares = allocateActivityShares(participants, eventId, xp), awards = [];
  participants.forEach((p, i) => {
    const marks = cashShares[i], personalXp = xpShares[i];
    const paid = Math.floor(marks * number(p.marksMultiplier, 1, 1, 1.5));
    const gained = Math.floor(personalXp * number(p.xpMultiplier, 1, 1, 1.5));
    if (input.deferPayment) {
      state.metrics.pendingPremium = whole(state.metrics.pendingPremium) + paid - marks;
      state.metrics.pendingIssued = whole(state.metrics.pendingIssued) + paid;
    } else {
      state.metrics.premium += paid - marks;
      state.metrics.issued += paid;
    }
    awards.push({ id: clean(p.id), marks: paid, xp: gained, baseMarks: marks, baseXp: personalXp });
  });
  const loot = input.allowGear !== false && (input.random || Math.random)() < dropChanceForTier(config, tier) * participation
    ? takeLoot(state, config, Math.max(config.minBudget, number(input.baseXp) * config.budgetPerXp)
      * participation * (config.gearTierMoney || config.tierMoney)[tier - 1] * (config.dangerMoney[mode] || 1), input.priceOf || (() => 0),
    { tier, now: input.now, random: input.random }) : null;
  const supplies = [];
  for (const row of input.supplies || []) {
    if (state._catalog?.get(row.id)?.purpose !== 'supply') continue;
    const wanted = whole(row.qty * participation), count = Math.min(wanted, stockCount(state, row.id));
    if (count > 0) { takeStock(state, row.id, count); supplies.push({ id: row.id, qty: count }); }
    if (wanted) noteDemand(state, config, row.id, wanted, input.now || Date.now(), wanted - count);
  }
  if (premium) for (let i = 0; i < awards.length; i++) {
    const prepared = premium[i], bonus = { loot: [], itemRuntimeRecords: {}, itemConditions: {} };
    if (prepared.gearChance > 0 && premiumRewards.roll(prepared.gearSeed) < prepared.gearChance) {
      const drawn = takeLoot(state, config, Math.max(config.minBudget, number(input.baseXp) * config.budgetPerXp)
        * participation * (config.gearTierMoney || config.tierMoney)[tier - 1] * (config.dangerMoney[mode] || 1),
      input.priceOf || (id => state._catalog?.get(id)?.price || 0), { tier, now: input.now,
        random: premiumRewards.random({ ...prepared.gearSeed, namespace: 'ready-gear-model' }),
        eligibleItem: id => premiumRewards.eligibleItem(state._flowCatalog?.get(id)) });
      if (drawn) mergeRewardLoot(bonus, { loot: [{ id: drawn.itemId, qty: 1 }],
        itemRuntimeRecords: drawn.record ? { [drawn.itemId]: [drawn.record] } : {},
        itemConditions: { [drawn.itemId]: [drawn.condition] } });
    }
    mergeRewardLoot(bonus, drawAuthoredLoot(state, config, [...prepared.supplies, ...prepared.natural, ...prepared.authored],
      { now: input.now, premiumBonus: true }));
    if (participants[i].lootMultiplier !== undefined) {
      awards[i].lootMultiplier = prepared.lootMultiplier; awards[i].bonusLoot = bonus;
    }
  }
  const result = { eventId, tier, mode, budget: money, funding, awards, loot, supplies, replay: false,
    ...(policyMeta === undefined ? {} : { authoredBudget, budgetPolicy: policyMeta }),
    ...(input.deferPayment ? { deferred: true } : {}) };
  const sinkRequests = new Map();
  for (const row of input.procurementLoot || []) {
    const sink = config.procurementSinks[row.id];
    if (!sink || !money) continue;
    const current = sinkRequests.get(row.id) || 0;
    sinkRequests.set(row.id, Math.min(sink.maxPerActivity,
      current + whole(row.qty * participation * sink.demandPerUnit)));
  }
  for (const [id, qty] of sinkRequests) if (qty > 0) noteDemand(state, config, id, qty, input.now || Date.now());
  recordItemFlow(state, config, { world: input.naturalLoot || [] }, input.now || Date.now());
  if (plan?.controlState !== undefined) state.budgetControl = plan.controlState;
  if (plan?.telemetryState !== undefined) state.budgetTelemetry = plan.telemetryState;
  state.metrics.activities++; state.revision++; remember(state, eventId, result);
  return result;
}

function preparePremiumActivity(state, config, input, participants, eventId) {
  if (!participants.some(p => p.lootMultiplier !== undefined)) return null;
  const participation = premiumRewards.fraction(input.participationShare === undefined ? 1 : input.participationShare, 'participation');
  const total = participants.reduce((sum, p) => sum + premiumRewards.fraction(p.contribution, 'contribution', 0, 1e12), 0);
  const itemOf = id => state._flowCatalog?.get(id);
  const streams = { supplies: premiumRewards.validateRows(input.supplies || []),
    natural: premiumRewards.validateRows(input.premiumNaturalLoot || []),
    authored: premiumRewards.validateRows(input.premiumLoot || []) };
  const seen = new Set();
  for (const [stream, rows] of Object.entries(streams)) for (const row of rows) {
    if (!premiumRewards.eligibleItem(itemOf(row.id), row)) continue;
    if (seen.has(row.id)) throw new Error(`Premium reward streams overlap at ${row.id}`);
    seen.add(row.id);
    if (stream === 'natural' && premiumRewards.manufacturedItem(itemOf(row.id)))
      throw new Error(`Premium natural reward is manufactured: ${row.id}`);
  }
  return participants.map(p => {
    const lootMultiplier = premiumRewards.multiplier(p.lootMultiplier), share = number(p.contribution) / total;
    const context = { lootMultiplier, share, participation, eventId, ownerId: clean(p.id) };
    const gearSeed = { eventId, ownerId: clean(p.id), namespace: 'ready-gear-chance', itemId: `gear_t${whole(input.tier || 1)}` };
    const gearChance = input.allowGear === false ? 0 : premiumRewards.bonusChance(dropChanceForTier(config, input.tier), context);
    return { lootMultiplier, gearSeed, gearChance,
      supplies: premiumRewards.bonusLootRows(streams.supplies.filter(row => state._catalog?.get(row.id)?.purpose === 'supply'),
        { ...context, namespace: 'activity-supply' }, itemOf),
      natural: premiumRewards.bonusLootRows(streams.natural, { ...context, namespace: 'activity-natural' }, itemOf),
      authored: premiumRewards.bonusLootRows(streams.authored, { ...context, namespace: 'activity-authored' }, itemOf) };
  });
}

function mergeRewardLoot(target, extra) {
  for (const row of extra.loot || []) {
    const existing = target.loot.find(old => old.id === row.id);
    if (existing) existing.qty += row.qty; else target.loot.push(clone(row));
  }
  for (const field of ['itemRuntimeRecords', 'itemConditions']) for (const [id, rows] of Object.entries(extra[field] || {}))
    (target[field][id] ||= []).push(...clone(rows));
  return target;
}

function recordDeferredPayment(state, award, options = {}) {
  const marks = whole(award.marks), premium = marks - whole(award.baseMarks);
  if (whole(state.metrics.pendingIssued) < marks || whole(state.metrics.pendingPremium) < premium)
    throw new Error('Deferred reward has no matching monetary liability');
  state.metrics.pendingIssued -= marks; state.metrics.pendingPremium -= premium;
  // Previously claimed legacy rewards are retired, not emitted again.
  if (!options.historical) { state.metrics.issued += marks; state.metrics.premium += premium; }
  state.revision++;
}

// Authored reward rows request real manufactured items. Natural materials and
// trophies keep their world origin; a missing manufactured item only adds demand.
function drawAuthoredLoot(state, config, rows = [], options = {}) {
  const lootMultiplier = premiumRewards.multiplier(options.lootMultiplier);
  if (lootMultiplier > 1) {
    const extra = premiumRewards.bonusLootRows(rows, { lootMultiplier, eventId: options.eventId, ownerId: options.ownerId,
      namespace: options.namespace || 'authored-loot' }, id => state._flowCatalog?.get(id));
    const baseQuantities = new Map(premiumRewards.validateRows(rows).map(row => [row.id, row.qty]));
    for (const row of extra) if (!Number.isSafeInteger(baseQuantities.get(row.id) + row.qty))
      throw new RangeError('Premium authored total exceeds safe quantity range');
    const original = drawAuthoredLoot(state, config, rows, { ...options, lootMultiplier: undefined });
    return mergeRewardLoot(original, drawAuthoredLoot(state, config, extra,
      { ...options, lootMultiplier: undefined, premiumBonus: true }));
  }
  const loot = [], itemRuntimeRecords = {}, itemConditions = {};
  const natural = [];
  let changed = false;
  for (const row of rows) {
    const item = state._catalog?.get(row.id);
    if (options.premiumBonus && !premiumRewards.eligibleItem(state._flowCatalog?.get(row.id), row)) continue;
    if (options.premiumBonus && !item && premiumRewards.manufacturedItem(state._flowCatalog?.get(row.id))) continue;
    // Only trusted authored grant rows may explicitly originate a non-economic
    // unlock. Uniqueness/premium-exclusion metadata alone is not this permission.
    if (row.nonEconomic === true && !options.premiumBonus) { loot.push(clone(row)); continue; }
    const manufactured = item && (['weapons', 'armor', 'tools', 'ammo', 'aid'].includes(item.category)
      || item.purpose === 'supply' || options.premiumBonus && premiumRewards.manufacturedItem(state._flowCatalog?.get(row.id)));
    if (manufactured && !options.premiumBonus && options.includeSupplies === false && item.purpose === 'supply') {
      loot.push(clone(row)); continue;
    }
    if (!manufactured) { loot.push(clone(row)); natural.push(row); continue; }
    if (options.eligible === false) continue;
    const wanted = whole(row.qty), taken = takeStock(state, row.id, wanted, options);
    const quantity = taken.reduce((sum, lot) => sum + lot.qty, 0);
    if (wanted) noteDemand(state, config, row.id, wanted, options.now || Date.now(), wanted - quantity);
    if (taken.length) {
      loot.push({ id: row.id, qty: quantity });
      if (item.condition && item.purpose !== 'supply')
        itemConditions[row.id] = taken.flatMap(lot => Array(lot.qty).fill(lot.c));
      const records = taken.filter(unit => unit.record).map(unit => clone(unit.record));
      if (records.length) itemRuntimeRecords[row.id] = records;
      state.orders[row.id].issued += quantity;
    }
    changed ||= wanted > 0;
  }
  if (options.recordNatural !== false) recordItemFlow(state, config, { world: natural }, options.now || Date.now());
  if (changed) state.revision++;
  return { loot, itemRuntimeRecords, itemConditions };
}

function tick(state, config, priceOf = () => 0, now = Date.now()) {
  let changed = false;
  if (state.procurementReservations) {
    if (now < state.procurementReservations.asOf) throw new RangeError('Procurement maintenance clock cannot move backwards');
    const previous = state.procurementReservations;
    state.procurementReservations = reservationBook.expired(previous, now);
    changed ||= Object.keys(previous.byItem).length !== Object.keys(state.procurementReservations.byItem).length;
  }
  state.itemFlows = itemFlows.tick(state.itemFlows, config.smoothingHours, now);
  for (const [id, order] of Object.entries(state.orders)) {
    const elapsed = Math.max(0, now - order.sampledAt) / HOUR;
    if (elapsed < 1 / 60) continue;
    const alpha = 1 - Math.exp(-elapsed / config.smoothingHours);
    order.rate = order.rate * (1 - alpha) + order.samples / elapsed * alpha;
    order.samples = 0; order.sampledAt = now;
    // Old unfulfilled requests do not accumulate forever while the world is idle.
    const finiteSink = ['sink', 'naturalSink'].includes(order.purpose);
    order.requested = finiteSink && now - order.demandAt >= config.coverageHours * HOUR ? 0
      : Math.min(config.maxOrderPerItem,
        Math.max(finiteSink ? 0 : config.rareReserve,
          Math.ceil(order.requested * Math.exp(-elapsed / config.coverageHours))));
    const target = targetStock(order, config), count = finiteSink ? 0 : stockCount(state, id, { minCondition: 100 });
    const flow = state.itemFlows.rates[id];
    const blocked = Object.values(state.itemFlowBlockers || {}).some(rows => Object.hasOwn(rows || {}, id));
    const direction = blocked ? 0 : order.purpose === 'naturalSink' && flow
      ? flow.demand > flow.supply * 1.1 ? 1 : flow.supply > flow.demand * 1.1 ? -1 : 0
      : count < target ? 1 : count > target ? -1 : 0;
    order.multiplier = number(order.multiplier + direction * config.priceStepPerHour * Math.min(elapsed, 1),
      1, config.minMultiplier, config.maxMultiplier);
    order.lastAt = now; changed = true;
  }
  const hour = whole(now / HOUR);
  state.metrics.hours ||= {};
  state.metrics.hours[hour] = { funded: state.metrics.funded, issued: state.metrics.issued,
    paid: state.metrics.paid, procurementIssued: state.metrics.procurementIssued,
    procurementTransferred: state.metrics.procurementTransferred,
    burned: state.metrics.burned, activities: state.metrics.activities };
  for (const key of Object.keys(state.metrics.hours)) if (Number(key) < hour - 168) delete state.metrics.hours[key];
  const rates = Object.entries(state.orders).reduce((sum, [id, order]) =>
    sum + order.rate * itemPrice(state, config, id), 0);
  const minimumBacking = Object.entries(state.orders).reduce((sum, [id, order]) => sum
    + Math.min(config.rareReserve, Math.max(0, targetStock(order, config)
      - (['sink', 'naturalSink'].includes(order.purpose) ? 0 : stockCount(state, id, { minCondition: 100 }))))
      * itemPrice(state, config, id), 0);
  const ceiling = Math.max(config.startingTreasury, minimumBacking, Math.ceil(rates * config.fundingCoverageHours),
    reservationBook.total(state.procurementReservations));
  if (state.treasury > ceiling) {
    state.metrics.retiredFunding += state.treasury - ceiling;
    state.treasury = ceiling; changed = true;
  }
  state.lastDecayAt = now;
  if (changed) state.revision++;
  const procurement = maintenanceProcurement(state, config, priceOf, now);
  return { destroyed: 0, changed: changed || procurement.changed };
}

function bootstrap(state, config, rows = [], key = 'warehouse', now = Date.now()) {
  if (state.bootstrap[key]) return false;
  for (const row of rows) {
    if (!state._catalog?.has(row.id)) continue;
    const stock = state.stock[row.id] ||= [];
    const qty = whole(row.qty), records = row.records || [];
    for (let i = 0; i < Math.min(qty, records.length); i++) appendLot(stock,
      { c: 100, t: now, record: clone(records[i]), source: 'bootstrap', qty: 1 });
    if (qty > records.length) appendLot(stock, { c: 100, t: now, source: 'bootstrap', qty: qty - records.length });
    // One-time seeding is not consumption and must not fabricate a demand rate.
    orderFor(state, config, row.id, now);
  }
  recordItemFlow(state, config, { opening: rows }, now);
  state.bootstrap[key] = now || 1; state.revision++;
  return true;
}

function bootstrapRows(items, config, kind = 'auction') {
  const seed = config.bootstrap, rows = [];
  const variant = (base, tier) => items.find(item => (item.tierGroup || item.variantOf || item.id) === base && item.tier === tier);
  const gear = [...(seed.weaponModels || []), ...(seed.armorModels || [])];
  for (const [tier, qty] of Object.entries(kind === 'auction' ? seed.auctionGear || {} : seed.rewardGear || {}))
    for (const base of gear) {
      const item = variant(base, Number(tier));
      if (item) rows.push({ id: item.id, qty: whole(qty) });
    }
  if (kind === 'auction') {
    for (const base of seed.toolModels || []) {
      const item = variant(base, 1); if (item) rows.push({ id: item.id, qty: whole(seed.auctionTools) });
    }
    for (const item of items.filter(i => i.category === 'materials' && i.materialKind === 'raw' && i.tier === 1))
      rows.push({ id: item.id, qty: whole(seed.materialsPerFamily) });
    for (const [id, qty] of Object.entries(seed.components || {})) if (items.some(i => i.id === id)) rows.push({ id, qty: whole(qty) });
  }
  if (kind !== 'reward') for (const [id, qty] of Object.entries(seed.consumables || {}))
    if (items.some(i => i.id === id)) rows.push({ id, qty: whole(qty) * (kind === 'supply' ? whole(seed.supplyMultiplier || 1) : 1) });
  return rows;
}

function publicState(state, config, priceOf = () => 0, coefficient = 1) {
  const allocation = backedOrders(state, config, priceOf);
  return { version: VERSION, revision: state.revision, treasury: state.treasury,
    supplyReserveTotal: Object.values(state.supplyReserve || {}).reduce((sum, amount) => sum + moneyWhole(amount), 0),
    stockCount: Object.keys(state.stock).reduce((n, id) => n + stockCount(state, id), 0),
    orders: Object.keys(state.orders).sort().map(id => availableOrder(state, config, id, priceOf(id), coefficient, allocation)),
    ...(config.procurementReservations || state.procurementReservations
      ? { procurement: procurementDiagnostics(state, config, priceOf) } : {}),
    metrics: { ...state.metrics, hours: undefined },
    regulation: { mode: 'observe', status: 'global-ledger-required', automaticChanges: false,
      recommendation: 'Для рекомендации нужен общий денежный журнал, а не счётчики отдельного рынка.' } };
}

function referencePrice(state, config, id, trades = [], now = Date.now()) {
  const item = state._catalog?.get(id);
  if (!item) return 0;
  // null means verify the last authoritative quote without supplying new
  // market observations. An empty array is a real sparse-market observation
  // and may move the reference toward authored price; verification must not.
  if (trades === null) {
    const stored = state.reference[id];
    return stored && Number.isFinite(stored.value) && stored.value >= 1
      && Number.isSafeInteger(stored.at) && stored.at > 0
      ? Math.min(Number.MAX_SAFE_INTEGER, stored.value) : item.price;
  }
  const rules = config.reference;
  const eligible = (Array.isArray(trades) ? trades : []).filter(t => t
    && Number.isSafeInteger(t.at) && t.at > 0 && t.at <= now && t.at >= now - rules.hours * HOUR
    && Number.isSafeInteger(t.qty) && t.qty > 0
    && typeof t.buyer === 'string' && typeof t.seller === 'string' && t.buyer && t.seller
    && t.buyer !== t.seller && !t.system
    && !t.buyer.startsWith('system_') && !t.seller.startsWith('system_')
    && Number.isFinite(t.price) && t.price >= item.price * .25 && t.price <= item.price * 4);
  const previousRow = state.reference[id];
  const previous = previousRow && Number.isFinite(previousRow.value) && previousRow.value >= 1
    && Number.isSafeInteger(previousRow.at) && previousRow.at > 0
    ? { value: Math.min(Number.MAX_SAFE_INTEGER, previousRow.value), at: Math.min(now, previousRow.at) }
    : { value: item.price, at: now - HOUR };
  const minVolume = rules.minVolume ?? 20, participantShare = rules.maxParticipantShare ?? .25,
    pairShare = rules.maxPairShare ?? .25;
  // The cache is transient: persisted reference values and old trade receipts
  // keep their existing contract. Repeated unchanged quotes hash/filter their
  // small recent journal but do not rerun the concentration estimator.
  const signature = require('node:crypto').createHash('sha256').update(JSON.stringify([
    item.price, rules.minTrades, rules.minParticipants, minVolume, participantShare, pairShare,
    eligible.map(t => [t.at, t.qty, t.price, t.buyer, t.seller])])).digest('hex');
  if (!state._referenceTargets) Object.defineProperty(state, '_referenceTargets',
    { value: new Map(), configurable: true });
  let estimate = state._referenceTargets.get(id);
  if (!estimate || estimate.signature !== signature) {
    estimate = { signature, low: item.price, high: item.price, reliable: false };
    const participants = new Set(eligible.flatMap(t => [t.buyer, t.seller]));
    if (eligible.length >= rules.minTrades && participants.size >= rules.minParticipants) {
      // Economic volume is quantity times this SKU's authored price, so using
      // quantity here is equivalent. A trade cannot raise its own weight merely
      // by naming a higher price. Scale all quantities by the same maximum to
      // keep arithmetic finite even for large legitimate receipt quantities.
      const scale = eligible.reduce((maximum, t) => Math.max(maximum, t.qty), 0);
      const weighted = eligible.map(t => ({ price: t.price, buyer: t.buyer, seller: t.seller,
        pair: JSON.stringify(t.buyer < t.seller ? [t.buyer, t.seller] : [t.seller, t.buyer]),
        weight: t.qty / scale }));
      const totals = () => {
        const pairs = new Map(), endpoints = new Map(); let total = 0;
        for (const row of weighted) {
          total += row.weight;
          pairs.set(row.pair, (pairs.get(row.pair) || 0) + row.weight);
          endpoints.set(row.buyer, (endpoints.get(row.buyer) || 0) + row.weight);
          endpoints.set(row.seller, (endpoints.get(row.seller) || 0) + row.weight);
        }
        return { total, pairs, endpoints };
      };
      const feasible = summary => {
        const tolerance = summary.total * 1e-12;
        return summary.total > 0 && summary.total * scale >= minVolume
          && [...summary.pairs.values()].every(weight => weight <= summary.total * pairShare + tolerance)
          // Each endpoint receives HALF of the trade's economic weight.
          && [...summary.endpoints.values()].every(weight => weight / 2 <= summary.total * participantShare + tolerance)
          && [...summary.endpoints.values()].filter(weight => weight > 0).length >= rules.minParticipants;
      };
      let summary = totals();
      for (let iteration = 0; iteration < 64 && !feasible(summary); iteration++) {
        if (!summary.total || summary.total * scale < minVolume) break;
        let changed = false;
        for (const row of weighted) {
          const pairWeight = summary.pairs.get(row.pair), pairOthers = Math.max(0, summary.total - pairWeight);
          let factor = pairWeight > 0 ? Math.min(1, pairShare / (1 - pairShare) * pairOthers / pairWeight) : 0;
          if (participantShare < .5) for (const endpoint of [row.buyer, row.seller]) {
            const endpointWeight = summary.endpoints.get(endpoint), others = Math.max(0, summary.total - endpointWeight);
            factor = Math.min(factor, endpointWeight > 0
              ? 2 * participantShare / (1 - 2 * participantShare) * others / endpointWeight : 0);
          }
          if (factor < 1) { row.weight *= factor; changed = true; }
        }
        if (!changed) break;
        summary = totals();
      }
      // Infeasible concentrated/sparse markets use the authored target; a
      // bounded unfinished approximation must never become a quoted price.
      if (feasible(summary)) {
        const prices = weighted.filter(row => row.weight > 0).sort((a, b) => a.price - b.price);
        const half = summary.total / 2, tolerance = summary.total * 1e-12;
        let accumulated = 0;
        for (let index = 0; index < prices.length; index++) {
          accumulated += prices[index].weight;
          if (accumulated < half - tolerance) continue;
          estimate.low = prices[index].price;
          estimate.high = Math.abs(accumulated - half) <= tolerance && prices[index + 1]
            ? prices[index + 1].price : estimate.low;
          estimate.reliable = true;
          break;
        }
      }
    }
    state._referenceTargets.set(id, estimate);
  }
  // At an exact half/half boundary the median is an interval. Retain the
  // nearest previous value inside it rather than let half the volume pick one
  // extreme. This limits one participant/pair, not a many-account conspiracy.
  const target = Math.min(estimate.high, Math.max(estimate.low, previous.value));
  const elapsedHours = Math.min(1, Math.max(0, now - previous.at) / HOUR);
  // Fractional updates compose to exactly the authored hourly bound. Repeated
  // minute quotes must not turn a 5% hourly ceiling into ~5.125% growth.
  const value = number(target, item.price,
    Math.max(1, previous.value * Math.pow(1 - rules.maxChangePerHour, elapsedHours)),
    previous.value * Math.pow(1 + rules.maxChangePerHour, elapsedHours));
  state.reference[id] = { value, at: now };
  return value;
}

function supplyOffers(state, config, mode = 'peaceful', tradesOf = () => [], now = Date.now()) {
  return [...(state._catalog?.values() || [])].filter(item => item.purpose === 'supply')
    .filter(item => stockCount(state, item.id, { minCondition: 100 })).map(item => ({ id: item.id,
      qty: stockCount(state, item.id, { minCondition: 100 }),
      price: Math.max(Math.ceil(referencePrice(state, config, item.id, tradesOf(item.id), now)
        * config.caravanSell[mode]), itemPrice(state, config, item.id) + 1) }));
}

function buySupplies(state, config, rows, mode = 'peaceful', tradesOf = () => [], now = Date.now()) {
  const offers = new Map(supplyOffers(state, config, mode, tradesOf, now).map(row => [row.id, row]));
  const totals = new Map(), lines = []; let total = 0;
  for (const row of rows) {
    const offer = offers.get(row.id), qty = whole(row.qty);
    const used = (totals.get(row.id) || 0) + qty; totals.set(row.id, used);
    if (!qty || !offer || offer.qty < used) return { ok: false, error: 'Расходник закончился в общем запасе.' };
    total += qty * offer.price;
    lines.push({ id: row.id, qty, unitPrice: offer.price, replacementPrice: itemPrice(state, config, row.id) });
  }
  return { ok: true, total, revision: state.revision, mode, rows: lines };
}

function applySupplyPurchase(state, config, quote, now = Date.now()) {
  if (!quote?.ok || quote.revision !== state.revision) return { ok: false, error: 'Снабжение изменилось.' };
  const fresh = buySupplies(state, config, quote.rows, quote.mode || 'peaceful', () => null, now);
  if (!fresh.ok || fresh.total !== quote.total || fresh.rows.some((row, i) =>
    row.unitPrice !== quote.rows[i].unitPrice || row.replacementPrice !== quote.rows[i].replacementPrice))
    return { ok: false, error: 'Снабжение изменилось.' };
  quote = fresh;
  let reserved = 0;
  for (const row of quote.rows) {
    takeStock(state, row.id, row.qty, { minCondition: 100 });
    noteDemand(state, config, row.id, row.qty, now);
    const replacement = config.reinvestSupplies
      ? Math.min(row.replacementPrice, Math.max(0, row.unitPrice - 1)) * row.qty : 0;
    if (replacement > 0) state.supplyReserve[row.id] = moneyWhole(state.supplyReserve[row.id]) + replacement;
    reserved += replacement;
  }
  state.metrics.supplyReceived += quote.total; state.metrics.supplyReserved += reserved;
  state.metrics.burned += quote.total - reserved; state.revision++;
  return { ok: true, total: quote.total, reserved, burned: quote.total - reserved };
}

module.exports = { VERSION, normalizeConfig, dropChanceForTier, normalizeState, attachCatalog, attachMoneyBudgetPolicy,
  activityMoneyBudget, previewActivityMoney, orderFor,
  stockCount, takeStock, commitTransaction,
  noteDemand, targetStock, itemPrice, backedOrders, availableOrder, quoteSale, applySale, fund,
  takeLoot, baseActivityMarks, awardActivity, recordDeferredPayment, drawAuthoredLoot, recordItemFlow, tick, bootstrap, publicState, referencePrice, supplyOffers,
  treasuryShareForTier, maintenanceProcurement, procurementDiagnostics, recordProcurementRefusal,
  buySupplies, applySupplyPurchase, bootstrapRows, stageTransaction };
