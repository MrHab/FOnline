'use strict';

// Offline adapter over committed model operations. The production FIFO basis
// module remains the authority. Each modeled actor has an independent bounded
// commodity sidecar. Their quantities must sum to the physical communal bag.
// Shared purchasing allocates actual receipts before use; borrowing, loss and
// recovery remain unknown. This does not model individual wallet solvency.
const assert = require('node:assert/strict');
const basis = require('../src/server/self-provision-basis');
const equal = (a, b) => JSON.stringify(a) === JSON.stringify(b);
const OWNER = 'cohort_hunter';
const RESOURCES = ['ammo9', 'medkit', 'repairKit'];
function inventory(model) {
  return ['hunter', ...(model.solo ? ['producer'] : [])].flatMap(slot =>
    [...model[slot]].map(([id, qty]) => ({ id, qty, slot })))
    .sort((a, b) => a.slot.localeCompare(b.slot) || a.id.localeCompare(b.id));
}
function create(model) {
  const runtime = { state: null, epoch: 0, eventHead: 0,
    previous: inventory(model), operations: {}, faults: {}, maxOwnerLots: 0, capacityLosses: 0 };
  if (model.solo) return runtime;
  const actors = model.equipment.flat();
  runtime.owners = new Map(actors.map(actor => [actor.basisOwnerKey,
    { ownerKey: actor.basisOwnerKey, bag: new Map(), state: null, epoch: 0, eventHead: 0,
      pendingResources: {}, pendingWear: 0 }]));
  runtime.totals = new Map(RESOURCES.map(id => [id, 0]));
  runtime.holders = new Map(RESOURCES.map(id => [id, new Set()]));
  runtime.group = [...runtime.owners.keys()]; runtime.targets = {}; runtime.cursors = {};
  return runtime;
}
const rowsOf = owner => [...owner.bag].map(([id, qty]) => ({ id, qty, slot: 'hunter' }))
  .sort((a, b) => a.id.localeCompare(b.id));
function note(runtime, result, action, previous) {
  runtime.operations[action.kind] = (runtime.operations[action.kind] || 0) + 1;
  if (result.reason) runtime.faults[result.reason] = (runtime.faults[result.reason] || 0) + 1;
  const lots = Object.values(result.state.goods).reduce((n, row) => n + row.lots.length, 0);
  runtime.maxOwnerLots = Math.max(runtime.maxOwnerLots, lots);
  if (result.trusted && ['purchase', 'craft'].includes(action.kind)) {
    const outputs = action.outputs || [action.output];
    for (const row of outputs) {
      const key = JSON.stringify([row.slot || 'bag', row.id]);
      if (previous?.goods[key] && !result.state.goods[key]) runtime.capacityLosses++;
    }
  }
}
function ownerCommit(runtime, owner, action, mutate) {
  const before = rowsOf(owner), previous = owner.state;
  mutate();
  const next = owner.epoch + 1, after = rowsOf(owner);
  const result = basis.transition(previous, { ownerKey: owner.ownerKey,
    operationId: `${owner.ownerKey}:${next}`, beforeEpoch: owner.epoch, afterEpoch: next,
    before, after, action });
  owner.state = result.state; owner.epoch = next;
  note(runtime, result, action, previous);
  return result;
}
function setQty(runtime, owner, id, qty) {
  const previous = owner.bag.get(id) || 0;
  assert.ok(Number.isSafeInteger(qty) && qty >= 0);
  runtime.totals.set(id, runtime.totals.get(id) + qty - previous);
  if (qty) { owner.bag.set(id, qty); runtime.holders.get(id).add(owner.ownerKey); }
  else { owner.bag.delete(id); runtime.holders.get(id).delete(owner.ownerKey); }
}
function unknownChange(runtime, owner, id, delta) {
  ownerCommit(runtime, owner, { kind: 'unknown', touched: [{ id, slot: 'hunter' }] },
    () => setQty(runtime, owner, id, (owner.bag.get(id) || 0) + delta));
}
function removeUnknown(runtime, id, qty, preferred = runtime.activeOwner, excluded = null) {
  let left = qty;
  const first = runtime.owners.get(preferred);
  if (first?.bag.get(id)) {
    const n = Math.min(left, first.bag.get(id)); unknownChange(runtime, first, id, -n); left -= n;
  }
  while (left) {
    let key; for (const candidate of runtime.holders.get(id)) if (candidate !== excluded) { key = candidate; break; }
    const owner = runtime.owners.get(key);
    assert.ok(owner, `Missing modeled owner custody for ${id}`);
    const n = Math.min(left, owner.bag.get(id)); unknownChange(runtime, owner, id, -n); left -= n;
  }
}
function reconcile(model) {
  const runtime = model.cohortCostBasis;
  for (const id of RESOURCES) {
    const delta = (model.hunter.get(id) || 0) - runtime.totals.get(id);
    if (delta < 0) removeUnknown(runtime, id, -delta);
    else if (delta > 0) {
      const owner = runtime.owners.get(runtime.activeOwner || runtime.group[0]);
      assert.ok(owner, 'Commodity receipt has no modeled actor'); unknownChange(runtime, owner, id, delta);
    }
  }
}
function commit(model, before, action) {
  const runtime = model.cohortCostBasis;
  if (!runtime) return;
  const after = inventory(model), next = runtime.epoch + 1;
  const result = basis.transition(runtime.state, { ownerKey: OWNER,
    operationId: `model_operation_${next}`, beforeEpoch: runtime.epoch, afterEpoch: next,
    before, after, action });
  runtime.state = result.state; runtime.epoch = next; runtime.previous = after;
  note(runtime, result, action, null);
  return result;
}
function begin(model) {
  if (!model.cohortCostBasis) return null;
  if (!model.solo) { reconcile(model); return true; }
  const before = inventory(model);
  if (!equal(before, model.cohortCostBasis.previous))
    commit(model, model.cohortCostBasis.previous, { kind: 'unknown' });
  return before;
}
function end(model, before, action) {
  if (!before) return;
  if (model.solo) return commit(model, before, action);
  const runtime = model.cohortCostBasis;
  if (action.kind === 'purchase') {
    for (const row of action.outputs) {
      if (!RESOURCES.includes(row.id)) continue;
      let left = row.qty, costLeft = row.totalCostMicros;
      let cursor = runtime.cursors[row.id] || 0;
      while (left) {
        let owner, capacity = 0;
        while (cursor < runtime.group.length) {
          owner = runtime.owners.get(runtime.group[cursor]);
          capacity = Math.max(0, (runtime.targets[row.id] || 0) - (owner.bag.get(row.id) || 0));
          if (capacity) break;
          cursor++;
        }
        if (!capacity) { owner = runtime.owners.get(runtime.group[0]); capacity = left; }
        assert.ok(owner, 'Purchase has no modeled recipient');
        const n = Math.min(left, capacity);
        const cost = n === left ? costLeft : Number(BigInt(row.totalCostMicros) * BigInt(n) / BigInt(row.qty));
        ownerCommit(runtime, owner, { kind: 'purchase', cashCostMicros: cost,
          outputs: [{ id: row.id, qty: n, slot: 'hunter', totalCostMicros: cost }] },
        () => setQty(runtime, owner, row.id, (owner.bag.get(row.id) || 0) + n));
        left -= n; costLeft -= cost;
      }
      runtime.cursors[row.id] = cursor;
      assert.equal(costLeft, 0, 'Recipient debits differ from actual purchase cash');
    }
  } else if (action.kind === 'use') {
    const owner = runtime.owners.get(runtime.activeOwner); assert.ok(owner, 'Accepted use has no modeled actor');
    for (const row of action.items) {
      const missing = Math.max(0, row.qty - (owner.bag.get(row.id) || 0));
      if (missing) {
        removeUnknown(runtime, row.id, missing, null, owner.ownerKey);
        unknownChange(runtime, owner, row.id, missing);
        runtime.operations['shared-borrow'] = (runtime.operations['shared-borrow'] || 0) + missing;
      }
    }
    ownerCommit(runtime, owner, action, () => {
      for (const row of action.items) setQty(runtime, owner, row.id, owner.bag.get(row.id) - row.qty);
    });
    for (const row of action.items) owner.pendingResources[row.id] = (owner.pendingResources[row.id] || 0) + row.qty;
  }
  assertQuantities(model);
}
function setRoute(model, actors, targets) {
  if (!model.cohortCostBasis || model.solo) return;
  begin(model);
  const runtime = model.cohortCostBasis;
  runtime.group = actors.map(actor => actor.basisOwnerKey); runtime.targets = targets; runtime.cursors = {};
}
function selectActor(model, actor) {
  if (!model.cohortCostBasis || model.solo) return;
  begin(model); model.cohortCostBasis.activeOwner = actor.basisOwnerKey;
}
function recordWear(model, actor, micros) {
  if (model.cohortCostBasis && !model.solo)
    model.cohortCostBasis.owners.get(actor.basisOwnerKey).pendingWear += micros;
}
function episode(model, eventId, ownerKey) {
  begin(model);
  const runtime = model.cohortCostBasis;
  if (runtime?.owners) {
    const owner = runtime.owners.get(ownerKey); if (!owner?.state) return {};
    const prior = owner.state, eventHead = ++owner.eventHead;
    const result = basis.consumeEpisode(prior, { ownerKey, eventId, eventHead }); owner.state = result.state;
    const measured = { resources: { ...owner.pendingResources }, wearLiabilityMicros: owner.pendingWear };
    owner.pendingResources = {}; owner.pendingWear = 0;
    return { ownerKey, ...measured, selfProvision: result.episode,
      selfProvisionExpected: { fromEpoch: prior.consumedEpoch, throughEpoch: prior.epoch, eventHead } };
  }
  if (!runtime?.state) return {};
  const prior = runtime.state, eventHead = ++runtime.eventHead;
  const result = basis.consumeEpisode(prior, { ownerKey: OWNER, eventId, eventHead });
  runtime.state = result.state;
  return { selfProvision: result.episode, selfProvisionExpected: {
    fromEpoch: prior.consumedEpoch, throughEpoch: prior.epoch, eventHead } };
}
function restart(model) {
  begin(model);
  const runtime = model.cohortCostBasis;
  if (runtime.owners) for (const owner of runtime.owners.values()) {
    if (owner.state) owner.state = basis.normalizeState(structuredClone(owner.state));
    owner.bag = new Map(owner.bag);
  }
  else runtime.state = basis.normalizeState(structuredClone(runtime.state));
  assertQuantities(model);
}
function assertQuantities(model) {
  const runtime = model.cohortCostBasis;
  if (!runtime?.owners) return;
  for (const id of RESOURCES) assert.equal(runtime.totals.get(id), model.hunter.get(id) || 0,
    `Independent modeled owners differ from actual pooled ${id}`);
}
function summary(model) {
  const runtime = model.cohortCostBasis;
  return { ownerCount: runtime.owners?.size || 1, maxOwnerLots: runtime.maxOwnerLots,
    capacityLosses: runtime.capacityLosses, commodityQuantitiesReconciled: true,
    individualWalletsProven: false };
}
function audit(model) {
  if (!model.cohortCostBasis) return;
  begin(model);
  const runtime = model.cohortCostBasis;
  if (!runtime.owners) return;
  const sums = new Map(RESOURCES.map(id => [id, 0]));
  for (const owner of runtime.owners.values()) for (const [id, qty] of owner.bag)
    sums.set(id, sums.get(id) + qty);
  for (const id of RESOURCES) assert.equal(sums.get(id), model.hunter.get(id) || 0,
    `Sum of independent actual owner sidecars differs for ${id}`);
}
module.exports = { OWNER, RESOURCES, inventory, create, begin, end, episode, restart,
  setRoute, selectActor, recordWear, assertQuantities, audit, summary };
