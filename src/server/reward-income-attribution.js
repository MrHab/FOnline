'use strict';

// Evidence only. Account cash and inventory stay owned by their server systems.
// Unproved transitions discard eligibility; they never change owned assets.
const crypto = require('node:crypto');
const telemetry = require('./reward-budget-telemetry');
const scopes = new WeakMap(), grants = new WeakMap();
const MAX_ROWS = 4096, MAX_PENDING = 64, MINUTE = 60000;
const clone = value => structuredClone(value);
const whole = value => { if (!Number.isSafeInteger(value) || value < 0) throw new TypeError('Invalid income evidence integer'); return value; };
const add = (a, b) => whole(whole(a) + whole(b));
const id = value => { if (typeof value !== 'string' || !value || value.length > 160 || /[\u0000-\u001f\u007f]/u.test(value)) throw new TypeError('Invalid income evidence ID'); return value; };
const hash = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const shard = key => hash(id(key)).slice(0, 2);
const cfgFor = input => telemetry.normalizeConfig({ ...input, profiles: {} });
const keyOf = row => JSON.stringify([id(row.slot || 'bag'), id(row.id)]);
function inventory(rows) {
  if (!Array.isArray(rows) || rows.length > MAX_ROWS) throw new Error('Income inventory exceeds bounds');
  const map = new Map();
  for (const row of rows) if (whole(row.qty)) map.set(keyOf(row), { id: row.id, slot: row.slot || 'bag',
    qty: add(map.get(keyOf(row))?.qty || 0, row.qty) });
  return { map, hash: hash([...map].sort(([a], [b]) => a.localeCompare(b))) };
}
function create() { return { version: 1, revision: 0, owners: {}, accounts: {}, ownerCount: 0, accountCount: 0,
  sources: {}, sourceCount: 0, tracker: telemetry.normalizeState(null), diagnostics: {} }; }
function get(state, field, key) {
  const bucket = state[field]?.[shard(key)];
  return Object.prototype.hasOwnProperty.call(bucket || {}, key) ? bucket[key] : undefined;
}
function set(state, field, key, value) {
  const s = shard(key); state[field] = { ...state[field], [s]: { ...state[field]?.[s], [key]: value } };
}
function trackerActor(state, key, mutate) {
  const s = crypto.createHash('sha256').update(key).digest('hex').slice(0, 2), old = state.tracker.ownerShards[s]?.[key];
  if (!old) return;
  const actor = clone(old); mutate(actor);
  state.tracker = { ...state.tracker, ownerShards: { ...state.tracker.ownerShards,
    [s]: { ...state.tracker.ownerShards[s], [key]: actor } } };
}
function clearCash(state, key) {
  const s = crypto.createHash('sha256').update(key).digest('hex').slice(0, 2), old = state.tracker.cashShards[s]?.[key];
  if (old) state.tracker = { ...state.tracker, cashShards: { ...state.tracker.cashShards,
    [s]: { ...state.tracker.cashShards[s], [key]: { ...old, credits: [] } } } };
}
function clearOwner(state, key, metadata) {
  trackerActor(state, key, actor => { actor.goods = {}; actor.funding = {}; actor.pending.incomeUsed = 0; });
  metadata.resourceCredit = {}; metadata.serviceCredit = 0; metadata.creditExpiresAt = 0;
}
function expireOwner(state, key, metadata, at) {
  if (metadata.creditExpiresAt && at > metadata.creditExpiresAt) {
    trackerActor(state, key, actor => { for (const lots of Object.values(actor.funding)) for (const row of lots) row.income = 0;
      actor.pending.incomeUsed = 0; });
    metadata.resourceCredit = {}; metadata.serviceCredit = 0; metadata.creditExpiresAt = 0;
  }
}
function actorAt(state, ownerKey) {
  const s = crypto.createHash('sha256').update(ownerKey).digest('hex').slice(0, 2);
  return state.tracker.ownerShards[s]?.[ownerKey];
}
function rowQty(inv, itemId, slot = 'bag') { return inv.map.get(JSON.stringify([slot, itemId]))?.qty || 0; }
function deltaMatches(before, after, removed, added) {
  const expected = new Map([...before.map].map(([key, row]) => [key, row.qty]));
  for (const row of removed) { const key = keyOf(row), qty = whole(row.qty), have = expected.get(key) || 0;
    if (qty > have) return false; expected.set(key, have - qty); }
  for (const row of added) { const key = keyOf(row); expected.set(key, add(expected.get(key) || 0, whole(row.qty))); }
  return [...expected].every(([key, qty]) => qty === (after.map.get(key)?.qty || 0))
    && [...after.map].every(([key, row]) => row.qty === (expected.get(key) || 0));
}

// Mint only at an original authoritative PvE receipt hook, never from payloads.
function createGrantReceipt(input) {
  id(input.ownerKey); id(input.sourceId); id(input.receiptId); id(input.id); whole(input.inventoryHead); whole(input.qty);
  if (!['pve-natural', 'pve-reward'].includes(input.origin) || input.conditionMode !== 'none' || !input.qty)
    throw new Error('Unsupported income grant origin');
  const token = Object.freeze({ version: 1, receiptId: input.receiptId }); grants.set(token, clone(input)); return token;
}

// The root calls this only after an original natural NPC's physical inventory
// has moved into its durable loot bag. Re-registering a source never refills it.
function registerNaturalSource(raw, input, config = {}) {
  const cfg = cfgFor(config), key = id(input.sourceKey), receiptId = id(input.receiptId);
  if (get(raw || create(), 'sources', key)) return raw;
  const state = raw ? { ...raw, revision: add(raw.revision, 1) } : create();
  const at = whole(input.at ?? 0), expiresAt = whole(input.expiresAt ?? at + 10 * MINUTE);
  if (expiresAt <= at) return raw || state;
  if ((state.sourceCount || 0) >= cfg.maxOwners) {
    // Bound live-source evidence, not the lifetime number of NPC deaths.
    // Expired original bags cannot be picked up or re-registered at old terms.
    for (const [bucket, values] of Object.entries(state.sources)) {
      const retained = Object.fromEntries(Object.entries(values).filter(([, row]) => row.expiresAt > at));
      const removed = Object.keys(values).length - Object.keys(retained).length;
      if (removed) { state.sources = { ...state.sources, [bucket]: retained }; state.sourceCount -= removed; }
    }
  }
  if ((state.sourceCount || 0) >= cfg.maxOwners) return raw || state;
  const physical = inventory(input.physicalRows), eligible = {};
  for (const row of input.rows || []) {
    id(row.id); const qty = Math.min(whole(row.qty), rowQty(physical, row.id));
    if (qty) eligible[row.id] = Math.min(rowQty(physical, row.id), add(eligible[row.id] || 0, qty));
  }
  if (!Object.keys(eligible).length || Object.keys(eligible).length > MAX_PENDING) return raw || state;
  set(state, 'sources', key, { receiptId, snapshotHash: physical.hash, eligible, sequence: 0, at, expiresAt });
  state.sourceCount = add(state.sourceCount || 0, 1); return state;
}
function takeNaturalSource(raw, input) {
  const key = id(input.sourceKey), old = get(raw || create(), 'sources', key);
  if (!old) return { state: raw, receipts: [] };
  const before = inventory(input.before), after = inventory(input.after), state = { ...raw, revision: add(raw.revision, 1) };
  const source = { ...old, eligible: { ...old.eligible }, sequence: add(old.sequence, 1) }, receipts = [];
  const at = whole(input.at ?? 0);
  if (at < source.at || at >= source.expiresAt || source.snapshotHash !== before.hash
    || !deltaMatches(before, after, input.rows, [])) source.eligible = {};
  else for (const row of input.rows) {
    const qty = whole(row.qty), have = rowQty(before, row.id), eligible = source.eligible[row.id] || 0;
    const accepted = Math.max(0, qty - Math.max(0, have - eligible));
    source.eligible[row.id] = Math.max(0, eligible - accepted);
    if (accepted) receipts.push(createGrantReceipt({ ownerKey: input.ownerKey, sourceId: key,
      receiptId: `natural:${hash([source.receiptId, source.sequence, row.id]).slice(0, 48)}`,
      inventoryHead: input.inventoryHead, id: row.id, qty: accepted, conditionMode: 'none', origin: 'pve-natural' }));
  }
  source.snapshotHash = after.hash; set(state, 'sources', key, source); return { state, receipts };
}
function accountBoundary(raw, input, config = {}) {
  const key = id(input.cashOwnerKey), state = raw ? { ...raw, revision: add(raw.revision, 1) } : create();
  whole(input.head); whole(input.balance); whole(input.at);
  const old = get(state, 'accounts', key);
  if (!old && state.accountCount >= cfgFor(config).maxOwners) return raw || state;
  clearCash(state, key);
  if (!old) state.accountCount++;
  set(state, 'accounts', key, { head: Math.max(input.head, old?.head || 0), balance: input.balance,
    at: Math.max(input.at, old?.at || 0) });
  return state;
}

function transition(raw, input, config = {}) {
  const cfg = cfgFor(config), state = raw ? { ...raw, revision: add(raw.revision, 1), diagnostics: { ...raw.diagnostics } } : create();
  if (state.version !== 1) throw new Error('Unsupported income attribution state');
  const ownerKey = id(input.ownerKey), accountKey = id(input.cashOwnerKey), at = whole(input.at);
  id(input.operationId); const beforeHead = whole(input.beforeInventoryHead), afterHead = whole(input.afterInventoryHead);
  const before = inventory(input.before), after = inventory(input.after), action = input.action || { kind: 'unknown' };
  const oldOwner = get(state, 'owners', ownerKey);
  if (!oldOwner && state.ownerCount >= cfg.maxOwners) return { state: raw || state, trusted: false, reason: 'income-owner-capacity' };
  if (oldOwner && afterHead <= oldOwner.inventoryHead) return { state: raw, trusted: false, reason: 'income-stale-inventory-head' };
  const owner = oldOwner ? { ...oldOwner, resourceCredit: { ...oldOwner.resourceCredit } }
    : { accountKey, inventoryHead: beforeHead, snapshotHash: before.hash, at, eventHead: 0,
      resourceCredit: {}, serviceCredit: 0, creditExpiresAt: 0 };
  let fault = null;
  if (owner.accountKey !== accountKey || owner.inventoryHead !== beforeHead || afterHead !== beforeHead + 1
    || owner.snapshotHash !== before.hash || at < owner.at) fault = 'income-inventory-discontinuity';
  if (fault) { clearOwner(state, ownerKey, owner); clearCash(state, accountKey); }
  expireOwner(state, ownerKey, owner, at);
  owner.accountKey = accountKey; owner.inventoryHead = afterHead; owner.snapshotHash = after.hash; owner.at = Math.max(at, owner.at);
  if (!oldOwner) state.ownerCount++;
  const call = (method, payload) => { state.tracker = telemetry[method](state.tracker,
    { ...payload, ownerKey, cashOwnerKey: accountKey, at }, cfg); };
  let removed = [], added = [], grantRows = [];
  if (action.kind === 'pveGrant') {
    const tokens = action.receipts || [action.receipt], seen = new Set();
    if (tokens.length > MAX_PENDING) fault ||= 'income-grant-capacity';
    for (const token of tokens) {
      const grant = grants.get(token);
      if (!grant || seen.has(token) || grant.ownerKey !== ownerKey || grant.inventoryHead !== afterHead)
        fault ||= 'income-grant-untrusted';
      else { seen.add(token); grantRows.push({ ...grant, token }); }
    }
    added = action.outputs || grantRows.map(row => ({ id: row.id, slot: 'bag', qty: row.qty }));
    for (const sku of new Set(grantRows.map(row => row.id))) if (grantRows.filter(row => row.id === sku)
      .reduce((n, row) => add(n, row.qty), 0) > added.filter(row => row.id === sku && (row.slot || 'bag') === 'bag')
        .reduce((n, row) => add(n, row.qty), 0)) fault ||= 'income-grant-quantity';
  } else if (action.kind === 'purchase') added = action.outputs || [];
  else if (action.kind === 'use') removed = action.items || [];
  else if (action.kind === 'transfer') {
    const moves = action.moves || [action];
    removed = moves.map(row => ({ id: row.id, slot: row.fromSlot, qty: row.qty }));
    added = moves.map(row => ({ id: row.id, slot: row.toSlot, qty: row.qty }));
  } else if (action.kind === 'sale') removed = action.rows || [];
  else if (!['ordinary', 'unknown'].includes(action.kind)) fault ||= 'income-action-unclassified';
  if (removed.length + added.length > MAX_ROWS || !['ordinary', 'unknown'].includes(action.kind)
    && !deltaMatches(before, after, removed, added)) fault ||= 'income-delta-mismatch';
  if (action.kind === 'unknown') fault ||= 'income-action-unknown';
  const cash = input.cash;
  let cashTrusted = false;
  if (cash) {
    const previous = get(state, 'accounts', accountKey);
    if (!previous && state.accountCount >= cfg.maxOwners) fault ||= 'income-account-capacity';
    else {
      for (const field of ['beforeHead', 'afterHead', 'beforeMarks', 'afterMarks']) whole(cash[field]);
      if (previous && cash.afterHead <= previous.head) fault ||= 'income-stale-cash-head';
      const gap = previous && (previous.head !== cash.beforeHead || previous.balance !== cash.beforeMarks || at < previous.at)
        || cash.afterHead !== cash.beforeHead + 1;
      if (gap) fault ||= 'income-cash-discontinuity';
      cashTrusted = !gap && !(previous && cash.afterHead <= previous.head);
      if (!previous) state.accountCount++;
      if (!previous || cash.afterHead > previous.head)
        set(state, 'accounts', accountKey, { head: cash.afterHead, balance: cash.afterMarks, at: Math.max(at, previous?.at || 0) });
    }
  }
  const bankShard = crypto.createHash('sha256').update(accountKey).digest('hex').slice(0, 2);
  const bankExpiry = Math.min(at + cfg.creditAgeMinutes * MINUTE,
    ...(state.tracker.cashShards[bankShard]?.[accountKey]?.credits || []).map(row => row.at + cfg.creditAgeMinutes * MINUTE));
  const creditExpiry = () => { owner.creditExpiresAt = owner.creditExpiresAt
    ? Math.min(owner.creditExpiresAt, bankExpiry) : bankExpiry; };
  if (fault) { clearOwner(state, ownerKey, owner); clearCash(state, accountKey); }
  if (cash && cashTrusted && !fault) {
    if (cash.kind === 'debit' && whole(cash.amount) === cash.beforeMarks - cash.afterMarks) {
      let purpose = cash.purpose === 'service' ? 'service' : 'other', resourceRows = [];
      if (cash.purpose === 'supplyPurchase' && action.kind === 'purchase') {
        resourceRows = added.map(row => ({ id: row.id, qty: row.qty,
          beforeQty: rowQty(before, row.id), totalCost: whole(row.totalCostMicros / 1000000) }));
        if (resourceRows.reduce((n, row) => add(n, row.totalCost), 0) !== cash.amount) fault = 'income-purchase-debit-mismatch';
        else purpose = 'supplyPurchase';
      }
      if (!fault) {
        const oldIncome = actorAt(state, ownerKey)?.pending.incomeUsed || 0;
        call('recordCashSpend', { operationId: `income:cash:${cash.afterHead}`, amount: cash.amount, purpose, resourceRows });
        if (purpose === 'service') {
          const used = (actorAt(state, ownerKey)?.pending.incomeUsed || 0) - oldIncome;
          owner.serviceCredit = add(owner.serviceCredit, used); if (used) creditExpiry();
        }
        if (purpose === 'supplyPurchase') creditExpiry();
      }
    } else if (cash.kind === 'sale' && action.kind === 'sale'
      && action.rows.every(row => row.slot === undefined || row.slot === 'bag')
      && action.rows.every(row => row.conditionMode === 'none' && !row.attributedSaleCosts)
      && action.rows.reduce((n, row) => add(n, whole(row.paid)), 0) === cash.afterMarks - cash.beforeMarks) {
      // Drop prior credits on a full bank instead of refreshing their expiry.
      const s = crypto.createHash('sha256').update(accountKey).digest('hex').slice(0, 2);
      if ((state.tracker.cashShards[s]?.[accountKey]?.credits.length || 0) >= cfg.maxCredits) clearCash(state, accountKey);
      call('recordSale', { operationId: `income:cash:${cash.afterHead}`, spendableMarksAfter: cash.afterMarks,
        rows: action.rows.map(row => ({ ...row, beforeQty: rowQty(before, row.id) })) });
    } else { clearCash(state, accountKey); cashTrusted = false; }
  } else if (cash) clearCash(state, accountKey);
  if (fault) clearOwner(state, ownerKey, owner);
  if (!fault && action.kind === 'use') for (const [index, row] of removed.entries()) {
    const previous = actorAt(state, ownerKey)?.pending.incomeUsed || 0;
    call('recordUse', { acceptedOperationId: `income:use:${afterHead}:${index}`, items: [row] });
    const amount = (actorAt(state, ownerKey)?.pending.incomeUsed || 0) - previous;
    if (amount) {
      if (!Object.hasOwn(owner.resourceCredit, row.id) && Object.keys(owner.resourceCredit).length >= MAX_PENDING) clearOwner(state, ownerKey, owner);
      else owner.resourceCredit[row.id] = add(owner.resourceCredit[row.id] || 0, amount);
    }
  }
  if (!fault && action.kind === 'transfer') {
    const working = new Map([...before.map].map(([key, row]) => [key, row.qty]));
    for (const [index, move] of (action.moves || [action]).entries()) {
      const from = JSON.stringify([move.fromSlot, move.id]), to = JSON.stringify([move.toSlot, move.id]);
      call('moveFunding', { operationId: `income:move:${afterHead}:${index}`, ...move,
        fromQty: working.get(from) || 0, toQty: working.get(to) || 0 });
      working.set(from, (working.get(from) || 0) - move.qty); working.set(to, add(working.get(to) || 0, move.qty));
    }
  }
  if (fault) clearOwner(state, ownerKey, owner);
  const keys = new Set([...before.map.keys(), ...after.map.keys()]);
  for (const key of keys) {
    const row = after.map.get(key) || before.map.get(key), from = before.map.get(key)?.qty || 0, to = after.map.get(key)?.qty || 0;
    if (from === to) continue;
    if (!fault && action.kind === 'sale' && cashTrusted && cash?.kind === 'sale' && row.slot === 'bag') continue;
    call('recordGoods', { operationId: `income:goods:${afterHead}:${hash(key).slice(0, 24)}`, id: row.id, slot: row.slot,
      beforeQty: from, afterQty: to, fundingMoved: !fault && ['transfer', 'use', 'sale'].includes(action.kind),
      pveGrantedQty: !fault && row.slot === 'bag' ? grantRows.filter(grant => grant.id === row.id)
        .reduce((n, grant) => add(n, grant.qty), 0) : 0 });
  }
  if (fault) state.diagnostics[fault] = add(state.diagnostics[fault] || 0, 1);
  set(state, 'owners', ownerKey, owner);
  return { state, trusted: !fault && (!cash || cashTrusted), reason: fault || (cash && !cashTrusted ? 'income-cash-unclassified' : null) };
}

function proofSignature(proof) { return hash({ version: proof.version, eventId: proof.eventId, at: proof.at, routeKey: proof.routeKey,
  profileKey: proof.profileKey, profileHash: proof.profileHash, complete: proof.complete, reasons: proof.reasons,
  minimumQtyMicros: proof.minimumQtyMicros, current: (proof.current || []).map(row => ({ ownerKey: row.ownerKey,
    fromHead: row.fromHead, throughHead: row.throughHead, resources: row.resources, cashServiceCost: row.cashServiceCost,
    selfProvision: row.selfProvision, selfProvisionExpected: row.selfProvisionExpected })) }); }
function capture(raw, { proof, bindings, now }, config = {}) {
  const cfg = cfgFor(config), state = raw ? { ...raw, revision: add(raw.revision, 1) } : create();
  whole(now); const accepted = new Map(), rows = [];
  const map = new Map((bindings || []).map(row => [row.ownerKey, row]));
  for (const measured of proof.current || []) {
    const key = id(measured.ownerKey), previous = get(state, 'owners', key), binding = map.get(key);
    if (!previous || !binding) continue;
    const owner = { ...previous, resourceCredit: { ...previous.resourceCredit } }; expireOwner(state, key, owner, now);
    const account = get(state, 'accounts', owner.accountKey), actor = actorAt(state, key);
    const valid = binding.cashOwnerKey === owner.accountKey && binding.inventoryHead === owner.inventoryHead
      && binding.inventoryRows && inventory(binding.inventoryRows).hash === owner.snapshotHash
      && account && binding.cashHead === account.head && binding.cashMarks === account.balance && now >= owner.at && now >= account.at
      && actor && !actor.pending.unresolved.length
      && actor.pending.cashServiceCost === measured.cashServiceCost
      && JSON.stringify(Object.entries(actor.pending.resources).sort()) === JSON.stringify(Object.entries(measured.resources || {}).sort());
    if (valid) {
      const row = { ownerKey: key, cashOwnerKey: owner.accountKey, inventoryHead: owner.inventoryHead,
        cashHead: account.head, fromHead: measured.fromHead, throughHead: measured.throughHead,
        resourceCredit: { ...owner.resourceCredit }, serviceCredit: owner.serviceCredit };
      accepted.set(key, row); rows.push(row);
    }
    trackerActor(state, key, next => { next.pending = { ...next.pending, resources: {}, uses: 0, cashServiceCost: 0,
      wearLiabilityMicros: 0, wearByKey: {}, incomeUsed: 0, unresolved: [] }; next.consumedHead = next.sequence; });
    owner.resourceCredit = {}; owner.serviceCredit = 0; owner.eventHead = add(owner.eventHead, 1); set(state, 'owners', key, owner);
  }
  const scope = Object.freeze({ version: 1, eventId: proof.eventId, at: now, owners: rows.map(clone) });
  scopes.set(scope, { signature: proofSignature(proof), accepted, at: now });
  return { state, scope };
}
function verifiedCredit(scope, proof, ownerKey, knownResources, cashServiceCost, at) {
  const issued = scope && scopes.get(scope);
  if (!issued || issued.at !== at || proofSignature(proof) !== issued.signature) return { verified: false, amount: 0 };
  const row = issued.accepted.get(ownerKey); if (!row) return { verified: false, amount: 0 };
  let amount = Math.min(whole(row.serviceCredit), whole(cashServiceCost));
  for (const [sku, credit] of Object.entries(row.resourceCredit)) {
    const part = knownResources?.[sku]; if (!part || !whole(part.knownQty)) continue;
    amount = add(amount, Math.min(whole(credit), Math.floor(whole(part.cashBasisMicros) / 1000000)));
  }
  return { verified: true, amount };
}
function normalizeState(raw, config = {}) {
  if (raw == null) return create();
  const state = clone(raw), cfg = cfgFor(config);
  if (state.version !== 1 || whole(state.ownerCount) > cfg.maxOwners || whole(state.accountCount) > cfg.maxOwners)
    throw new Error('Invalid income attribution state');
  whole(state.revision); state.sources ||= {}; state.sourceCount ??= 0;
  if (whole(state.sourceCount) > cfg.maxOwners) throw new Error('Income sources exceed bound');
  state.tracker = telemetry.normalizeState(state.tracker, cfg);
  let owners = 0, accounts = 0;
  for (const [bucket, values] of Object.entries(state.owners)) for (const [key, row] of Object.entries(values)) {
    if (bucket !== shard(key)) throw new Error('Invalid income owner shard'); owners++; id(row.accountKey);
    for (const field of ['inventoryHead', 'at', 'eventHead', 'serviceCredit', 'creditExpiresAt']) whole(row[field]);
    if (!/^[a-f0-9]{64}$/.test(row.snapshotHash) || Object.keys(row.resourceCredit).length > MAX_PENDING) throw new Error('Invalid income owner evidence');
    for (const [sku, amount] of Object.entries(row.resourceCredit)) { id(sku); whole(amount); }
    const actor = actorAt(state, key), total = Object.values(row.resourceCredit).reduce((n, amount) => add(n, amount), row.serviceCredit);
    if (total && (!actor || total > actor.pending.incomeUsed || row.serviceCredit > actor.pending.cashServiceCost
      || Object.keys(row.resourceCredit).some(sku => !actor.pending.resources[sku])))
      throw new Error('Income credit differs from consumed evidence');
  }
  for (const [bucket, values] of Object.entries(state.accounts)) for (const [key, row] of Object.entries(values)) {
    if (bucket !== shard(key)) throw new Error('Invalid income account shard'); accounts++;
    for (const field of ['head', 'balance', 'at']) whole(row[field]);
  }
  if (owners !== state.ownerCount || accounts !== state.accountCount) throw new Error('Income owner count mismatch');
  let sources = 0;
  for (const [bucket, values] of Object.entries(state.sources)) for (const [key, row] of Object.entries(values)) {
    if (bucket !== shard(key) || !/^[a-f0-9]{64}$/.test(row.snapshotHash)) throw new Error('Invalid income source shard');
    id(row.receiptId); whole(row.sequence); sources++;
    whole(row.at); whole(row.expiresAt); if (row.expiresAt <= row.at) throw new Error('Invalid income source expiry');
    if (Object.keys(row.eligible).length > MAX_PENDING) throw new Error('Income source exceeds bounds');
    for (const [sku, qty] of Object.entries(row.eligible)) { id(sku); whole(qty); }
  }
  if (sources !== state.sourceCount) throw new Error('Income source count mismatch');
  return state;
}
module.exports = { createGrantReceipt, registerNaturalSource, takeNaturalSource, accountBoundary, transition, capture, verifiedCredit, normalizeState };
