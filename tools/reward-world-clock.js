'use strict';

// A chronological exercised-cohort driver. Sixty-second background saves are
// an explicit scenario approximation of native conditional world persistence,
// not the production audit's ten-second throttle or a global custody proof.
const VERSION = 2, MINUTE = 60000;
const clone = value => structuredClone(value);
function whole(value, name) {
  if (!Number.isSafeInteger(value) || value < 0) throw new TypeError(`Invalid world clock ${name}`);
  return value;
}
function add(a, b) { return whole(whole(a, 'counter') + whole(b, 'counter'), 'sum'); }
function modes(world) {
  const clock = world.options?.clockMode || 'event-only', reference = world.options?.referenceMode || 'authored';
  if (!['event-only', 'native'].includes(clock) || !['authored', 'native'].includes(reference)) throw new Error('Unsupported world clock/reference mode');
  if ((clock === 'native' || reference === 'native') && world.options.sourceMode !== 'authored')
    throw new Error('Native world clock requires the chronological authored scheduler');
  if (clock === 'native' && world.options.budgetMode !== 'native')
    throw new Error('Native world clock requires the native exercised-cohort budget ledger');
  return { clock, reference, enabled: clock === 'native' || reference === 'native' };
}
function tradesOf(world, itemId) {
  const accounts = new Map([...world.agents.values()].map(actor => [actor.id, actor.accountId || actor.id]));
  const account = id => typeof id === 'string' && id.startsWith('system_') ? id : accounts.get(id) || '';
  // Native retained receipts already bound successful fills. Hourly averages,
  // asking prices and truncated observer events are not reference evidence.
  return (world.auction.referenceTrades?.[itemId] || []).map(row => ({ ...row,
    buyer: account(row.buyer), seller: account(row.seller) }));
}
function coverage(world) {
  const mode = modes(world);
  return { version: VERSION, scope: 'exercised-cohorts', fullServerCoverage: false,
    clockMode: mode.clock, referenceMode: mode.reference,
    backgroundPersistenceMs: mode.clock === 'native' ? MINUTE : null,
    nativeBlackMarketTickMs: mode.clock === 'native' ? MINUTE : null,
    nativeAuctionTickMs: mode.clock === 'native' ? MINUTE : null,
    nativeReferenceTickMs: mode.reference === 'native' ? MINUTE : null,
    auditThrottleMs: 10000, auditThrottleIsIndependentTimer: false,
    assumptions: ['A planned background save every 60s approximates conditional native running-world persistence; full-world writes are not simulated.',
      'Monetary observations use current accepted heads at that clock, including zero changes; no interval is backfilled.',
      'At equal clocks the background job precedes player jobs; live asynchronous ordering is not claimed.',
      'Only native monetary audit/sample runs in the background. Control recommendations remain reward-admission-only.',
      'Authored prices remain valuation/fee/gear-budget anchors. Native reference is a guarded completed-trade median, not a clearing-price proof.'],
    missing: ['full server background write cadence and ambient world economy', 'geography/carry and market venue access',
      'seller price discovery; fixed model asking strategy remains declared', 'multi-account collusion identification'] };
}
function createClockAdapter({ market, budget, priceOf, auction, auctionRules } = {}) {
  if (![market?.stageTransaction, market?.commitTransaction, market?.tick, market?.referencePrice, budget?.audit, priceOf]
    .every(fn => typeof fn === 'function')) throw new TypeError('World clock needs native market and budget functions');
  function initialize(world) {
    const mode = modes(world); if (!mode.enabled) return world;
    if (mode.clock === 'native' && (typeof auction?.expireOrders !== 'function' || !auctionRules))
      throw new TypeError('Native world clock needs the native auction expiry adapter and rules');
    if (world.clock !== undefined) throw new Error('World clock is already initialized');
    const now = whole(world.now, 'opening time');
    world.clock = { version: VERSION, initializedAt: now, lastJobAt: now,
      nextMarketAt: mode.clock === 'native' ? add(now, MINUTE) : null,
      nextReferenceAt: mode.reference === 'native' ? add(now, MINUTE) : null,
      nextPersistenceAt: mode.clock === 'native' ? add(now, MINUTE) : null,
      marketTicks: 0, marketChanged: 0, referenceTicks: 0, monetarySamples: 0, auctionTicks: 0, auctionExpiredOrders: 0 };
    world.coverage = { ...world.coverage, economicClock: coverage(world) }; return world;
  }
  function nextAt(world) {
    if (!modes(world).enabled) return null;
    if (!world.clock || world.clock.version !== VERSION) throw new Error('World clock is not initialized');
    return Math.min(...['nextMarketAt', 'nextReferenceAt', 'nextPersistenceAt']
      .map(key => world.clock[key]).filter(value => value !== null));
  }
  function restore(world) {
    const mode = modes(world);
    if (!mode.enabled) { if (world.clock !== undefined) throw new Error('Saved world clock differs from disabled modes'); return world; }
    const state = world.clock, now = whole(world.now, 'restoration time');
    if (!state || state.version !== VERSION) throw new Error('Unsupported world clock snapshot');
    for (const key of ['initializedAt', 'lastJobAt', 'marketTicks', 'marketChanged', 'referenceTicks', 'monetarySamples', 'auctionTicks', 'auctionExpiredOrders']) whole(state[key], key);
    if (state.initializedAt > state.lastJobAt || state.lastJobAt > now || state.marketChanged > state.marketTicks)
      throw new Error('Invalid accepted world clock head');
    const elapsed = state.lastJobAt - state.initializedAt;
    if (elapsed % MINUTE) throw new Error('Accepted world clock head is outside its cadence');
    const acceptedTicks = elapsed / MINUTE, next = add(state.lastJobAt, MINUTE);
    for (const [key, enabled] of [['marketTicks', mode.clock === 'native'], ['monetarySamples', mode.clock === 'native'],
      ['referenceTicks', mode.reference === 'native'], ['auctionTicks', mode.clock === 'native']])
      if (state[key] !== (enabled ? acceptedTicks : 0)) throw new Error('World clock counter does not match its accepted head');
    if (mode.clock !== 'native' && state.auctionExpiredOrders !== 0)
      throw new Error('Disabled auction clock cannot have accepted expirations');
    if (mode.clock === 'native' && (typeof auction?.expireOrders !== 'function' || !auctionRules))
      throw new TypeError('Native world clock needs the native auction expiry adapter and rules');
    for (const [key, enabled] of [['nextMarketAt', mode.clock === 'native'], ['nextPersistenceAt', mode.clock === 'native'],
      ['nextReferenceAt', mode.reference === 'native']]) {
      if (!enabled) { if (state[key] !== null) throw new Error('Saved clock operation differs from modes'); continue; }
      whole(state[key], key);
      if (state[key] !== next || state[key] < now)
        throw new Error('Missed world clock interval; restoration cannot backfill it');
    }
    return world; // Functions are rebound by this factory; no sampling/admission.
  }
  function runDue(world) {
    const at = nextAt(world); if (at === null) return { ok: true, disabled: true };
    if (at !== world.now) throw new Error('World clock must run at its exact chronological deadline');
    const previous = { book: world.book, budget: world.budget, clock: world.clock, auction: world.auction };
    const stagedAuction = modes(world).clock === 'native' ? clone(world.auction) : world.auction;
    const staged = market.stageTransaction(world.book, [...new Set([...Object.keys(world.book.stock), ...Object.keys(world.book.orders)])]);
    staged.metrics.hours = { ...staged.metrics.hours };
    if (world.book._referenceTargets) Object.defineProperty(staged, '_referenceTargets',
      { configurable: true, value: new Map(world.book._referenceTargets) });
    const state = clone(world.clock); world.book = staged; world.auction = stagedAuction;
    let changed = false, sampled = false, reference = false;
    try {
      if (state.nextMarketAt === at) {
        const expired = auction.expireOrders(world.auction, auctionRules, at);
        state.auctionTicks = add(state.auctionTicks, 1);
        state.auctionExpiredOrders = add(state.auctionExpiredOrders, whole(expired.length, 'expired order count'));
      }
      if (state.nextReferenceAt === at) {
        for (const id of Object.keys(staged.orders)) market.referencePrice(staged, world.config, id, tradesOf(world, id), at);
        state.referenceTicks = add(state.referenceTicks, 1); state.nextReferenceAt = add(at, MINUTE); reference = true;
      }
      if (state.nextMarketAt === at) {
        changed = market.tick(staged, world.config, priceOf, at).changed === true;
        state.marketTicks = add(state.marketTicks, 1); if (changed) state.marketChanged = add(state.marketChanged, 1);
        state.nextMarketAt = add(at, MINUTE);
      }
      if (state.nextPersistenceAt === at) {
        budget.audit(world); state.monetarySamples = add(state.monetarySamples, 1);
        state.nextPersistenceAt = add(at, MINUTE); sampled = true;
      }
      market.commitTransaction(world.book); state.lastJobAt = at; world.clock = state;
      return { ok: true, at, marketChanged: changed, sampled, reference };
    } catch (error) { Object.assign(world, previous); throw error; }
  }
  return { initialize, restore, nextAt, runDue, tradesOf, coverage, validateModes: modes };
}
module.exports = { VERSION, MINUTE, createClockAdapter, tradesOf, coverage,
  sourceFiles: () => ['tools/reward-world-clock.js'] };
