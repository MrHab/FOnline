#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const income = require('../src/server/reward-income-attribution');
const control = require('../src/server/reward-budget-control');
const reward = require('../src/server/reward-market');
const accountSin = require('../src/server/account-sin');
const cfg = { creditAgeMinutes: 1 };
const copy = value => structuredClone(value);
assert.equal(accountSin.normalizeAccountStore({ one: { rewardIncomeCashHead: 123 } }).one.rewardIncomeCashHead, 123);
for (const invalid of [-1, 1.2, Number.MAX_SAFE_INTEGER + 1, '12'])
  assert.equal(accountSin.normalizeAccountStore({ one: { rewardIncomeCashHead: invalid } }).one.rewardIncomeCashHead, 0);
function fixture() {
  let state, head = 0, cashHead = 0, marks = 100, rows = [], at = 1000;
  function step(next, action, cash, ownerKey = 'hunter') {
    const previous = state, before = copy(state), beforeRows = rows;
    const input = { ownerKey, cashOwnerKey: 'account', operationId: `op:${head + 1}`, at: ++at,
      beforeInventoryHead: head, afterInventoryHead: ++head, before: rows, after: next, action,
      ...(cash ? { cash: { beforeHead: cashHead, afterHead: ++cashHead, beforeMarks: marks,
        afterMarks: cash.after, ...cash } } : {}) };
    const result = income.transition(state, input, cfg); state = result.state;
    assert.deepEqual(beforeRows, rows); if (before) assert.deepEqual(previous, before, 'transition mutated accepted state');
    rows = next; if (cash) marks = cash.after; return { result, input, before };
  }
  function grant(qty = 2) {
    const receipt = income.createGrantReceipt({ ownerKey: 'hunter', sourceId: 'npc:one', receiptId: `receipt:${head}`,
      inventoryHead: head + 1, id: 'trophy', qty, origin: 'pve-natural', conditionMode: 'none' });
    return step([{ id: 'trophy', qty }], { kind: 'pveGrant', receipt });
  }
  function sale() { return step([], { kind: 'sale', rows: [{ id: 'trophy', qty: 2,
    conditionMode: 'none', paid: 40, issued: 30, transferred: 10 }] }, { kind: 'sale', after: marks + 40 }); }
  function buy() { return step([{ id: 'ammo', qty: 4 }], { kind: 'purchase', outputs: [{ id: 'ammo', qty: 4,
    totalCostMicros: 40000000 }] }, { kind: 'debit', purpose: 'supplyPurchase', amount: 40, after: marks - 40 }); }
  function capture(resources, service = 0, binding = {}) {
    const proof = { version: 1, eventId: `activity:${head}`, at: ++at, routeKey: 'mutant:T1', profileKey: 'hunter',
      profileHash: 'a'.repeat(64), current: [{ ownerKey: 'hunter', fromHead: 0, throughHead: head,
        resources, cashServiceCost: service }] };
    const previous = copy(state), out = income.capture(state, { proof, now: at, bindings: [{ ownerKey: 'hunter',
      cashOwnerKey: 'account', inventoryHead: head, cashHead, cashMarks: marks, inventoryRows: rows, ...binding }] }, cfg);
    assert.deepEqual(state, previous, 'capture mutated accepted state'); state = out.state; return { ...out, proof };
  }
  return { step, grant, sale, buy, capture, get state() { return state; }, set state(value) { state = value; },
    setCash(nextHead, nextMarks) { cashHead = nextHead; marks = nextMarks; },
    get head() { return head; }, get at() { return at; }, set at(value) { at = value; }, get rows() { return rows; } };
}
{
  const f = fixture(); f.grant(); f.sale();
  const accepted = f.state, before = copy(accepted);
  const alt = income.transition(accepted, { ownerKey: 'account-alt', cashOwnerKey: 'account', operationId: 'alt:debit',
    at: f.at + 1, beforeInventoryHead: 0, afterInventoryHead: 1, before: [], after: [], action: { kind: 'ordinary' },
    cash: { beforeHead: 1, afterHead: 2, beforeMarks: 140, afterMarks: 100, kind: 'debit', purpose: 'other', amount: 40 } }, cfg);
  assert(alt.trusted); assert.deepEqual(accepted, before);
  f.state = alt.state; f.at++; f.setCash(2, 100); f.buy();
  f.step([{ id: 'ammo', qty: 3 }], { kind: 'use', items: [{ id: 'ammo', qty: 1 }] });
  const c = f.capture({ ammo: 1 }); assert.equal(income.verifiedCredit(c.scope, c.proof, 'hunter',
    { ammo: { knownQty: 1, cashBasisMicros: 10000000 } }, 0, c.proof.at).amount, 0,
  'Shared-account alt debit left the same credit spendable twice');
}
{
  const f = fixture(), first = f.grant();
  const prepared = income.transition(undefined, first.input, cfg);
  assert(prepared.trusted, 'An abandoned COW preparation consumed a process-global grant capability');
  assert.strictEqual(income.transition(f.state, first.input, cfg).state, f.state, 'Accepted inventory head replay mutated state');
}
assert.throws(() => income.createGrantReceipt({ ownerKey: 'hunter', sourceId: 'npc', receiptId: 'conditioned',
  inventoryHead: 1, id: 'gear', qty: 1, origin: 'pve-natural', conditionMode: 'conditioned' }), /Unsupported/);
{
  const source = (key, at, expiresAt) => ({ sourceKey: key, receiptId: key,
    physicalRows: [{ id: 'trophy', qty: 1 }], rows: [{ id: 'trophy', qty: 1 }], at, expiresAt });
  const first = income.registerNaturalSource(null, source('one', 1, 10), { maxOwners: 1 });
  assert.equal(income.takeNaturalSource(first, { sourceKey: 'one', ownerKey: 'hunter', inventoryHead: 1, at: 10,
    before: [{ id: 'trophy', qty: 1 }], after: [], rows: [{ id: 'trophy', qty: 1 }] }).receipts.length, 0);
  const snapshot = copy(first), next = income.registerNaturalSource(first, source('two', 11, 20), { maxOwners: 1 });
  assert.deepEqual(first, snapshot); assert.equal(next.sourceCount, 1, 'Expired source permanently filled bounded registry');
  assert.equal(income.normalizeState(next, { maxOwners: 1 }).sourceCount, 1);
}
function paidRound({ restart = false, badHead = false, expire = false } = {}) {
  const f = fixture(); f.grant(); f.sale(); f.buy();
  if (restart) f.state = income.normalizeState(JSON.parse(JSON.stringify(f.state)), cfg);
  f.step([{ id: 'ammo', slot: 'mag:real', qty: 4 }], { kind: 'transfer', moves: [
    { id: 'ammo', qty: 4, fromSlot: 'bag', toSlot: 'mag:real' }] });
  if (expire) f.at += 60001;
  const old = copy(f.state), used = f.step([{ id: 'ammo', slot: 'mag:real', qty: 3 }],
    { kind: 'use', items: [{ id: 'ammo', slot: 'mag:real', qty: 1 }] });
  assert.deepEqual(used.before, old); assert(used.result.trusted);
  const captured = f.capture({ ammo: 1 }, 0, badHead ? { cashHead: 999 } : {});
  const known = { ammo: { knownQty: 1, cashBasisMicros: 10000000 } };
  const result = income.verifiedCredit(captured.scope, captured.proof, 'hunter', known, 0, captured.proof.at);
  assert.equal(result.amount, badHead || expire ? 0 : 10);
  assert.equal(income.verifiedCredit(copy(captured.scope), captured.proof, 'hunter', known, 0, captured.proof.at).amount, 0);
  assert.equal(income.verifiedCredit(captured.scope, { ...captured.proof, eventId: 'forged' }, 'hunter', known, 0, captured.proof.at).amount, 0);
  assert.equal(income.verifiedCredit(captured.scope, captured.proof, 'hunter', { ammo: { knownQty: 0, cashBasisMicros: 0 } }, 0, captured.proof.at).amount, 0);
  assert.equal(income.verifiedCredit(captured.scope, captured.proof, 'hunter', { ammo: { knownQty: 1, cashBasisMicros: 3000000 } }, 0, captured.proof.at).amount, badHead || expire ? 0 : 3);
  const again = f.capture({ ammo: 1 });
  assert.equal(income.verifiedCredit(again.scope, again.proof, 'hunter', known, 0, again.proof.at).amount, 0);
  income.normalizeState(JSON.parse(JSON.stringify(f.state)), cfg);
}
paidRound(); paidRound({ restart: true }); paidRound({ badHead: true }); paidRound({ expire: true });
for (const kind of ['ordinary', 'unknown']) {
  const f = fixture(); f.step([{ id: 'trophy', qty: 2 }], { kind }); f.sale(); f.buy();
  f.step([{ id: 'ammo', qty: 3 }], { kind: 'use', items: [{ id: 'ammo', qty: 1 }] });
  const c = f.capture({ ammo: 1 });
  assert.equal(income.verifiedCredit(c.scope, c.proof, 'hunter', { ammo: { knownQty: 1, cashBasisMicros: 10000000 } }, 0, c.proof.at).amount, 0);
}
{
  const f = fixture(); f.grant(); f.sale();
  f.step([], { kind: 'ordinary' }, { kind: 'debit', purpose: 'other', amount: 40, after: 100 });
  f.buy(); f.step([{ id: 'ammo', qty: 3 }], { kind: 'use', items: [{ id: 'ammo', qty: 1 }] });
  const c = f.capture({ ammo: 1 }); assert.equal(income.verifiedCredit(c.scope, c.proof, 'hunter',
    { ammo: { knownQty: 1, cashBasisMicros: 10000000 } }, 0, c.proof.at).amount, 0, 'other debit must spend cash credit once');
}
{
  const f = fixture(); f.grant(); f.sale();
  f.step([], { kind: 'ordinary' }, { kind: 'debit', purpose: 'service', amount: 12, after: 128 });
  const c = f.capture({}, 12); assert.equal(income.verifiedCredit(c.scope, c.proof, 'hunter', {}, 12, c.proof.at).amount, 12);
}
{
  const f = fixture(), forged = { version: 1, receiptId: 'fake' };
  assert.equal(f.step([{ id: 'trophy', qty: 2 }], { kind: 'pveGrant', receipt: forged }).result.trusted, false);
  f.sale(); f.buy(); f.step([{ id: 'ammo', qty: 3 }], { kind: 'use', items: [{ id: 'ammo', qty: 1 }] });
  const c = f.capture({ ammo: 1 }); assert.equal(income.verifiedCredit(c.scope, c.proof, 'hunter',
    { ammo: { knownQty: 1, cashBasisMicros: 10000000 } }, 0, c.proof.at).amount, 0);
}
{
  let state = income.registerNaturalSource(null, { sourceKey: 'room:bag', receiptId: 'death:one',
    rows: [{ id: 'trophy', qty: 2 }], physicalRows: [{ id: 'trophy', qty: 3 }] });
  const original = copy(state);
  assert.strictEqual(income.registerNaturalSource(state, { sourceKey: 'room:bag', receiptId: 'death:one' }), state);
  let taken = income.takeNaturalSource(state, { sourceKey: 'room:bag', ownerKey: 'hunter', inventoryHead: 1,
    before: [{ id: 'trophy', qty: 3 }], after: [{ id: 'trophy', qty: 2 }], rows: [{ id: 'trophy', qty: 1 }] });
  assert.equal(taken.receipts.length, 0, 'unknown goods leave first'); assert.deepEqual(state, original); state = taken.state;
  state = income.normalizeState(JSON.parse(JSON.stringify(state)));
  taken = income.takeNaturalSource(state, { sourceKey: 'room:bag', ownerKey: 'hunter', inventoryHead: 1,
    before: [{ id: 'trophy', qty: 2 }], after: [], rows: [{ id: 'trophy', qty: 2 }] });
  assert.equal(taken.receipts.length, 1);
  const f = fixture(); assert(f.step([{ id: 'trophy', qty: 2 }], { kind: 'pveGrant', receipts: taken.receipts }).result.trusted);
  assert.equal(income.takeNaturalSource(taken.state, { sourceKey: 'room:bag', ownerKey: 'hunter', inventoryHead: 2,
    before: [{ id: 'trophy', qty: 2 }], after: [], rows: [{ id: 'trophy', qty: 2 }] }).receipts.length, 0, 'source cannot replay/refill');
}
// Bound actual native money, including unknown initial carry and premium phases.
for (const share of [0, .2, .3, .4, 1]) for (const budget of [0, 1, 2, 3, 7, 22, 101])
  for (const initial of [0, .19, .81, .999]) for (const premium of [false, true]) {
    const config = reward.normalizeConfig({ treasuryShare: share, bootstrap: { enabled: false } });
    const state = reward.normalizeState({}, config, 1); state.fundingRemainder = initial; state.premiumRemainder = initial;
    let personal = 0, funded = 0;
    for (let n = 0; n < 9; n++) {
      const p = reward.previewActivityMoney(state, config, { baseMarks: budget, tier: 1, participants: [{ id: 'one', contribution: 1,
        marksMultiplier: premium ? 1.5 : 1 }] }, budget);
      personal += p.actualPersonal; funded += p.funding;
      // Native fund/award carry is exercised through awardActivity, not a copied formula.
      reward.awardActivity(state, config, { eventId: `proof:${n}`, now: n + 1, baseMarks: budget, kind: 'mutant',
        tier: 1, mode: 'peaceful', moneyBudget: budget, allowGear: false,
        participants: [{ id: 'one', contribution: 1, marksMultiplier: premium ? 1.5 : 1 }] });
    }
    const p = control.budgetProof({ baselineBudget: budget, activityCount: 9, premiumCount: premium ? 9 : 0,
      fundingShareBps: Math.round(share * 10000) });
    assert(funded <= p.futureFundingPermissionUpper); assert(personal >= p.personalCashLower && personal <= p.personalCashUpper);
  }
console.log('Reward income attribution: PASS (native funding bounds, original grants, cash FIFO, reload/use, scoped credit, restart, expiry, forged heads/receipts)');
