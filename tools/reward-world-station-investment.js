'use strict';

// A bounded opt-in builder policy. Native inventories, plots and monetary
// adapters retain all custody. This sidecar never issues goods or money.
const crypto = require('node:crypto');
const path = require('node:path');
const nativePlots = require('../src/server/crafting-plots');
const nativeAuction = require('../src/server/faction-market');
const VERSION = 1;
const STATIONS = ['tool_bench', 'chem_station', 'ammo_bench'];
const SEED = Object.freeze({ metalBar: 5, chemicals: 16, medicine: 4 });
const REPAIR_PLAN = Object.freeze({ id: 'repair-chain-v1', version: 1,
  stations: Object.freeze([...STATIONS, 'repair_bench']),
  seed: Object.freeze({ ...SEED, electronics: 3 }),
  basketItems: Object.freeze(['metalBar', 'chemicals', 'medicine', 'electronics']) });
const DEFAULT_PLAN = Object.freeze({ stations: STATIONS, seed: SEED,
  basketItems: Object.freeze(['metalBar', 'chemicals', 'medicine']) });
function planOf(world) {
  if (world.options?.investmentPlan === undefined) return DEFAULT_PLAN;
  if (world.options.investmentPlan === REPAIR_PLAN.id) return REPAIR_PLAN;
  throw new TypeError('Invalid investment plan');
}
const frames = new WeakMap(), spendTokens = new WeakMap();
const clone = value => structuredClone(value);
const fail = reason => ({ ok: false, reason });
const whole = (value, name, min = 0) => {
  if (!Number.isSafeInteger(value) || value < min) throw new TypeError(`Invalid investment ${name}`);
  return value;
};
const identifier = (value, name) => {
  if (typeof value !== 'string' || !/^[a-zA-Z0-9_-]{1,96}$/.test(value) || Object.hasOwn(Object.prototype, value))
    throw new TypeError(`Invalid investment ${name}`);
  return value;
};
const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const keys = (value, allowed, name) => {
  if (!value || typeof value !== 'object' || Array.isArray(value)
    || Object.keys(value).sort().join() !== [...allowed].sort().join()) throw new TypeError(`Invalid investment ${name} shape`);
};
const enabled = world => world.options?.investmentMode === 'bootstrap-t1';
const ownerOf = (world, owner) => world.agents.get(typeof owner === 'string' ? owner : owner?.id);
const pendingTag = pending => pending?.investment;

function createAdapter({ api, stations = require('./reward-world-station-plots'), activities = require('./reward-world-activities') }) {
  const state = world => world.investment;
  const founder = world => ownerOf(world, state(world)?.founderId || world.options.investmentFounderId);
  const held = (world, sku) => founder(world)?.inventory.get(sku) || 0;
  const terminal = project => ['completed', 'failed'].includes(project?.status);
  const owns = (world, owner) => enabled(world) && ownerOf(world, owner)?.id === state(world)?.founderId && !terminal(state(world));
  const target = (world, station) => state(world).targets.find(row => row.station === station);
  const actualPlot = (world, row) => row.plotId && world.activities?.plots?.plots?.[row.plotId];
  function emit(world, input) {
    const txnId = `world_tx_${whole(world.sequence + 1, 'event sequence', 1)}`;
    world.sequence++;
    const event = { id: txnId, txnId, at: world.now, hour: world.hour, kind: 'investment',
      projectId: state(world).id, agentId: state(world).founderId, ...input };
    if (world.events.length < world.options.maxEventsPerHour) world.events.push(event);
    else world.eventsDropped++;
    return event;
  }
  function validateOptions(world) {
    const o = world.options;
    planOf(world);
    if (o.investmentMode === undefined || o.investmentMode === 'none') {
      if (o.investmentPlan !== undefined) throw new TypeError('Investment plan requires bootstrap-t1 mode');
      return;
    }
    if (!enabled(world)) throw new TypeError('Invalid investment mode');
    for (const [key, value] of Object.entries({ sourceMode: 'authored', strategyMode: 'maintained',
      progressionMode: 'native', stationAccessMode: 'native-plots', clockMode: 'native', intentMode: 'persistent' }))
      if (o[key] !== value) throw new TypeError(`Investment requires ${key}=${value}`);
    identifier(o.investmentFounderId, 'founder'); identifier(o.investmentCityLocationId, 'city');
    whole(o.investmentMaxOwnCash, 'own cash cap');
    whole(o.investmentPollMs, 'poll interval', 1);
    if (o.investmentPollMs > api.HOUR) throw new TypeError('Investment poll exceeds personal scheduler horizon');
    const actor = world.agents.get(o.investmentFounderId);
    if (!actor || actor.role !== 'producer') throw new TypeError('Investment founder must be an actual producer');
    if (!stations.cityIds(world.catalogs).includes(o.investmentCityLocationId)
      || !stations.budgetLocation(world, o.investmentCityLocationId)) throw new TypeError('Investment city unavailable');
    if (o.investmentShareStationRefs !== undefined && typeof o.investmentShareStationRefs !== 'boolean')
      throw new TypeError('Invalid investment shared station references');
    if (o.investmentShareStationRefs === true && (o.investmentCityLocationId !== o.budgetMarketHubLocationId
      || o.investmentActorsSameCity !== true)) throw new TypeError('Shared investment stations require declared same-city market access');
  }
  function initialize(world) {
    validateOptions(world); if (!enabled(world)) return;
    if (world.investment !== undefined) throw new Error('Investment already initialized');
    const actor = world.agents.get(world.options.investmentFounderId), plan = planOf(world);
    if (actor.wallet < world.options.investmentMaxOwnCash) throw new Error('Investment cap exceeds initial owned wallet');
    if (actor.productionIntents?.active || world.pendingActions[actor.id]) throw new Error('Investment conflicts with existing personal parent');
    world.investment = { version: VERSION, ...(plan === REPAIR_PLAN ? { planId: plan.id, planVersion: plan.version } : {}), id: `investment_${digest(plan === REPAIR_PLAN ? [plan.id, plan.version, actor.id, world.options.investmentCityLocationId, world.now] : [actor.id, world.options.investmentCityLocationId, world.now]).slice(0, 32)}`,
      founderId: actor.id, cityLocationId: world.options.investmentCityLocationId, openedAt: world.now,
      maxOwnCash: world.options.investmentMaxOwnCash, grossDebited: 0, costHead: 0, actionHead: 0,
      status: 'working', phase: 'seed', reason: null, nextRetryAt: null, pending: null,
      targets: plan.stations.map(station => ({ station, status: 'unselected', plotId: null, objectId: null,
        bidAt: null, bidEndsAt: null, bidAmount: 0, buildReceiptId: null, builtAt: null })),
      metrics: { actions: 0, pendingStarted: 0, completedChildren: 0, purchases: 0, purchasedQty: 0,
        gatheredQty: 0, craftedQty: 0, bids: 0, builds: 0, settled: 0, lostBids: 0 },
      purchases: Object.fromEntries(Object.keys(plan.seed).map(sku => [sku, { qty: 0, paid: 0 }])),
      cashBySource: {} };
  }
  function restore(world) {
    validateOptions(world); if (!enabled(world)) {
      if (world.investment !== undefined) throw new TypeError('Investment state without active mode');
      return;
    }
    const s = state(world), plan = planOf(world);
    keys(s, ['version', ...(plan === REPAIR_PLAN ? ['planId', 'planVersion'] : []), 'id', 'founderId', 'cityLocationId', 'openedAt', 'maxOwnCash', 'grossDebited', 'costHead',
      'actionHead', 'status', 'phase', 'reason', 'nextRetryAt', 'pending', 'targets', 'metrics', 'purchases', 'cashBySource'], 'project');
    if (!s || s.version !== VERSION || s.founderId !== world.options.investmentFounderId
      || s.cityLocationId !== world.options.investmentCityLocationId || s.maxOwnCash !== world.options.investmentMaxOwnCash)
      throw new TypeError('Investment saved identity mismatch');
    if (plan === REPAIR_PLAN && (s.planId !== plan.id || s.planVersion !== plan.version))
      throw new TypeError('Investment saved plan mismatch');
    identifier(s.id, 'project'); whole(s.openedAt, 'opening time');
    for (const key of ['grossDebited', 'costHead', 'actionHead']) whole(s[key], key);
    if (s.openedAt > world.now || s.grossDebited > s.maxOwnCash || !['working', 'waiting', 'blocked', 'failed', 'completed'].includes(s.status)
      || !['seed', 'first-basket', 'tool-auction', 'refine', 'second-baskets', 'second-auctions', 'complete'].includes(s.phase)
      || s.reason !== null && (typeof s.reason !== 'string' || s.reason.length > 160)) throw new TypeError('Invalid investment saved phase');
    if (s.nextRetryAt !== null) whole(s.nextRetryAt, 'next retry time');
    if (s.status === 'blocked' && s.nextRetryAt === null) throw new TypeError('Missing investment retry deadline');
    if (!Array.isArray(s.targets) || s.targets.length !== plan.stations.length || s.targets.some((row, i) => row.station !== plan.stations[i]))
      throw new TypeError('Invalid investment saved targets');
    for (const row of s.targets) {
      keys(row, ['station', 'status', 'plotId', 'objectId', 'bidAt', 'bidEndsAt', 'bidAmount', 'buildReceiptId', 'builtAt'], 'target');
      if (!['unselected', 'bidding', 'leased', 'built', 'lost'].includes(row.status)) throw new TypeError('Invalid investment target status');
      whole(row.bidAmount, 'bid amount');
      for (const key of ['bidAt', 'bidEndsAt', 'builtAt']) if (row[key] !== null) whole(row[key], key);
      if (row.status !== 'unselected' && (typeof row.plotId !== 'string' || typeof row.objectId !== 'string'
        || row.plotId !== nativePlots.plotIdFor(s.cityLocationId, row.objectId) || !row.bidAmount)) throw new TypeError('Invalid investment target identity');
      if (row.status === 'built' && (!row.buildReceiptId || row.builtAt === null)) throw new TypeError('Missing investment build receipt');
      if (row.status === 'built') {
        const plot = actualPlot(world, row), receipt = world.activities?.receipts?.[row.buildReceiptId];
        if (!plot || plot.station !== row.station || receipt?.kind !== 'plotBuild' || receipt.agentId !== s.founderId)
          throw new TypeError('Investment build facts unconfirmed');
        refFor(world, row);
      }
    }
    keys(s.metrics, ['actions', 'pendingStarted', 'completedChildren', 'purchases', 'purchasedQty', 'gatheredQty',
      'craftedQty', 'bids', 'builds', 'settled', 'lostBids'], 'counters');
    for (const n of Object.values(s.metrics)) whole(n, 'counter');
    if (!s.purchases || Object.keys(s.purchases).sort().join() !== Object.keys(plan.seed).sort().join()) throw new TypeError('Invalid investment purchase rows');
    for (const [sku, row] of Object.entries(s.purchases)) {
      keys(row, ['qty', 'paid'], 'purchase'); whole(row.qty, 'purchased qty'); whole(row.paid, 'purchase payment');
      if (row.qty > plan.seed[sku]) throw new TypeError('Investment seed quantity exceeded');
    }
    if (!s.cashBySource || Array.isArray(s.cashBySource) || Object.keys(s.cashBySource).length > 16) throw new TypeError('Unbounded investment cash sources');
    let cash = 0; for (const [source, n] of Object.entries(s.cashBySource)) {
      if (!/^[a-zA-Z0-9_-]{1,64}$/.test(source)) throw new TypeError('Invalid saved investment cash source');
      cash += whole(n, 'source payment');
    }
    if (!Number.isSafeInteger(cash) || cash !== s.grossDebited) throw new TypeError('Investment cash totals mismatch');
    const acceptedKnownPayments = s.targets.reduce((n, row) => n + row.bidAmount, 0)
      + Object.values(s.purchases).reduce((n, row) => n + row.paid, 0);
    if (!Number.isSafeInteger(acceptedKnownPayments) || acceptedKnownPayments > s.grossDebited)
      throw new TypeError('Investment accepted payments exceed recorded gross debits');
    if (s.pending) {
      keys(s.pending, ['actionId', 'kind', 'finishAt'], 'pending');
      const child = world.pendingActions[s.founderId], tag = pendingTag(child);
      if (!child || !tag || tag.projectId !== s.id || tag.actionId !== s.pending.actionId
        || child.finishAt !== s.pending.finishAt || child.kind !== s.pending.kind || child.agentId !== s.founderId
        || !['gather', 'craft'].includes(child.kind) || tag.kind !== child.kind || tag.itemId !== child.args.id
        || tag.actionId !== `investment_action_${s.actionHead}`
        || Object.keys(tag).some(key => !['projectId', 'actionId', 'kind', 'itemId', 'batches'].includes(key))
        || child.kind === 'craft' && tag.batches !== (child.args.options.batches ?? 1)) throw new TypeError('Investment pending child mismatch');
    }
    for (const child of Object.values(world.pendingActions)) if (child.investment
      && (child.agentId !== s.founderId || !s.pending)) throw new TypeError('Stray investment pending tag');
    if (s.status === 'completed' && (s.phase !== 'complete' || s.targets.some(row => row.status !== 'built')))
      throw new TypeError('Incomplete investment marked completed');
  }
  function allowance(world, owner) {
    const a = ownerOf(world, owner);
    return owns(world, owner) ? Math.min(a.wallet, state(world).maxOwnCash - state(world).grossDebited) : a?.wallet || 0;
  }
  function withFrame(world, owner, context, fn) {
    const s = state(world), actor = ownerOf(world, owner);
    if (!s || actor?.id !== s.founderId || context.projectId !== s.id || typeof context.actionId !== 'string')
      throw new TypeError('Invalid investment action frame');
    const previous = frames.get(world);
    frames.set(world, Object.freeze({ ...context, ownerId: actor.id }));
    try { return fn(); } finally { if (previous) frames.set(world, previous); else frames.delete(world); }
  }
  function copyFrame(from, to) { if (frames.has(from)) frames.set(to, frames.get(from)); }
  function planSpend(world, owner, amount, source) {
    if (!owns(world, owner)) return null;
    whole(amount, 'accepted debit'); const frame = frames.get(world), s = state(world);
    if (!frame || frame.ownerId !== s.founderId) return fail('investment-action-frame-required');
    if (amount > allowance(world, owner)) return fail('investment-own-cash-cap');
    const sourceId = typeof source === 'string' ? source : source?.id;
    if (typeof sourceId !== 'string' || !/^[a-zA-Z0-9_-]{1,64}$/.test(sourceId)) throw new TypeError('Invalid investment cash source');
    if (!Object.hasOwn(s.cashBySource, sourceId) && Object.keys(s.cashBySource).length >= 16) throw new TypeError('Investment cash source limit');
    const token = Object.freeze({ ok: true, amount });
    spendTokens.set(token, { world, projectId: s.id, actionId: frame.actionId, head: s.costHead, before: s.grossDebited, amount, sourceId });
    return token;
  }
  function commitSpend(world, owner, token) {
    if (token == null) return;
    const p = spendTokens.get(token), s = state(world), frame = frames.get(world);
    if (!p || p.world !== world || p.projectId !== s?.id || p.actionId !== frame?.actionId
      || ownerOf(world, owner)?.id !== s.founderId || p.head !== s.costHead || p.before !== s.grossDebited)
      throw new TypeError('Untrusted investment debit capability');
    spendTokens.delete(token);
    s.grossDebited = whole(s.grossDebited + p.amount, 'gross debit total'); s.costHead++;
    s.cashBySource[p.sourceId] = whole((s.cashBySource[p.sourceId] || 0) + p.amount, 'source debit total');
  }
  function reservePlan(world) {
    const wanted = {};
    for (const row of state(world).targets) if (row.status !== 'built')
      for (const [sku, n] of Object.entries(nativePlots.stationBuildCost(world.economy.plots, row.station))) wanted[sku] = (wanted[sku] || 0) + n;
    const futureBars = Math.max(0, (wanted.metalBar || 0) - held(world, 'metalBar'));
    const recipe = world.recipes.get('metalBar');
    if (recipe) {
      const batches = Math.ceil(futureBars / api.runtime.outputQty(recipe, founder(world).profile));
      for (const [sku, n] of Object.entries(recipe.inputs)) if (sku !== 'silver') wanted[sku] = (wanted[sku] || 0) + n * batches;
    }
    return wanted;
  }
  function retainedQty(world, owner, sku) {
    if (!owns(world, owner)) return 0;
    return Math.min(held(world, sku), reservePlan(world)[sku] || 0);
  }
  function canConsume(world, owner, rows, context = {}) {
    if (!owns(world, owner)) return { ok: true };
    const frame = frames.get(world), s = state(world);
    const matchingCraft = frame?.kind === 'craft' && context.kind === 'craft'
      && context.itemId === frame.itemId && context.batches === frame.batches;
    const matchingBuild = frame?.kind === 'build' && context.kind === 'consume' && context.source === 'station-construction';
    const approved = frame?.ownerId === s.founderId && frame.projectId === s.id && (matchingCraft || matchingBuild);
    let allowed = {};
    if (approved && frame.kind === 'craft') {
      const recipe = world.recipes.get(frame.itemId);
      if (recipe) allowed = Object.fromEntries(Object.entries(recipe.inputs).filter(([sku]) => sku !== 'silver').map(([sku, n]) => [sku, n * frame.batches]));
    }
    if (approved && frame.kind === 'build') allowed = nativePlots.stationBuildCost(world.economy.plots, frame.station) || {};
    const totals = new Map();
    for (const row of rows) totals.set(row.id, whole((totals.get(row.id) || 0) + whole(row.qty, 'removal qty', 1), 'removal total', 1));
    for (const [sku, n] of totals) {
      if (retainedQty(world, owner, sku) && (!approved || n > (allowed[sku] || 0))) return fail('investment-material-reserved');
    }
    return { ok: true };
  }
  function block(world, reason, retryAt) {
    const s = state(world), previousReason = s.reason;
    s.reason = String(reason).slice(0, 160);
    const exhausted = s.grossDebited >= s.maxOwnCash && /cash|cap/.test(s.reason);
    const unsupported = /native-refining-recipe-missing|production-parent-conflict/.test(s.reason);
    s.status = exhausted || unsupported ? 'failed' : 'blocked';
    s.nextRetryAt = s.status === 'failed' ? null : whole(retryAt || world.now + world.options.investmentPollMs, 'retry deadline', 1);
    if (previousReason !== s.reason) emit(world, { action: s.status, reason: s.reason });
    return { ...fail(s.reason), ...(s.nextRetryAt ? { retryAt: s.nextRetryAt, calendarWait: true } : {}) };
  }
  function nativeActivity(world, input) {
    const result = activities.applyHour(world, api, { worldActivities: { hourIndex: world.hour,
      events: [{ hour: world.hour, agentId: state(world).founderId, ...input }] } }).events[0];
    return result || fail('investment-native-activity-missing-result');
  }
  function refFor(world, row) {
    const object = stations.stationObjects(world, state(world).cityLocationId).find(object => object.interactive?.plotId === row.objectId
      && stations.matchesStation(world.catalogs, object, row.station));
    if (!object) throw new Error('Investment committed station object missing');
    return { locationId: state(world).cityLocationId, objectId: object.id, plotId: row.plotId };
  }
  function attach(world, row) {
    const ref = refFor(world, row), actors = world.options.investmentShareStationRefs === true ? [...world.agents.values()] : [founder(world)];
    for (const a of actors) a.stationRefs = { ...a.stationRefs, [row.station]: { ...ref } };
  }
  function perform(world, info, mutate) {
    const s = state(world), actionId = `investment_action_${s.actionHead + 1}`, before = s.grossDebited;
    const context = { projectId: s.id, actionId, ...info };
    const result = withFrame(world, s.founderId, context, mutate);
    if (result?.reason === 'transaction-aborted' || result?.reason === 'rejected' && result.error)
      throw new Error(result.error || 'Investment native transaction aborted');
    if (result?.pending) {
      const child = world.pendingActions[s.founderId];
      if (!child || !['gather', 'craft'].includes(child.kind)) throw new Error('Investment native pending child missing');
      child.investment = { ...context };
      state(world).pending = { actionId, kind: child.kind, finishAt: child.finishAt };
      state(world).actionHead++; state(world).metrics.pendingStarted++;
      if (state(world).grossDebited !== before) throw new Error('Investment pending admission spent cash');
      emit(world, { action: 'pending', actionId, nativeKind: child.kind, finishAt: child.finishAt, itemId: info.itemId });
      return result;
    }
    if (!result?.ok) return result;
    const expected = info.kind === 'purchase' ? result.paid : info.kind === 'bid' ? result.escrow
      : info.kind === 'craft' ? result.cashCost : info.kind === 'repair' ? result.cost : 0;
    if (state(world).grossDebited - before !== whole(expected || 0, 'native accepted payment')) throw new Error('investment-cash-hook-unconfirmed');
    state(world).actionHead++; state(world).metrics.actions++;
    state(world).status = 'working'; state(world).reason = null; state(world).nextRetryAt = null;
    emit(world, { action: info.kind, actionId, itemId: info.itemId, station: info.station,
      qty: result.qty || 0, actualDebited: expected || 0 });
    return result;
  }
  function buySeed(world, sku, need) {
    const orders = nativeAuction.bookSide(world.auction, sku, 'sell', world.now).filter(row => row.ownerCharacterId !== state(world).founderId);
    if (!orders.length) return block(world, `investment-missing-offer:${sku}`);
    const quote = orders[0], n = Math.min(need - held(world, sku), quote.qty, Math.floor(allowance(world, founder(world)) / quote.price));
    if (!n) return block(world, `investment-own-cash-unavailable:${sku}`);
    const result = perform(world, { kind: 'purchase', itemId: sku }, () => api.buyAuction(world, state(world).founderId, sku, n));
    if (!result.ok) return block(world, result.reason || 'investment-purchase-rejected');
    const p = state(world).purchases[sku]; p.qty += result.qty; p.paid += result.paid;
    state(world).metrics.purchases++; state(world).metrics.purchasedQty += result.qty; return result;
  }
  function gather(world, sku) {
    const result = perform(world, { kind: 'gather', itemId: sku }, () => api.gather(world, state(world).founderId, sku));
    if (result.retryAt && !result.pending) return block(world, result.reason, result.retryAt);
    if (!result.ok && !result.pending && !result.retryAt && result.reason !== 'insufficient-personal-time') return block(world, result.reason);
    if (result.ok) state(world).metrics.gatheredQty += result.qty || 0;
    return result;
  }
  function build(world, row) {
    const receipt = `investment_build_${digest([state(world).id, row.station]).slice(0, 32)}`;
    const result = perform(world, { kind: 'build', station: row.station }, () => nativeActivity(world,
      { id: receipt, kind: 'plotBuild', plotId: row.plotId, station: row.station }));
    if (!result.ok) return block(world, result.reason || result.error || 'investment-build-rejected');
    row = target(world, row.station); row.status = 'built'; row.builtAt = world.now; row.buildReceiptId = `event:${receipt}`;
    state(world).metrics.builds++; attach(world, row); return result;
  }
  function bid(world, row) {
    const s = state(world), used = new Set(s.targets.map(row => row.plotId).filter(Boolean));
    const city = stations.budgetLocation(world, s.cityLocationId);
    const lot = city.cityPlan.plots.filter(row => row.open).find(lot => {
      const id = nativePlots.plotIdFor(s.cityLocationId, lot.id), plot = world.activities?.plots?.plots?.[id];
      return !used.has(id) && (!plot || !plot.station && !plot.bid && !nativePlots.leaseActive(plot, world.now));
    });
    if (!lot) return block(world, 'investment-vacant-plot-unavailable');
    const plotId = nativePlots.plotIdFor(s.cityLocationId, lot.id), amount = nativePlots.minNextBid(world.activities?.plots?.plots?.[plotId], world.economy.plots);
    if (allowance(world, founder(world)) < amount) return block(world, 'investment-own-cash-unavailable:plot-bid');
    const result = perform(world, { kind: 'bid', station: row.station }, () => nativeActivity(world,
      { id: `investment_bid_${digest([s.id, row.station]).slice(0, 32)}`, kind: 'plotBid', locationId: s.cityLocationId, objectId: lot.id, amount }));
    if (!result.ok) return block(world, result.reason || result.error || 'investment-bid-rejected');
    row = target(world, row.station); const actual = world.activities.plots.plots[plotId];
    Object.assign(row, { status: 'bidding', plotId, objectId: lot.id, bidAt: actual.bid.at,
      bidEndsAt: actual.auctionEndsAt, bidAmount: actual.bid.amount }); state(world).metrics.bids++;
    return result;
  }
  function nextAt(world) {
    if (!enabled(world) || !state(world)) return null;
    const due = state(world).targets.filter(row => row.status === 'bidding').map(row => {
      const plot = actualPlot(world, row);
      return !plot?.bid || plot.bid.characterId !== state(world).founderId ? world.now : plot.auctionEndsAt;
    });
    return due.length ? Math.min(...due) : null;
  }
  function onClock(world) {
    if (!enabled(world) || nextAt(world) === null || nextAt(world) > world.now) return { ok: true, changed: false };
    return api.transaction(world, draft => {
      activities.applyHour(draft, api, { worldActivities: { hourIndex: draft.hour, events: [] } });
      const s = state(draft); let changed = false;
      for (const row of s.targets) if (row.status === 'bidding') {
        const plot = actualPlot(draft, row);
        if (plot?.bid?.characterId === s.founderId) { row.bidEndsAt = plot.auctionEndsAt; continue; }
        changed = true;
        if (nativePlots.leaseActive(plot, draft.now) && plot.lessee.characterId === s.founderId) {
          row.status = 'leased'; s.metrics.settled++; emit(draft, { action: 'leased', station: row.station, plotId: row.plotId, rent: row.bidAmount });
        } else { row.status = 'lost'; s.metrics.lostBids++; s.status = 'failed'; s.reason = 'investment-bid-lost';
          emit(draft, { action: 'lost-bid', station: row.station, plotId: row.plotId }); }
      }
      if (!['failed', 'blocked'].includes(s.status)) s.status = 'working';
      return { ok: true, changed };
    });
  }
  function actInside(world, owner) {
    let s = state(world);
    if (s.status === 'blocked' && s.nextRetryAt > world.now) return { ...fail(s.reason), retryAt: s.nextRetryAt, calendarWait: true };
    if (s.status === 'blocked') s.status = 'working';
    if (s.pending || world.pendingActions[s.founderId]) return { ok: false, pending: true, reason: 'action-pending', finishAt: world.pendingActions[s.founderId]?.finishAt };
    if (founder(world).productionIntents?.active) return block(world, 'investment-production-parent-conflict');
    for (const [sku, n] of Object.entries(planOf(world).seed)) if (s.phase === 'seed' && held(world, sku) < n) return buySeed(world, sku, n);
    if (s.phase === 'seed') s.phase = 'first-basket';
    const tool = target(world, 'tool_bench');
    if (tool.status === 'unselected') {
      if (held(world, 'wood') < 10) return gather(world, 'wood');
      s.phase = 'tool-auction'; return bid(world, tool);
    }
    if (tool.status === 'leased') return build(world, tool);
    const recipe = world.recipes.get('metalBar');
    if (!recipe) return block(world, 'investment-native-refining-recipe-missing');
    const wantedBars = s.targets.filter(row => row.status !== 'built')
      .reduce((n, row) => n + (nativePlots.stationBuildCost(world.economy.plots, row.station).metalBar || 0), 0);
    const batches = Math.ceil(Math.max(0, wantedBars - held(world, 'metalBar')) / api.runtime.outputQty(recipe, founder(world).profile));
    for (const [sku, n] of Object.entries(recipe.inputs)) if (sku !== 'silver' && held(world, sku) < n * batches) return gather(world, sku);
    if (tool.status === 'bidding') { s.status = 'waiting'; return { ok: false, reason: 'investment-auction-wait', retryAt: nextAt(world), calendarWait: true }; }
    if (tool.status !== 'built') return block(world, 'investment-tool-station-unavailable');
    if (batches > 0) {
      s.phase = 'refine';
      const result = perform(world, { kind: 'craft', itemId: 'metalBar', batches }, () => api.craft(world, s.founderId, 'metalBar', { batches }));
      if (!result.ok && !result.pending && result.reason !== 'insufficient-personal-time') return block(world, result.reason);
      if (result.ok) state(world).metrics.craftedQty += result.qty;
      return result;
    }
    s.phase = 'second-baskets';
    for (const sku of planOf(world).basketItems) {
      const required = s.targets.filter(row => row.status !== 'built').reduce((n, row) => n + (nativePlots.stationBuildCost(world.economy.plots, row.station)[sku] || 0), 0);
      if (held(world, sku) < required) return block(world, `investment-second-basket-missing:${sku}`);
    }
    s.phase = 'second-auctions';
    for (const row of s.targets.slice(1)) if (row.status === 'unselected') return bid(world, row);
    for (const row of s.targets.slice(1)) if (row.status === 'leased') return build(world, row);
    if (s.targets.every(row => row.status === 'built')) {
      s.status = 'completed'; s.phase = 'complete'; s.reason = null; emit(world, { action: 'completed' }); return { ok: true, completed: true };
    }
    s.status = 'waiting'; return { ok: false, reason: 'investment-auction-wait', retryAt: nextAt(world), calendarWait: true };
  }
  function act(world, owner) {
    if (!owns(world, owner)) return null;
    if (state(world).status === 'blocked' && state(world).nextRetryAt > world.now)
      return { ...fail(state(world).reason), retryAt: state(world).nextRetryAt, calendarWait: true };
    let outcome;
    const accepted = api.transaction(world, draft => { outcome = actInside(draft, owner);
      return outcome?.reason === 'transaction-aborted' ? outcome : { ok: true }; });
    return accepted.ok ? outcome : accepted;
  }
  function completePending(world, pending, mutate) {
    const tag = pendingTag(pending), s = state(world);
    if (!enabled(world) || !tag || tag.projectId !== s?.id || pending.agentId !== s.founderId
      || s.pending?.actionId !== tag.actionId || s.pending.finishAt !== pending.finishAt) throw new Error('Investment completion identity mismatch');
    let outcome;
    const accepted = api.transaction(world, draft => {
      const before = state(draft).grossDebited;
      outcome = withFrame(draft, s.founderId, tag, () => mutate(draft, s.founderId));
      if (!outcome?.ok) {
        if (!outcome?.nativePlotRefusal) return outcome;
        // The accepted child has spent its real time, but a current native
        // price/access/cap refusal must close its project child consistently.
        state(draft).pending = null; block(draft, outcome.reason);
        emit(draft, { action: 'child-refused', actionId: tag.actionId, nativeKind: pending.kind,
          itemId: tag.itemId, reason: outcome.reason });
        return { ok: true };
      }
      const expected = pending.kind === 'craft' ? outcome.cashCost : 0;
      if (state(draft).grossDebited - before !== whole(expected || 0, 'completion debit')) throw new Error('investment-cash-hook-unconfirmed');
      state(draft).pending = null; state(draft).metrics.completedChildren++; state(draft).metrics.actions++;
      state(draft).metrics[pending.kind === 'craft' ? 'craftedQty' : 'gatheredQty'] += outcome.qty || 0;
      emit(draft, { action: 'child-completed', actionId: tag.actionId, nativeKind: pending.kind, itemId: tag.itemId, qty: outcome.qty || 0, actualDebited: expected || 0 });
      return { ok: true };
    });
    return accepted.ok ? outcome : accepted;
  }
  function summary(world) {
    if (!enabled(world)) return { applicable: false, mode: world.options.investmentMode || 'none' };
    const s = state(world);
    return { applicable: true, mode: 'bootstrap-t1', ...(planOf(world) === REPAIR_PLAN ? { planId: s.planId, planVersion: s.planVersion } : {}), projectId: s.id, founderId: s.founderId, cityLocationId: s.cityLocationId,
      status: s.status, phase: s.phase, reason: s.reason, maxOwnCash: s.maxOwnCash, grossDebited: s.grossDebited,
      nextRetryAt: s.nextRetryAt, pollMs: world.options.investmentPollMs,
      remainingCashAllowance: allowance(world, s.founderId), cashBySource: clone(s.cashBySource), purchases: clone(s.purchases),
      targets: clone(s.targets), metrics: clone(s.metrics), nextAt: nextAt(world),
      retained: Object.entries(reservePlan(world)).map(([id]) => ({ id, qty: retainedQty(world, s.founderId, id) })).filter(row => row.qty),
      shareStationRefs: world.options.investmentShareStationRefs === true,
      scope: 'One declared T1 builder; native custody/cost/work, no pooling, upgrades, travel, price discovery or guaranteed completion',
      interpretation: 'Gross bid funding is counted once, settlement rent is not a second wallet spend; refunds do not restore project cap; waiting is calendar only' };
  }
  function sourceFiles() { return [...new Set([module.exports.candidateSourceFile || __filename, ...stations.sourceFiles(api.catalogs),
    path.resolve(__dirname, '../src/server/faction-market.js')])].sort(); }
  return { enabled, owns, validateOptions, initialize, restore, act, nextAt, onClock, allowance, retainedQty, canConsume,
    withFrame, copyFrame, planSpend, commitSpend, completePending, summary, sourceFiles };
}
module.exports = { createAdapter, enabled, candidateSourceFile: null };
