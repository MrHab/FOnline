'use strict';

// Opt-in bridge for actual named world mutations, committed together with
// their scoped cost and income evidence.
const budget = require('./reward-world-budget');
const reward = require('../src/server/reward-market');
const frames = new WeakMap(), personalFrames = new WeakSet(), plotParents = new WeakMap();
const clone = value => structuredClone(value), MICRO = 1000000;
const actorOf = (world, actor) => world.agents.get(typeof actor === 'string' ? actor : actor?.id);
const native = world => world.options?.budgetMode === 'native' && world.budget?.version === 1;
const active = (world, actor) => frames.get(world)?.has(actorOf(world, actor)?.id) === true;
const shouldWrap = (world, actor) => native(world) && !!actorOf(world, actor) && !active(world, actor);
const shouldTransfer = (world, from, to) => shouldWrap(world, from) && shouldWrap(world, to)
  && actorOf(world, from) !== actorOf(world, to);
function enter(world, actor) { const set = frames.get(world) || new Set(); set.add(actor.id); frames.set(world, set); }
function leave(world, actor) { const set = frames.get(world); set?.delete(actor.id); if (!set?.size) frames.delete(world); }
function snapshotActor(actor) {
  return { inventory: new Map(actor.inventory), wallet: actor.wallet,
    conditions: clone([...actor.conditions]), issued: 0, transferred: 0 };
}
function delta(before, after, positive) {
  const keys = new Set([...before.keys(), ...after.keys()]);
  return [...keys].flatMap(id => { const qty = positive ? (after.get(id) || 0) - (before.get(id) || 0)
    : (before.get(id) || 0) - (after.get(id) || 0); return qty > 0 ? [{ id, qty, slot: 'bag' }] : []; });
}
function conditionRows(entries) {
  return new Map(entries.flatMap(([itemId, lots]) => lots.map((lot, index) => [lot.record?.itemRuntimeId || lot.record?.id || `${itemId}:${index}`,
    { itemId, condition: lot.c, qty: lot.qty }])));
}
function wearRows(before, actor) {
  const previous = conditionRows(before.conditions), current = conditionRows([...actor.conditions]);
  return [...current].flatMap(([wearKey, row]) => previous.has(wearKey) && previous.get(wearKey).condition !== row.condition
    ? [{ itemId: row.itemId, wearKey }] : []);
}
function evidenceFor(world, actor, kind, before, result) {
  const inputs = delta(before.inventory, actor.inventory, false), outputs = delta(before.inventory, actor.inventory, true);
  const debit = before.wallet - actor.wallet, evidence = { basisAction: { kind: 'unknown' }, cashPurpose: 'other', wear: wearRows(before, actor) };
  if (kind === 'gather' && !inputs.length) evidence.basisAction = { kind: 'gather', outputs };
  if (kind === 'craft' && outputs.length === 1 && debit >= 0)
    evidence.basisAction = { kind: 'craft', inputs, output: outputs[0], cashFeeMicros: debit * MICRO };
  if (kind === 'purchase' && outputs.length === 1 && !inputs.length && debit > 0) {
    evidence.cashPurpose = 'supplyPurchase';
    evidence.basisAction = { kind: 'purchase', cashCostMicros: debit * MICRO,
      outputs: [{ ...outputs[0], totalCostMicros: debit * MICRO }] };
  }
  if (kind === 'use') {
    evidence.basisAction = { kind: 'use', items: inputs }; evidence.uses = { items: inputs };
  }
  if (kind === 'service') evidence.service = { nativeResult: true };
  if (kind === 'sale' && inputs.length === 1 && !outputs.length && actor.wallet > before.wallet) {
    const paid = actor.wallet - before.wallet;
    const issued = world.book.metrics.procurementIssued - before.issued;
    const transferred = world.book.metrics.procurementTransferred - before.transferred;
    if (paid === issued + transferred && issued >= 0 && transferred >= 0) evidence.incomeAction = { kind: 'sale',
      rows: [{ ...inputs[0], paid, issued, transferred,
        conditionMode: world.items.get(inputs[0].id)?.conditionMode === 'none' ? 'none' : 'conditioned' }] };
  }
  return evidence;
}
function envelope(world, owners, options = {}) {
  const previous = { ...world }, originals = owners.map(owner => actorOf(world, owner));
  const restoreBinding = world.options.plotBudgetMode === 'native' ? budget.captureBinding(world) : null;
  world.agents = new Map(world.agents);
  for (const original of originals) {
    const next = clone({ ...original, inventory: [...original.inventory], conditions: [...original.conditions] });
    next.inventory = new Map(next.inventory); next.conditions = new Map(next.conditions);
    world.agents.set(next.id, next);
  }
  world.book = reward.stageTransaction(world.book, [...new Set([...Object.keys(world.book.stock), ...Object.keys(world.book.orders)])]);
  world.cash = { ...world.cash, bySource: { ...world.cash.bySource } }; world.events = world.events.slice();
  world.pendingActions = { ...world.pendingActions };
  if (options.auction) world.auction = clone(world.auction);
  // Gathering only changes charges/respawn metadata of this actual family.
  // A synchronous undo preserves the native resource-array index on success.
  const resourceUndo = options.resourceId ? world.resources.filter(row => row.itemId === options.resourceId)
    .map(row => [row, clone(row)]) : [];
  const finish = accepted => {
    const installBinding = accepted && restoreBinding ? budget.prepareAdoption(world, world) : null;
    if (accepted) {
      reward.commitTransaction(world.book);
      for (const original of originals) {
        const next = world.agents.get(original.id);
        for (const key of Object.keys(original)) delete original[key]; Object.assign(original, next);
        world.agents.set(original.id, original);
      }
    } else {
      for (const [row, saved] of resourceUndo) {
        for (const key of Object.keys(row)) delete row[key]; Object.assign(row, saved);
      }
      for (const key of Object.keys(world)) if (!Object.hasOwn(previous, key)) delete world[key];
      Object.assign(world, previous);
    }
    if (restoreBinding) { if (installBinding) installBinding(); else restoreBinding(); }
    else rebind(world);
  };
  return finish;
}
function run(world, owner, kind, mutate, options = {}) {
  let actor = actorOf(world, owner);
  if (!shouldWrap(world, actor)) return mutate();
  const parent = plotParents.get(world);
  const finish = personalActive(world) || parent ? null : envelope(world, [actor], options);
  actor = actorOf(world, actor);
  const before = snapshotActor(actor), sequence = parent?.sequence ?? (world.budget.operationSequence || 0) + 1;
  before.issued = world.book.metrics.procurementIssued; before.transferred = world.book.metrics.procurementTransferred;
  const operationId = parent ? `${parent.operationId}:child:${++parent.childSequence}:${kind}` : `world-operation:${sequence}:${kind}`;
  const token = budget.beginOperation(world, actor, { operationId });
  let result, craftCapability, ownParent;
  const plotAdapter = world.options.plotBudgetMode === 'native' ? require('./reward-world-plot-budget') : null;
  try {
    if (plotAdapter && kind === 'craft') {
      if (!options.nativePlotCraft) throw new Error('Native plot craft requires its named operation context');
      craftCapability = plotAdapter.beginCraft(world, actor, { ...options.nativePlotCraft, operationToken: token });
      if (!parent) {
        ownParent = { capability: craftCapability, sequence, operationId, childSequence: 0, changed: false };
        plotParents.set(world, ownParent);
      }
    }
    enter(world, actor);
    try { result = mutate(); } finally { leave(world, actor); }
    const changed = before.wallet !== actor.wallet || JSON.stringify([...before.inventory]) !== JSON.stringify([...actor.inventory])
      || JSON.stringify(before.conditions) !== JSON.stringify([...actor.conditions]);
    if (changed) {
      const evidence = result?.ok === false ? {} : evidenceFor(world, actor, kind, before, result);
      if (craftCapability) {
        if (result?.ok === false) plotAdapter.cancelCraft(world, craftCapability);
        else { plotAdapter.commitCraft(world, craftCapability, result || { ok: true }); evidence.plotCraftCapability = craftCapability; }
      }
      budget.commitOperation(world, token, result || { ok: true }, evidence);
      if (parent) parent.changed = true;
      else if (ownParent) ownParent.changed = true;
      else world.budget = { ...world.budget, operationSequence: sequence };
    }
    if (!changed && craftCapability) plotAdapter.cancelCraft(world, craftCapability);
    if (ownParent?.changed) world.budget = { ...world.budget, operationSequence: sequence };
    if (finish) finish(true);
  } catch (error) {
    if (finish) finish(false);
    throw error;
  } finally { if (ownParent) plotParents.delete(world); }
  return result;
}
// Only a private native plot capability opens this parent. Its outer named
// activity/station transaction owns ALL domain and sidecar rollback. Child
// wallet boundaries share one sequence and never adopt partial actor drafts.
function plotActivity(world, capability, mutate) {
  if (!native(world)) return mutate();
  const adapter = require('./reward-world-plot-budget'); adapter.assertParent(world, capability);
  if (plotParents.has(world)) throw new Error('Nested native plot parent');
  const sequence = (world.budget.operationSequence || 0) + 1;
  const parent = { capability, sequence, operationId: `world-plot:${sequence}:activity`, childSequence: 0, changed: false };
  plotParents.set(world, parent);
  try {
    const result = mutate();
    if (result?.ok !== false && parent.changed) world.budget = { ...world.budget, operationSequence: sequence };
    return result;
  } finally { plotParents.delete(world); }
}
function plotParentCapability(world) {
  const parent = plotParents.get(world);
  if (!parent) throw new Error('Plot payout requires an accepted named parent frame');
  return parent.capability;
}
function payout(world, capability, mutate) {
  const adapter = require('./reward-world-plot-budget'), parent = plotParents.get(world);
  if (!parent) throw new Error('Plot payout requires its native parent');
  const actor = adapter.payoutActor(world, capability, parent.capability);
  if (!actor) { const result = mutate(); adapter.commitPayout(world, capability, result); return result; }
  if (active(world, actor)) throw new Error('Plot payout receiver already has a cash frame');
  // Begin before takePayout. No audit/admission/restore runs in the temporary
  // gap between removing plot custody and adding the authoritative wallet.
  const before = actor.wallet, token = budget.beginOperation(world, actor,
    { operationId: `${parent.operationId}:child:${++parent.childSequence}:payout` });
  enter(world, actor); let result;
  try { result = mutate(); } finally { leave(world, actor); }
  adapter.commitPayout(world, capability, result);
  if (actor.wallet !== before) {
    budget.commitOperation(world, token, result, { basisAction: { kind: 'unknown' }, cashPurpose: 'other' });
    parent.changed = true;
  }
  return result;
}
function transfer(world, from, to, mutate) {
  let a = actorOf(world, from), b = actorOf(world, to);
  if (!native(world) || !a || !b || a === b || active(world, a) || active(world, b)) return mutate();
  const finish = envelope(world, [a, b]); a = actorOf(world, a); b = actorOf(world, b);
  const sequence = (world.budget.operationSequence || 0) + 1;
  const tokens = [a, b].map((actor, index) => budget.beginOperation(world, actor,
    { operationId: `world-transfer:${sequence}:${index}` }));
  try {
    enter(world, a); enter(world, b); let result;
    try { result = mutate(); } finally { leave(world, a); leave(world, b); }
    if (result?.ok !== false) {
      for (const token of tokens) budget.commitOperation(world, token, result || { ok: true });
      world.budget = { ...world.budget, operationSequence: sequence };
    }
    finish(result?.ok !== false); return result;
  } catch (error) { finish(false); throw error; }
}
function initialize(world) {
  if (world.options.budgetMode !== 'native') return world;
  budget.initialize(world, { scopeManifest: { operations: budget.REQUIRED_OPERATIONS,
    hooks: { gather: 'accepted-native-yield-and-condition', craft: 'actual-net-inputs-and-fee',
      buySupply: 'actual-paid-basis', buyAuction: 'actual-paid-basis', sellToBook: 'actual-issued-transferred-split',
      repair: 'actual-native-quote-and-debit', consumeItems: 'explicit-use-only',
      list: 'unknown-custody-and-other-cash', claim: 'unknown-custody-and-cash',
      transferItems: 'unknown-two-owner-boundary', transferCash: 'unknown-two-owner-boundary',
      credit: 'unknown-cash', debit: 'other-cash', burn: 'other-cash', grantItems: 'unknown-grant',
      destroyItems: 'unknown-physical-sink', hunt: 'personal-draft-use-before-reward-and-native-natural-handoff' },
    ...(world.options.plotBudgetMode === 'native' ? { plotBudget: require('./reward-world-plot-budget').descriptor(world) } : {}),
    unresolved: world.options.activities && world.options.plotBudgetMode !== 'native' ? ['additional-activity-cost-adapters-unconfirmed'] : [],
    assumptions: ['Only named core operations are instrumented; additional activity handlers are not certified.',
      'Hunting consumption/frequency remains the scenario combat assumption; no incoming damage/death is invented.',
      'Original natural rewards use native generated rows and an immediate-pickup custody handoff in the same accepted hunt.',
      'The runner owns the complete frozen code/data source closure; adapter fingerprints are additional restore compatibility.'] } });
  world.coverage = { ...world.coverage, liveBudgetController: true, budgetScope: 'exercised-cohorts', fullServerCoverage: false,
    unmodeled: (world.coverage.unmodeled || []).filter(row => row !== 'production live reward-budget policy; current authored baseline awards are used') };
  return world;
}
function rebind(world) { if (native(world)) budget.bind(world); return world; }
function prepareAdoption(world, draft) { return native(world) && world.options.plotBudgetMode === 'native' ? budget.prepareAdoption(world, draft) : null; }
function restore(world) { if (world.options.budgetMode === 'native') budget.restore(world, world.budget); return world; }
function snapshot(world) { return native(world) ? budget.snapshot(world) : undefined; }

// Shallow world envelope, one cloned owner, COW native book/sidecars. No full
// world JSON copy per kill. Other owners, resource rows and auction are readonly
// throughout hunt; only its new carcass/resource-array membership is adopted.
function personal(world, owner, mutate) {
  const actor = actorOf(world, owner);
  if (!native(world) || !actor || personalFrames.has(world)) return mutate(world, actor);
  const nextActor = clone({ ...actor, inventory: [...actor.inventory], conditions: [...actor.conditions] });
  nextActor.inventory = new Map(nextActor.inventory); nextActor.conditions = new Map(nextActor.conditions);
  const draft = { ...world, agents: new Map(world.agents), cash: { ...world.cash, bySource: { ...world.cash.bySource } },
    book: reward.stageTransaction(world.book, [...new Set([...Object.keys(world.book.stock), ...Object.keys(world.book.orders)])]),
    events: world.events.slice(), resources: world.resources.slice(), pendingActions: { ...world.pendingActions },
    sources: { ...world.sources, sharedTargets: { ...world.sources.sharedTargets } } };
  draft.agents.set(actor.id, nextActor); budget.bind(draft); personalFrames.add(draft);
  let result;
  try { result = mutate(draft, nextActor); }
  catch (error) { throw error; }
  finally { personalFrames.delete(draft); }
  if (result?.ok === false && !result.pending || result?.replay) return result;
  const installBinding = prepareAdoption(world, draft);
  for (const key of Object.keys(actor)) delete actor[key]; Object.assign(actor, nextActor);
  draft.agents.set(actor.id, actor); Object.assign(world, draft); if (installBinding) installBinding(); else rebind(world); return result;
}
const personalActive = world => personalFrames.has(world);

function huntCosts(world, actor, { ammunition, shots, med, weaponId, weaponLot, brokenBelow, restoreQty, shotWear }, api) {
  if (!native(world)) return;
  if (med) run(world, actor, 'use', () => {
    const result = api.consumeItems(world, actor, [{ id: 'medkit', qty: med }], 'hunt-use');
    if (!result.ok) throw new Error('Prevalidated hunt medical supply changed');
    return result;
  });
  let fired = 0;
  while (fired < shots) {
    if (weaponLot.c < brokenBelow) run(world, actor, 'use', () => {
      const result = api.consumeItems(world, actor, [{ id: 'repairKit', qty: 1 }], 'hunt-use');
      if (!result.ok) throw new Error('Prevalidated hunt repair supply changed');
      weaponLot.c = Math.min(100, weaponLot.c + restoreQty); if (weaponLot.record) weaponLot.record.condition = weaponLot.c;
      return result;
    });
    // Keep each repair as its own accepted settlement. Consecutive shots can
    // share one use proof: native condition rounding and FIFO purchase basis
    // are unchanged, without hashing the full owner inventory per bullet.
    let burst = 0, preview = weaponLot.c;
    do { burst++; preview = Math.max(1, preview - shotWear); }
    while (fired + burst < shots && preview >= brokenBelow);
    run(world, actor, 'use', () => {
      const result = api.consumeItems(world, actor, [{ id: ammunition, qty: burst }], 'hunt-use');
      if (!result.ok) throw new Error('Prevalidated hunt ammunition changed');
      for (let index = 0; index < burst; index++) weaponLot.c = Math.max(1, weaponLot.c - shotWear);
      if (weaponLot.record) weaponLot.record.condition = weaponLot.c;
      return result;
    });
    fired += burst;
  }
}
function naturalGrant(world, actor, rows, eventId, mutate) {
  if (!native(world) || !rows.length) return mutate();
  if (!world.book.receipts[eventId]) throw new Error('Natural income origin lacks its accepted native reward receipt');
  const sourceKey = `world-natural:${eventId}`, sequence = (world.budget.operationSequence || 0) + 1;
  budget.registerNaturalSource(world, { sourceKey, receiptId: eventId, rows, physicalRows: rows,
    at: world.now, expiresAt: world.now + 600000 });
  const token = budget.beginOperation(world, actor, { operationId: `world-operation:${sequence}:natural-pickup` });
  const incomeAction = budget.takeNaturalSource(world, token, { sourceKey, before: rows, after: [], rows });
  enter(world, actor); let result;
  try { result = mutate(); } finally { leave(world, actor); }
  budget.commitOperation(world, token, result || { ok: true }, { incomeAction });
  world.budget = { ...world.budget, operationSequence: sequence }; return result;
}
function sourceFiles() { return ['tools/reward-world-budget-operations.js', ...budget.sourceFiles()]; }
module.exports = { native, active, shouldWrap, shouldTransfer, run, transfer, initialize, rebind, restore, snapshot, prepareAdoption,
  personal, personalActive, huntCosts, naturalGrant, sourceFiles, plotActivity, plotParentCapability, payout };
