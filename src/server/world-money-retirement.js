'use strict';

const { randomUUID } = require('node:crypto');
const own = (value, key) => Object.prototype.hasOwnProperty.call(value || {}, key);
const record = value => value && typeof value === 'object' && !Array.isArray(value);
const copy = value => structuredClone(value);
const safeAmount = value => Number.isSafeInteger(Number(value)) && Number(value) >= 0 ? Number(value) : null;
const validEpoch = value => typeof value === 'string' && value.length > 0 && value.length <= 160
  && !/[\u0000-\u001f\u007f]/u.test(value);

function diagnostic(state, code, details = {}) {
  state.monetaryDiagnostics ||= [];
  const entry = { code, ...details };
  if (!state.monetaryDiagnostics.some(row => JSON.stringify(row) === JSON.stringify(entry)))
    state.monetaryDiagnostics.push(entry);
}

function lifecycle(state) {
  let value = state.monetaryLifecycle;
  if (value !== undefined && !record(value)) throw new Error('Invalid world monetary lifecycle');
  value ||= {};
  if (value.version != null && value.version !== 1) throw new Error('Unsupported world monetary lifecycle version');
  if (value.namespace != null && (typeof value.namespace !== 'string'
    || !/^[0-9a-f-]{36}$/i.test(value.namespace))) throw new Error('Invalid world monetary lifecycle namespace');
  if (value.nextEpoch != null && safeAmount(value.nextEpoch) === null)
    throw new Error('Invalid world monetary epoch counter');
  value.version = 1;
  value.namespace ||= randomUUID();
  value.nextEpoch = Number(value.nextEpoch || 0);
  for (const field of ['holdings', 'disposed']) {
    if (own(value, field) && !record(value[field])) throw new Error(`Invalid world monetary ${field}`);
    value[field] ||= {};
    for (const [epoch, holding] of Object.entries(value[field])) {
      if (!validEpoch(epoch) || !record(holding) || safeAmount(holding.silver) === null)
        throw new Error(`Invalid retained world monetary ${field} entry`);
    }
  }
  if (own(value, 'quarantine') && !Array.isArray(value.quarantine)) throw new Error('Invalid world monetary quarantine');
  value.quarantine ||= [];
  state.monetaryLifecycle = value;
  return value;
}

function allocateEpoch(state) {
  const value = lifecycle(state);
  let epoch;
  do {
    if (!Number.isSafeInteger(value.nextEpoch + 1)) throw new RangeError('World monetary epoch exhausted');
    epoch = `${value.namespace}:${++value.nextEpoch}`;
  } while (own(value.holdings, epoch) || own(value.disposed, epoch));
  return epoch;
}

function inventoryAmount(rows) {
  let result = 0;
  if (!Array.isArray(rows)) return result;
  for (const row of rows) if ((row?.id || row?.itemId) === 'silver') {
    const amount = safeAmount(row.qty ?? row.count ?? 0);
    if (amount === null || !Number.isSafeInteger(result + amount)) return null;
    result += amount;
  }
  return result;
}

function setInventoryAmount(owner, amount) {
  owner.inventory = [...(Array.isArray(owner.inventory) ? owner.inventory : [])
    .filter(row => (row?.id || row?.itemId) !== 'silver'), ...(amount ? [{ id: 'silver', qty: amount }] : [])];
}

// Descriptors point at actual owning balances. Cargo delivery histories,
// reward budgets and disposal receipts deliberately do not appear here.
function descriptors(state, { includeHoldings = false, includeRaw = true } = {}) {
  const out = [];
  function scalar(owner, field, kind, id, epochField, priority, branch, epochOwner = owner) {
    if (!record(owner)) return;
    const epoch = epochField === 'monetaryEpoch' ? epochOwner.monetaryEpoch : epochOwner.monetaryEpochs?.[epochField];
    out.push({ ownerKind: kind, ownerId: String(id || ''), epoch, priority, branch,
      amount: safeAmount(owner[field] ?? 0), raw: owner[field], owner,
      set: amount => { owner[field] = amount; },
      setEpoch: value => {
        if (epochField === 'monetaryEpoch') epochOwner.monetaryEpoch = value;
        else { epochOwner.monetaryEpochs ||= {}; epochOwner.monetaryEpochs[epochField] = value; }
      } });
  }
  function actor(owner, priority, branch) {
    if (!record(owner)) return;
    const id = String(owner.id || owner.actorId || '');
    let amount = inventoryAmount(owner.inventory);
    // A saved version-0 scalar is physical legacy money, not a seed hint.
    if (!amount && Number(owner.inventoryVersion || 0) < 1 && (owner.caps != null || owner.traderCaps != null))
      amount = safeAmount(owner.caps ?? owner.traderCaps);
    out.push({ ownerKind: 'actor', ownerId: id, epoch: owner.monetaryWalletEpoch,
      priority, branch, amount, owner,
      raw: includeRaw || amount === null
        ? copy({ inventory: owner.inventory, caps: owner.caps, traderCaps: owner.traderCaps }) : undefined,
      set: value => { setInventoryAmount(owner, value); owner.inventoryVersion = Math.max(1, owner.inventoryVersion || 0); },
      setEpoch: value => { owner.monetaryWalletEpoch = value; } });
  }
  function branch(value, name, archived) {
    if (!record(value)) return;
    for (const [id, site] of Object.entries(value.sites || {})) {
      if (!record(site)) continue;
      site.monetaryEpochs ||= {};
      site.stockpile ||= {};
      scalar(site.stockpile, 'silver', 'siteTreasury', site.id || id, 'treasury', 10, name, site);
      for (const [key, market] of Object.entries(site.retailMarkets || {}))
        scalar(market, 'caps', 'retail', `${site.id || id}:${market?.key || key}`, 'monetaryEpoch', 10, name);
    }
    for (const [id, party] of Object.entries(value.parties || {})) {
      if (!record(party)) continue;
      party.monetaryEpochs ||= {};
      party.cargo ||= {};
      scalar(party.cargo, 'silver', 'partyCargo', party.id || id, 'cargo', 10, name, party);
      const inventorySilver = inventoryAmount(party.inventory);
      out.push({ ownerKind: 'partyInventory', ownerId: String(party.id || id),
        epoch: party.monetaryEpochs.inventory, priority: 10, branch: name,
        amount: inventorySilver, raw: includeRaw || inventorySilver === null ? copy(party.inventory) : undefined, owner: party,
        set: value => setInventoryAmount(party, value),
        setEpoch: value => { party.monetaryEpochs.inventory = value; } });
      for (const row of party.actorSnapshots || []) actor(row, 5, name);
    }
    for (const zone of value.worldZones || []) for (const row of zone?.details?.actors || [])
      actor(row, archived ? 3 : zone.status === 'active' ? 10 : 2, name);
  }
  branch(state, 'world', false);
  branch(state.retiredWorldSites, 'retiredWorld', true);
  if (includeHoldings) for (const [epoch, holding] of Object.entries(lifecycle(state).holdings)) {
    out.push({ ...holding, epoch, amount: safeAmount(holding.silver), priority: 15, branch: 'holding', owner: holding,
      set: value => { holding.silver = value; } });
  }
  return out;
}

function adoptOwnerEpochs(state) {
  const value = lifecycle(state);
  const aliases = new Map();
  const rows = descriptors(state, { includeRaw: false });
  for (const epoch of [...rows.map(row => row.epoch), ...Object.keys(value.holdings), ...Object.keys(value.disposed)]) {
    if (typeof epoch !== 'string' || !epoch.startsWith(`${value.namespace}:`)) continue;
    const suffix = epoch.slice(value.namespace.length + 1);
    if (!/^\d+$/.test(suffix) || !Number.isSafeInteger(Number(suffix))) throw new Error('Invalid saved monetary epoch');
    value.nextEpoch = Math.max(value.nextEpoch, Number(suffix));
  }
  // Explicit identities win before missing legacy aliases are adopted.
  for (const row of rows) if (validEpoch(row.epoch)) {
    const key = JSON.stringify([row.branch, row.ownerKind, row.ownerId]);
    const old = aliases.get(key);
    if (old && old !== row.epoch) aliases.set(key, null);
    else if (!aliases.has(key)) aliases.set(key, row.epoch);
  }
  for (const row of rows) {
    if (!validEpoch(row.epoch)) {
      const key = JSON.stringify([row.branch, row.ownerKind, row.ownerId]);
      let epoch = aliases.get(key);
      if (!epoch) {
        epoch = allocateEpoch(state);
        if (!aliases.has(key)) aliases.set(key, epoch);
        else diagnostic(state, 'ambiguous_legacy_wallet_epoch', { ownerKind: row.ownerKind, ownerId: row.ownerId });
      }
      row.setEpoch(epoch); row.epoch = epoch;
    }
    if (row.amount === null) {
      const value = lifecycle(state);
      if (!value.quarantine.some(entry => entry.epoch === row.epoch))
        value.quarantine.push({ epoch: row.epoch, ownerKind: row.ownerKind, ownerId: row.ownerId,
          code: 'invalid_wallet_amount', raw: copy(row.raw) });
      diagnostic(state, 'invalid_wallet_amount', { ownerKind: row.ownerKind, ownerId: row.ownerId });
      // Remove the invalid cash from executable balances, preserving its exact
      // raw representation in quarantine without claiming that its amount is0.
      row.set(0);
    }
  }
  return state.monetaryLifecycle;
}

function snapshotOwners(state) {
  adoptOwnerEpochs(state);
  const oldMetrics = state.monetaryMetrics;
  const branches = [state, state.retiredWorldSites].filter(record).map(branch => {
    const sites = { ...(branch.sites || {}) }, parties = { ...(branch.parties || {}) }, zones = [...(branch.worldZones || [])];
    const owners = [...Object.values(sites).filter(record).map(owner => [owner, { ...owner,
      stockpile: { ...(owner.stockpile || {}) }, retailMarkets: { ...(owner.retailMarkets || {}) } }]),
    ...Object.values(parties).filter(record).map(owner => [owner, { ...owner,
      cargo: { ...(owner.cargo || {}) }, inventory: copy(owner.inventory || []), actorSnapshots: [...(owner.actorSnapshots || [])] }]),
    ...zones.filter(record).map(owner => [owner, { ...owner, details: { ...(owner.details || {}),
      actors: [...(owner.details?.actors || [])] } }])];
    return { branch, sites, parties, zones, owners };
  });
  const chosen = new Map();
  const sourceDescriptors = descriptors(state, { includeRaw: false });
  for (const row of sourceDescriptors) {
    const previous = chosen.get(row.epoch);
    if (!previous || row.priority > previous.priority) chosen.set(row.epoch, row);
    else if (row.priority === previous.priority && row.amount !== previous.amount)
      diagnostic(state, 'wallet_alias_balance_conflict', { ownerKind: row.ownerKind, ownerId: row.ownerId });
  }
  const result = [...chosen.values()].map(row => ({ epoch: row.epoch, ownerKind: row.ownerKind,
    ownerId: row.ownerId, silver: row.amount, priority: row.priority,
    inventoryVersion: row.owner.inventoryVersion || 0 }));
  // This rollback material stays in memory, never in runtime JSON. Copies are
  // limited to owning graph records/cash rather than the whole simulation.
  Object.defineProperty(result, 'restore', { value: () => {
    for (const { branch, sites, parties, zones, owners } of branches) {
      for (const [owner, saved] of owners) Object.assign(owner, saved);
      branch.sites = sites; branch.parties = parties; branch.worldZones = zones;
    }
    for (const row of sourceDescriptors) if (row.amount !== null) row.set(row.amount);
    state.monetaryMetrics = oldMetrics;
  } });
  return result;
}

function addCounter(state, field, amount) {
  const metrics = state.monetaryMetrics ||= { issued: 0, burned: 0, transferred: 0 };
  const previous = safeAmount(metrics[field] ?? 0);
  if (previous === null || !Number.isSafeInteger(previous + amount)) throw new RangeError('World monetary counter overflow');
  return { ...metrics, [field]: previous + amount };
}

function liveActors(input) {
  if (input == null) return [];
  if (!Array.isArray(input)) throw new TypeError('getLiveMonetaryActors must return an array synchronously');
  return input;
}

function retireMissingOwners(state, before, { policy = 'burn', reason = 'runtime_disposal', live = [] } = {}) {
  if (!['burn', 'freeze'].includes(policy)) throw new TypeError('Invalid wallet retirement policy');
  adoptOwnerEpochs(state);
  const value = lifecycle(state), remaining = descriptors(state, { includeRaw: false });
  const byEpoch = new Map();
  for (const row of remaining) {
    const old = byEpoch.get(row.epoch);
    if (!old || row.priority > old.priority) byEpoch.set(row.epoch, row);
  }
  let changed = false;
  const plans = [], updates = [], totals = { burned: 0, transferred: 0 };
  const total = (field, amount) => {
    if (!Number.isSafeInteger(totals[field] + amount)) throw new RangeError('World monetary retirement overflow');
    totals[field] += amount;
  };
  for (const old of before) {
    const survivor = byEpoch.get(old.epoch);
    if (survivor) {
      // Closing an active scene returns its final purse to the lower-priority
      // saved party alias, rather than restoring an older party balance.
      if (old.priority > survivor.priority && old.silver !== survivor.amount) {
        for (const row of remaining) if (row.epoch === old.epoch) updates.push(() => row.set(old.silver));
        changed = true;
      }
      continue;
    }
    if (value.disposed[old.epoch] || value.holdings[old.epoch]) continue;
    const matching = liveActors(live).filter(actor => String(actor.actorId || actor.id || '') === old.ownerId);
    const exact = matching.find(actor => actor.monetaryWalletEpoch === old.epoch || actor.walletEpoch === old.epoch);
    const unknown = matching.some(actor => !validEpoch(actor.monetaryWalletEpoch || actor.walletEpoch));
    const holding = { ownerKind: old.ownerKind, ownerId: old.ownerId, silver: old.silver,
      policy, reason, atHour: Number(state.worldHour || 0), inventoryVersion: old.inventoryVersion || 0 };
    if (old.ownerKind === 'actor' && (exact || unknown)) {
      if (unknown) diagnostic(state, 'live_wallet_epoch_unknown', { actorId: old.ownerId });
      if (exact) {
        const amount = inventoryAmount(exact.inventory);
        if (amount === null) diagnostic(state, 'invalid_live_wallet_amount', { actorId: old.ownerId });
        // Pending reward conversion must still validate against the previous
        // canonical amount. Its live zero is not yet a proven removal.
        else if (!exact.monetaryBurnProof) holding.silver = amount;
      }
      plans.push(() => { value.holdings[old.epoch] = { ...holding, status: 'awaitingLiveRelease' }; });
    } else if (policy === 'freeze') {
      total('transferred', holding.silver);
      plans.push(() => { value.holdings[old.epoch] = { ...holding, status: 'frozen' }; });
    } else {
      total('burned', holding.silver);
      plans.push(() => { value.disposed[old.epoch] = holding; });
    }
    changed = true;
  }
  const metrics = { ...state.monetaryMetrics };
  for (const field of ['burned', 'transferred']) metrics[field] = addCounter(state, field, totals[field])[field];
  for (const apply of [...updates, ...plans]) apply();
  state.monetaryMetrics = metrics;
  return changed;
}

function settleRetiringOwners(state, snapshots = []) {
  const value = lifecycle(state), live = liveActors(snapshots);
  const survivors = descriptors(state, { includeRaw: false });
  const plans = [], totals = { burned: 0, transferred: 0 };
  let changed = false;
  for (const [epoch, holding] of Object.entries(value.holdings)) {
    if (holding.status !== 'awaitingLiveRelease') continue;
    const survivor = survivors.find(row => row.epoch === epoch);
    if (survivor) {
      if (survivor.amount === holding.silver) { plans.push(() => { delete value.holdings[epoch]; }); changed = true; }
      else diagnostic(state, 'retiring_wallet_alias_conflict', { ownerKind: holding.ownerKind, ownerId: holding.ownerId });
      continue;
    }
    if (live.some(actor => String(actor.actorId || actor.id || '') === holding.ownerId
      && (!validEpoch(actor.monetaryWalletEpoch || actor.walletEpoch)
        || (actor.monetaryWalletEpoch || actor.walletEpoch) === epoch))) continue;
    const amount = safeAmount(holding.silver);
    if (amount === null) throw new Error('Invalid retained world wallet');
    const field = holding.policy === 'freeze' ? 'transferred' : 'burned';
    if (!Number.isSafeInteger(totals[field] + amount)) throw new RangeError('World retirement counter overflow');
    totals[field] += amount;
    plans.push(() => {
      if (holding.policy === 'freeze') holding.status = 'frozen';
      else { value.disposed[epoch] = { ...holding }; delete value.holdings[epoch]; }
    });
    changed = true;
  }
  const metrics = { ...state.monetaryMetrics };
  for (const field of ['burned', 'transferred']) metrics[field] = addCounter(state, field, totals[field])[field];
  for (const apply of plans) apply();
  state.monetaryMetrics = metrics;
  return changed;
}

module.exports = { lifecycle, allocateEpoch, adoptOwnerEpochs, descriptors, snapshotOwners,
  retireMissingOwners, settleRetiringOwners, inventoryAmount, validEpoch, diagnostic };
