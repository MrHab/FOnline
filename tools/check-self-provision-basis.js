#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const basis = require('../src/server/self-provision-basis');
const clone = value => structuredClone(value), MICRO = 1000000;
const row = (id, qty, slot = 'bag') => ({ id, qty, slot });
function player(initial = []) {
  let state = null, inventory = clone(initial), epoch = 0, eventHead = 0;
  return {
    get state() { return state; }, get inventory() { return inventory; }, get epoch() { return epoch; },
    replace(raw) { state = raw; },
    step(action, after, extra = {}) {
      const input = { ownerKey: 'character-one', operationId: `op-${epoch + 1}`, beforeEpoch: epoch,
        afterEpoch: epoch + 1, before: inventory, after, action, ...extra };
      const old = clone(state), before = clone(input), result = basis.transition(state, input);
      assert.deepEqual(state, old, 'A transition changed previously committed proof');
      assert.deepEqual(input, before, 'A transition changed an authoritative input');
      state = result.state; inventory = clone(after); epoch = input.afterEpoch;
      assert.deepEqual(basis.normalizeState(JSON.parse(JSON.stringify(state))), state, 'State does not survive JSON persistence');
      return result;
    },
    episode(eventId = `event-${eventHead + 1}`) {
      const old = clone(state), result = basis.consumeEpisode(state,
        { ownerKey: 'character-one', eventId, eventHead: ++eventHead });
      assert.deepEqual(state, old, 'Capture changed committed proof'); state = result.state; return result.episode;
    }
  };
}
function purchase(id, qty, cash, slot = 'bag') {
  return { kind: 'purchase', outputs: [{ id, slot, qty, totalCostMicros: cash }], cashCostMicros: cash };
}
function use(id, qty, slot = 'bag') { return { kind: 'use', items: [row(id, qty, slot)] }; }

// Opening, gifts, pickup and storage carry no invented price. Opening unknown
// quantity remains a FIFO barrier ahead of a later actual paid purchase.
{
  const p = player([row('ammo', 3)]);
  p.step(purchase('ammo', 2, 10 * MICRO), [row('ammo', 5)]);
  let used = p.step(use('ammo', 2), [row('ammo', 3)]).use;
  assert.equal(used.knownQty, 0); assert.equal(used.unknownQty, 2); assert.equal(used.cashBasisMicros, 0);
  used = p.step(use('ammo', 1), [row('ammo', 2)]).use; assert.equal(used.unknownQty, 1);
  used = p.step(use('ammo', 2), []).use; assert.equal(used.knownQty, 2); assert.equal(used.cashBasisMicros, 10 * MICRO);
  const episode = p.episode(); assert.equal(episode.usedQty, 5); assert.equal(episode.unknownQty, 3);
  assert.equal(episode.cashBasisMicros, 10 * MICRO); assert.equal(episode.complete, false);
  assert.equal(p.episode().cashBasisMicros, 0, 'Acquisition cash was charged twice');
}

// Actual own gathering can prove zero cash paid. Actual crafting propagates
// every consumed input cost and the completed fee exactly once into its output.
{
  const p = player();
  p.step({ kind: 'gather', outputs: [row('ore', 2)] }, [row('ore', 2)]);
  p.step(purchase('coal', 2, 7 * MICRO), [row('ore', 2), row('coal', 2)]);
  p.step({ kind: 'craft', inputs: [row('ore', 1), row('coal', 1)], output: row('ammo', 3), cashFeeMicros: 3 * MICRO },
    [row('ore', 1), row('coal', 1), row('ammo', 3)]);
  assert.equal(p.state.pending.usedQty, 0, 'Crafting inputs were mistaken for combat use');
  let sum = 0;
  for (let left = 2; left >= 0; left--) sum += p.step(use('ammo', 1),
    [row('ore', 1), row('coal', 1), ...(left ? [row('ammo', left)] : [])]).use.cashBasisMicros;
  assert.equal(sum, 6.5 * MICRO);
  const e = p.episode(); assert.equal(e.complete, true); assert.equal(e.cashBasisMicros, sum);
  assert.equal(e.knownQty, 3); assert.equal(e.unknownQty, 0);
  const gatherUse = p.step(use('ore', 1), [row('coal', 1)]).use;
  assert.equal(gatherUse.knownQty, 1); assert.equal(gatherUse.cashBasisMicros, 0);
  assert.equal(p.episode().complete, true, 'Known zero actual cash cost became unknown');
}
{
  const p = player([row('unknownOre', 1)]);
  p.step(purchase('coal', 1, 4 * MICRO), [row('unknownOre', 1), row('coal', 1)]);
  p.step({ kind: 'craft', inputs: [row('unknownOre', 1), row('coal', 1)], output: row('ammo', 2), cashFeeMicros: MICRO },
    [row('ammo', 2)]);
  const e = p.step(use('ammo', 2), []).use;
  assert.equal(e.unknownQty, 2); assert.equal(e.knownQty, 0); assert.equal(e.cashBasisMicros, 0,
    'Known partial inputs or station fee made an incompletely known output eligible');
}

// Reload moves exact bag FIFO lots into the actual magazine; existing unknown
// magazine rounds stay in front, and a transfer is never a consumed resource.
{
  const mag = 'mag:weapon-instance';
  const p = player([row('ammo', 2), row('ammo', 1, mag)]);
  p.step(purchase('ammo', 5, 13 * MICRO), [row('ammo', 7), row('ammo', 1, mag)]);
  p.step({ kind: 'transfer', id: 'ammo', qty: 3, fromSlot: 'bag', toSlot: mag }, [row('ammo', 4), row('ammo', 4, mag)]);
  assert.equal(p.state.pending.usedQty, 0);
  assert.equal(p.step(use('ammo', 3, mag), [row('ammo', 4), row('ammo', 1, mag)]).use.unknownQty, 3);
  assert.equal(p.step(use('ammo', 1, mag), [row('ammo', 4)]).use.cashBasisMicros, 2.6 * MICRO);
  assert.equal(p.step(use('ammo', 4), []).use.cashBasisMicros, 10.4 * MICRO);
}
{
  const p = player(); p.step(purchase('ammo', 5, 11), [row('ammo', 5)]);
  p.step({ kind: 'transfer', moves: [
    { id: 'ammo', qty: 2, fromSlot: 'bag', toSlot: 'mag:left' },
    { id: 'ammo', qty: 3, fromSlot: 'bag', toSlot: 'mag:right' }
  ] }, [row('ammo', 2, 'mag:left'), row('ammo', 3, 'mag:right')]);
  assert.equal(p.step(use('ammo', 2, 'mag:left'), [row('ammo', 3, 'mag:right')]).use.cashBasisMicros, 4);
  assert.equal(p.step(use('ammo', 3, 'mag:right'), []).use.cashBasisMicros, 7);
}

// A new unknown unit and an equal-net drop/pick invalidate only the named
// custody/SKU. No-op inventory assignments still advance the durable epoch.
{
  const p = player();
  p.step(purchase('ammo', 2, 10 * MICRO), [row('ammo', 2)]);
  p.step(purchase('ore', 2, 8 * MICRO), [row('ammo', 2), row('ore', 2)]);
  p.step({ kind: 'unknown' }, [row('ammo', 2), row('ore', 2), row('gift', 1)]);
  p.step({ kind: 'unknown' }, p.inventory); assert.equal(p.epoch, 4);
  p.step({ kind: 'unknown', touched: [{ id: 'ammo' }] }, p.inventory);
  assert.equal(p.step(use('ammo', 1), [row('ammo', 1), row('ore', 2), row('gift', 1)]).use.unknownQty, 1);
  assert.equal(p.step(use('ore', 1), [row('ammo', 1), row('ore', 1), row('gift', 1)]).use.cashBasisMicros, 4 * MICRO);
  p.step({ kind: 'unknown' }, [row('ammo', 1), row('gift', 1)]);
  p.step({ kind: 'unknown' }, [row('ammo', 1), row('ore', 1), row('gift', 1)]);
  assert.equal(p.step(use('ore', 1), [row('ammo', 1), row('gift', 1)]).use.unknownQty, 1,
    'Storage withdrawal retained invalid provenance');
}

// Missing any inventory transition or seeing a different inventory snapshot
// loses proof even for equal final quantities. Fresh actual acquisitions can
// become known again, but the discontinuous episode remains inadmissible.
{
  const p = player();
  p.step(purchase('ammo', 2, 6 * MICRO), [row('ammo', 2)]);
  const result = p.step(use('ammo', 1), [row('ammo', 1)], { beforeEpoch: 3, afterEpoch: 4 });
  assert.equal(result.reason, 'inventory-discontinuity'); assert.equal(result.use.unknownQty, 1);
  assert.equal(p.episode().complete, false);
  p.step(purchase('known', 1, MICRO), [row('ammo', 1), row('known', 1)]);
  assert.equal(p.step(use('known', 1), [row('ammo', 1)]).use.cashBasisMicros, MICRO);
  assert.equal(p.episode().complete, true);
}
{
  const p = player(); p.step(purchase('ammo', 3, 9 * MICRO), [row('ammo', 3)]);
  p.step(use('ammo', 1), [row('ammo', 2)]);
  assert.equal(p.state.pending.cashBasisMicros, 3 * MICRO);
  p.step({ kind: 'unknown' }, [row('ammo', 2)], { beforeEpoch: 4, afterEpoch: 5 });
  const e = p.episode(); assert.equal(e.cashBasisMicros, 0); assert.equal(e.usedQty, 0); assert.equal(e.complete, false,
    'An interrupted mutation retained potentially uncommitted consumption');
}
{
  const p = player(); p.step(purchase('ammo', 2, 6 * MICRO), [row('ammo', 2)]);
  const changed = clone(p.state); changed.snapshotHash = '0'.repeat(64); p.replace(changed);
  assert.equal(p.step(use('ammo', 1), [row('ammo', 1)]).use.unknownQty, 1);
  const corrupt = clone(p.state); corrupt.goods.bad = { qty: 100 }; p.replace(corrupt);
  const r = p.step(use('ammo', 1), []); assert.equal(r.reason, 'state-invalid'); assert.equal(r.use.unknownQty, 1);
}

// A claimed recipe delta, fee or purchase amount must match its committed
// physical/cash transition. A rejected pure operation cannot damage old state.
{
  const p = player(); p.step(purchase('ammo', 2, 6 * MICRO), [row('ammo', 2)]);
  const old = clone(p.state);
  const input = { ownerKey: 'character-one', operationId: 'fault', beforeEpoch: 1, afterEpoch: 2,
    before: p.inventory, after: [row('ammo', 3)], action: { ...purchase('ammo', 1, 3 * MICRO), cashCostMicros: 4 * MICRO } };
  assert.throws(() => basis.transition(p.state, input), /actual debit/); assert.deepEqual(p.state, old);
  const mismatched = p.step(purchase('ammo', 1, 3 * MICRO), [row('ammo', 4)]);
  assert.equal(mismatched.trusted, false); assert.equal(mismatched.reason, 'action-delta-mismatch');
  assert.equal(p.step(use('ammo', 4), []).use.knownQty, 0);
}
{
  const p = player(); p.step(purchase('ore', 1, Number.MAX_SAFE_INTEGER), [row('ore', 1)]);
  const old = clone(p.state), input = { ownerKey: 'character-one', operationId: 'mid-craft-overflow',
    beforeEpoch: 1, afterEpoch: 2, before: [row('ore', 1)], after: [row('ammo', 1)],
    action: { kind: 'craft', inputs: [row('ore', 1)], output: row('ammo', 1), cashFeeMicros: 1 } };
  assert.throws(() => basis.transition(p.state, input), /safe integer/);
  assert.deepEqual(p.state, old, 'A failure after input extraction changed committed lots');
  assert.equal(p.step(use('ore', 1), []).use.cashBasisMicros, Number.MAX_SAFE_INTEGER);
}

// Cash multiplication and lot splitting use exact BigInt intermediates; the
// remaining microscopic remainder is conserved across all partial uses.
{
  const p = player(), max = Number.MAX_SAFE_INTEGER;
  p.step(purchase('ammo', max, max), [row('ammo', max)]);
  assert.equal(p.step(use('ammo', 1), [row('ammo', max - 1)]).use.cashBasisMicros, 1);
  assert.equal(p.step(use('ammo', max - 1), []).use.cashBasisMicros, max - 1);
  assert.equal(p.episode().cashBasisMicros, max);
  const q = player(); q.step(purchase('ammo', 3, 2), [row('ammo', 3)]);
  assert.deepEqual([2, 1, 0].map(left => q.step(use('ammo', 1), left ? [row('ammo', left)] : []).use.cashBasisMicros), [0, 1, 1]);
  const old = clone(q.state);
  assert.throws(() => basis.transition(q.state, { ownerKey: 'character-one', operationId: 'overflow',
    beforeEpoch: q.epoch, afterEpoch: q.epoch + 1, before: [], after: [row('x', 1), row('y', 1)],
    action: { kind: 'purchase', outputs: [{ ...row('x', 1), totalCostMicros: max }, { ...row('y', 1), totalCostMicros: 1 }],
      cashCostMicros: max } }), /safe integer/);
  assert.deepEqual(q.state, old);
}

// The durable inventory/event heads stop stale replays after restart and after
// the bounded recent ID windows have rotated. New use is never recaptured.
{
  const p = player(); p.step(purchase('ammo', 50, 50 * MICRO), [row('ammo', 50)]);
  p.step(use('ammo', 1), [row('ammo', 49)]); const e = p.episode('first');
  assert.equal(e.cashBasisMicros, MICRO);
  const replay = basis.transition(JSON.parse(JSON.stringify(p.state)), { ownerKey: 'character-one', operationId: 'op-2',
    beforeEpoch: 1, afterEpoch: 2, before: [row('ammo', 50)], after: [row('ammo', 49)], action: use('ammo', 1) });
  assert.equal(replay.reason, 'stale-epoch'); assert.equal(replay.use, null);
  for (let i = 0; i < 40; i++) { p.step({ kind: 'unknown' }, p.inventory); p.episode(); }
  p.step(use('ammo', 1), [row('ammo', 48)]);
  const raw = JSON.parse(JSON.stringify(p.state));
  const stale = basis.consumeEpisode(raw, { ownerKey: 'character-one', eventId: 'first', eventHead: 1 });
  assert.equal(stale.episode, null); assert.deepEqual(stale.state, raw);
  assert.equal(p.episode().cashBasisMicros, MICRO);
  assert.ok(p.state.recentOps.length <= 32 && p.state.recentEvents.length <= 32);
  const reused = p.step(use('ammo', 1), [row('ammo', 47)], { operationId: `op-${p.epoch}` });
  assert.equal(reused.reason, 'operation-reused'); assert.equal(reused.use, null);
}

// Per-owner memory is finite. Exhausting lots or resource summaries removes
// proof admission, without changing authoritative inventory or cash input.
{
  const p = player();
  for (let i = 1; i <= 129; i++) p.step(purchase('ammo', 1, i), [row('ammo', i)]);
  assert.ok(Object.keys(p.state.goods).length <= 128);
  assert.ok(Object.values(p.state.goods).reduce((n, item) => n + item.lots.length, 0) <= 128);
  assert.equal(p.step(use('ammo', 129), []).use.knownQty, 0);
  const q = player();
  for (let i = 1; i <= 129; i++) {
    q.step({ kind: 'gather', outputs: [row(`resource-${i}`, 1)] }, [row(`resource-${i}`, 1)]);
    q.step(use(`resource-${i}`, 1), []);
  }
  const e = q.episode(); assert.equal(e.complete, false); assert.equal(e.usedQty, 129);
  assert.equal(Object.keys(e.resources).length, 128);
}

// Identifiers are data, including prototype-shaped names; custody/SKU tuples
// remain collision-free, and normalization rejects forged quantity/cost lots.
{
  const p = player(); p.step(purchase('__proto__', 1, MICRO), [row('__proto__', 1)]);
  const used = p.step(use('__proto__', 1), []).use;
  assert.equal(Object.hasOwn(used.resources, '__proto__'), true); assert.equal(used.resources.__proto__.cashBasisMicros, MICRO);
  const q = player(); q.step(purchase('ammo', 2, MICRO), [row('ammo', 2)]);
  const invalid = clone(q.state); Object.values(invalid.goods)[0].lots[0].qty++;
  assert.throws(() => basis.normalizeState(invalid), /quantity mismatch/);
}
console.log('Self-provision cash basis OK: actual gather/purchase/craft/use, unknown-first FIFO, exact custody transfer, cash conservation, epoch discontinuity, bounded replay/restart, proof-only capacity loss and copy-on-write faults.');
