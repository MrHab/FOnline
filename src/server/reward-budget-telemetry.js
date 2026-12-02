'use strict';

// Trusted accepted-operation telemetry. These quantities are evidence for a
// reward policy, never wallets or item custody. Losing attribution loses only
// eligibility for a discount, never owned money or items.
const crypto = require('node:crypto');
const MICRO = 1000000, MINUTE = 60000, MAX_RESOURCES = 64;
const copy = value => structuredClone(value);
function whole(n, label = 'quantity') {
  if (!Number.isSafeInteger(n) || n < 0) throw new TypeError(`Invalid reward telemetry ${label}`);
  return n;
}
function add(a, b) { return whole(whole(a) + whole(b)); }
function id(value) {
  if (typeof value !== 'string' || !value.length || value.length > 160 || /[\u0000-\u001f\u007f]/u.test(value))
    throw new TypeError('Invalid trusted reward telemetry ID');
  return value;
}
const shard = value => crypto.createHash('sha256').update(id(value)).digest('hex').slice(0, 2);
const fraction = (value, qty, total) => Number(BigInt(whole(value)) * BigInt(whole(qty)) / BigInt(whole(total)));
function normalizeConfig(raw = {}) {
  const integer = (key, fallback, low, high) => Math.min(high, Math.max(low, Number.isSafeInteger(raw[key]) ? raw[key] : fallback));
  const profiles = {};
  for (const [key, input] of Object.entries(raw.profiles || {})) {
    id(key);
    const resources = [...new Set(input.resources || [])].map(id);
    if (resources.length > MAX_RESOURCES) throw new Error('Reward profile resources exceed bound');
    profiles[key] = { version: id(String(input.version || '1')), resources,
      minimumQtyMicros: Object.fromEntries(Object.entries(input.minimumQtyMicros || {}).map(([sku, qty]) => [id(sku), whole(qty)])),
      allowNoUse: input.allowNoUse === true };
    if (Object.keys(profiles[key].minimumQtyMicros).some(sku => !resources.includes(sku)))
      throw new Error('Reward profile minimum is not a registered resource');
  }
  if (Object.keys(profiles).length > 512) throw new Error('Reward profiles exceed bound');
  return Object.freeze({ profiles, maxRoutes: integer('maxRoutes', 512, 1, 512),
    maxOwners: integer('maxOwners', 32768, 1, 65536), maxGoods: integer('maxGoods', 64, 1, 128),
    maxCredits: integer('maxCredits', 16, 1, 64), maxFundingLots: integer('maxFundingLots', 32, 1, 64),
    bucketMinutes: integer('bucketMinutes', 15, 1, 60), maxBuckets: integer('maxBuckets', 16, 2, 16),
    minCompletions: integer('minCompletions', 10, 1, 1000), minObservationMinutes: integer('minObservationMinutes', 60, 1, 240),
    creditAgeMinutes: integer('creditAgeMinutes', 60, 1, 1440),
    profileHash: crypto.createHash('sha256').update(JSON.stringify(profiles)).digest('hex') });
}
function create() {
  return { version: 1, revision: 0, ownerCount: 0, cashOwnerCount: 0,
    ownerShards: {}, cashShards: {}, routes: {}, diagnostics: {} };
}
function pending(at) { return { from: at, uses: 0, resources: {}, cashServiceCost: 0,
  wearLiabilityMicros: 0, wearByKey: {}, incomeUsed: 0, unresolved: [] }; }
function owner(at) { return { at, sequence: 0, consumedHead: 0, goods: {}, funding: {},
  pending: pending(at), recentOps: [] }; }
function diag(state, code) {
  state.diagnostics = { ...state.diagnostics, [code]: add(state.diagnostics[code] || 0, 1) };
}
function start(raw) {
  const state = raw || create();
  if (state.version !== 1) throw new Error('Unsupported reward budget telemetry');
  return { ...state, revision: add(state.revision, 1) };
}
function writeOwner(state, key, at, cfg) {
  whole(at, 'time'); const s = shard(key), previous = state.ownerShards[s]?.[key];
  if (!previous && state.ownerCount >= cfg.maxOwners) { diag(state, 'owner-capacity'); return null; }
  const next = previous ? { ...previous, goods: { ...previous.goods }, funding: { ...previous.funding },
    pending: { ...previous.pending, resources: { ...previous.pending.resources }, wearByKey: { ...previous.pending.wearByKey },
      unresolved: [...previous.pending.unresolved] },
    recentOps: previous.recentOps.slice() } : owner(at);
  if (at < next.at) {
    if (!next.pending.unresolved.includes('owner-time-backwards')) next.pending.unresolved.push('owner-time-backwards');
    diag(state, 'owner-time-backwards');
  }
  next.at = Math.max(at, next.at); next.sequence = add(next.sequence, 1);
  state.ownerShards = { ...state.ownerShards, [s]: { ...state.ownerShards[s], [key]: next } };
  if (!previous) state.ownerCount++;
  return next;
}
function writeCash(state, key, at, cfg) {
  const s = shard(key), previous = state.cashShards[s]?.[key];
  if (!previous && state.cashOwnerCount >= cfg.maxOwners) { diag(state, 'cash-owner-capacity'); return null; }
  const next = previous ? { ...previous, credits: previous.credits.filter(row => at >= row.at
    && at - row.at <= cfg.creditAgeMinutes * MINUTE).map(row => ({ ...row })), recentOps: previous.recentOps.slice() }
    : { at, credits: [], recentOps: [] };
  if (at < next.at) { next.credits = []; diag(state, 'cash-time-backwards'); }
  next.at = Math.max(at, next.at);
  state.cashShards = { ...state.cashShards, [s]: { ...state.cashShards[s], [key]: next } };
  if (!previous) state.cashOwnerCount++;
  return next;
}
function remember(row, operationId) {
  if (!operationId) return false;
  id(operationId);
  if (row.recentOps.includes(operationId)) return true;
  row.recentOps.push(operationId); if (row.recentOps.length > 32) row.recentOps.shift(); return false;
}
function consumeCredit(cash, amount, at) {
  let left = whole(amount), used = 0;
  if (!cash) return 0;
  for (const row of cash.credits) if (row.at <= at && left) {
    const n = Math.min(left, row.amount); row.amount -= n; left -= n; used += n;
  }
  cash.credits = cash.credits.filter(row => row.amount); return used;
}
function fundingKey(sku, slot = 'bag') { return JSON.stringify([id(slot), id(sku)]); }
function fundingQty(actor, sku, slot = 'bag') {
  return (actor.funding[fundingKey(sku, slot)] || []).reduce((n, row) => add(n, row.qty), 0);
}
function reconcileFunding(state, actor, sku, qty, slot, cfg) {
  whole(qty);
  if (fundingQty(actor, sku, slot) === qty) return;
  const key = fundingKey(sku, slot);
  if (actor.funding[key]?.some(row => row.income)) diag(state, 'funding-snapshot-mismatch');
  delete actor.funding[key];
  if (qty) putFunding(state, actor, sku, [{ qty, income: 0 }], slot, cfg);
}
function takeFunding(actor, sku, qty, slot = 'bag') {
  const key = fundingKey(sku, slot), lots = (actor.funding[key] || []).map(row => ({ ...row }));
  const out = []; let left = whole(qty);
  for (const row of lots) if (left) {
    const n = Math.min(left, row.qty), income = fraction(row.income, n, row.qty);
    row.qty -= n; row.income -= income; left -= n; out.push({ qty: n, income });
  }
  actor.funding[key] = lots.filter(row => row.qty);
  if (!actor.funding[key].length) delete actor.funding[key];
  // Unknown opening/untracked units are real quantity barriers. They cannot
  // disappear from FIFO and let a later paid lot finance an earlier unit.
  if (left) out.push({ qty: left, income: 0 });
  return { lots: out, income: out.reduce((n, row) => add(n, row.income), 0) };
}
function putFunding(state, actor, sku, lots, slot, cfg) {
  const key = fundingKey(sku, slot), next = (actor.funding[key] || []).map(row => ({ ...row }));
  for (const row of lots.filter(row => row.qty)) {
    whole(row.qty); whole(row.income);
    const last = next.at(-1);
    if (last && !last.income && !row.income) last.qty = add(last.qty, row.qty);
    else next.push({ ...row });
  }
  const count = Object.values(actor.funding).reduce((n, rows) => n + rows.length, 0)
    - (actor.funding[key]?.length || 0) + next.length;
  if (count > cfg.maxFundingLots) { delete actor.funding[key]; diag(state, 'funding-capacity'); return; }
  if (next.length) actor.funding[key] = next;
}
function recordGoods(raw, input, cfg = normalizeConfig()) {
  const state = start(raw), actor = writeOwner(state, input.ownerKey, input.at, cfg);
  if (!actor) return state;
  const sku = id(input.id), before = whole(input.beforeQty), after = whole(input.afterQty), grant = whole(input.pveGrantedQty || 0);
  if (grant > Math.max(0, after - before)) throw new Error('PvE grant exceeds actual received quantity');
  if (remember(actor, input.operationId)) return raw || state;
  if (!actor.goods[sku] && Object.keys(actor.goods).length >= cfg.maxGoods) { diag(state, 'goods-capacity'); return state; }
  const old = actor.goods[sku];
  let eligible = old?.qty === before ? old.eligible : 0;
  if (old && old.qty !== before) diag(state, 'goods-snapshot-mismatch');
  if (after < before) {
    eligible = Math.max(0, eligible - (before - after));
    if (!input.fundingMoved && fundingQty(actor, sku, input.slot || 'bag') !== after) {
      reconcileFunding(state, actor, sku, before, input.slot || 'bag', cfg);
      takeFunding(actor, sku, before - after, input.slot || 'bag');
    }
  } else if (after > before && fundingQty(actor, sku, input.slot || 'bag') !== after) {
    reconcileFunding(state, actor, sku, before, input.slot || 'bag', cfg);
    putFunding(state, actor, sku, [{ qty: after - before, income: 0 }], input.slot || 'bag', cfg);
  }
  reconcileFunding(state, actor, sku, after, input.slot || 'bag', cfg);
  if (after) actor.goods[sku] = { qty: after, eligible: Math.min(after, add(eligible, grant)) };
  else delete actor.goods[sku];
  return state;
}
function recordUse(raw, input, cfg = normalizeConfig()) {
  const state = start(raw), actor = writeOwner(state, input.ownerKey, input.at, cfg);
  if (!actor) return state;
  if (remember(actor, input.acceptedOperationId)) return raw || state;
  if ((input.unresolved || []).length > 8) throw new Error('Reward use diagnostics exceed bound');
  for (const code of input.unresolved || []) if (!actor.pending.unresolved.includes(id(code))) {
    if (actor.pending.unresolved.length < 16) actor.pending.unresolved.push(code);
    else diag(state, 'use-diagnostic-capacity');
  }
  actor.pending.uses = add(actor.pending.uses, 1);
  actor.pending.cashServiceCost = add(actor.pending.cashServiceCost, whole(input.cashServiceCost || 0));
  recordWear(state, actor, input);
  for (const row of input.items || []) {
    const sku = id(row.id), qty = whole(row.qty);
    if (!Object.hasOwn(actor.pending.resources, sku) && Object.keys(actor.pending.resources).length >= MAX_RESOURCES) {
      if (!actor.pending.unresolved.includes('resource-capacity')) actor.pending.unresolved.push('resource-capacity');
      diag(state, 'resource-capacity'); continue;
    }
    actor.pending.resources[sku] = add(actor.pending.resources[sku] || 0, qty);
    actor.pending.incomeUsed = add(actor.pending.incomeUsed, takeFunding(actor, sku, qty, row.slot || 'bag').income);
  }
  return state;
}
function recordWear(state, actor, input) {
  const p = actor.pending, increase = whole(input.wearLiabilityMicros || 0), settled = whole(input.wearSettledMicros || 0);
  const key = input.wearKey === undefined ? null : id(input.wearKey);
  if (settled && key) {
    const known = p.wearByKey[key] || 0, retired = Math.min(known, settled);
    p.wearLiabilityMicros -= retired;
    if (known > retired) p.wearByKey[key] = known - retired; else delete p.wearByKey[key];
  }
  p.wearLiabilityMicros = add(p.wearLiabilityMicros, increase);
  if (increase && key) {
    if (Object.hasOwn(p.wearByKey, key) || Object.keys(p.wearByKey).length < 16)
      p.wearByKey[key] = add(p.wearByKey[key] || 0, increase);
    else {
      if (!p.unresolved.includes('wear-asset-capacity')) p.unresolved.push('wear-asset-capacity');
      diag(state, 'wear-asset-capacity');
    }
  }
}
function moveFunding(raw, input, cfg = normalizeConfig()) {
  const state = start(raw), actor = writeOwner(state, input.ownerKey, input.at, cfg);
  if (!actor) return state;
  if (remember(actor, input.operationId)) return raw || state;
  if (input.fromQty === undefined || input.toQty === undefined) {
    delete actor.funding[fundingKey(input.id, input.fromSlot || 'bag')];
    delete actor.funding[fundingKey(input.id, input.toSlot)];
    diag(state, 'funding-transfer-snapshot-missing'); return state;
  }
  if (whole(input.qty) > whole(input.fromQty)) throw new Error('Funding movement exceeds actual source quantity');
  reconcileFunding(state, actor, input.id, input.fromQty, input.fromSlot || 'bag', cfg);
  reconcileFunding(state, actor, input.id, whole(input.toQty), input.toSlot, cfg);
  const moved = takeFunding(actor, input.id, whole(input.qty), input.fromSlot || 'bag');
  putFunding(state, actor, input.id, moved.lots, input.toSlot, cfg); return state;
}
function recordCashSpend(raw, input, cfg = normalizeConfig()) {
  const state = start(raw), actor = writeOwner(state, input.ownerKey, input.at, cfg);
  const bank = writeCash(state, input.cashOwnerKey, input.at, cfg);
  if (bank && remember(bank, input.operationId)) return raw || state;
  const amount = whole(input.amount), used = consumeCredit(bank, amount, input.at);
  if (!actor) return state;
  if (input.purpose === 'supplyPurchase') {
    const rows = input.resourceRows || [];
    if (rows.reduce((n, row) => add(n, whole(row.totalCost)), 0) !== amount) throw new Error('Supply purchase costs do not match actual debit');
    let left = used;
    for (const row of rows) {
      const income = Math.min(left, row.totalCost); left -= income;
      if (row.beforeQty === undefined) {
        delete actor.funding[fundingKey(row.id)]; diag(state, 'purchase-snapshot-missing'); continue;
      }
      reconcileFunding(state, actor, row.id, whole(row.beforeQty), 'bag', cfg);
      putFunding(state, actor, row.id, [{ qty: whole(row.qty), income }], 'bag', cfg);
    }
  } else if (input.purpose === 'service') {
    recordWear(state, actor, { wearKey: input.wearKey, wearSettledMicros: input.wearSettledMicros });
    actor.pending.cashServiceCost = add(actor.pending.cashServiceCost, amount);
    actor.pending.incomeUsed = add(actor.pending.incomeUsed, used);
  }
  return state;
}
function recordSale(raw, input, cfg = normalizeConfig()) {
  const state = start(raw), actor = writeOwner(state, input.ownerKey, input.at, cfg);
  const bank = writeCash(state, input.cashOwnerKey, input.at, cfg);
  if (!actor || !bank) return state;
  if (remember(bank, input.operationId)) return raw || state;
  let net = 0;
  for (const row of input.rows || []) {
    const sku = id(row.id), before = whole(row.beforeQty), qty = whole(row.qty), paid = whole(row.paid);
    const issued = whole(row.issued), transferred = whole(row.transferred), costs = whole(row.attributedSaleCosts || 0);
    if (qty > before || (!qty && paid) || paid !== add(issued, transferred)) throw new Error('Sale differs from actual owned quantity/cash flow');
    const old = actor.goods[sku], eligible = old?.qty === before ? old.eligible : 0;
    if (old && old.qty !== before) diag(state, 'goods-snapshot-mismatch');
    const eligibleSold = Math.max(0, qty - (before - eligible));
    const eligiblePaid = qty ? fraction(paid, eligibleSold, qty) : 0;
    // Costs here are atomic costs of this trade only. Earlier maintenance is
    // separately recorded by recordCashSpend(service), never deducted again.
    net = add(net, Math.max(0, eligiblePaid - costs));
    if (costs > paid) {
      const loss = costs - paid, used = consumeCredit(bank, loss, input.at);
      actor.pending.cashServiceCost = add(actor.pending.cashServiceCost, loss);
      actor.pending.incomeUsed = add(actor.pending.incomeUsed, used);
    }
    if (before === qty) delete actor.goods[sku];
    else if (old || Object.keys(actor.goods).length < cfg.maxGoods)
      actor.goods[sku] = { qty: before - qty, eligible: eligible - eligibleSold };
    else diag(state, 'goods-capacity');
    reconcileFunding(state, actor, sku, before, 'bag', cfg); takeFunding(actor, sku, qty);
  }
  if (net) {
    if (bank.credits.length >= cfg.maxCredits) {
      // Merge paid cash from this account; retain latest availability so no
      // receipt can finance an earlier expense. Quantity is not discarded.
      const amount = bank.credits.reduce((n, row) => add(n, row.amount), net);
      bank.credits = [{ at: input.at, amount }];
    } else bank.credits.push({ at: input.at, amount: net });
  }
  if (input.spendableMarksAfter !== undefined) {
    let capacity = whole(input.spendableMarksAfter);
    bank.credits = bank.credits.flatMap(row => { const amount = Math.min(row.amount, capacity); capacity -= amount;
      return amount ? [{ ...row, amount }] : []; });
  }
  return state;
}
function captureActivity(raw, input, cfg = normalizeConfig()) {
  const state = start(raw), routeKey = id(input.routeKey), profileKey = id(input.profileKey), at = whole(input.now);
  const profile = cfg.profiles[profileKey], reasons = [], current = [];
  const routeProfileHash = crypto.createHash('sha256').update(JSON.stringify(profile || null)).digest('hex');
  const actorKeys = [...new Set((input.ownerKeys || []).map(id))];
  if (!actorKeys.length) reasons.push('participants-missing');
  for (const key of actorKeys) {
    const actor = writeOwner(state, key, at, cfg);
    if (!actor) { reasons.push('owner-capacity'); continue; }
    const p = actor.pending;
    reasons.push(...p.unresolved);
    if (!p.uses && !profile?.allowNoUse) reasons.push('accepted-use-missing');
    if (profile && Object.keys(p.resources).some(sku => !profile.resources.includes(sku))) reasons.push('resource-unclassified');
    current.push({ ownerKey: key, fromHead: actor.consumedHead, throughHead: actor.sequence,
      uses: p.uses, resources: copy(p.resources), cashServiceCost: p.cashServiceCost,
      wearLiabilityMicros: p.wearLiabilityMicros, confirmedNetIncomeConsumed: p.incomeUsed });
    actor.consumedHead = actor.sequence; actor.pending = pending(at);
  }
  const routeId = JSON.stringify([routeKey, profileKey]), period = cfg.bucketMinutes * MINUTE;
  let route = state.routes[routeId];
  if (!route && Object.keys(state.routes).length >= cfg.maxRoutes) reasons.push('route-capacity');
  else {
    let buckets = route?.profileHash === routeProfileHash ? route.buckets.filter(row => row.at >= at - period * cfg.maxBuckets).map(copy) : [];
    if (buckets.length && at - buckets.at(-1).through > period * 2) {
      buckets = []; reasons.push('route-observation-gap');
    }
    const slot = Math.floor(at / period); let bucket = buckets.at(-1);
    if (!bucket || bucket.slot !== slot) { bucket = { slot, at, through: at, completions: 0, resources: {}, uses: 0 }; buckets.push(bucket); }
    bucket.through = at; bucket.completions = add(bucket.completions, 1);
    for (const row of current) {
      bucket.uses = add(bucket.uses, row.uses);
      for (const [sku, qty] of Object.entries(row.resources)) bucket.resources[sku] = add(bucket.resources[sku] || 0, qty);
    }
    if (buckets.length > cfg.maxBuckets) buckets.shift();
    route = { profileHash: routeProfileHash, buckets };
    state.routes = { ...state.routes, [routeId]: route };
  }
  const buckets = route?.buckets || [], completedActivities = buckets.reduce((n, row) => add(n, row.completions), 0);
  const from = buckets[0]?.at ?? at;
  if (!profile) reasons.push('profile-unregistered');
  if (completedActivities < cfg.minCompletions || at - from < cfg.minObservationMinutes * MINUTE) reasons.push('route-warming-up');
  return { state, proof: { version: 1, eventId: id(input.eventId), routeKey, profileKey,
    profileVersion: profile?.version || '', profileHash: cfg.profileHash, at, from, through: at,
    completedActivities, current, minimumQtyMicros: profile?.minimumQtyMicros || {},
    reasons: [...new Set(reasons)], complete: reasons.length === 0 } };
}
function normalizeState(raw, cfg = normalizeConfig()) {
  if (raw == null) return create();
  if (raw.version !== 1) throw new Error('Unsupported reward budget telemetry');
  const state = copy(raw);
  for (const key of ['revision', 'ownerCount', 'cashOwnerCount']) whole(state[key]);
  if (state.ownerCount > cfg.maxOwners || state.cashOwnerCount > cfg.maxOwners || Object.keys(state.routes).length > cfg.maxRoutes)
    throw new Error('Reward telemetry exceeds bounds');
  let actors = 0, banks = 0;
  for (const rows of Object.values(state.ownerShards)) for (const actor of Object.values(rows)) {
    actors++; whole(actor.at); whole(actor.sequence); whole(actor.consumedHead);
    actor.pending.wearByKey ||= {};
    if (Object.keys(actor.goods).length > cfg.maxGoods || actor.recentOps.length > 32
      || Object.keys(actor.pending.resources).length > MAX_RESOURCES || actor.pending.unresolved.length > 16
      || Object.keys(actor.pending.wearByKey).length > 16
      || Object.values(actor.funding).reduce((n, lots) => n + lots.length, 0) > cfg.maxFundingLots)
      throw new Error('Reward actor telemetry exceeds bounds');
    for (const row of Object.values(actor.goods)) { whole(row.qty); whole(row.eligible); if (row.eligible > row.qty) throw new Error('Invalid eligible goods'); }
    for (const lots of Object.values(actor.funding)) for (const row of lots) { whole(row.qty); whole(row.income); }
    for (const qty of Object.values(actor.pending.resources)) whole(qty);
    for (const field of ['cashServiceCost', 'wearLiabilityMicros', 'incomeUsed', 'uses', 'from']) whole(actor.pending[field]);
    if (Object.entries(actor.pending.wearByKey).reduce((n, [key, qty]) => { id(key); return add(n, whole(qty)); }, 0)
      > actor.pending.wearLiabilityMicros) throw new Error('Reward wear assets exceed actual pending liability');
    if (actor.consumedHead > actor.sequence || actor.pending.from > actor.at) throw new Error('Invalid reward telemetry operation head');
    actor.recentOps.forEach(id); actor.pending.unresolved.forEach(id);
  }
  for (const rows of Object.values(state.cashShards)) for (const bank of Object.values(rows)) {
    banks++; whole(bank.at);
    if (bank.credits.length > cfg.maxCredits || bank.recentOps.length > 32) throw new Error('Reward cash telemetry exceeds bounds');
    for (const row of bank.credits) { whole(row.at); whole(row.amount); }
    bank.recentOps.forEach(id);
  }
  if (actors !== state.ownerCount || banks !== state.cashOwnerCount) throw new Error('Reward telemetry owner counts differ');
  for (const route of Object.values(state.routes)) {
    if (route.buckets.length > cfg.maxBuckets) throw new Error('Reward route history exceeds bound');
    for (const row of route.buckets) { whole(row.at); whole(row.through); whole(row.slot); whole(row.completions); whole(row.uses);
      for (const qty of Object.values(row.resources)) whole(qty); }
  }
  if (state.incomeAttribution) state.incomeAttribution = require('./reward-income-attribution').normalizeState(state.incomeAttribution, cfg);
  return state;
}
module.exports = { MICRO, MAX_RESOURCES, normalizeConfig, normalizeState, recordGoods, recordUse, recordSale,
  recordCashSpend, moveFunding, captureActivity };
