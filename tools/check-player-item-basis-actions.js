#!/usr/bin/env node
'use strict';

// Execute production action wrappers and self-provision accounting together.
// Acquisitions and the outer snapshot/frame adapter are test fixtures; accepted
// consumption, repair, attack, reload and unload run their real server bodies.
const assert = require('node:assert/strict');
const vm = require('node:vm');
const basis = require('../src/server/self-provision-basis');
const { runtime, production } = require('./check-player-reward-telemetry');
const copy = value => JSON.parse(JSON.stringify(value));
const MICRO = 1000000;

function fixture() {
  const r = runtime(), { c, p } = r, frames = new WeakSet(), actions = [];
  let state = null, epoch = 0;
  for (const name of ['serverItemBasisQuantityDeltas', 'serverItemBasisUseAction', 'serverItemBasisReloadAction'])
    vm.runInContext(production(name), c);
  function snapshot() {
    const rows = p.inventory.filter(row => row.qty > 0 && row.id !== 'silver' && !c.SERVER_WEAPONS[row.id])
      .map(row => ({ id: row.id, slot: 'bag', qty: row.qty }));
    for (const [slot, id] of Object.entries(p.equipment || {}))
      if (id && !c.SERVER_WEAPONS[id]) rows.push({ id, slot: `equipment:${slot}`, qty: 1 });
    for (const entry of r.entries(p)) {
      const qty = p.serverCombat.weapons[entry.itemKey]?.loaded || 0;
      if (qty) rows.push({ id: entry.weapon.ammoType, slot: `mag:${entry.itemKey}`, qty });
    }
    return rows;
  }
  function transition(before, after, action) {
    const previous = copy(state);
    const result = basis.transition(state, { ownerKey: p.characterId, operationId: `fixture-${epoch + 1}`,
      beforeEpoch: epoch, afterEpoch: ++epoch, before, after, action: copy(action) });
    assert.deepEqual(copy(state), previous, 'Accepted action mutated previously committed proof');
    state = result.state; actions.push({ action: copy(action), trusted: result.trusted, use: result.use });
    assert.deepEqual(copy(basis.normalizeState(copy(state))), copy(state));
  }
  c.serverItemBasisActive = player => frames.has(player);
  c.serverWithItemBasis = (player, mutate, actionOf) => {
    assert.equal(player, p); assert.equal(frames.has(player), false, 'Nested action opened another outer frame');
    const before = snapshot(); frames.add(player);
    try {
      const result = mutate(), after = snapshot();
      transition(before, after, actionOf(result, before, after));
      return result;
    } finally { frames.delete(player); }
  };
  function acquire(id, qty, cashBasisMicros = 0, slot = 'bag') {
    const before = snapshot();
    if (slot === 'bag') c.serverInventoryAdd(p, id, qty);
    else { assert(slot.startsWith('equipment:')); assert.equal(qty, 1); p.equipment[slot.slice(10)] = id; }
    const output = { id, qty, slot };
    transition(before, snapshot(), cashBasisMicros ? { kind: 'purchase',
      outputs: [{ ...output, totalCostMicros: cashBasisMicros }], cashCostMicros: cashBasisMicros }
      : { kind: 'gather', outputs: [output] });
  }
  return { ...r, actions, acquire, snapshot, get state() { return state; }, get pending() { return state?.pending; } };
}

function magazineFundingAndReplay() {
  const r = fixture(), { c, p } = r;
  try {
    r.acquire('ammo9', 4, 40 * MICRO);
    assert(c.serverApplyReload(p, {}).ok);
    assert.equal(r.pending.usedQty, 0); assert(r.actions.at(-1).trusted);
    assert.deepEqual(r.actions.at(-1).action, { kind: 'transfer', moves: [
      { id: 'ammo9', fromSlot: 'bag', toSlot: 'mag:ui_pistol_one', qty: 4 }
    ] });
    const now = Date.now(); assert(r.shot('basis-first', now).ok);
    assert.equal(r.pending.usedQty, 1); assert.equal(r.pending.knownQty, 1);
    assert.equal(r.pending.cashBasisMicros, 10 * MICRO);
    const used = copy(r.pending);
    assert(r.shot('basis-first', now + 1).reused);
    assert.equal(r.actions.at(-1).action.kind, 'unknown'); assert.deepEqual(copy(r.pending), used);
    p.serverCombat.weapons.ui_pistol_one.condition = 1;
    assert.equal(r.shot('basis-broken', now + 100).ok, false);
    assert.deepEqual(copy(r.pending), used);
    p.serverCombat.weapons.ui_pistol_one.condition = 100;
    assert(c.performServerUnloadWeapon(p, { itemRuntimeId: 'ui_pistol_one', requestId: 'basis_unload' }).ok);
    assert(r.actions.at(-1).trusted);
    assert.deepEqual(r.actions.at(-1).action, { kind: 'transfer', moves: [
      { id: 'ammo9', fromSlot: 'mag:ui_pistol_one', toSlot: 'bag', qty: 3 }
    ] });
    assert.deepEqual(copy(r.pending), used, 'Unload counted transferred ammo as use');
    assert(c.serverApplyReload(p, {}, now + 200).ok);
    assert.deepEqual(copy(r.pending), used, 'Reload counted transferred ammo as use');
    for (let i = 1; i <= 3; i++) assert(r.shot(`basis-shot-${i}`, now + 200 + i * 100).ok);
    assert.equal(r.pending.usedQty, 4); assert.equal(r.pending.knownQty, 4);
    assert.equal(r.pending.cashBasisMicros, 40 * MICRO);
    const empty = copy(r.pending);
    assert.equal(r.shot('basis-empty', now + 700).ok, false);
    assert.deepEqual(copy(r.pending), empty);
  } finally { r.cleanup(); }
}

function dualMagazineTransfer() {
  const r = fixture(), { c, p } = r;
  try {
    p.dual = true; p.equipment.offhand = 'pistol'; p.equipmentRuntime.offhand = 'ui_pistol_two';
    p.serverCombat.weapons.ui_pistol_two = { weaponId: 'pistol', loaded: 0, condition: 100 };
    r.acquire('ammo9', 4);
    assert(c.serverApplyReload(p, {}).ok); assert(r.actions.at(-1).trusted);
    assert.deepEqual(r.actions.at(-1).action, { kind: 'transfer', moves: [
      { id: 'ammo9', fromSlot: 'bag', toSlot: 'mag:ui_pistol_one', qty: 2 },
      { id: 'ammo9', fromSlot: 'bag', toSlot: 'mag:ui_pistol_two', qty: 2 }
    ] });
    assert.equal(r.pending.usedQty, 0);
    assert(r.shot('basis-dual', Date.now()).ok); assert(r.actions.at(-1).trusted);
    assert.equal(r.pending.usedQty, 2); assert.equal(r.pending.knownQty, 2);
    assert.equal(r.pending.unknownQty, 0); assert.equal(r.pending.cashBasisMicros, 0);
    assert.deepEqual(r.actions.at(-1).action, { kind: 'use', items: [
      { id: 'ammo9', slot: 'mag:ui_pistol_one', qty: 1 },
      { id: 'ammo9', slot: 'mag:ui_pistol_two', qty: 1 }
    ] });
  } finally { r.cleanup(); }
}

function equippedConsumptionAndRepair() {
  const r = fixture(), { c, p } = r;
  try {
    r.acquire('water', 1, 2 * MICRO, 'equipment:offhand');
    assert(c.serverConsumeOwnedItem(p, 'water', 1));
    assert.equal(p.equipment.offhand, ''); assert(r.actions.at(-1).trusted);
    assert.deepEqual(r.actions.at(-1).action, { kind: 'use', items: [{ id: 'water', slot: 'equipment:offhand', qty: 1 }] });
    assert.equal(r.pending.cashBasisMicros, 2 * MICRO);
    r.acquire('medkit', 3, 9 * MICRO);
    assert(c.serverConsumeOwnedItem(p, 'medkit', 2)); assert(r.actions.at(-1).trusted);
    assert.equal(r.pending.cashBasisMicros, 8 * MICRO); assert.equal(r.pending.usedQty, 3);
    const beforeFailure = copy(r.pending);
    assert.equal(c.serverConsumeOwnedItem(p, 'medkit', 2), false);
    assert.deepEqual(copy(r.pending), beforeFailure);
    p.serverCombat.weapons.ui_pistol_one.condition = 90;
    r.acquire('repairKit', 1, 3 * MICRO);
    assert(c.performServerRepairItem(p, { itemRuntimeId: 'ui_pistol_one', requestId: 'basis_kit' }).ok);
    assert(r.actions.at(-1).trusted);
    assert.deepEqual(r.actions.at(-1).action, { kind: 'use', items: [{ id: 'repairKit', slot: 'bag', qty: 1 }] });
    assert.equal(r.pending.cashBasisMicros, 11 * MICRO); assert.equal(r.pending.usedQty, 4);
    const repaired = copy(r.pending);
    assert.equal(c.performServerRepairItem(p, { itemRuntimeId: 'ui_pistol_one', requestId: 'basis_kit' }).ok, false);
    assert.deepEqual(copy(r.pending), repaired);
    assert.deepEqual(copy(c.serverItemBasisReloadAction(
      [{ id: 'ammo9', slot: 'bag', qty: 2 }], [{ id: 'ammo9', slot: 'mag:one', qty: 1 }]
    )), { kind: 'unknown' }, 'Unbalanced transfer invented provenance');
    assert.deepEqual(copy(c.serverItemBasisReloadAction(
      [{ id: 'ammo9', slot: 'equipment:offhand', qty: 1 }], [{ id: 'ammo9', slot: 'mag:one', qty: 1 }]
    )), { kind: 'unknown' }, 'Ambiguous equipment movement was treated as reload');
  } finally { r.cleanup(); }
}

magazineFundingAndReplay(); dualMagazineTransfer(); equippedConsumptionAndRepair();
console.log('Player item basis actions OK: real accepted/rejected/replayed action wrappers, actual bag/equipped/magazine decreases, exact single/dual reload and unload transfers, FIFO paid/zero basis, repair-kit expense once, immutable proof and JSON normalization.');
