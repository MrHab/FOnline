'use strict';

// Optional observational sidecar for the offline model. It never writes a
// wallet, quotes a price, adds goods, or changes production reward rules.
const assert = require('node:assert/strict');
const ORIGINS = new Set(['opening', 'reward', 'world-trophy', 'purchased', 'crafted', 'gathered', 'recycled', 'unattributed']);
const MAX_RECORDS = 100000;
const clone = value => structuredClone(value);
const whole = n => { assert.ok(Number.isSafeInteger(n) && n >= 0, 'invalid attribution quantity'); return n; };
const sum = rows => rows.reduce((n, v) => whole(n + whole(v)), 0);
const key = row => JSON.stringify([row.origin, row.routeId, row.acquiredAt, row.recoveryCount || 0]);
function track(bag) { bag.provenance = new Map(); return bag; }
function received(bag, id, qty, condition, metadata) {
  if (!bag.provenance || !qty) return;
  const chunks = Array.isArray(metadata) ? metadata : [{ ...metadata, qty }];
  assert.equal(sum(chunks.map(row => row.qty)), qty, 'received provenance quantity mismatch');
  const lots = bag.provenance.get(id) || [];
  for (const input of chunks) {
    const row = { origin: input.origin || 'unattributed', routeId: input.routeId || null,
      acquiredAt: input.acquiredAt ?? 0, recoveryCount: input.recoveryCount || 0, qty: input.qty, c: condition };
    assert.ok(ORIGINS.has(row.origin)); whole(row.acquiredAt); whole(row.recoveryCount);
    if (['reward', 'world-trophy'].includes(row.origin)) assert.ok(row.routeId, 'PvE provenance requires a route');
    const previous = lots.find(lot => key(lot) === key(row) && lot.c === row.c);
    if (previous) previous.qty = whole(previous.qty + row.qty); else lots.push(row);
  }
  bag.provenance.set(id, lots);
}
function taken(bag, id, qty, condition) {
  if (!bag.provenance || !qty) return undefined;
  const lots = bag.provenance.get(id) || [], out = [];
  let left = whole(qty);
  while (left) {
    const index = lots.findIndex(row => row.c === condition), row = lots[index];
    assert.ok(row, `missing ${id} provenance at condition ${condition}`);
    const n = Math.min(left, row.qty); out.push({ ...row, qty: n }); row.qty -= n; left -= n;
    if (!row.qty) lots.splice(index, 1);
  }
  if (!lots.length) bag.provenance.delete(id);
  return out;
}
function recondition(bag, id, qty, from, to) {
  if (!bag.provenance || from === to || !qty) return;
  received(bag, id, qty, to, taken(bag, id, qty, from));
}
function peek(bag, id, qty, condition) {
  if (!bag.provenance) return undefined;
  const out = []; let left = qty;
  for (const row of bag.provenance.get(id) || []) if (row.c === condition && left) {
    const n = Math.min(left, row.qty); out.push({ ...row, qty: n }); left -= n;
  }
  assert.equal(left, 0, 'repair provenance mismatch'); return out;
}
function firstQuantity(rows, qty) {
  const out = []; let left = whole(qty);
  for (const row of rows || []) if (left) { const n = Math.min(left, row.qty); out.push({ ...row, qty: n }); left -= n; }
  assert.equal(left, 0, 'insufficient original returned provenance'); return out;
}
function assertInventory(bag) {
  if (!bag.provenance) return;
  for (const id of new Set([...bag.keys(), ...bag.provenance.keys()])) {
    const lots = bag.provenance.get(id) || [];
    assert.equal(sum(lots.map(row => row.qty)), bag.get(id) || 0, `${id} provenance custody`);
    const conditions = bag.conditions.get(id);
    if (conditions) for (const c of new Set([...conditions.map(row => row.c), ...lots.map(row => row.c)]))
      assert.equal(sum(lots.filter(row => row.c === c).map(row => row.qty)),
        sum(conditions.filter(row => row.c === c).map(row => row.qty)), `${id} provenance condition custody`);
  }
}
function create(opening) {
  for (const amount of Object.values(opening)) whole(amount);
  return { version: 1, sequence: 0, lastAt: 0, attemptSequence: 0, openingRemaining: clone(opening),
    receipts: [], credits: [], sales: [], settledAttempts: {}, expenses: [], debits: [] };
}
function append(state, field, row) {
  assert.ok(state[field].length < MAX_RECORDS, `attribution ${field} analysis limit exceeded`);
  const at = row.at ?? row.acquiredAt;
  whole(at); assert.ok(at >= state.lastAt, 'attribution time moved backwards');
  state.lastAt = at;
  state.sequence = whole(state.sequence + 1);
  const entry = { ...row, sequence: state.sequence };
  state[field].push(entry); return entry;
}
function eligible(row) { return ['reward', 'world-trophy'].includes(row.origin) && !!row.routeId; }
function acquire(state, row) {
  if (!state || !row.qty) return;
  whole(row.qty); assert.ok(ORIGINS.has(row.origin));
  append(state, 'receipts', clone(row));
}
function spend(state, { owner, amount, at, routeId = null, kind = 'other', countAsCashCost = true }) {
  if (!state || !amount) return;
  whole(amount); whole(at);
  assert.ok(at >= state.lastAt, 'attribution time moved backwards');
  let left = amount; const incomeDraw = [];
  for (const credit of state.credits) if (credit.owner === owner && credit.availableAt <= at && left) {
    const qty = Math.min(left, credit.remaining);
    if (qty) { credit.remaining -= qty; left -= qty;
      incomeDraw.push({ saleSequence: credit.saleSequence, earningRouteId: credit.routeId, amount: qty }); }
  }
  const openingDraw = Math.min(left, state.openingRemaining[owner] || 0);
  state.openingRemaining[owner] = (state.openingRemaining[owner] || 0) - openingDraw; left -= openingDraw;
  state.credits = state.credits.filter(row => row.remaining);
  append(state, 'debits', { owner, at, routeId, kind, amount, incomeDraw, openingDraw,
    otherCash: left, countAsCashCost });
}
function repairExpense(state, { owner, itemId, chunks, unitCost, at, attempt }) {
  if (!state || !unitCost) return;
  for (const chunk of chunks || []) append(state, 'expenses', { owner, itemId, origin: chunk.origin,
    routeId: chunk.routeId, acquiredAt: chunk.acquiredAt, recoveryCount: chunk.recoveryCount,
    qty: chunk.qty, amount: whole(chunk.qty * unitCost), kind: 'sale-repair', at, attempt });
}
function splitAmount(amount, rows) {
  whole(amount); const qty = sum(rows.map(row => row.qty));
  if (!qty) { assert.equal(amount, 0); return []; }
  const pieces = rows.map(row => Number(BigInt(amount) * BigInt(row.qty) / BigInt(qty)));
  let left = amount - sum(pieces);
  for (let i = 0; left; i++, left--) pieces[i % pieces.length]++;
  return pieces;
}
// Settle one synchronous attempted sale as a net cash transaction for source
// allocation. Repairs remain separate actual expense rows even on rejection.
// Netting only within this attempt avoids consuming opening/old-sale cash for
// an expense immediately reimbursed by its accepted sale. Wallets are untouched.
function settleSale(state, { owner, itemId, at, attempt, qty, paid, issued, transferred, chunks = [], expenseStart = 0 }) {
  if (!state) return;
  whole(at); whole(attempt);
  for (const n of [qty, paid, issued, transferred]) whole(n);
  assert.equal(paid, issued + transferred, 'sale emission/transfer mismatch');
  assert.equal(sum(chunks.map(row => row.qty)), qty, 'accepted provenance quantity mismatch');
  const priorIndex = state.settledAttempts[String(attempt)];
  if (priorIndex !== undefined) {
    const prior = state.sales[priorIndex];
    for (const [field, value] of Object.entries({ owner, itemId, at, qty, paid, issued, transferred }))
      assert.equal(prior[field], value, 'attribution sale replay conflict');
    assert.deepEqual(prior.origins.map(row => [key(row), row.qty]), chunks.map(row => [key(row), row.qty]),
      'attribution provenance replay conflict');
    return prior;
  }
  const expenses = state.expenses.slice(expenseStart).filter(row => row.attempt === attempt);
  const incrementalRepair = sum(expenses.map(row => row.amount));
  const paidShares = splitAmount(paid, chunks);
  // Assign actual transferred cash FIFO within the paid chunks. This is an
  // explicit source-allocation convention, not an additional transfer.
  let transferLeft = transferred;
  const transferShares = paidShares.map(amount => { const n = Math.min(amount, transferLeft); transferLeft -= n; return n; });
  assert.equal(transferLeft, 0);
  const origins = chunks.map((row, i) => ({ ...row, paid: paidShares[i], transferred: transferShares[i],
    issued: paidShares[i] - transferShares[i] }));
  // Repair costs are attached to their original quantities, not silently
  // assigned to unrelated accepted lots when a sale was partial/rejected.
  const sale = append(state, 'sales', { owner, itemId, at, availableAt: at, attempt, qty, paid, issued, transferred,
    incrementalRepair, fees: 0, net: paid - incrementalRepair, origins, accepted: qty > 0,
    expenseSequences: expenses.map(row => row.sequence) });
  state.settledAttempts[String(attempt)] = state.sales.length - 1;
  const repairByOrigin = new Map();
  for (const row of expenses) repairByOrigin.set(key(row), (repairByOrigin.get(key(row)) || 0) + row.amount);
  const netByOrigin = new Map();
  for (const row of origins) {
    const k = key(row), entry = netByOrigin.get(k) || { ...row, paid: 0 };
    entry.paid += row.paid; netByOrigin.set(k, entry);
  }
  for (const row of expenses) if (!netByOrigin.has(key(row))) netByOrigin.set(key(row), { ...row, paid: 0 });
  // Losses are debited before gains; both are real and a rejected quote can
  // consume already earned credit/finite opening capital exactly once.
  for (const [k, row] of netByOrigin) {
    const net = row.paid - (repairByOrigin.get(k) || 0);
    if (net < 0) spend(state, { owner, amount: -net, at, routeId: row.routeId,
      kind: 'sale-loss', countAsCashCost: true });
  }
  for (const [k, row] of netByOrigin) {
    const net = row.paid - (repairByOrigin.get(k) || 0);
    if (net > 0 && eligible(row)) {
      assert.ok(state.credits.length < MAX_RECORDS, 'attribution credit analysis limit exceeded');
      state.credits.push({ owner, routeId: row.routeId, saleSequence: sale.sequence, availableAt: at, remaining: net });
    }
  }
  return sale;
}
function assertCash(state, wallets) {
  if (!state) return;
  assert.equal(state.version, 1);
  for (const [owner, wallet] of Object.entries(wallets)) {
    const unspent = sum(state.credits.filter(row => row.owner === owner).map(row => row.remaining));
    assert.ok(unspent + state.openingRemaining[owner] <= wallet, 'attributed funds exceed actual wallet');
  }
}
function summary(state) {
  if (!state) return undefined;
  const routes = {};
  const ensure = (owner, id) => routes[id ? (['hunter', 'solo'].includes(owner) ? id : `${owner}:${id}`)
    : `unassigned:${owner}`] ||= { owner, routeId: id, cashCost: 0, netRealizedOtherIncomeUsed: 0,
    allocatedOpeningDraw: 0, otherCash: 0, incomeSources: {}, acceptedSaleCash: 0,
    incrementalSaleRepair: 0, rejectedSaleRepair: 0, saleLossCashCost: 0 };
  for (const row of state.debits) {
    const route = ensure(row.owner, row.routeId);
    if (!row.countAsCashCost) continue;
    route.cashCost += row.amount; route.allocatedOpeningDraw += row.openingDraw;
    if (row.kind === 'sale-loss') route.saleLossCashCost += row.amount;
    route.otherCash += row.otherCash;
    for (const income of row.incomeDraw) {
      route.netRealizedOtherIncomeUsed += income.amount;
      route.incomeSources[income.earningRouteId] = (route.incomeSources[income.earningRouteId] || 0) + income.amount;
    }
  }
  const acceptedAttempts = new Set(state.sales.filter(row => row.accepted).map(row => row.attempt));
  for (const sale of state.sales) {
    for (const row of sale.origins) ensure(sale.owner, row.routeId).acceptedSaleCash += row.paid;
  }
  for (const row of state.expenses) {
    const route = ensure(row.owner, row.routeId); route.incrementalSaleRepair += row.amount;
    if (!acceptedAttempts.has(row.attempt)) route.rejectedSaleRepair += row.amount;
  }
  for (const row of Object.values(routes)) row.netPersonalNeed = Math.max(0,
    row.cashCost - row.netRealizedOtherIncomeUsed - row.allocatedOpeningDraw);
  for (const row of Object.values(routes)) row.realizedNetSaleCash = row.acceptedSaleCash - row.incrementalSaleRepair;
  return { version: 1, observationalOnly: true, automaticControllerCredits: false,
    incomeBasis: 'already-paid-net-PvE-sale-cash-consumed-once',
    netPersonalNeedBasis: 'retrospective-policy-residual-after-confirmed-PvE-sale-and-finite-opening-draw',
    residualOtherCashSourcesNotExhaustivelyClassified: true,
    expenseBasis: 'actual-cash-cost-after-netting-each-sale-attempt; rejected-sale-losses-included',
    perRouteAttributionComplete: !state.debits.some(row => !row.routeId && ['hunter', 'solo'].includes(row.owner)),
    futureSupplyIncomeGuaranteed: false, openingIsFiniteCashNotSeedItemValue: true,
    receipts: clone(state.receipts), sales: clone(state.sales), expenses: clone(state.expenses), debits: clone(state.debits), routes,
    unspentCredits: clone(state.credits.filter(row => row.remaining)), openingRemaining: clone(state.openingRemaining) };
}
module.exports = { track, received, taken, recondition, peek, firstQuantity, assertInventory,
  create, acquire, spend, repairExpense, settleSale, assertCash, summary, splitAmount };
