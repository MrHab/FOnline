'use strict';

// V3: separate durable owners, native books and event rewards. No pooled
// wallets, no implicit borrowing, no fabricated scavenging or balancing sinks.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const tiers = require('../src/server/kromka-tiers');
const reward = require('../src/server/reward-market');
const auction = require('../src/server/faction-market');
const bootstrap = require('../src/server/reward-auction-bootstrap');
const plots = require('../src/server/crafting-plots');
const gathering = require('../src/server/gathering');
const premium = require('../src/server/premium-rewards');
const flows = require('../src/server/economic-item-flows');
const { loadWorldEconomy } = require('../src/server/world-economy');
const { createRuntime } = require('./reward-world-runtime');
const budgetOperations = require('./reward-world-budget-operations');
const { createProgressionAdapter } = require('./reward-world-progression');
const productionIntents = require('./reward-world-intents');
let demandInstance;
function playerDemand() { return demandInstance ||= require('./reward-world-player-demand').createAdapter({api:module.exports}); }
const fundedProducerFrames = new WeakSet();
const fundedClaimFrames = new WeakSet();
const fundedDemand = world => world.options.demandMode === 'funded';
function playerDemandSummary(world) { return playerDemand().summary(world); }
const stationPlots=require('./reward-world-station-plots');
let investmentInstance;
const investing = world => world.options?.investmentMode === 'bootstrap-t1';
function investmentPolicy() { return investmentInstance ||= require('./reward-world-station-investment').createAdapter({api:module.exports,stations:stationPlots}); }
function investmentSummary(world) { return investing(world) ? investmentPolicy().summary(world) : {applicable:false}; }
function investmentRemoval(world, owner, rows, context) { return investing(world) ? investmentPolicy().canConsume(world,owner,rows,context) : {ok:true}; }
function queueInvestmentClock(world) {
  if (!investing(world) || !world.phaseState) return;
  const phase=world.phaseState, at=investmentPolicy().nextAt(world);
  const existing=phase.queue.filter(row=>row.investmentClock);
  const wanted=at!==null && at<=phase.through;
  if (wanted && at<world.now) throw new Error('Missed chronological investment clock');
  if (existing.length===(wanted?1:0) && (!wanted || existing[0].at===at)) return;
  const kept=phase.queue.filter(row=>!row.investmentClock);phase.queue.length=0;
  for(const row of kept)queuePush(phase.queue,row);
  if(wanted)queuePush(phase.queue,{at,order:-2,investmentClock:true});
}
let stationAdapter;const plotCraft=()=>stationAdapter ||= stationPlots.createAdapter({api:module.exports});
const ROOT = path.resolve(__dirname, '..'), HOUR = 3600000, START = 1780000000000;
const raw = JSON.parse(fs.readFileSync(path.join(ROOT, 'data/kromka/economy.json')));
const catalogs = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
const economy = loadWorldEconomy(path.join(ROOT, 'data/kromka/economy.json'));
const runtime = createRuntime(catalogs, economy, raw);
const items = new Map(catalogs.itemCatalog.items.map(row => [row.id, row]));
const recipes = new Map(catalogs.recipeCatalog.recipes.map(row => [row.output.id, row]));
const progression = createProgressionAdapter({ tierConfig: catalogs.config,
  items: catalogs.itemCatalog.items, recipes: catalogs.recipeCatalog.recipes, harvestXp: runtime.harvestXp });
const resourceManifestCache = new Map();
const resourceIndexes = new WeakMap();
function resourceNodes(world, itemId) {
  let index = resourceIndexes.get(world);
  if (!index || index.rows !== world.resources || index.length > world.resources.length)
    resourceIndexes.set(world, index = { rows: world.resources, length: 0, groups: new Map() });
  for (; index.length < world.resources.length; index.length++) {
    const node = world.resources[index.length], group = index.groups.get(node.itemId) || [];
    group.push(node); index.groups.set(node.itemId, group);
  }
  return index.groups.get(itemId) || [];
}
function pruneExpiredResourceDescriptors(world) {
  let kept = null, removed = 0;
  for (let i = 0; i < world.resources.length; i++) {
    const row = world.resources[i];
    const expired = Number.isSafeInteger(row.expiresAt) && row.expiresAt <= world.now;
    const unreserved = row.reserved === undefined || row.reserved === null || row.reserved === 0;
    // Permanent/renewable nodes and unfinished charged work are not garbage.
    if (expired && unreserved && row.respawnAt === undefined && row.respawnMs === undefined) {
      kept ??= world.resources.slice(0, i); removed++;
    } else if (kept) kept.push(row);
  }
  // A new array identity invalidates the existing resourceNodes WeakMap index.
  // Live descriptors keep their IDs/order/object identity. No item flow occurs.
  if (kept) world.resources = kept;
  return removed;
}
function getResourceManifest(options = {}) {
  const settings = { mode: 'actual', locationIds: options.resourceLocationIds || options.locationIds };
  const key = JSON.stringify(settings);
  if (!resourceManifestCache.has(key)) resourceManifestCache.set(key,
    require('./reward-world-resources').buildResources({ ...settings, catalogs }));
  return clone(resourceManifestCache.get(key));
}
const resourceSourceFiles = options => getResourceManifest(options).sourceFiles;
const clone = value => structuredClone(value), sum = values => values.reduce((n, value) => n + value, 0);
const fail = reason => ({ ok: false, reason });
function safe(value, name = 'amount', min = 0) {
  if (!Number.isSafeInteger(value) || value < min) throw new RangeError(`Invalid world ${name}`);
  return value;
}
const add = (a, b) => safe(a + b, 'sum');
const validId = value => typeof value === 'string' && /^[a-zA-Z0-9_-]{1,96}$/.test(value);
const agentOf = (world, agent) => world.agents.get(typeof agent === 'string' ? agent : agent?.id);
const priceOf = id => items.get(id)?.basePrice || 0;
const economicClock = require('./reward-world-clock').createClockAdapter({
  market: reward, budget: require('./reward-world-budget'), priceOf,
  auction, auctionRules: economy.auctions.rules });
const qty = (agent, id) => agent.inventory.get(id) || 0;
function random(world) {
  let value = world.randomState >>> 0; value ^= value << 13; value ^= value >>> 17; value ^= value << 5;
  world.randomState = value >>> 0; return world.randomState / 4294967296;
}
function rowsOf(rows) {
  const totals = new Map();
  for (const row of rows || []) {
    if (!items.has(row.id) || row.id === 'silver') throw new TypeError(`Unknown/nonphysical world item ${row.id}`);
    safe(row.qty, 'item quantity'); totals.set(row.id, add(totals.get(row.id) || 0, row.qty));
  }
  return [...totals].filter(([, n]) => n).map(([id, quantity]) => ({ id, qty: quantity }));
}
function event(world, input) {
  const txnId = `world_tx_${++world.sequence}`;
  const row = { id: txnId, txnId, at: world.now, hour: world.hour, ...input };
  if (world.events.length < world.options.maxEventsPerHour) world.events.push(row);
  else world.eventsDropped++;
  return row;
}
function sourceOf(source, kind = 'issue') {
  if (typeof source === 'string') source = { kind, id: source };
  if (!source || !['issue', 'transfer'].includes(source.kind || kind) || typeof source.id !== 'string' || !source.id)
    throw new TypeError('Cash requires an explicit economic source');
  return { kind, ...source };
}
function cashCounter(world, source, field, amount) {
  const row = { ...(world.cash.bySource[source.id] || { issued: 0, burned: 0, transferred: 0, from: source.from || null }) };
  row[field] = add(row[field], amount);
  world.cash.bySource[source.id] = row;
}
function credit(world, agent, amount, source) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'cash', () => credit(world, agent, amount, source));
  agent = agentOf(world, agent); safe(amount); source = sourceOf(source);
  if (!agent) return fail('unknown-agent');
  const next = add(agent.wallet, amount);
  const native = ['reward-market', 'auction', 'world-activities'].includes(source.from);
  const issued = source.kind === 'issue' && !native ? add(world.cash.externalIssued, amount) : world.cash.externalIssued;
  cashCounter(world, source, source.kind === 'issue' ? 'issued' : 'transferred', amount);
  world.cash.externalIssued = issued; agent.wallet = next; return { ok: true, amount };
}
function debit(world, agent, amount, source) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'cash', () => debit(world, agent, amount, source));
  agent = agentOf(world, agent); safe(amount); source = sourceOf(source, 'transfer');
  if (!agent) return fail('unknown-agent');
  if (agent.wallet < amount) return fail('insufficient-personal-cash');
  const plannedSpend = productionSpendPlan(world, agent, amount, source);
  if (plannedSpend?.ok === false) return plannedSpend;
  const investmentSpend = investing(world) && amount ? investmentPolicy().planSpend(world,agent,amount,source) : null;
  if (investmentSpend?.ok === false) return investmentSpend;
  const transferred = !['reward-market', 'auction', 'world-activities'].includes(source.from)
    ? add(world.cash.externalTransferred, amount) : world.cash.externalTransferred;
  cashCounter(world, source, 'transferred', amount);
  world.cash.externalTransferred = transferred; agent.wallet -= amount; if(investmentSpend)investmentPolicy().commitSpend(world,agent,investmentSpend); commitProductionSpend(world, agent, plannedSpend); return { ok: true, amount };
}
function burn(world, agent, amount, source) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'cash', () => burn(world, agent, amount, source));
  agent = agentOf(world, agent); safe(amount); source = sourceOf(source);
  if (!agent) return fail('unknown-agent');
  if (agent.wallet < amount) return fail('insufficient-personal-cash');
  const plannedSpend = productionSpendPlan(world, agent, amount, source);
  if (plannedSpend?.ok === false) return plannedSpend;
  const investmentSpend = investing(world) && amount ? investmentPolicy().planSpend(world,agent,amount,source) : null;
  if (investmentSpend?.ok === false) return investmentSpend;
  const burned = !['reward-market', 'auction', 'world-activities'].includes(source.from)
    ? add(world.cash.externalBurned, amount) : world.cash.externalBurned;
  cashCounter(world, source, 'burned', amount);
  world.cash.externalBurned = burned; agent.wallet -= amount; if(investmentSpend)investmentPolicy().commitSpend(world,agent,investmentSpend); commitProductionSpend(world, agent, plannedSpend); return { ok: true, amount };
}
function transferCash(world, from, to, amount, source = 'agent-transfer') {
  if (budgetOperations.shouldTransfer(world, from, to))
    return budgetOperations.transfer(world, from, to, () => transferCash(world, from, to, amount, source));
  from = agentOf(world, from); to = agentOf(world, to); safe(amount);
  source = sourceOf(source, 'transfer');
  if (!from || !to) return fail('unknown-agent');
  if (from.id === to.id) return fail('self-transfer');
  if(investing(world)&&investmentPolicy().owns(world,from))return fail('investment-cash-reserved');
  if (from.wallet < amount) return fail('insufficient-personal-cash');
  const next = add(to.wallet, amount), transferred = add(world.cash.externalTransferred, amount);
  cashCounter(world, source, 'transferred', amount);
  from.wallet -= amount; to.wallet = next; world.cash.externalTransferred = transferred; return { ok: true, amount };
}
function grantItems(world, agent, input, options = {}) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'grant', () => grantItems(world, agent, input, options));
  agent = agentOf(world, agent); if (!agent) return fail('unknown-agent');
  const rows = rowsOf(input);
  for (const row of rows) add(qty(agent, row.id), row.qty);
  if (options.source === 'world' && rows.some(row => premium.manufacturedItem(items.get(row.id))))
    return fail('manufactured-world-source');
  if (options.source && !['world', 'opening', 'crafted', 'recycled'].includes(options.source)) throw new TypeError('Invalid item source');
  for (const row of rows) for (const c of options.drawn?.itemConditions?.[row.id] || [])
    if (!Number.isFinite(c) || c < 0 || c > 100) throw new RangeError('Invalid physical condition');
  for (const row of rows) for (const record of options.drawn?.itemRuntimeRecords?.[row.id] || [])
    if (typeof (record.itemRuntimeId || record.id) !== 'string' || !(record.itemRuntimeId || record.id)
      || record.condition !== undefined && (!Number.isFinite(record.condition) || record.condition < 0 || record.condition > 100))
      throw new RangeError('Invalid runtime identity/condition');
  let newInstances = 0;
  for (const row of rows) {
    const count = options.drawn?.itemRuntimeRecords?.[row.id]?.length || 0;
    if (count > row.qty) throw new RangeError('More runtime records than granted items');
    if (items.get(row.id).conditionMode === 'runtime') newInstances += row.qty - count;
  }
  add(world.instanceSequence, newInstances);
  if (options.condition !== undefined && (!Number.isFinite(options.condition) || options.condition < 0 || options.condition > 100))
    throw new RangeError('Invalid physical condition');
  for (const row of rows) {
    agent.inventory.set(row.id, add(qty(agent, row.id), row.qty));
    if (items.get(row.id).conditionMode !== 'none' || options.drawn?.itemRuntimeRecords?.[row.id]?.length) {
      const conditions = options.drawn?.itemConditions?.[row.id] || [], records = options.drawn?.itemRuntimeRecords?.[row.id] || [];
      const lots = agent.conditions.get(row.id) || [];
      for (let i = 0; i < row.qty; i++) {
        const c = records[i]?.condition ?? conditions[i] ?? options.condition ?? 100;
        if (!Number.isFinite(c) || c < 0 || c > 100) throw new RangeError('Invalid physical condition');
        const template = options.recordTemplates?.[row.id]?.[i] || {};
        const previous = lots.at(-1), record = records[i] ? clone(records[i]) : items.get(row.id).conditionMode === 'runtime'
          ? { ...clone(template), id: `ui_world_${++world.instanceSequence}`, itemRuntimeId: `ui_world_${world.instanceSequence}`,
            baseId: row.id, condition: c, weaponMods: clone(template.weaponMods || {}) } : null;
        if (previous && previous.c === c && !previous.record && !record) previous.qty++;
        else lots.push({ qty: 1, c, ...(record ? { record } : {}) });
      }
      agent.conditions.set(row.id, lots);
    }
  }
  if (options.source) reward.recordItemFlow(world.book, world.config, { [options.source]: rows }, world.now);
  return { ok: true, items: rows, accepted: rows };
}
function removeItems(world, agent, input, options = {}) {
  agent = agentOf(world, agent); if (!agent) return fail('unknown-agent');
  const rows = rowsOf(input);
  const removal=investmentRemoval(world,agent,rows,options.investmentContext||{kind:'remove'});if(!removal.ok)return removal;
  if (rows.some(row => qty(agent, row.id) < row.qty)) return fail('insufficient-personal-items');
  const removed = [];
  for (const row of rows) {
    const next = qty(agent, row.id) - row.qty;
    if (next) agent.inventory.set(row.id, next); else agent.inventory.delete(row.id);
    const lots = agent.conditions.get(row.id);
    if (!lots) { removed.push({ ...row, c: 100 }); continue; }
    const selected = options.selected?.[row.id];
    if (selected) {
      assert.equal(sum(selected.map(lot => lot.qty)), row.qty, 'Selected physical quantity differs');
      assert.equal(new Set(selected.map(lot => lot.index)).size, selected.length, 'Repeated selected lot');
      for (const selection of selected) {
        const lot = lots[selection.index];
        assert.ok(lot && selection.qty > 0 && selection.qty <= lot.qty, 'Selected physical lot changed');
        assert.equal(lot.record?.itemRuntimeId || lot.record?.id, selection.record?.itemRuntimeId || selection.record?.id,
          'Selected runtime instance changed');
      }
      for (const selection of [...selected].sort((a, b) => b.index - a.index)) {
        const lot = lots[selection.index];
        removed.push({ id: row.id, qty: selection.qty, c: lot.c, ...(lot.record ? { record: clone(lot.record) } : {}) });
        lot.qty -= selection.qty; if (!lot.qty) lots.splice(selection.index, 1);
      }
      if (!lots.length) agent.conditions.delete(row.id);
      continue;
    }
    let left = row.qty;
    while (left) {
      const lot = lots[0], n = Math.min(left, lot.qty); removed.push({ id: row.id, qty: n, c: lot.c, ...(lot.record ? { record: clone(lot.record) } : {}) });
      lot.qty -= n; left -= n; if (!lot.qty) lots.shift();
    }
    if (!lots.length) agent.conditions.delete(row.id);
  }
  return { ok: true, items: rows, removed };
}
function consumeItems(world, agent, rows, source = 'actual-use') {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent,
    ['actual-use', 'food-use', 'hunt-use'].includes(source) ? 'use' : 'unknown', () => consumeItems(world, agent, rows, source));
  const result = removeItems(world, agent, rows, {investmentContext:{kind:'consume',source}}); if (!result.ok) return result;
  reward.recordItemFlow(world.book, world.config, { consumed: result.items }, world.now);
  return { ...result, source };
}
function destroyItems(world, agent, rows, source = 'native-destruction') {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'unknown', () => destroyItems(world, agent, rows, source));
  const result = removeItems(world, agent, rows, {investmentContext:{kind:'destroy'}}); if (!result.ok) return result;
  reward.recordItemFlow(world.book, world.config, { destroyed: result.items }, world.now);
  return { ...result, source };
}
function transferItems(world, from, to, rows) {
  if (budgetOperations.shouldTransfer(world, from, to))
    return budgetOperations.transfer(world, from, to, () => transferItems(world, from, to, rows));
  from = agentOf(world, from); to = agentOf(world, to); rows = rowsOf(rows);
  if (!from || !to) return fail('unknown-agent');
  if (from.id === to.id) return fail('self-transfer');
  const removal=investmentRemoval(world,from,rows,{kind:'transfer'});if(!removal.ok)return removal;
  if (rows.some(row => qty(from, row.id) < row.qty)) return fail('insufficient-personal-items');
  for (const row of rows) add(qty(to, row.id), row.qty);
  const removed = removeItems(world, from, rows, {investmentContext:{kind:'transfer'}});
  for (const lot of removed.removed) grantItems(world, to, [{ id: lot.id, qty: lot.qty }], { source: null,
    condition: lot.c, drawn: lot.record ? { itemRuntimeRecords: { [lot.id]: [lot.record] } } : undefined });
  return { ok: true, items: rows };
}
function spendTime(world, agent, milliseconds) {
  agent = agentOf(world, agent); safe(milliseconds, 'work time');
  if (world.phaseState?.completing?.agentId === agent?.id) return { ok: true, prepaid: true };
  if (!agent || agent.timeRemainingMs < milliseconds) return fail('insufficient-personal-time');
  agent.timeRemainingMs -= milliseconds; agent.workedMs = add(agent.workedMs, milliseconds); return { ok: true };
}
const authored = world => world.options.sourceMode === 'authored';
const maintained = world => world.options.strategyMode === 'maintained';
const nativeProgression = world => world.options.progressionMode === 'native';
const productionFrames = new WeakMap();
const persistentProduction = world => world.options.intentMode === 'persistent';
function productionScope(world, owner) {
  const agent = agentOf(world, owner), active = persistentProduction(world) && agent?.productionIntents?.active;
  if (!active) return null;
  return productionFrames.get(world)?.has(agent.id)
    || world.phaseState?.completing?.productionIntentId === active.id ? active : null;
}
function withProductionFrame(world, owner, mutate) {
  const id = agentOf(world, owner).id, frames = productionFrames.get(world) || new Set();
  const previous = frames.has(id); frames.add(id); productionFrames.set(world, frames);
  try { return mutate(); }
  finally { if (!previous) frames.delete(id); if (!frames.size) productionFrames.delete(world); }
}
function productionCashAllowance(world, owner) {
  const agent = agentOf(world, owner);
  const ordinary=productionScope(world, agent) ? productionIntents.preview(agent.productionIntents, agent.wallet).spendAllowance : agent.wallet;
  return investing(world) ? Math.min(ordinary,investmentPolicy().allowance(world,agent)) : ordinary;
}
function productionSpendPlan(world, owner, amount, source) {
  const agent = agentOf(world, owner), active = productionScope(world, agent);
  if (investing(world) && amount) { const preflight=investmentPolicy().planSpend(world,agent,amount,source);if(preflight?.ok===false)return preflight; }
  if (!active || !amount) return null;
  if (amount > productionCashAllowance(world, agent)) return fail('production-intent-cash-cap');
  const sequence = add(world.sequence, 1), id = `world_tx_${sequence}`;
  const result = productionIntents.observe(agent.productionIntents, { id, sequence, intentId: active.id,
    now: world.now, kind: 'cost', marks: amount, applied: true });
  if (!result.ok) throw new Error(`Production cost metadata rejected: ${result.reason}`);
  return { state: result.state, sequence, id, row: { kind: 'production-cost', agentId: agent.id,
    intentId: active.id, amount, sourceId: source.id || String(source), scope: 'model-intent-metadata' } };
}
function commitProductionSpend(world, owner, plan) {
  if (!plan) return;
  const row = event(world, plan.row); assert.equal(row.txnId, plan.id);
  agentOf(world, owner).productionIntents = plan.state;
}
function productionBid(offer, id) {
  if (offer?.kind === 'auction-buy') return offer;
  return offer?.qty > 0 && offer.price > 0 ? { kind: 'procurement', id: offer.reservationId || `procurement:${id}`,
    itemId: id, coveredQty: offer.qty, unitPrice: offer.price, expiresAt: offer.expiresAt || null } : null;
}
function productionDeliveryPlan(world, owner, id, n, paid, offer) {
  const agent = agentOf(world, owner), active = productionScope(world, agent);
  if (!active || active.itemId !== id) return null;
  const bid = productionBid(offer, id);
  if (!bid || bid.id !== active.bid.id || bid.unitPrice !== active.bid.unitPrice) return fail('production-intent-bid-changed');
  const sequence = add(world.sequence, 1), txnId = `world_tx_${sequence}`;
  const result = productionIntents.observe(agent.productionIntents, { id: txnId, sequence, intentId: active.id,
    now: world.now, kind: 'delivery', itemId: id, bidId: bid.id, qty: n, proceeds: paid, applied: true });
  if (!result.ok) throw new Error(`Production delivery metadata rejected: ${result.reason}`);
  return { state: result.state, id: txnId, intentId: active.id };
}
function refreshProductionIntent(world, owner) {
  const agent = agentOf(world, owner), active = agent.productionIntents.active;
  if (!active) return { ok: true };
  const recipe = recipes.get(active.itemId), permission = recipe ? craftAccess(world, agent, recipe)
    : { stationAllowed: false, professionAllowed: false };
  const offer = active.bid.kind === 'auction-buy'
    ? playerDemand().producerBids(world, agent.id, active.itemId).find(row => row.id === active.bid.id)
    : reward.availableOrder(world.book, world.config, active.itemId, priceOf(active.itemId));
  const child = world.pendingActions[agent.id];
  const result = productionIntents.reconcile(agent.productionIntents, { now: world.now, ownWallet: agent.wallet,
    backedBid: productionBid(offer, active.itemId), access: permission,
    pending: child ? { id: `${agent.id}:${child.kind}:${child.startedAt}:${child.finishAt}`, finishAt: child.finishAt } : null });
  if (!result.ok) return result;
  agentOf(world, agent.id).productionIntents = result.state;
  if (!result.state.active) {
    const closed = result.state.lastClosed;
    event(world, { kind: 'production-intent', action: 'cancelled', agentId: agent.id, intentId: closed.id,
      itemId: closed.itemId, reason: closed.reason, spent: closed.spent, deliveredQty: closed.deliveredQty });
    return fail('production-intent-cancelled');
  }
  return result.state.active.status === 'blocked' ? fail(`production-intent:${result.state.active.reason}`) : { ok: true };
}
function actPersistentProducer(world, owner) {
  if (fundedDemand(world) && !fundedProducerFrames.has(world)) {
    let outcome;
    const accepted = transaction(world,draft=>{
      fundedProducerFrames.add(draft);
      try {
        outcome=actPersistentProducer(draft,owner);
        return outcome?.reason==='transaction-aborted'?outcome:{ok:true};
      } finally { fundedProducerFrames.delete(draft); }
    });
    if (accepted.ok && outcome?.reason==='no-backed-production-demand')
      return {...outcome,retryAt:world.now+world.options.demandPollMs};
    return accepted.ok?outcome:accepted;
  }
  let agent = agentOf(world, owner);
  reward.maintenanceProcurement(world.book, world.config, priceOf, world.now);
  const outstanding = world.pendingActions[agent.id];
  if (outstanding) {
    if (agent.productionIntents.active) refreshProductionIntent(world, agent.id);
    return { ok: false, reason: 'action-pending', pending: true, finishAt: outstanding.finishAt };
  }
  const resumed = !!agent.productionIntents.active;
  if (resumed) { const current = refreshProductionIntent(world, agent.id); if (!current.ok) return current; }
  else {
    const allocation = reward.backedOrders(world.book, world.config, priceOf);
    let candidates = [...recipes].filter(([, recipe]) => {
      const permission = craftAccess(world, agent, recipe); return permission.stationAllowed && permission.professionAllowed;
    }).map(([id, recipe]) => ({ id, recipe, offer: reward.availableOrder(world.book, world.config, id, priceOf(id), 1, allocation) }))
      .filter(row => row.offer.qty > 0 && row.offer.price > 0);
    if (fundedDemand(world)) {
      const funded = playerDemand().producerBids(world, agent.id).flatMap(offer => {
        const recipe = recipes.get(offer.itemId), access = recipe && craftAccess(world, agent, recipe);
        return access?.stationAllowed && access.professionAllowed
          ? [{id:offer.itemId,recipe,offer:{...offer,qty:offer.coveredQty,price:offer.unitPrice}}] : [];
      });
      if (funded.length) candidates = funded;
    }
    if (!candidates.length) return fail('no-backed-production-demand');
    const chosen = candidates[(world.hour + agent.index) % candidates.length], sequence = agent.productionIntents.sequence + 1;
    const result = productionIntents.begin(agent.productionIntents, { id: `production_${agent.id}_${sequence}`, sequence,
      itemId: chosen.id, qty: Math.min(chosen.offer.qty, Math.max(1, runtime.outputQty(chosen.recipe, agent.profile))),
      backedBid: productionBid(chosen.offer, chosen.id), now: world.now,
      ownWallet: agent.wallet, maxOwnCash: Math.min(agent.wallet, world.options.intentMaxOwnCash ?? agent.wallet),
      deadline: add(world.now, world.options.intentDeadlineMs), missingBidGraceMs: world.options.intentMissingBidGraceMs,
      access: craftAccess(world, agent, chosen.recipe) });
    if (!result.ok) return fail(result.reason);
    agent.productionIntents = result.state;
    event(world, { kind: 'production-intent', action: 'started', agentId: agent.id, intentId: result.intent.id,
      itemId: chosen.id, qty: result.intent.qty, bidId: result.intent.bid.id,
      ...(fundedDemand(world) ? {bidKind:result.intent.bid.kind} : {}),
      maxOwnCash: result.intent.maxOwnCash, deadline: result.intent.deadline, scope: 'model-intent-metadata' });
  }
  return withProductionFrame(world, agent.id, () => {
    agent = agentOf(world, owner);
    const active = agent.productionIntents.active, id = active.itemId, recipe = recipes.get(id);
    const remaining = active.qty - active.deliveredQty;
    const available = maintained(world) ? personalSurplus(world, agent, id).qty : qty(agent, id);
    if (available < remaining) {
      const batches = Math.ceil((remaining - available) / runtime.outputQty(recipe, agent.profile));
      for (const [input, n] of Object.entries(recipe.inputs).filter(([id])=>!stationPlots.enabled(world)||id!=='silver')) {
        const got = obtain(world, agentOf(world, owner), input, n * batches);
        agent = agentOf(world, owner);
        if (!got.ok) {
          if (got.pending) refreshProductionIntent(world, agent.id);
          return got;
        }
      }
      const validated = refreshProductionIntent(world, owner); if (!validated.ok) return validated;
      const made = craft(world, owner, id, { batches });
      agent = agentOf(world, owner);
      if (!made.ok) { if (made.pending) refreshProductionIntent(world, owner); return made; }
    }
    agent = agentOf(world, owner);
    const validated = refreshProductionIntent(world, owner); if (!validated.ok) return validated;
    const offered = maintained(world) ? personalSurplus(world, agent, id, remaining).lots : agent.conditions.get(id) || [];
    if (offered.some(row => row.c < 100)) {
      const fixed = repair(world, owner, id, { surplus: maintained(world) }); if (!fixed.ok) return fixed;
      agent = agentOf(world, owner);
    }
    const current = refreshProductionIntent(world, owner); if (!current.ok) return current;
    if (active.bid.kind === 'auction-buy') {
      const parent = playerDemand().producerBids(world, owner, id).find(row=>row.id===active.bid.id);
      if (!parent) return fail('production-intent-bid-unavailable');
      return playerDemand().fulfill(world, owner, parent, remaining, (draft,result,trade)=>{
        const maker = agentOf(draft,owner), current = maker.productionIntents.active;
        if (!current || current.id !== active.id) return fail('production-intent-changed');
        const accepted = productionIntents.observe(maker.productionIntents,{id:trade.txnId,
          sequence:Number(trade.txnId.replace('world_tx_','')),intentId:current.id,now:draft.now,
          kind:'delivery',itemId:id,bidId:parent.id,qty:result.qty,proceeds:result.proceeds,applied:true});
        if (!accepted.ok) return accepted;
        trade.intentId=current.id; maker.productionIntents=accepted.state;
        return {ok:true};
      });
    }
    return sellToBook(world, owner, id, remaining, { surplus: maintained(world) });
  });
}

function craftAccess(world, agent, recipe) {
  if(stationPlots.enabled(world)) {
    const station=stationPlots.resolve(world,agent,recipe);
    const access=nativeProgression(world)?progression.access({professionXp:agent.professionXp,recipeId:recipe.id,stationCraftMaxTier:station.ok?station.craftMaxTier:0})
      :{professionAllowed:(recipe.tier||1)<=agent.professionTier};
    return {...access,stationAllowed:station.ok,station};
  }
  if (!nativeProgression(world)) return { stationAllowed: (recipe.tier || 1) <= agent.stationTier,
    professionAllowed: (recipe.tier || 1) <= agent.professionTier };
  return progression.access({ professionXp: agent.professionXp, recipeId: recipe.id,
    stationCraftMaxTier: agent.stationTier });
}
function validateProgressionAgent(agent) {
  safe(agent.xp, 'saved character XP');
  if (!agent.professionXp || typeof agent.professionXp !== 'object' || Array.isArray(agent.professionXp))
    throw new TypeError('Missing saved native profession XP');
  progression.summary(agent.professionXp);
  const cap = tiers.professionXpForLevel(catalogs.config, catalogs.config.professions.maxLevel);
  for (const skill of catalogs.config.professions.skills) if ((agent.professionXp[skill.id] || 0) > cap)
    throw new TypeError('Saved native profession XP exceeds native cap');
  safe(agent.stationTier, 'declared station tier'); assert.ok(agent.stationTier <= 5);
}
function openingProgression(world, agent, explicit, profile) {
  if (!nativeProgression(world)) return;
  safe(agent.professionTier, 'declared opening profession tier', 1); assert.ok(agent.professionTier <= 5);
  const supplied = Object.hasOwn(explicit, 'professionXp');
  if (profile === 'young' && Object.values(agent.professionXp).some(value => value !== 0))
    throw new TypeError('Young native opening profession XP must be zero');
  if (!supplied && profile === 'established') {
    const minimumXp = tiers.professionXpForLevel(catalogs.config, tiers.tierRow(catalogs.config, agent.professionTier).level);
    agent.professionXp = Object.fromEntries(catalogs.config.professions.skills.map(skill => [skill.id, minimumXp]));
    agent.progressionOpening = { source: 'declared-endowed-access', configuredProfessionTier: agent.professionTier,
      minimumXpPerProfession: minimumXp };
  } else agent.progressionOpening = { source: profile === 'young' ? 'young-zero-XP' : 'explicit-opening-XP' };
  validateProgressionAgent(agent);
}
function applyProgression(agent, packet) {
  if (!packet) return null;
  agent.xp = add(agent.xp, packet.characterXpAward); agent.professionXp = packet.nextProfessionXp;
  return { workUnits: packet.workUnits, characterXp: packet.characterXpAward,
    profession: packet.professionAward };
}
const runtimeId = lot => lot?.record?.itemRuntimeId || lot?.record?.id || null;
function pinPersonalKit(world, owner) {
  const agent = agentOf(world, owner); if (!agent || !maintained(world)) return;
  const kit = agent.personalKit ||= {};
  const pin = (slot, id) => {
    const lots = agent.conditions.get(id) || [], old = kit[slot];
    if (!qty(agent, id)) return;
    if (old?.itemId === id && (!old.runtimeId || lots.some(lot => runtimeId(lot) === old.runtimeId))) return;
    kit[slot] = { itemId: id, runtimeId: runtimeId(lots[0]), qty: 1 };
  };
  pin('weapon', agent.weaponId);
  for (const group of ['leather', 'boots', 'pickaxe', 'axe', 'handPump', 'sickle', 'skinningKnife']) {
    const best = [...agent.inventory].filter(([id, n]) => n > 0 && (items.get(id)?.tierGroup || id) === group)
      .sort(([a], [b]) => (items.get(b)?.tier || 1) - (items.get(a)?.tier || 1))[0];
    if (best) pin(`group:${group}`, best[0]);
  }
}
function personalSurplus(world, owner, id, wanted = Infinity) {
  const agent = agentOf(world, owner); if (!agent) return { qty: 0, lots: [] };
  pinPersonalKit(world, agent);
  const pins = maintained(world) ? Object.values(agent.personalKit || {}).filter(pin => pin.itemId === id) : [];
  const reservedIds = new Set(pins.map(pin => pin.runtimeId).filter(Boolean));
  let reserve = sum(pins.filter(pin => !pin.runtimeId).map(pin => pin.qty));
  if(investing(world))reserve+=investmentPolicy().retainedQty(world,agent,id);
  const lots = [], held = agent.conditions.get(id);
  let available = 0;
  if (!held) return { qty: Math.min(wanted, Math.max(0, qty(agent, id) - reserve)), lots };
  for (let index = 0; index < held.length && available < wanted; index++) {
    const lot = held[index]; if (reservedIds.has(runtimeId(lot))) continue;
    const keep = Math.min(lot.qty, reserve); reserve -= keep;
    const n = Math.min(lot.qty - keep, wanted - available); if (!n) continue;
    lots.push({ ...lot, index, qty: n }); available += n;
  }
  return { qty: available, lots };
}
function selectedLots(world, agent, id, wanted, options) {
  if (options?.surplus && maintained(world)) return personalSurplus(world, agent, id, wanted);
  let left = Math.min(wanted, qty(agent, id)); const count = left, lots = [];
  for (const [index, lot] of (agent.conditions.get(id) || []).entries()) {
    const n = Math.min(left, lot.qty); if (!n) break;
    lots.push({ ...lot, index, qty: n }); left -= n;
  }
  return { qty: count, lots };
}
const timeAvailable = (world, agent) => {
  const prepaid=world.phaseState?.completing?.agentId===agent.id?world.phaseState.completing.milliseconds:0;
  const available=agent.timeRemainingMs+prepaid;
  // Online calendar waiting grants no work. A new job must still finish in
  // this admitted session; an already prepaid completion keeps its work.
  return investing(world)&&world.phaseState&&!prepaid?Math.min(available,Math.max(0,world.phaseState.through-world.now)):available;
};
function deferAction(world, agent, kind, args, milliseconds) {
  if (!authored(world) || !world.phaseState || world.phaseState.completing) return null;
  if (world.pendingActions[agent.id]) throw new Error('Owner already has an unfinished action');
  if (!spendTime(world, agent, milliseconds).ok) return fail('insufficient-personal-time');
  const pending = { agentId: agent.id, kind, args: clone(args), milliseconds, startedAt: world.now,
    finishAt: world.now + milliseconds,
    ...(productionScope(world, agent) || args.productionIntentId ? { productionIntentId: productionScope(world, agent)?.id || args.productionIntentId } : {}) };
  world.pendingActions[agent.id] = pending;
  return { ok: false, reason: 'action-pending', pending: true, finishAt: pending.finishAt };
}
function rulesFor(world, agent) {
  if (world.options.plotBudgetMode === 'native') return require('./reward-world-station-budget-view').auctionRules(world, agent);
  const config = world.options.clockMode === 'native' ? economy.auctions : raw.auctions;
  return auction.normalizeMarketRules({ ...(config.rules || config),
    taxPct: agent.premium ? config.premiumTaxPct : config.taxPct });
}
function claim(world, agent) {
  if (fundedDemand(world) && !fundedClaimFrames.has(world)) return playerDemand().claim(world,agent,(draft,owner)=>{
    fundedClaimFrames.add(draft);
    try { return claim(draft,owner); } finally { fundedClaimFrames.delete(draft); }
  });
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'claim', () => claim(world, agent), { auction: true });
  agent = agentOf(world, agent); if (!agent) return fail('unknown-agent');
  const shelf = auction.shelfFor(world.auction, agent.id);
  for (const row of shelf.items) add(qty(agent, row.itemId), row.qty);
  add(agent.wallet, shelf.silver);
  auction.commitShelfClaim(world.auction, agent.id, shelf);
  credit(world, agent, shelf.silver, { kind: 'transfer', id: 'auction-claim', from: 'auction' });
  for (const row of shelf.items) grantItems(world, agent, [{ id: row.itemId, qty: row.qty }], { source: null,
    condition: row.condition ?? 100, drawn: { itemRuntimeRecords: { [row.itemId]: row.records } } });
  return { ok: true, silver: shelf.silver, items: shelf.items };
}
function list(world, agent, id, quantity, unitPrice, options = {}) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'list', () => list(world, agent, id, quantity, unitPrice, options), { auction: true });
  agent = agentOf(world, agent); safe(quantity, 'listing quantity', 1); safe(unitPrice, 'listing price', 1);
  if (!agent || qty(agent, id) < quantity) return fail('insufficient-personal-items');
  const rules = rulesFor(world, agent);
  let selection = selectedLots(world, agent, id, quantity, options);
  quantity = selection.qty; if (!quantity) return fail('personal-equipment-reserved');
  const first = selection.lots[0];
  if (first && (first.c < 100 || (first.record?.condition ?? first.c) < 100)) return fail('repair-required');
  // A conditioned lot is listed as one actual unit with an immutable runtime
  // record; no averaging hides worn equipment or duplicates a whole instance.
  if (first) quantity = maintained(world) ? Math.min(quantity, first.record ? 1 : first.qty) : 1;
  selection = selectedLots(world, agent, id, quantity, options);
  const removal=investmentRemoval(world,agent,[{id,qty:quantity}],{kind:'sale'});if(!removal.ok)return removal;
  const actualFee = auction.setupFeeFor(quantity, unitPrice, rules);
  if (agent.wallet < actualFee) return fail('insufficient-personal-cash');
  const intentFee = productionSpendPlan(world, agent, actualFee, 'auction-list'); if (intentFee?.ok === false) return intentFee;
  const record = first ? { ...(first.record || { id: `ui_world_${agent.id}_${world.sequence + 1}`, baseId: id }), condition: first.c } : null;
  const result = auction.placeSellOrder(world.auction, { ownerCharacterId: agent.id, ownerName: agent.id,
    itemId: id, qty: quantity, price: unitPrice, category: items.get(id)?.category,
    ...(record ? { records: [record] } : {}), taxPct: rules.taxPct }, rules, world.now);
  if (!result.ok) return fail(result.error);
  removeItems(world, agent, [{ id, qty: quantity }], { selected: { [id]: selection.lots },investmentContext:{kind:'sale'} });
  debit(world, agent, actualFee, { kind: 'transfer', id: 'auction-list', from: 'auction' });
  if (result.proceeds) credit(world, agent, result.proceeds, { kind: 'transfer', id: 'auction-fill', from: 'auction' });
  for (const fill of result.fills || []) event(world, { kind: 'trade', source: 'auction', buyerId: fill.buyerCharacterId,
    sellerId: agent.id, buyerAccountId: fill.buyerCharacterId, sellerAccountId: agent.id,
    itemId: id, qty: fill.qty, unitPrice: fill.price, tax: fill.tax, fee: actualFee, condition: first?.c ?? 100 });
  event(world, { kind: 'listing', itemId: id, qty: quantity, sellerId: agent.id, fee: actualFee });
  return result;
}
function buyAuction(world, agent, id, wanted) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'purchase', () => buyAuction(world, agent, id, wanted), { auction: true });
  agent = agentOf(world, agent); safe(wanted, 'purchase quantity');
  if (!agent) return fail('unknown-agent');
  let received = 0, paid = 0;
  for (const order of auction.bookSide(world.auction, id, 'sell', world.now)) {
    if (received >= wanted) break;
    if (order.ownerCharacterId === agent.id) continue;
    const n = Math.min(wanted - received, order.qty, Math.floor(productionCashAllowance(world, agent) / order.price));
    if (!n) continue;
    const intentPurchase = productionSpendPlan(world, agent, n * order.price, 'auction-purchase'); if (intentPurchase?.ok === false) return intentPurchase;
    const sellerId = order.ownerCharacterId, c = order.records?.[0]?.condition ?? 100;
    const result = auction.takeSellOrder(world.auction, order.id, agent.id, n, rulesFor(world, agent), world.now);
    if (!result.ok) continue;
    debit(world, agent, result.cost, { kind: 'transfer', id: 'auction-purchase', from: 'auction' });
    grantItems(world, agent, [{ id, qty: n }], { source: null, condition: c,
      drawn: { itemRuntimeRecords: { [id]: result.records } } });
    received += n; paid += result.cost;
    event(world, { kind: 'trade', source: 'auction', buyerId: agent.id, sellerId,
      buyerAccountId: agent.id, sellerAccountId: sellerId, itemId: id, qty: n, unitPrice: result.price,
      tax: result.tax, fee: 0, condition: c, system: sellerId.startsWith('system_') });
  }
  event(world, { kind: 'fulfillment', source: 'auction', itemId: id, requested: wanted, fulfilled: received, tier: items.get(id)?.tier });
  return { ok: received > 0 || wanted === 0, qty: received, paid, reason: received < wanted ? 'auction-or-personal-cash-shortage' : undefined };
}
function buySupply(world, agent, id, wanted) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'purchase', () => buySupply(world, agent, id, wanted));
  agent = agentOf(world, agent); safe(wanted, 'supply quantity'); if (!agent) return fail('unknown-agent');
  const trades = world.options.referenceMode === 'native' ? itemId => economicClock.tradesOf(world, itemId) : () => [];
  const offer = reward.supplyOffers(world.book, world.config, agent.mode, trades, world.now).find(row => row.id === id);
  const n = offer ? Math.min(wanted, offer.qty, Math.floor(productionCashAllowance(world, agent) / offer.price)) : 0;
  if (n) {
    const intentPurchase = productionSpendPlan(world, agent, n * offer.price, 'caravan-supply'); if (intentPurchase?.ok === false) return intentPurchase;
    const quote = reward.buySupplies(world.book, world.config, [{ id, qty: n }], agent.mode, trades, world.now);
    if (!quote.ok) return fail(quote.error);
    const result = reward.applySupplyPurchase(world.book, world.config, quote, world.now); if (!result.ok) return fail(result.error);
    debit(world, agent, result.total, { kind: 'transfer', id: 'caravan-supply', from: 'reward-market' });
    grantItems(world, agent, [{ id, qty: n }], { source: null });
  }
  event(world, { kind: 'fulfillment', source: 'supply', itemId: id, requested: wanted, fulfilled: n, tier: items.get(id)?.tier });
  return { ok: n > 0 || wanted === 0, qty: n, reason: n < wanted ? 'supply-or-personal-cash-shortage' : undefined };
}
function repair(world, agent, id, options = {}) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'service', () => repair(world, agent, id, options));
  agent = agentOf(world, agent);
  const spareLots = options.surplus && agent ? selectedLots(world, agent, id, Infinity, options).lots : [];
  const lot = options.surplus && agent ? spareLots.find(row => row.c < 100) || spareLots[0]
    : options.runtimeId && agent ? agent.conditions.get(id)?.find(row => runtimeId(row) === options.runtimeId)
      : agent?.conditions.get(id)?.[0];
  if (items.get(id)?.conditionMode === 'none') return fail('not-repairable');
  if (!lot) return fail('missing-personal-equipment');
  const cost = runtime.repairPrice(id, lot.c, agent.profile);
  if (agent.wallet < cost) return fail('insufficient-personal-cash');
  const intentRepair = productionSpendPlan(world, agent, cost, 'repair-service'); if (intentRepair?.ok === false) return intentRepair;
  burn(world, agent, cost, 'repair-service');
  const actual = options.surplus ? agent.conditions.get(id)[lot.index] : lot;
  actual.c = 100; if (actual.record) actual.record.condition = 100;
  return { ok: true, cost };
}
function sellToBook(world, agent, id, wanted, options = {}) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'sale', () => sellToBook(world, agent, id, wanted, options));
  agent = agentOf(world, agent); if (!agent) return fail('unknown-agent');
  reward.maintenanceProcurement(world.book, world.config, priceOf, world.now);
  const offer = reward.availableOrder(world.book, world.config, id, priceOf(id));
  const selection = selectedLots(world, agent, id, Math.min(wanted, offer.qty), options);
  const n = selection.qty; if (!n) return fail('no-backed-order');
  const lots = selection.lots;
  if ((!maintained(world) ? agent.conditions.get(id) || [] : lots).some(row => row.c < 100)) return fail('repair-required');
  const records = (lots || []).flatMap(lot => Array.from({ length: lot.qty }, () => lot.record)).slice(0, n).filter(Boolean);
  const quote = reward.quoteSale(world.book, world.config, [{ id, qty: n, condition: 100, records }], priceOf,
    () => true, { now: world.now }); if (!quote.ok) return fail(quote.reason || quote.error);
  const intentDelivery = productionDeliveryPlan(world, agent, id, n, quote.total, offer); if (intentDelivery?.ok === false) return intentDelivery;
  const removal=investmentRemoval(world,agent,[{id,qty:n}],{kind:'sale'});if(!removal.ok)return removal;
  const result = reward.applySale(world.book, world.config, quote, priceOf, world.now); if (!result.ok) return fail(result.reason || result.error);
  removeItems(world, agent, [{ id, qty: n }], { selected: { [id]: lots },investmentContext:{kind:'sale'} });
  credit(world, agent, result.paid, { kind: 'transfer', id: 'procurement', from: 'reward-market' });
  const settled = event(world, { kind: 'procurement', source: 'reward-market', sellerId: agent.id, itemId: id, qty: n, paid: result.paid,
    ...(intentDelivery ? { intentId: intentDelivery.intentId } : {}) });
  if (intentDelivery) { assert.equal(settled.id, intentDelivery.id); agentOf(world, agent).productionIntents = intentDelivery.state; }
  return { ok: true, qty: n, paid: result.paid };
}
function craft(world, agent, id, options = {}) {
  if(stationPlots.enabled(world)&&!stationPlots.active(world))return plotCraft().wrap(world,agent,id,options,draft=>craft(draft,typeof agent==='string'?agent:agent.id,id,options));
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'craft', () => craft(world, agent, id, options),
    world.options.plotBudgetMode === 'native' ? { nativePlotCraft: { itemId: id, batches: options.batches ?? 1 } } : {});
  agent = agentOf(world, agent); const recipe = recipes.get(id), batches = options.batches ?? 1;
  safe(batches, 'craft batches', 1);
  if (!agent || !recipe) return fail('unavailable-recipe');
  const access = craftAccess(world, agent, recipe);
  if (!access.stationAllowed) return stationPlots.enabled(world)?{...fail(access.station.reason),nativePlotRefusal:true}:fail('station-tier-locked');
  if (!access.professionAllowed) return fail('profession-tier-locked');
  if(stationPlots.enabled(world)&&world.phaseState?.completing?.agentId===agent.id) {
    const admitted=options.stationAdmission,now=access.station;
    if(!admitted||['plotId','objectId','locationId','station'].some(k=>admitted[k]!==now[k]))return {...fail('station-reference-changed'),nativePlotRefusal:true};
    if(admitted.fee!==now.quote.fee)return {...fail('price-changed'),nativePlotRefusal:true};
  }
  const milliseconds = Math.ceil(recipe.workSeconds * batches * 1000);
  if (timeAvailable(world, agent) < milliseconds) return fail('insufficient-personal-time');
  const required = Object.entries(recipe.inputs).filter(([itemId])=>!stationPlots.enabled(world)||itemId!=='silver')
    .map(([itemId, n]) => ({ id: itemId, qty: n * batches }));
  const materialMarks=stationPlots.enabled(world)?safe(safe(recipe.inputs.silver??0,'craft material marks')*batches,'craft material marks total'):0;
  const removal=investmentRemoval(world,agent,required,{kind:'craft',itemId:id,batches});if(!removal.ok)return removal;
  if (required.some(row => qty(agent, row.id) < row.qty)) return fail('insufficient-personal-items');
  const quantity = runtime.outputQty(recipe, agent.profile) * batches;
  const quote = stationPlots.enabled(world)?access.station.quote:plots.plotCraftFee(null, economy.plots, agent.id, priceOf(id) * recipe.output.qty, recipe.silverFee, world.now);
  const fee = quote.fee * batches, cashCost=stationPlots.enabled(world)?add(fee,materialMarks):fee;
  if (agent.wallet < cashCost) return {...fail('insufficient-personal-cash'),...(stationPlots.enabled(world)?{nativePlotRefusal:true}:{})};
  const intentFee = productionSpendPlan(world, agent, cashCost, 'unleased-craft');
  if(intentFee?.ok===false)return stationPlots.enabled(world)&&world.phaseState?.completing?.kind==='craft'&&world.phaseState.completing.agentId===agent.id
    ?{...intentFee,nativePlotRefusal:true}:intentFee;
  add(qty(agent, id), quantity);
  const actualOptions=stationPlots.enabled(world)?{...options,stationAdmission:{...Object.fromEntries(['plotId','objectId','locationId','station'].map(k=>[k,access.station[k]])),fee:quote.fee}}:options;
  const deferred = deferAction(world, agent, 'craft', { id, options:actualOptions }, milliseconds); if (deferred) return deferred;
  // Actual requirements for each completed batch, before native plot returns.
  const xpPacket = nativeProgression(world) ? progression.craft({ professionXp: agent.professionXp,
    recipeId: recipe.id, requirementsByBatch: Array.from({ length: batches }, () => recipe.inputs) }) : null;
  if (xpPacket) add(agent.xp, xpPacket.characterXpAward);
  const returned = new Map();
  for (let i = 0; i < batches; i++) for (const row of plots.rollPlotReturns(Object.entries(recipe.inputs)
    .map(([input, n]) => ({ id: input, qty: n })), plots.plotReturnRate(economy.plots, stationPlots.enabled(world)?access.station.locationId:'caravanCamp', recipe.station, false, stationPlots.enabled(world)&&access.station.specialized), () => random(world)))
    returned.set(row.id, (returned.get(row.id) || 0) + row.qty);
  removeItems(world, agent, required, {investmentContext:{kind:'craft',itemId:id,batches}});
  for (const [itemId, n] of returned) grantItems(world, agent, [{ id: itemId, qty: n }], { source: null });
  reward.recordItemFlow(world.book, world.config, { consumed: flows.netConsumed(required,
    [...returned].map(([itemId, n]) => ({ id: itemId, qty: n }))) }, world.now);
  if(stationPlots.enabled(world)&&materialMarks) {
    // This is a monetary recipe input, distinct from the station's transfer or
    // unleased fee. The surrounding native-plot transaction owns both legs.
    const paid=burn(world,agent,materialMarks,'craft-materials');
    if(!paid.ok)throw Error(`Prevalidated craft monetary material payment failed: ${paid.reason}`);
  }
  if(stationPlots.enabled(world))plotCraft().payFee(world,agent,access.station,fee);else burn(world, agent, fee, 'unleased-craft'); spendTime(world, agent, milliseconds);
  grantItems(world, agent, [{ id, qty: quantity }], { source: 'crafted', condition: runtime.outputCondition(id, agent.profile) });
  const xp = applyProgression(agent, xpPacket);
  event(world, { kind: 'craft', agentId: agent.id, itemId: id, qty: quantity, fee, milliseconds,
    ...(stationPlots.enabled(world)?{materialMarks,cashCost}:{}),
    ...(stationPlots.enabled(world)?{station:{plotId:access.station.plotId,locationId:access.station.locationId,craftMaxTier:access.station.craftMaxTier,payee:quote.payee,leased:quote.leased,own:quote.own}}:{}),
    ...(fundedDemand(world) && productionScope(world,agent) ? {intentId:productionScope(world,agent).id} : {}),
    ...(xp ? { progression: xp } : {}) });
  return { ok: true, qty: quantity, fee, milliseconds, returned: [...returned],
    ...(stationPlots.enabled(world)?{materialMarks,cashCost}:{}), ...(xp ? { progression: xp } : {}) };
}
function gatherTool(world, agent, definition) {
  pinPersonalKit(world, agent);
  return [...agent.inventory].filter(([key, n]) => n && (items.get(key)?.tierGroup || key) === definition.toolId)
    .map(([id]) => {
      const rows = agent.conditions.get(id) || [], pin = maintained(world) && agent.personalKit?.[`group:${definition.toolId}`];
      const lot = pin?.itemId === id && pin.runtimeId ? rows.find(row => runtimeId(row) === pin.runtimeId) : rows[0];
      return { id, tier: items.get(id).tier, condition: lot?.c ?? 100, lot };
    }).sort((a, b) => b.tier - a.tier)[0];
}
function repairGatherTool(world, owner, itemId) {
  const agent = agentOf(world, owner), item = items.get(itemId);
  const family = item && catalogs.config.families.find(row => row.raw.ids.includes(itemId));
  const definition = family && runtime.resourceDefs[family.resourceType];
  if (!agent || !definition) return fail('unknown-agent-or-item');
  const tool = gatherTool(world, agent, definition);
  if (!maintained(world) || !tool || tool.tier < (item.tier || 1)
    || tool.condition >= economy.zones.brokenBelowCondition) return { ok: true, repaired: false };
  const cost = runtime.repairPrice(tool.id, tool.condition, agent.profile);
  // Low-condition harvesting is legal natively. Lack of repair money must not
  // become an artificial production gate or a free condition restoration.
  if (agent.wallet < cost) return { ok: true, repaired: false, unaffordable: true, cost };
  const result = repair(world, agent, tool.id, { runtimeId: runtimeId(tool.lot) });
  if (result.ok) event(world, { kind: 'tool-maintenance', agentId: agent.id, itemId: tool.id,
    runtimeId: runtimeId(tool.lot), cost, oldCondition: tool.condition });
  return { ...result, repaired: result.ok };
}
function gather(world, agent, id) {
  if (budgetOperations.shouldWrap(world, agent)) return budgetOperations.run(world, agent, 'gather', () => gather(world, agent, id), { resourceId: id });
  agent = agentOf(world, agent); const item = items.get(id);
  if (!agent || !item) return fail('unknown-agent-or-item');
  const family = catalogs.config.families.find(row => row.raw.ids.includes(id));
  if (!family) return fail('source-unmodeled');
  const type = family.resourceType, definition = runtime.resourceDefs[type];
  if (!definition) return fail('source-unmodeled');
  const tier = item.tier || 1;
  if (nativeProgression(world)) {
    if (!progression.access({ professionXp: agent.professionXp, itemId: id }).professionAllowed)
      return fail('profession-tier-locked');
  } else if (tier > agent.professionTier + catalogs.config.gathering.skillTierAhead) return fail('profession-tier-locked');
  const tool = gatherTool(world, agent, definition);
  if (!gathering.toolAllowsNode(catalogs.config, tool, tier)) return fail('missing-personal-tool');
  // Native harvesting at low condition still yields raw material; condition
  // affects bonuses. Retain the old adapter gate only for baseline comparison.
  if (!maintained(world) && tool?.tier >= tier && tool.condition < economy.zones.brokenBelowCondition) return fail('personal-tool-broken');
  const completing = world.phaseState?.completing;
  const nodes = resourceNodes(world, id).filter(row => row.expiresAt === undefined || row.expiresAt > world.now);
  if (authored(world)) for (const row of nodes) if (!row.expiresAt && row.respawnAt <= world.now) {
    row.charges = row.maxCharges; delete row.respawnAt;
  }
  const cycleMs = gathering.gatherCycleMs(catalogs.config, tier, tool?.tier || 0);
  const node = completing?.agentId === agent.id && completing.kind === 'gather'
    ? nodes.find(row => row.id === completing.args.nodeId) : nodes.find(row => row.charges > 0
      && (!authored(world) || row.expiresAt === undefined || row.expiresAt > world.now + cycleMs));
  if (!node) return { ...fail(type === 'hide' ? 'no-authored-carcass' : 'resource-depleted'),
    ...(authored(world) && nodes.some(row => row.respawnAt > world.now)
      ? { retryAt: Math.min(...nodes.filter(row => row.respawnAt > world.now).map(row => row.respawnAt)) } : {}) };
  if (timeAvailable(world, agent) < cycleMs) return fail('insufficient-personal-time');
  const deferred = deferAction(world, agent, 'gather', { id, nodeId: node.id }, cycleMs);
  if (deferred) {
    if (deferred.pending) {
      node.charges--; node.reserved = (node.reserved || 0) + 1;
      node.reservedUntil = Math.max(node.reservedUntil || 0, deferred.finishAt);
      if (!node.charges && !node.expiresAt) node.respawnAt = node.reservedUntil + (node.respawnMs ?? runtime.resourceRespawnMs);
    }
    return deferred;
  }
  const result = runtime.gather(agent, item, tool, () => random(world), { nativeYield: authored(world), mode: node.mode });
  // Main accepted resource qty includes native/premium rounding; herbs are byproducts.
  const xpPacket = nativeProgression(world) ? progression.gather({ professionXp: agent.professionXp,
    itemId: id, actualQty: result.qty,
    premiumGather: agent.premium ? economy.accountSin.premium.gatherMultiplier : 1,
    premiumXp: agent.premium ? economy.accountSin.premium.xpMultiplier : 1 }) : null;
  if (xpPacket) add(agent.xp, xpPacket.characterXpAward);
  if (completing?.agentId === agent.id && completing.kind === 'gather') {
    node.reserved--; if (!node.reserved) { delete node.reserved; delete node.reservedUntil; }
  } else { node.charges--; if (!node.charges && !node.expiresAt) node.respawnAt = world.now + (node.respawnMs ?? runtime.resourceRespawnMs); }
  spendTime(world, agent, cycleMs);
  if (tool && tool.tier >= tier) {
    const wear = 1.5 * (authored(world) ? tiers.tierWearMultiplier(catalogs.config, tool.tier || 1) : 1);
    const lot = tool.lot; lot.c = Number(Math.max(1, lot.c - wear).toFixed(2));
    if (lot.record) lot.record.condition = lot.c;
  }
  grantItems(world, agent, [{ id, qty: result.qty }], { source: 'world' });
  if (result.bonus?.length) grantItems(world, agent, result.bonus, { source: 'world' });
  const xp = applyProgression(agent, xpPacket);
  event(world, { kind: 'gather', agentId: agent.id, itemId: id, qty: result.qty, bonus: result.bonus,
    nodeId: node.id, locationId: node.locationId || null, mode: node.mode || agent.mode, milliseconds: cycleMs,
    ...(xp ? { progression: xp } : {}) });
  return { ok: true, qty: result.qty, bonus: result.bonus, milliseconds: cycleMs, ...(xp ? { progression: xp } : {}) };
}
function hunt(world, agent, options = {}) {
  if (budgetOperations.shouldWrap(world, agent) && !budgetOperations.personalActive(world))
    return budgetOperations.personal(world, agent, (draft, owner) => hunt(draft, owner, options));
  agent = agentOf(world, agent); if (!agent) return fail('unknown-agent');
  const expectedId = `world_${agent.id}_hunt_${agent.huntHead + 1}`;
  if (options.eventId && options.eventId === agent.lastHunt?.eventId) return { ...clone(agent.lastHunt), replay: true };
  if (options.eventId && options.eventId !== expectedId) return fail('stale-or-foreign-event');
  const species = options.species || agent.species;
  const tier = options.tier ?? agent.tier, mode = options.mode || agent.mode;
  if (!Number.isSafeInteger(tier) || tier < 1 || tier > agent.tier) return fail('hunt-tier-unavailable');
  if (!['peaceful', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack', 'pvpEvent'].includes(mode)) return fail('hunt-mode-unavailable');
  const creature = runtime.creatures.find(row => row.id === species);
  const humanRoute = species === 'raider' || creature?.classification === 'human';
  if (!creature && species !== 'raider' || humanRoute && !authored(world)) return fail('human-corpse-adapter-unmodeled');
  if (humanRoute && !options.sourceId) return fail('human-authored-source-required');
  if (!humanRoute && !catalogs.config.enemies.species[species]?.tiers.includes(tier)) return fail('species-tier-unavailable');
  pinPersonalKit(world, agent);
  const weaponId = agent.weaponId, weaponLots = agent.conditions.get(weaponId) || [];
  const pinned = maintained(world) && agent.personalKit?.weapon?.runtimeId;
  const weaponLot = pinned ? weaponLots.find(lot => runtimeId(lot) === pinned) : weaponLots[0];
  if (!qty(agent, weaponId) || !weaponLot) return fail('missing-personal-weapon');
  const route = runtime.route(species, tier, mode, weaponId);
  const duration = Math.ceil(HOUR / world.options.killsPerHour);
  if (!Number.isFinite(duration) || timeAvailable(world, agent) < duration) return fail('insufficient-personal-time');
  const ammunition = runtime.weapon(weaponId)?.ammoType || 'ammo9', med = agent.lastMedkitHour !== world.hour ? 1 : 0;
  if (qty(agent, ammunition) < route.shotsPerKill || qty(agent, 'medkit') < med) return fail('missing-personal-supplies');
  let condition = weaponLot.c, kits = 0;
  for (let i = 0; i < route.shotsPerKill; i++) {
    if (condition < economy.zones.brokenBelowCondition) { kits++; condition = Math.min(100, condition + runtime.fieldRepairRestore(agent.profile, weaponId)); }
    condition = Math.max(1, condition - runtime.shotWear(agent.profile));
  }
  if (qty(agent, 'repairKit') < kits) return fail('missing-personal-repair-kit');
  const sourceRespawn = options.sourceId && world.options.sourceAssumptions?.humanRespawnMs?.[options.sourceId];
  if (sourceRespawn !== undefined && sourceRespawn !== false) safe(sourceRespawn, 'scenario human respawn', 1);
  if (options.sourceId && !runtime.humanSources.some(row => row.id === options.sourceId && row.species === species)) return fail('unknown-human-source');
  const sourceTarget = options.sourceId && world.sources.sharedTargets[options.sourceId];
  const completing = world.phaseState?.completing;
  const ownsReservation = completing?.agentId === agent.id && sourceTarget?.eventId === expectedId;
  if (sourceTarget && !ownsReservation && (sourceTarget.reservedBy || sourceTarget.claimedAt !== undefined
    && !(sourceTarget.nextAvailableAt <= world.now))) return fail('human-source-unavailable');
  const deferred = deferAction(world, agent, 'hunt', { species, tier, mode, sourceId: options.sourceId }, duration);
  if (deferred) {
    if (deferred.pending && options.sourceId) world.sources.sharedTargets[options.sourceId] = {
      reservedBy: agent.id, eventId: expectedId, finishAt: deferred.finishAt };
    return deferred;
  }
  const demandBeforeUse = fundedDemand(world) ? new Map([ammunition,'medkit','repairKit'].map(id=>[id,qty(agent,id)])) : null;
  if (budgetOperations.native(world)) budgetOperations.huntCosts(world, agent, {
    ammunition, shots: route.shotsPerKill, med, weaponId, weaponLot,
    brokenBelow: economy.zones.brokenBelowCondition, restoreQty: runtime.fieldRepairRestore(agent.profile, weaponId),
    shotWear: runtime.shotWear(agent.profile) }, { consumeItems });
  const demandConsumed = demandBeforeUse ? [...demandBeforeUse].flatMap(([id,before])=>before>qty(agent,id)?[{id,qty:before-qty(agent,id)}]:[]) : null;
  const rngState = world.randomState, drawRandom = () => random(world);
  const human = humanRoute ? runtime.human(species, tier, drawRandom, { sourceId: options.sourceId,
    seed: expectedId, mode, scroungerRank: agent.profile.talentRanks?.scrounger || 0 }) : null;
  const natural = human ? human.retained : runtime.natural(species, tier, drawRandom);
  const supplies = human?.supplies || [];
  const touched = [...(world.book._rewards.get(tier) || []).map(row => row.id), ...natural.map(row => row.id),
    ...supplies.map(row => row.id), ...(human?.inventory || []).map(row => row.id)];
  const staged = reward.stageTransaction(world.book, touched, { deferReceipts: true });
  let result, baseRoll;
  try {
    if (human) reward.recordItemFlow(staged, world.config, { world: human.inventory,
      destroyed: [...human.converted.destroyed, ...supplies], recycled: human.converted.recycled }, world.now);
    let first = true;
    result = reward.awardActivity(staged, world.config, { eventId: expectedId, tier, mode, kind: 'enemy', creatureTypeId: species, economyContext: { family: 'enemy', species },
      baseMarks: route.baseMarks, baseXp: authored(world) ? runtime.rewardBaseXp(species) : route.baseXp,
      naturalLoot: human ? [] : natural, premiumNaturalLoot: human ? human.premiumNatural : natural,
      supplies, premiumLoot: human?.premiumAuthored || [],
      procurementLoot: human?.corpse.filter(row => world.config.procurementSinks[row.id]) || [],
      priceOf, now: world.now, random: () => { const value = drawRandom(); if (first) { baseRoll = value; first = false; } return value; },
      participants: [{ id: agent.id, contribution: 1, marksMultiplier: agent.premium ? 1.5 : 1,
        xpMultiplier: agent.premium ? 1.5 : 1, lootMultiplier: agent.premium ? 1.5 : 1 }] });
    add(agent.wallet, result.awards[0].marks);
  } catch (error) { world.randomState = rngState; throw error; }
  world.book = reward.commitTransaction(staged, world.book);
  const award = result.awards[0];
  if (!budgetOperations.native(world)) {
    consumeItems(world, agent, [{ id: ammunition, qty: route.shotsPerKill }, { id: 'medkit', qty: med }, { id: 'repairKit', qty: kits }]);
    weaponLot.c = condition; if (weaponLot.record) weaponLot.record.condition = condition;
  }
  credit(world, agent, award.marks, { kind: 'issue', id: 'pve-personal', from: 'reward-market' });
  if (budgetOperations.native(world) && !human) budgetOperations.naturalGrant(world, agent, natural, expectedId,
    () => grantItems(world, agent, natural, { source: null }));
  else grantItems(world, agent, natural, { source: null });
  grantItems(world, agent, result.supplies || [], { source: null });
  if (result.loot) grantItems(world, agent, [{ id: result.loot.itemId, qty: 1 }], { source: null,
    condition: result.loot.condition, drawn: result.loot.record ? { itemRuntimeRecords: { [result.loot.itemId]: [result.loot.record] } } : undefined });
  if (award.bonusLoot) grantItems(world, agent, award.bonusLoot.loot, { source: null, drawn: award.bonusLoot });
  spendTime(world, agent, duration); agent.xp = add(agent.xp, award.xp); agent.huntHead++; agent.lastMedkitHour = world.hour;
  if (options.sourceId) {
    world.sources.sharedTargets[options.sourceId] = { eventId: expectedId, ownerId: agent.id, claimedAt: world.now,
      ...(sourceRespawn ? { nextAvailableAt: world.now + sourceRespawn } : {}) };
  }
  const chance = reward.dropChanceForTier(world.config, tier), bonusRequested = agent.premium
    && premium.roll({ eventId: expectedId, ownerId: agent.id, namespace: 'ready-gear-chance', itemId: `gear_t${tier}` })
      < premium.bonusChance(chance, { lootMultiplier: 1.5 });
  const bonusGear = (award.bonusLoot?.loot || []).filter(row => ['weapons', 'armor'].includes(items.get(row.id)?.category));
  event(world, { kind: 'fulfillment', source: 'reward', tier, itemId: result.loot?.itemId || bonusGear[0]?.id || null,
    requested: (baseRoll < chance ? 1 : 0) + (bonusRequested ? 1 : 0), fulfilled: (result.loot ? 1 : 0) + sum(bonusGear.map(row => row.qty)) });
  if (supplies.length) for (const row of supplies) event(world, { kind: 'fulfillment', source: 'npc-supply',
    itemId: row.id, tier: items.get(row.id)?.tier, requested: row.qty,
    fulfilled: sum((result.supplies || []).filter(item => item.id === row.id).map(item => item.qty)) });
  event(world, { kind: 'hunt', agentId: agent.id, eventId: expectedId,
    ...(demandConsumed ? {consumedSupplies:demandConsumed} : {}),
    budget: result.budget, authoredBudget: result.authoredBudget ?? result.budget, budgetPolicy: result.budgetPolicy || null, marks: award.marks, species, sourceId: options.sourceId || null, tier, mode,
    baseXp: authored(world) ? runtime.rewardBaseXp(species) : route.baseXp, milliseconds: duration,
    natural: clone(natural), supplies: clone(result.supplies || []), bonus: clone(award.bonusLoot?.loot || []),
    ...(human ? { spawned: human.inventory, destroyed: [...human.converted.destroyed, ...supplies], recycled: human.converted.recycled } : {}) });
  if (catalogs.config.hideDrops.species.includes(species)) {
    const [lo, hi] = catalogs.config.hideDrops.qty, charges = lo + Math.floor(random(world) * (hi - lo + 1));
    const family = catalogs.config.families.find(row => row.resourceType === 'hide');
    if (charges) world.resources.push({ id: `carcass_${agent.id}_${agent.huntHead}`, itemId: family.raw.ids[tier - 1], tier, mode,
      charges, maxCharges: charges, expiresAt: world.now + catalogs.config.gathering.carcassMs });
  }
  agent.lastHunt = { ok: true, eventId: expectedId, budget: result.budget,
    authoredBudget: result.authoredBudget ?? result.budget, budgetPolicy: result.budgetPolicy || null, marks: award.marks, xp: award.xp, natural, bonusLoot: award.bonusLoot,
    ...(human ? { human: { sourceId: options.sourceId, inventory: human.inventory, converted: human.converted,
      suppliesRequested: supplies, suppliesReceived: result.supplies, factionSupply: human.factionSupply } } : {}),
    gear: result.loot, milliseconds: duration }; return clone(agent.lastHunt);
}
function stop(world, agent, result) {
  const reason = result.reason || 'unclassified';
  agent.stops[reason] = (agent.stops[reason] || 0) + 1;
  world.stops[reason] = (world.stops[reason] || 0) + 1;
}
function sourceAction(world, agent, opportunity) {
  agent = agentOf(world, agent); if (!agent) return fail('unknown-agent');
  if (!authored(world)) return fail('source-unmodeled');
  const adapter = require('./reward-world-sources');
  if (opportunity.nextAvailableAt > world.now) return { ...fail('source-not-ready'), retryAt: opportunity.nextAvailableAt };
  const milliseconds = opportunity.milliseconds || 0;
  if (timeAvailable(world, agent) < milliseconds) return fail('insufficient-personal-time');
  if (!opportunity.delegated && milliseconds) {
    const deferred = deferAction(world, agent, 'source', { opportunity }, milliseconds); if (deferred) return deferred;
  }
  const before = { inventory: [...agent.inventory], wallet: agent.wallet };
  const result = adapter.performSource(world, module.exports, agent, opportunity);
  const pending = world.pendingActions[agent.id];
  if (pending && result.pending) pending.sourceContext = { opportunity: clone(opportunity), before };
  if (result.ok) event(world, { kind: 'source', agentId: agent.id, sourceId: opportunity.id,
    operationId: opportunity.operationId, sourceKind: opportunity.kind, items: result.items || [],
    inventoryDelta: result.inventoryDelta || [], walletDelta: result.walletDelta || 0,
    milliseconds: result.milliseconds || 0, pending: !!result.pending });
  return result.pending && result.readyAt && !pending ? { ...fail(result.reason || 'source-running'), retryAt: result.readyAt } : result;
}
function obtain(world, agent, id, need, depth = 0) {
  if (persistentProduction(world)) agent = agentOf(world, agent);
  if (qty(agent, id) >= need) return { ok: true };
  if (depth > 10) return fail('recipe-cycle');
  buyAuction(world, agent, id, need - qty(agent, id));
  if (persistentProduction(world)) agent = agentOf(world, agent);
  if (qty(agent, id) >= need) return { ok: true };
  if (['ammo', 'aid'].includes(items.get(id)?.category)) buySupply(world, agent, id, need - qty(agent, id));
  if (persistentProduction(world)) agent = agentOf(world, agent);
  if (qty(agent, id) >= need) return { ok: true };
  const recipe = recipes.get(id);
  if (recipe) {
    const access = craftAccess(world, agent, recipe);
    if (!access.stationAllowed) return fail('station-tier-locked');
    if (!access.professionAllowed) return fail('profession-tier-locked');
  if (timeAvailable(world, agent) < recipe.workSeconds * 1000) return fail('insufficient-personal-time');
    const batch = Math.ceil((need - qty(agent, id)) / runtime.outputQty(recipe, agent.profile));
    for (const [input, n] of Object.entries(recipe.inputs).filter(([id])=>!stationPlots.enabled(world)||id!=='silver')) {
      const got = obtain(world, agent, input, n * batch, depth + 1); if (!got.ok) return got;
      if (persistentProduction(world)) agent = agentOf(world, agent);
    }
    return craft(world, agent, id, { batches: batch });
  }
  if (authored(world) && !catalogs.config.families.some(row => row.raw.ids.includes(id))) {
    const opportunity = require('./reward-world-sources').findSource(world, agent, id, need - qty(agent, id));
    if (!opportunity) return fail('source-unmodeled');
    const result = sourceAction(world, agent, opportunity); if (!result.ok) return result;
    if (persistentProduction(world)) agent = agentOf(world, agent);
    return obtain(world, agent, id, need, depth + 1);
  }
  let attempts = 0;
  while (qty(agent, id) < need && attempts++ < 1000) {
    if (maintained(world)) repairGatherTool(world, agent, id);
    if (persistentProduction(world)) agent = agentOf(world, agent);
    const got = gather(world, agent, id);
    if (persistentProduction(world)) agent = agentOf(world, agent);
    if (!got.ok) {
      if (maintained(world) && authored(world) && got.reason === 'no-authored-carcass') {
        const target = require('./reward-world-sources').findHideHunt(world, agent, id);
        if (target) {
          const prepared = prepareHunt(world, agent, target); if (!prepared.ok) return prepared;
          if (persistentProduction(world)) agent = agentOf(world, agent);
          const huntTarget = productionScope(world, agent) ? { ...target, productionIntentId: productionScope(world, agent).id } : target;
          const killed = hunt(world, agent, huntTarget); if (!killed.ok) return killed;
          if (persistentProduction(world)) agent = agentOf(world, agent);
          continue;
        }
      }
      return got;
    }
  }
  return qty(agent, id) >= need ? { ok: true } : fail('action-bound');
}
function actProducer(world, agent) {
  if (persistentProduction(world)) return actPersistentProducer(world, agentOf(world, agent).id);
  reward.maintenanceProcurement(world.book, world.config, priceOf, world.now);
  const allocation = reward.backedOrders(world.book, world.config, priceOf);
  const candidates = [...recipes].filter(([, recipe]) => {
    const access = craftAccess(world, agent, recipe); return access.stationAllowed && access.professionAllowed;
  })
    .map(([id, recipe]) => ({ id, recipe, offer: reward.availableOrder(world.book, world.config, id, priceOf(id), 1, allocation) }))
    .filter(row => row.offer.qty && row.offer.price > 0);
  if (!candidates.length) return fail('no-backed-production-demand');
  const offset = (world.hour + agent.index) % candidates.length;
  for (let i = 0; i < candidates.length; i++) {
    const { id, recipe } = candidates[(i + offset) % candidates.length];
    const have = maintained(world) ? personalSurplus(world, agent, id).qty : qty(agent, id);
    if (!have) {
      let blocked;
      for (const [input, n] of Object.entries(recipe.inputs).filter(([id])=>!stationPlots.enabled(world)||id!=='silver')) { const result = obtain(world, agent, input, n); if (!result.ok) { blocked = result; break; } }
      if (blocked) { if (blocked.pending || blocked.retryAt) return blocked; stop(world, agent, blocked); continue; }
      const result = craft(world, agent, id); if (!result.ok) { if (result.pending) return result; stop(world, agent, result); continue; }
    }
    const offered = maintained(world) ? personalSurplus(world, agent, id).lots : agent.conditions.get(id);
    if (offered?.some(row => row.c < 100)) {
      const fixed = repair(world, agent, id, { surplus: maintained(world) }); if (!fixed.ok) return fixed;
    }
    const sold = sellToBook(world, agent, id, qty(agent, id), { surplus: maintained(world) });
    if (sold.ok) return sold;
  }
  return fail('no-executable-production');
}
function prepareHunt(world, owner, options = {}) {
  const agent = agentOf(world, owner); if (!agent) return fail('unknown-agent');
  const consumer = fundedDemand(world) && agent.role === 'hunter' && !productionScope(world,agent);
  const existingChild=consumer && world.options.demandFallbackMode==='self-supply' && world.pendingActions[agent.id];
  if(existingChild && !world.phaseState?.completing) return {ok:false,reason:'action-pending',pending:true,finishAt:existingChild.finishAt};
  if (consumer) { const received=claim(world,agent); if (!received.ok) return received; }
  if (!qty(agent, agent.weaponId)) return fail('missing-personal-weapon');
  pinPersonalKit(world, agent);
  const rows = agent.conditions.get(agent.weaponId) || [], pin = agent.personalKit?.weapon;
  const lot = maintained(world) && pin?.runtimeId ? rows.find(row => runtimeId(row) === pin.runtimeId) : rows[0];
  if (!lot) return fail('missing-personal-weapon');
  const route = runtime.route(options.species || agent.species, options.tier || agent.tier,
    options.mode || agent.mode, agent.weaponId);
  let condition = lot.c, kits = 0;
  for (let i = 0; i < route.shotsPerKill; i++) {
    if (condition < economy.zones.brokenBelowCondition) { kits++; condition = Math.min(100, condition + runtime.fieldRepairRestore(agent.profile, agent.weaponId)); }
    condition = Math.max(1, condition - runtime.shotWear(agent.profile));
  }
  const requirements=[[runtime.weapon(agent.weaponId)?.ammoType || 'ammo9', route.shotsPerKill],
    ['medkit', agent.lastMedkitHour === world.hour ? 0 : 1], ['repairKit', kits]];
  const fallback=consumer && world.options.demandFallbackMode==='self-supply';
  if(fallback) {
    const current=new Set(requirements.map(([id])=>id));
    for(const id of Object.keys(world.activities.playerOrders.owners[agent.id]?.needs||{})) if(!current.has(id)) {
      const cleared=playerDemand().covered(world,agent,id,0);if(!cleared.ok)return cleared;
    }
  }
  for (const [id, n] of requirements) {
    if (qty(agent, id) >= n) {
      if(consumer) {
        if(fallback) {const cleared=playerDemand().covered(world,agent,id,n);if(!cleared.ok)return cleared;}
        else playerDemand().covered(world,agent,id);
      }
      continue;
    }
    buyAuction(world, agent, id, n - qty(agent, id));
    if (qty(agent, id) < n) buySupply(world, agent, id, n - qty(agent, id));
    if (qty(agent, id) >= n && consumer) {
      if(fallback) {const cleared=playerDemand().covered(world,agent,id,n);if(!cleared.ok)return cleared;}
      else playerDemand().covered(world,agent,id);
    }
    if (qty(agent, id) < n) {
      if (consumer) {
        const result=playerDemand().shortage(world,agent,id,n);if(!result.ok)return result;
        if(result.selfSupply) {
          const before=[...agent.inventory],got=obtain(world,agent,id,n);
          try {playerDemand().observeFallback(world,agent,id,got,before);}
          catch {playerDemand().fallbackObservationFailed(world);}
          if(!got.ok)return got;
          if(qty(agent,id)<n)return fail('self-supply-target-not-yet-covered');
        }
        continue;
      }
      // Producers may gather/produce their own hunting supplies too. This does
      // not lend them another owner's money or invent a market order.
      const got = obtain(world, agent, id, n); if (!got.ok) return got;
    }
  }
  return { ok: true };
}
function actHunter(world, agent) {
  const creature = runtime.creatures.find(row => row.id === agent.species);
  if (!creature && agent.species !== 'raider' || (agent.species === 'raider' || creature?.classification === 'human') && !authored(world))
    return fail('human-corpse-adapter-unmodeled');
  if (!qty(agent, agent.weaponId)) return fail('missing-personal-weapon');
  if (maintained(world)) {
    const prepared = prepareHunt(world, agent); if (!prepared.ok) return prepared;
    const killed = hunt(world, agent); if (!killed.ok) return killed;
    liquidateSpare(world, agent); return killed;
  }
  const route = runtime.route(agent.species, agent.tier, agent.mode, agent.weaponId);
  let condition = agent.conditions.get(agent.weaponId)?.[0]?.c ?? 100, kitsNeeded = 0;
  for (let i = 0; i < route.shotsPerKill; i++) {
    if (condition < economy.zones.brokenBelowCondition) {
      kitsNeeded++; condition = Math.min(100, condition + runtime.fieldRepairRestore(agent.profile, agent.weaponId));
    }
    condition = Math.max(1, condition - runtime.shotWear(agent.profile));
  }
  for (const [id, n] of [[runtime.weapon(agent.weaponId)?.ammoType || 'ammo9', route.shotsPerKill],
    ['medkit', agent.lastMedkitHour === world.hour ? 0 : 1], ['repairKit', kitsNeeded]]) {
    if (qty(agent, id) >= n) continue;
    buyAuction(world, agent, id, n - qty(agent, id));
    if (qty(agent, id) < n) buySupply(world, agent, id, n - qty(agent, id));
    if (qty(agent, id) < n && agent.role === 'hybrid') { const got = obtain(world, agent, id, n); if (!got.ok) return got; }
  }
  const result = hunt(world, agent); if (!result.ok) return result;
  liquidateSpare(world, agent);
  return result;
}
function liquidateSpare(world, agent) {
  // Personal spare goods can circulate only through an actually funded order
  // or a real listing paid by this owner; retained equipment is not confiscated.
  for (const [id, n] of [...agent.inventory]) {
    const keep = id === agent.weaponId || ['leather', 'boots'].includes(items.get(id)?.tierGroup || id) ? 1 : 0;
    const spare = maintained(world) ? personalSurplus(world, agent, id).qty : n - keep;
    if (spare <= 0 || ['ammo', 'aid', 'tools'].includes(items.get(id)?.category)) continue;
    const sold = sellToBook(world, agent, id, spare, { surplus: maintained(world) });
    if (!sold.ok && !auction.ordersOf(world.auction, agent.id, world.now).some(row => row.itemId === id))
      list(world, agent, id, Math.min(spare, 100), Math.max(1, Math.ceil(priceOf(id) * world.options.askMultiplier)), { surplus: maintained(world) });
  }
}
function createWorld(input = {}) {
  const population = input.agents?.length ?? input.population ?? 10;
  safe(population, 'population', 1);
  const profile = input.profile || 'established'; assert.ok(['young', 'established'].includes(profile));
  const options = { seed: 17, premiumShare: .5, producerShare: .35, hybridShare: 0,
    tierDistribution: [.5, .25, .15, .08, .02], killsPerHour: 30, actionBudgetSeconds: 3600,
    askMultiplier: 1.15, maxActionsPerHour: 1000, maxEventsPerHour: 50000, nodesPerFamilyTier: 4,
    sourceMode: 'legacy-v3', sourceAssumptions: {}, budgetMode: 'authored', clockMode: 'event-only', referenceMode: 'authored',
    seedProfile: 'finite', ...input, profile, population };
  delete options.afterHour; delete options.agents;
  options.intentMode ??= 'legacy';
  assert.ok(['legacy', 'persistent'].includes(options.intentMode));
  assert.ok(options.intentMode !== 'persistent' || options.sourceMode === 'authored', 'Persistent intents require authored sources');
  options.intentDeadlineMs ??= 24 * HOUR; options.intentMissingBidGraceMs ??= 0;
  stationPlots.validateOptions({options});
  safe(options.intentDeadlineMs, 'intent deadline', 1); safe(options.intentMissingBidGraceMs, 'intent missing-bid grace');
  assert.ok(options.intentMissingBidGraceMs <= HOUR);
  if (options.intentMaxOwnCash !== undefined) safe(options.intentMaxOwnCash, 'intent own cash cap');
  options.progressionMode ??= 'fixed';
  assert.ok(['fixed', 'native'].includes(options.progressionMode));
  assert.ok(options.progressionMode !== 'native' || options.sourceMode === 'authored', 'Native progression requires authored sources');
  options.strategyMode ??= options.sourceMode === 'authored' ? 'maintained' : 'baseline';
  assert.ok(['baseline', 'maintained'].includes(options.strategyMode));
  assert.ok(['authored', 'native'].includes(options.budgetMode));
  economicClock.validateModes({ options });
  playerDemand().validateOptions({options,economy});
  for (const key of ['premiumShare', 'producerShare', 'hybridShare']) assert.ok(Number.isFinite(options[key]) && options[key] >= 0 && options[key] <= 1);
  assert.ok(options.producerShare + options.hybridShare <= 1);
  safe(options.actionBudgetSeconds, 'hour action seconds'); assert.ok(options.actionBudgetSeconds <= 3600);
  safe(options.killsPerHour, 'kill cap'); safe(options.nodesPerFamilyTier, 'node count');
  assert.ok(['finite', 'none'].includes(options.seedProfile));
  assert.ok(['authored', 'legacy-v3'].includes(options.sourceMode));
  const world = { version: 3, options, config: economy.blackMarket, catalogs, items, recipes, economy,
    agents: new Map(), book: reward.attachCatalog(reward.normalizeState({}, economy.blackMarket, START), catalogs.itemCatalog.items),
    auction: auction.normalizeMarketStore(), now: START, hour: 0, randomState: (options.seed >>> 0) || 17,
    sequence: 0, instanceSequence: 0, events: [], eventsDropped: 0, stops: {}, resources: [], activities: {},
    sources: { version: 1, sequence: 0, receipts: {}, cacheClaims: {}, sharedTargets: {}, metrics: { attempts: 0, accepted: 0, bySource: {} } },
    pendingActions: {},
    cash: { externalIssued: 0, externalBurned: 0, externalTransferred: 0, bySource: {} }, openingMarks: 0,
    coverage: { complete: false, individualCash: true, individualInventory: true, liveBudgetController: false,
      strategyMode: options.strategyMode, progressionMode: options.progressionMode, intentMode: options.intentMode,
      productionIntents: options.intentMode === 'persistent' ? { scope: 'model-intent-metadata',
        selection: 'Same native backed procurement candidate order; no catalog-profit optimization or reserved bid guarantee',
        deadlineMs: options.intentDeadlineMs, missingBidGraceMs: options.intentMissingBidGraceMs,
        maxOwnCash: options.intentMaxOwnCash ?? 'snapshot initial owned wallet; later credits do not increase cap',
        spendScope: ['native auction purchases/listing fee', 'native caravan purchases', 'native crafting fee', 'native repair service'],
        strategyClaim: 'Declared risk-budget experiment, not canonical human strategy or retention evidence' } : null,
      progression: options.progressionMode === 'native'
        ? 'Native per-profession XP/caps and main-resource harvest XP at successful completion; declared station/combat access remains fixed'
        : 'Scenario professionTier access is fixed; craft/gather XP is not simulated',
      sourceMode: options.sourceMode, chronologicalScheduler: options.sourceMode === 'authored',
      rewardXpBasis: options.sourceMode === 'authored' ? 'Native frozen pre-tier variant rewardBaseXp'
        : 'Historical V3 scaled combat XP; retained only as legacy experiment',
      naturalLoot: 'Actual species qty and enabled production tables; native premium event bonus.',
      prices: 'Fixed authored-anchor seller askMultiplier and procurement reference fallback experiment; actual matches are recorded, not market-clearing price discovery.',
      unmodeled: ['geography/carry/slots', 'within-hour wallclock scheduling/TTL; native book clock advances hourly', 'full combat incoming damage/death', 'human NPC corpse/remnant routes',
        'one medkit per hunting hour is a scenario consumption assumption, not observed incoming damage',
        'magazine reloads and embedded loaded-ammo commodity quantities; runtime loaded metadata is retained unchanged',
        options.progressionMode === 'native' ? 'character level effects and focus; profession XP/access is native'
          : 'profession/character progression and focus', 'unscheduled scavenging/components', 'actual authored geographic node counts',
        'production live reward-budget policy; current authored baseline awards are used'] } };
  if (options.seedProfile === 'finite') {
    for (const key of ['reward', 'supply']) reward.bootstrap(world.book, world.config,
      reward.bootstrapRows(catalogs.itemCatalog.items, world.config, key), key, world.now);
    const seeded=bootstrap.stageAuctionSeed(world.auction,catalogs.itemCatalog.items,world.config,'world',
      (baseId,id)=>({id,itemRuntimeId:id,baseId,condition:100,weaponMods:{}}),world.now);
    world.auction=seeded.book;
    reward.recordItemFlow(world.book,world.config,{opening:seeded.openingRows},world.now);
  }
  const modes = ['pve', 'pve', 'pvp', 'pvpFullDrop', 'pvpBlack'];
  const preferred = ['dustling', 'listener', 'rykhlyak', 'fold', 'fold'];
  const distribution = options.tierDistribution; assert.ok(distribution.length === 5 && Math.abs(sum(distribution) - 1) < 1e-9);
  // Independent seeded permutations prevent producer/premium identities from
  // accidentally selecting only the low tiers of a sorted population.
  function ranks(salt) {
    let state = ((options.seed >>> 0) ^ salt) >>> 0;
    const order = Array.from({ length: population }, (_, i) => i);
    for (let i = population - 1; i > 0; i--) {
      state ^= state << 13; state ^= state >>> 17; state ^= state << 5;
      const j = (state >>> 0) % (i + 1); [order[i], order[j]] = [order[j], order[i]];
    }
    return new Map(order.map((index, rank) => [index, rank]));
  }
  const tierRanks = ranks(0x7e31a2), roleRanks = ranks(0x19c875), premiumRanks = ranks(0xa42f69);
  const generatedRoles = Array.from({ length: population }, (_, i) => input.agents?.[i]?.role
    || (roleRanks.get(i) < Math.floor(population * options.producerShare) ? 'producer'
      : roleRanks.get(i) < Math.floor(population * (options.producerShare + options.hybridShare)) ? 'hybrid' : 'hunter'));
  const tierPositions = new Map();
  for (const role of ['hunter', 'producer', 'hybrid']) {
    const group = generatedRoles.map((value, index) => ({ value, index })).filter(row => row.value === role)
      .sort((a, b) => tierRanks.get(a.index) - tierRanks.get(b.index));
    group.forEach((row, rank) => tierPositions.set(row.index, (rank + .5) / group.length));
  }
  for (let i = 0; i < population; i++) {
    const explicit = input.agents?.[i] || {}, position = tierPositions.get(i);
    let tier = 1, edge = distribution[0]; while (tier < 5 && position >= edge) edge += distribution[tier++];
    if (profile === 'young') tier = 1;
    const role = generatedRoles[i];
    const id = explicit.id || `agent_${i}`; assert.ok(validId(id) && !world.agents.has(id));
    tier = profile === 'young' ? 1 : explicit.tier || tier;
    const agent = { id, accountId: id, index: i, wallet: explicit.wallet ?? input.startingMarks ?? (profile === 'young' ? 0 : 1000),
      inventory: new Map(), conditions: new Map(), tier, role, premium: explicit.premium ?? premiumRanks.get(i) < Math.floor(population * options.premiumShare),
      mode: explicit.mode || modes[tier - 1], species: explicit.species || explicit.route?.species || preferred[tier - 1],
      weaponId: explicit.weaponId || (tier === 1 ? 'pistol' : `pistolT${tier}`), stationTier: explicit.stationTier ?? (profile === 'young' ? 1 : tier),
      professionTier: explicit.professionTier ?? (profile === 'young' ? 1 : tier),
      profile: { repairNorm: 0, scienceNorm: 0, talentRanks: {}, residentBonuses: {}, ...explicit.profile },
      professionXp: clone(explicit.professionXp || {}),
      hp: 100, maxHp: 100, injuries: [], xp: 0, huntHead: 0, activeMs: 0, workedMs: 0,
      timeRemainingMs: 0, lastMedkitHour: -1, stops: {}, active: false };
    if(stationPlots.enabled(world))agent.stationRefs=clone(explicit.stationRefs||{});
    if (persistentProduction(world)) agent.productionIntents = productionIntents.createState(agent.id);
    openingProgression(world, agent, explicit, profile);
    safe(agent.wallet); assert.ok(['hunter', 'producer', 'hybrid'].includes(role));
    world.agents.set(id, agent); world.openingMarks = add(world.openingMarks, agent.wallet);
    const opening = explicit.inventory || (profile === 'young' ? [] : [agent.weaponId,
      ...['leather', 'boots'].map(group => [...items.values()].find(item => item.tierGroup === group && item.tier === tier)?.id || group),
      ...(['producer', 'hybrid'].includes(role) ? ['pickaxe', 'axe', 'handPump', 'sickle', 'skinningKnife']
        .map(group => [...items.values()].find(item => item.tierGroup === group && item.tier === Math.max(1, tier - 1))?.id || group) : [])]
      .map(itemId => ({ id: itemId, qty: 1 })));
    for (const row of opening) {
      const nativeRecords = row.records || [];
      grantItems(world, agent, [row], { source: 'opening', condition: row.condition,
        ...(nativeRecords.some(record => record.id || record.itemRuntimeId)
          ? { drawn: { itemRuntimeRecords: { [row.id]: nativeRecords } } }
          : { recordTemplates: { [row.id]: nativeRecords } }) });
    }
    pinPersonalKit(world, agent);
  }
  for (const family of catalogs.config.families) if (family.resourceType && family.resourceType !== 'hide')
    for (let tier = 1; tier <= 5; tier++) for (let i = 0; i < options.nodesPerFamilyTier; i++) {
      const charges = gathering.nodeCharges(catalogs.config, tier);
      world.resources.push({ id: `node_${family.id}_${tier}_${i}`, itemId: family.raw.ids[tier - 1], charges, maxCharges: charges });
    }
  if (authored(world)) {
    const manifest = getResourceManifest(options);
    world.resources = manifest.resources;
    world.coverage.resources = { ...manifest.coverage, summary: manifest.summary, sourceFiles: manifest.sourceFiles };
    world.coverage.sources = require('./reward-world-sources').coverage();
    world.coverage.unmodeled = world.coverage.unmodeled.filter(value => !value.startsWith('within-hour')
      && value !== 'human NPC corpse/remnant routes' && value !== 'actual authored geographic node counts');
    world.coverage.unmodeled.push('Live faction supply and dynamic NPC encounter population; human allowlists are finite authored actors');
  }
  conservation(world); budgetOperations.initialize(world); economicClock.initialize(world);
  if (fundedDemand(world)) playerDemand().initialize(world); stationPlots.initialize(world);
  if(world.options.investmentMode!==undefined)investmentPolicy().initialize(world);
  return world;
}
function stepLegacy(world, { activeIds = [...world.agents.keys()], reservedIds = [] } = {}) {
  const active = new Set(activeIds), reserved = new Set(reservedIds);
  for (const id of [...active, ...reserved]) if (!world.agents.has(id)) throw new TypeError('Unknown scheduled agent');
  world.events = []; world.eventsDropped = 0;
  for (const resource of world.resources) if (!resource.expiresAt && resource.respawnAt <= world.now) {
    resource.charges = resource.maxCharges; delete resource.respawnAt;
  }
  world.resources = world.resources.filter(row => !row.expiresAt || row.expiresAt > world.now);
  auction.expireOrders(world.auction, auction.normalizeMarketRules(raw.auctions), world.now);
  reward.maintenanceProcurement(world.book, world.config, priceOf, world.now);
  const actors = [...world.agents.values()];
  for (const agent of actors) {
    agent.active = active.has(agent.id); agent.timeRemainingMs = agent.active ? world.options.actionBudgetSeconds * 1000 : 0;
    if (agent.active) agent.activeMs = add(agent.activeMs, agent.timeRemainingMs);
    if (agent.active) claim(world, agent);
  }
  // Round-robin actions interleave actual native rewards and trades; no whole
  // hour of base loot receives priority over another owner's premium bonus.
  const stopped = new Set(reserved);
  for (let round = 0; round < world.options.maxActionsPerHour; round++) {
    let progressed = false;
    for (let i = 0; i < actors.length; i++) {
      const agent = actors[(i + world.hour) % actors.length];
      if (!agent.active || stopped.has(agent.id) || agent.timeRemainingMs <= 0) continue;
      const before = agent.timeRemainingMs;
      let result = agent.role === 'producer' || agent.role === 'hybrid' && round % 2 === 0
        ? actProducer(world, agent) : actHunter(world, agent);
      if (agent.role === 'hybrid' && !result.ok && agent.timeRemainingMs > 0) {
        stop(world, agent, result);
        result = round % 2 === 0 ? actHunter(world, agent) : actProducer(world, agent);
      }
      if (!result.ok) { stop(world, agent, result); stopped.add(agent.id); }
      progressed ||= agent.timeRemainingMs < before || result.ok;
    }
    if (!progressed) break;
  }
  const phase = { hour: world.hour, from: world.now, through: world.now + HOUR,
    activeIds: [...active], reservedIds: [...reserved], eventsDropped: world.eventsDropped };
  world.lastPhase = phase; world.hour++; world.now += HOUR;
  reward.tick(world.book, world.config, priceOf, world.now);
  conservation(world); return phase;
}
function queuePush(queue, value) {
  queue.push(value); let index = queue.length - 1;
  while (index) { const parent = (index - 1) >> 1;
    if (queue[parent].at < value.at || queue[parent].at === value.at && queue[parent].order <= value.order) break;
    queue[index] = queue[parent]; index = parent;
  }
  queue[index] = value;
}
function queuePop(queue) {
  const first = queue[0], last = queue.pop(); if (!queue.length) return first;
  let index = 0;
  while (index * 2 + 1 < queue.length) {
    let child = index * 2 + 1;
    if (child + 1 < queue.length && (queue[child + 1].at < queue[child].at
      || queue[child + 1].at === queue[child].at && queue[child + 1].order < queue[child].order)) child++;
    if (last.at < queue[child].at || last.at === queue[child].at && last.order <= queue[child].order) break;
    queue[index] = queue[child]; index = child;
  }
  queue[index] = last; return first;
}
function step(world, options = {}) {
  if (!authored(world)) return stepLegacy(world, options);
  if (!world.phaseState) {
    const active = new Set(options.activeIds || world.agents.keys()), reserved = new Set(options.reservedIds || []);
    for (const id of [...active, ...reserved]) if (!world.agents.has(id)) throw new TypeError('Unknown scheduled agent');
    world.events = []; world.eventsDropped = 0;
    const phase = world.phaseState = { hour: world.hour, from: world.now, through: world.now + HOUR,
      activeIds: [...active], reservedIds: [...reserved], queue: [], order: 0 };
    const nextClock = economicClock.nextAt(world);
    if (nextClock !== null) {
      if (nextClock < world.now) throw new Error('Missed chronological world clock');
      if (nextClock <= phase.through) queuePush(phase.queue, { at: nextClock, order: -1, economyClock: true });
    }
    const actors = [...world.agents.values()];
    for (let index = 0; index < actors.length; index++) {
      const agent = actors[(index + world.hour) % actors.length];
      agent.active = active.has(agent.id); agent.timeRemainingMs = agent.active ? world.options.actionBudgetSeconds * 1000 : 0;
      if (!agent.active) continue;
      agent.activeMs = add(agent.activeMs, agent.timeRemainingMs); claim(world, agent);
      if (!reserved.has(agent.id)) queuePush(phase.queue, { at: world.now, order: ++phase.order, agentId: agent.id, round: 0 });
    }
  }
  queueInvestmentClock(world);
  const phase = world.phaseState; let processed = 0;
  const limit = options.maxEvents ?? Infinity;
  while (phase.queue.length && processed++ < limit) {
    const job = queuePop(phase.queue); world.now = job.at;
    if (job.investmentClock) {
      try { const due=investmentPolicy().onClock(world);if(due?.ok===false)throw new Error(due.error||due.reason); }
      catch(error){queuePush(phase.queue,job);throw error;}
      queueInvestmentClock(world);continue;
    }
    if (job.economyClock) {
      try {
        if (fundedDemand(world)) playerDemand().runClock(world,()=>economicClock.runDue(world));
        else economicClock.runDue(world);
      }
      catch (error) { queuePush(phase.queue, job); throw error; }
      const next = economicClock.nextAt(world);
      if (next !== null && next <= phase.through) queuePush(phase.queue, { at: next, order: -1, economyClock: true });
      continue;
    }
    const agent = world.agents.get(job.agentId); let result;
    if (job.complete) {
      const pending = world.pendingActions[agent.id]; assert.ok(pending && pending.finishAt === job.at);
      phase.completing = pending;
      if(investing(world)&&pending.investment) {
        try {
          result=investmentPolicy().completePending(world,pending,(draft,owner)=>pending.kind==='gather'
            ?gather(draft,owner,pending.args.id):pending.kind==='craft'
              ?craft(draft,owner,pending.args.id,pending.args.options):(()=>{throw new Error('Unsupported investment child');})());
          if(!result.ok&&!result.nativePlotRefusal)throw new Error('Prevalidated investment child failed: '+(result.error||result.reason));
        }catch(error){delete phase.completing;queuePush(phase.queue,job);throw error;}
      }
      else if(pending.kind==='craft'&&stationPlots.enabled(world)) {
        // Only the unaccepted domain call is retryable. Post-commit source
        // attribution below remains outside this catch and must never reroll.
        try {
          result=craft(world,agent,pending.args.id,pending.args.options);
          if(!result.ok&&!result.nativePlotRefusal)throw new Error(`Prevalidated pending action failed: ${result.reason}`);
        }catch(error){
          delete phase.completing;queuePush(phase.queue,job);throw error;
        }
      }
      else if (pending.kind === 'hunt' && world.options.plotBudgetMode === 'native') {
        try {
          result = hunt(world, agent, pending.args);
          if (!result.ok) throw new Error(`Prevalidated pending action failed: ${result.reason}`);
        } catch (error) { delete phase.completing; queuePush(phase.queue, job); throw error; }
      }
      else if (pending.kind === 'gather') result = gather(world, agent, pending.args.id);
      else if (pending.kind === 'craft') result = craft(world, agent, pending.args.id, pending.args.options);
      else if (pending.kind === 'hunt') result = hunt(world, agent, pending.args);
      else if (pending.kind === 'source') result = sourceAction(world, agent, pending.args.opportunity);
      else throw new Error('Unknown pending native action');
      delete phase.completing; delete world.pendingActions[agent.id];
      if(!result.ok&&pending.kind==='craft'&&stationPlots.enabled(world)&&result.nativePlotRefusal) {
        event(world,{kind:'craft-refused',agentId:agent.id,itemId:pending.args.id,reason:result.reason,spentMilliseconds:pending.milliseconds});
        stop(world,agent,result);continue;
      }
      if (!result.ok) throw new Error(`Prevalidated pending action failed: ${result.reason}`);
      if (pending.sourceContext) {
        const adapter = require('./reward-world-sources');
        const accepted = adapter.acceptDelegated(world, module.exports, agent,
          pending.sourceContext.opportunity, result, pending.sourceContext.before);
        if (!accepted.ok) throw new Error(`Pending source attribution failed: ${accepted.reason}`);
        event(world, { kind: 'source', agentId: agent.id, sourceId: pending.sourceContext.opportunity.id,
          operationId: pending.sourceContext.opportunity.operationId, sourceKind: pending.sourceContext.opportunity.kind,
          items: accepted.items || [], inventoryDelta: accepted.inventoryDelta || [], walletDelta: accepted.walletDelta || 0,
          milliseconds: pending.milliseconds });
      }
      if (pending.kind === 'hunt' && !pending.sourceContext) liquidateSpare(world, agent);
      queuePush(phase.queue, { at: world.now, order: ++phase.order, agentId: agent.id, round: job.round });
      queueInvestmentClock(world);continue;
    }
    if (agent.timeRemainingMs <= 0 || job.round >= world.options.maxActionsPerHour) continue;
    const projectResult=investing(world)?investmentPolicy().act(world,agent.id):null;
    result = projectResult || (agent.role === 'producer' || agent.role === 'hybrid' && job.round % 2 === 0
      ? actProducer(world, agent) : actHunter(world, agent));
    if (agent.role === 'hybrid' && !result.ok && !result.pending && !result.retryAt && agent.timeRemainingMs > 0) {
      stop(world, agent, result); result = job.round % 2 === 0 ? actHunter(world, agent) : actProducer(world, agent);
    }
    const pending = world.pendingActions[agent.id];
    if (pending) queuePush(phase.queue, { at: pending.finishAt, order: ++phase.order, agentId: agent.id, round: job.round + 1, complete: true });
    else if (result.retryAt > world.now && result.retryAt < Math.min(phase.through, world.now + agent.timeRemainingMs)) {
      const wait = result.retryAt - world.now; if(!result.calendarWait)agent.timeRemainingMs -= wait;
      queuePush(phase.queue, { at: result.retryAt, order: ++phase.order, agentId: agent.id, round: job.round + 1 });
    } else if (result.ok) queuePush(phase.queue, { at: world.now, order: ++phase.order, agentId: agent.id, round: job.round + 1 });
    else stop(world, agent, result);
    queueInvestmentClock(world);
  }
  if (phase.queue.length) return { complete: false, hour: phase.hour, now: world.now };
  assert.equal(Object.keys(world.pendingActions).length, 0, 'Unfinished actions at hour boundary');
  world.now = phase.through; world.hour++;
  pruneExpiredResourceDescriptors(world);
  world.lastPhase = { hour: phase.hour, from: phase.from, through: phase.through,
    activeIds: phase.activeIds, reservedIds: phase.reservedIds, eventsDropped: world.eventsDropped };
  delete world.phaseState;
  if (world.activities?.bases && Object.keys(world.activities.bases).length)
    require('./reward-world-sources').advanceSources(world, module.exports, world.now);
  if (world.options.clockMode !== 'native') reward.tick(world.book, world.config, priceOf, world.now);
  conservation(world); return world.lastPhase;
}
function snapshotProjection(world) {
  return { version: 3, options: world.options, now: world.now, hour: world.hour, randomState: world.randomState,
    ...(world.budget ? { budget: budgetOperations.snapshot(world) } : {}),
    ...(world.clock ? { clock: world.clock } : {}),
    sequence: world.sequence, instanceSequence: world.instanceSequence, openingMarks: world.openingMarks, cash: world.cash, book: JSON.parse(JSON.stringify(world.book)),
    auction: world.auction, resources: world.resources, activities: world.activities, sources: world.sources, sourceMetrics: world.sourceMetrics,
    pendingActions: world.pendingActions, phaseState: world.phaseState, stops: world.stops,
    ...(world.investment===undefined?{}:{investment:world.investment}),
    events: world.events, eventsDropped: world.eventsDropped, lastPhase: world.lastPhase, coverage: world.coverage,
    agents: [...world.agents.values()].map(agent => ({ ...agent, inventory: [...agent.inventory], conditions: [...agent.conditions] })) };
}
function snapshot(world) { return clone(snapshotProjection(world)); }
function restore(saved) {
  assert.equal(saved.version, 3); return materializeOwned(clone(saved));
}
// snapshotProjection already owns a JSON-detached book. Clone the rest once;
// all existing normalization/validation still runs on exclusively owned data.
function transactionDraft(world) {
  const projection = snapshotProjection(world), privateBook = projection.book;
  const saved = clone({ ...projection, book: null }); saved.book = privateBook;
  return materializeOwned(saved);
}
function materializeOwned(saved) {
  saved.options.intentMode ??= 'legacy';
  assert.ok(['legacy', 'persistent'].includes(saved.options.intentMode));
  if (saved.options.intentMode === 'persistent') {
    assert.equal(saved.options.sourceMode, 'authored');
    for (const agent of saved.agents) {
      if (!agent.productionIntents) throw new TypeError('Missing saved production intent state');
      agent.productionIntents = productionIntents.createState(agent.id, agent.productionIntents);
    }
  }
  saved.options.progressionMode ??= 'fixed';
  assert.ok(['fixed', 'native'].includes(saved.options.progressionMode));
  if (saved.options.progressionMode === 'native') {
    assert.equal(saved.options.sourceMode, 'authored');
    for (const agent of saved.agents) validateProgressionAgent(agent);
  }
  const world = { ...saved, config: economy.blackMarket, economy, catalogs, items, recipes,
    book: reward.attachCatalog(reward.normalizeState(saved.book, economy.blackMarket, saved.now), catalogs.itemCatalog.items),
    auction: auction.normalizeMarketStore(saved.auction),
    agents: new Map(saved.agents.map(agent => [agent.id, { ...agent, inventory: new Map(agent.inventory), conditions: new Map(agent.conditions) }])) };
  budgetOperations.restore(world); economicClock.restore(world);
  if (fundedDemand(world)) playerDemand().restore(world); stationPlots.restore(world);
  if(world.options.investmentMode!==undefined||world.investment!==undefined)investmentPolicy().restore(world);
  return world;
}
function restart(world) { const result = restore(snapshot(world)); conservation(result); return result; }
function transaction(world, operation) {
  const draft = transactionDraft(world); let result, installBinding;
  if (productionFrames.has(world)) productionFrames.set(draft, new Set(productionFrames.get(world)));
  if(investing(world))investmentPolicy().copyFrame(world,draft);
  try { result = operation(draft); if (result?.ok === false) return result; conservation(draft);
    installBinding = budgetOperations.prepareAdoption(world, draft); }
  catch (error) { return { ok: false, reason: 'transaction-aborted', error: error.message }; }
  const owners = world.agents;
  if (world.phaseState && draft.phaseState) { Object.assign(world.phaseState, draft.phaseState); draft.phaseState = world.phaseState; }
  for (const [id, next] of draft.agents) if (owners.has(id)) {
    const original = owners.get(id); for (const key of Object.keys(original)) delete original[key];
    Object.assign(original, next); draft.agents.set(id, original);
  }
  Object.assign(world, draft); if (installBinding) installBinding(); else budgetOperations.rebind(world); return result ?? { ok: true };
}
function conservation(world) {
  const native = world.book.metrics, extra = world.activities?.monetary || {};
  assert.equal(world.config.startingTreasury + native.funded - native.procurementIssued - native.retiredFunding,
    world.book.treasury, 'Native procurement permission conservation');
  assert.equal(native.paid, native.procurementIssued + native.procurementTransferred, 'Procurement issuance/transfer split');
  const custody = sum([...world.agents.values()].map(agent => agent.wallet))
    + sum(Object.values(world.book.supplyReserve || {}))
    + sum(Object.values(world.auction.orders).filter(row => row.side === 'buy').map(row => row.escrow))
    + sum(Object.values(world.auction.shelves).map(row => row.silver)) + (extra.custody || 0);
  const issued = native.issued + native.procurementIssued + (world.auction.metrics?.issued || 0)
    + world.cash.externalIssued + (extra.issued || 0);
  const burned = native.burned + (world.auction.metrics?.burned || 0) + world.cash.externalBurned + (extra.burned || 0);
  const difference = world.openingMarks + issued - burned - custody;
  assert.equal(difference, 0, 'Individual world cash conservation');
  const physical = new Map(), runtimeOwners = new Map();
  const put = (id, n) => physical.set(id, (physical.get(id) || 0) + n);
  const instance = (record, owner, count = 1) => {
    if (!record) return;
    const id = record.itemRuntimeId || record.id;
    assert.ok(typeof id === 'string' && id.length, `Runtime instance without identity at ${owner}`);
    assert.equal(count, 1, `Whole runtime instance represented by multiple quantities at ${owner}`);
    assert.ok(!runtimeOwners.has(id), `Duplicate runtime instance ${id}: ${runtimeOwners.get(id)} and ${owner}`);
    runtimeOwners.set(id, owner);
  };
  for (const agent of world.agents.values()) {
    safe(agent.wallet);
    for (const [id, n] of agent.inventory) { safe(n); put(id, n); }
    for (const [id, lots] of agent.conditions) {
      assert.equal(sum(lots.map(row => row.qty)), qty(agent, id), 'Individual condition custody');
      for (const lot of lots) instance(lot.record, `agent:${agent.id}:${id}`, lot.qty);
    }
  }
  for (const id of Object.keys(world.book.stock)) {
    put(id, reward.stockCount(world.book, id));
    for (const lot of world.book.stock[id]) instance(lot.record, `warehouse:${id}`, lot.qty ?? 1);
  }
  for (const order of Object.values(world.auction.orders)) if (order.side === 'sell') {
    put(order.itemId, order.qty);
    assert.ok((order.records || []).length <= order.qty, 'Auction has more runtime records than physical items');
    for (const record of order.records || []) instance(record, `auction:${order.id}`);
  }
  for (const [ownerId, shelf] of Object.entries(world.auction.shelves)) for (const row of shelf.items) {
    put(row.itemId, row.qty);
    assert.ok((row.records || []).length <= row.qty, 'Shelf has more runtime records than physical items');
    for (const record of row.records || []) instance(record, `shelf:${ownerId}:${row.itemId}`);
  }
  for (const [id, n] of Object.entries(world.activities?.itemCustody || {})) put(id, n);
  // Pending physical delivery is custody. Receipts, artifact proof mirrors and
  // prior award snapshots are evidence, and are deliberately not counted again.
  for (const [ownerId, pending] of Object.entries(world.activities?.pending || {})) for (const draw of pending)
    for (const [id, records] of Object.entries(draw.itemRuntimeRecords || {})) {
      const n = (draw.loot || []).filter(row => row.id === id).reduce((total, row) => total + row.qty, 0);
      assert.ok(records.length <= n, 'Pending delivery has more records than physical units');
      for (const record of records) instance(record, `pending:${ownerId}:${id}`);
    }
  let itemDifference = 0; const byItem = {};
  for (const [id, row] of Object.entries(world.book.itemFlows.byItem)) {
    const gap = row.opening + row.world + row.crafted + row.recycled - row.consumed - row.destroyed - row.systemConsumed - (physical.get(id) || 0);
    assert.equal(gap, 0, `Individual world item conservation ${id}`); byItem[id] = gap; itemDifference += Math.abs(gap); physical.delete(id);
  }
  assert.ok([...physical.values()].every(n => n === 0), 'Physical goods without an authored/accepted source');
  return { cash: { opening: world.openingMarks, issued, burned, custody, difference }, items: { difference: itemDifference, byItem },
    runtimeInstances: { uniqueHeldIds: runtimeOwners.size, duplicates: 0, receiptMirrorsExcluded: true,
      embeddedAmmoQuantityCovered: false }, treasuryPermission: world.book.treasury, complete: false, scope: 'modeled-world' };
}
function simulate(options = {}, hooks = {}) {
  let world = createWorld(options); const hours = options.hours ?? 24;
  for (let hour = 0; hour < hours; hour++) {
    const schedule = typeof hooks.schedule === 'function' ? hooks.schedule(world, hour) : {};
    step(world, schedule); if (hooks.afterHour) hooks.afterHour(world, module.exports); conservation(world);
    if (options.restartAtHour === world.hour) world = restart(world);
  }
  return world;
}
module.exports = { investmentSummary, playerDemandSummary, clockAdapter: economicClock, createWorld, step, simulate, restart, restore, snapshot, transaction, conservation,
  credit, debit, burn, transferCash, grantItems, consumeItems, destroyItems, transferItems, spendTime,
  claim, list, buyAuction, buySupply, sellToBook, repair, craft, gather, hunt, obtain, sourceAction,
  pinPersonalKit, personalSurplus, repairGatherTool, prepareHunt, actProducer, actHunter, liquidateSpare,
  stationSourceFiles:()=>stationPlots.sourceFiles(catalogs), resolveStation:(w,a,id)=>stationPlots.resolve(w,a,recipes.get(id)),
  getResourceManifest, resourceSourceFiles, runtime, catalogs, items, recipes, economy, START, HOUR };
