'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const crypto = require('node:crypto');
const os = require('node:os');
const path = require('node:path');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const market = require('../src/server/reward-market');
const groups = require('../src/server/activity-reward-groups');
const integrity = require('../src/server/world-party-integrity');
const config = market.normalizeConfig();
const book = market.normalizeState({}, config), ledger = {};
const input = { eventId: 'group_fixture', taskId: 'task', now: 1000, baseMarks: 100, baseXp: 100,
  tier: 3, mode: 'pvpFullDrop', participants: [
    { id: 'first', contribution: 2, marksMultiplier: 1.5, xpMultiplier: 1.5 },
    { id: 'second', contribution: 1, marksMultiplier: 1, xpMultiplier: 1 }] };
const group = groups.stageGroup(ledger, book, config, input).group;
assert.equal(book.metrics.funded, 144);
assert.equal(book.metrics.issued, 0, 'reserving an offline reward was recorded as currency issued');
assert.equal(book.metrics.pendingIssued, 768);
assert.equal(group.awards.first.marks, 576);
assert.equal(group.awards.first.xp, 540);
assert.equal(group.awards.second.marks, 192);
assert.equal(groups.commitAward(group, book, 'first', 1001), true);
assert.equal(book.metrics.issued, 576);
assert.equal(book.metrics.pendingIssued, 192);
assert.equal(groups.commitAward(group, book, 'first', 1002), false);
const after = market.normalizeState(JSON.parse(JSON.stringify(book)), config);
const restarted = JSON.parse(JSON.stringify(ledger));
after.receipts = {}; after.receiptOrder = [];
assert.equal(groups.stageGroup(restarted, after, config, input).replay, true);
assert.equal(groups.commitAward(restarted.group_fixture, after, 'second', 2000), true);
assert.equal(after.metrics.issued, 768);
assert.equal(after.metrics.pendingIssued, 0);
assert.equal(after.metrics.pendingPremium, 0);
assert.equal(after.metrics.funded, 144);
const crowd = Array.from({ length: 10000 }, (_, i) => ({ id: `hunter_${i}`, contribution: 1 }));
const largeBook = market.normalizeState({}, config);
const large = groups.stageGroup({}, largeBook, config, { ...input, eventId: 'crowd', tier: 1,
  mode: 'peaceful', participants: crowd }).group;
assert.equal(Object.values(large.awards).reduce((sum, award) => sum + award.marks, 0), 80);
assert.equal(Object.values(large.awards).reduce((sum, award) => sum + award.xp, 0), 100);

// Execute the actual server freeze/claim functions with persisted identities.
const source = fs.readFileSync('server.js', 'utf8');
const functionSource = name => {
  const start = source.indexOf(`function ${name}(`); assert.ok(start >= 0, name);
  return source.slice(start, source.indexOf('\n}', start) + 2);
};
const now = Date.now();
const players = new Map();
const saves = { blackMarket: market.normalizeState({}, config), characters: {
  account_a: { first: { state: {} } }, account_b: { second: { state: {} } }, account_c: { idle: { state: {} } } },
  accounts: { account_a: { premiumUntil: now + 60000 }, account_b: { premiumUntil: 0 } } };
const task = { id: 'world_fixture', status: 'completed', type: 'recon_expedition', completedAt: now,
  reward: { caps: 100, xp: 100 }, details: { locationId: 'arena',
    rewardCharacterIds: ['first', 'second', 'idle'], rewardContributions: { first: 2, second: 1, idle: 0 } } };
const state = { worldTasks: [task], sites: {} };
const context = vm.createContext({ console, crypto, Date, Number, String, Object, Array, Map, Set, Math, structuredClone,
  rewardMarket: market, activityRewardGroups: groups, savesDb: saves, players,
  WORLD_ECONOMY: { blackMarket: config, worldModel: { accountSin: true },
    accountSin: { premium: { npcMarksMultiplier: 1.5, xpMultiplier: 1.5 } } },
  SERVER_MARKET_CHARACTER_ACCOUNTS: new Map(), SERVER_BLACK_MARKET_NORMALIZED: new WeakSet(),
  LOCATIONS: { arena: { pvpMode: 'pvpFullDrop' } },
  serverWorldTaskSite: (_state, id) => _state.sites[id], serverLocationTier: () => 3,
  locationPvpMode: location => location.pvpMode || 'peaceful',
  worldTaskClaimEligible: integrity.worldTaskClaimEligible, worldTransferId: id => String(id || ''),
  serverBlackMarketStore: () => saves.blackMarket, serverMarkBlackMarketDirty: () => {},
  serverWorldTaskById: id => ({ id, state, task }),
  sanitizeServerWorldTaskIds: ids => [...ids], sanitizeServerWorldTaskClaimIds: ids => [...ids],
  serverWorldTaskReputationFaction: () => '', serverWorldTaskRequiredFaction: () => '',
  sanitizeServerWorldFactionReputation: value => value, revokeServerFactionContract: () => {},
  serverInventoryQty: (inventory, id) => inventory[id] || 0,
  serverItemStackLimit: () => 1000000000,
  serverInventoryAdd: (p, id, qty) => { p.inventory[id] = (p.inventory[id] || 0) + qty; p.marks = p.inventory.silver || 0; },
  marketCreditShelfSilver: () => { throw new Error('Unexpected fixture overflow'); },
  serverAuctionStore: () => ({}), ZONE_RUNTIME: { cityOf: () => true },
  serverGrantXp: (p, xp, options) => { assert.equal(options.premiumApplied, true); p.xp += xp; },
  sanitizeCarrySnapshot: () => {}, publicAuthoritativePlayerState: p => p,
  SERVER_PLAYABLE_WORLD_ACTIVITY_TYPES: new Set(['recon_expedition']),
  setServerWorldActivityResult: () => {}, WASTELAND_SIM: { publicState: () => ({}) } });
for (const name of ['serverPayMarketProceeds', 'serverActivityRewardParticipants', 'serverFreezeWorldTaskReward',
  'serverWorldTaskRewardGroup', 'performServerWorldTaskAction']) vm.runInContext(functionSource(name), context);
context.serverWorldTaskRewardGroup(task, state);
assert.equal(task.details.rewardEconomy.participants.length, 2);
saves.accounts.account_a.premiumUntil = 0;
saves.accounts.account_b.premiumUntil = now + 60000;
const makePlayer = (id, userId) => ({ characterId: id, userId, marks: 0, inventory: {}, xp: 0,
  worldTaskAccepted: [task.id], worldTaskRewardClaims: [], worldFactionReputation: {} });
const first = makePlayer('first', 'account_a');
const second = makePlayer('second', 'account_b');
const outsider = makePlayer('idle', 'account_c');
assert.equal(context.performServerWorldTaskAction(outsider, { action: 'claim', taskId: task.id }).ok, false);
assert.equal(context.performServerWorldTaskAction(first, { action: 'claim', taskId: task.id }).ok, true);
assert.equal(first.marks, 576); assert.equal(first.xp, 540);
assert.equal(context.performServerWorldTaskAction(second, { action: 'claim', taskId: task.id }).ok, true);
assert.equal(second.marks, 192); assert.equal(second.xp, 180);
first.worldTaskRewardClaims = [];
assert.equal(context.performServerWorldTaskAction(first, { action: 'claim', taskId: task.id }).ok, false);
assert.equal(first.marks, 576);
assert.equal(saves.blackMarket.metrics.funded, 144);
assert.equal(saves.blackMarket.metrics.issued, 768);

const tmp = fs.mkdtempSync(path.join(os.tmpdir(), 'roa-group-rewards-'));
try {
  const file = path.join(tmp, 'world.json');
  const sim = createWastelandSimulation({ stateFile: file, sharedRewardMarket: true });
  const simState = sim.state();
  simState.sites.reward_fixture = { id: 'reward_fixture', name: 'Fixture', type: 'pointOfInterest',
    locationId: 'arena', x: 20, y: 20, owner: 'neutral', danger: 1,
    security: 50, stockpile: { silver: 0 } };
  const next = { ...task, id: 'completed_by_simulation', status: 'active',
    reward: { caps: 100, xp: 100 }, siteId: 'reward_fixture', details: { locationId: 'arena' } };
  simState.worldTasks.push(next);
  saves.accounts.account_a.premiumUntil = Date.now() + 60000;
  saves.accounts.account_b.premiumUntil = 0;
  sim.setRewardSettlementHandler((row, world) => context.serverWorldTaskRewardGroup(row, world));
  const completed = sim.completeWorldActivityTask(next.id, { grade: 'completed', objectiveCurrent: 3,
    rewardCharacterIds: ['first', 'second', 'idle'], rewardContributions: { first: 2, second: 1, idle: 0 } });
  assert.equal(completed.ok, true, completed.error);
  assert.equal(next.reward.caps, 100, 'empty NPC treasury reduced the shared activity budget');
  assert.equal(simState.sites.reward_fixture.stockpile.silver, 0);
  assert.ok(next.completedAt > 0);
  assert.equal(next.details.rewardEconomy.participants.length, 2);
  assert.equal(next.details.rewardEconomy.participants[0].marksMultiplier, 1.5);
  const exposed = sim.publicWorldTasks([next.id])[0];
  assert.equal(exposed.details.rewardEconomy, undefined, 'public task exposed private premium/account snapshot');
  assert.equal(exposed.details.rewardContributions, undefined);
  const reloaded = createWastelandSimulation({ stateFile: file, sharedRewardMarket: true });
  const savedTask = [...reloaded.state().worldTasks, ...reloaded.state().worldTaskHistory].find(row => row.id === next.id);
  assert.ok(savedTask, 'completed reward task disappeared during normalization');
  assert.equal(savedTask.completedAt, next.completedAt);
  assert.deepEqual(savedTask.details.rewardEconomy, JSON.parse(JSON.stringify(next.details.rewardEconomy)));
  const frozen = saves.activityRewardGroups[next.details.rewardEconomy.eventId];
  const unpaid = makePlayer('first', 'account_a');
  unpaid.worldTaskAccepted = [next.id];
  context.serverWorldTaskById = id => ({ id, state: simState, task: next });
  const validLiability = saves.blackMarket.metrics.pendingIssued;
  saves.blackMarket.metrics.pendingIssued = 0;
  assert.throws(() => context.performServerWorldTaskAction(unpaid, { action: 'claim', taskId: next.id }), /monetary liability/);
  assert.equal(unpaid.marks, 0, 'failed monetary validation credited the player');
  assert.equal(unpaid.xp, 0);
  assert.equal(frozen.awards.first.paidAt, 0);
  saves.blackMarket.metrics.pendingIssued = validLiability;
  const old = { ...task, id: 'legacy_completed', completedAt: 0,
    details: { rewardCharacterIds: ['first'], locationId: 'arena' } };
  const oldSnapshot = context.serverFreezeWorldTaskReward(old, state);
  assert.equal(oldSnapshot.participants[0].marksMultiplier, 1, 'migration applied premium retroactively to an undated legacy event');
  const background = { ...task, id: 'background_completed', details: { locationId: 'arena' } };
  const beforeBackground = JSON.stringify(saves.blackMarket);
  const empty = context.serverWorldTaskRewardGroup(background, state);
  assert.deepEqual(Object.keys(empty.awards), []);
  assert.equal(JSON.stringify(saves.blackMarket), beforeBackground, 'background completion created procurement or a receipt');
} finally {
  const resolved = path.resolve(tmp);
  assert.ok(resolved.startsWith(path.resolve(os.tmpdir()) + path.sep)
    && path.basename(resolved).startsWith('roa-group-rewards-'), 'unsafe fixture cleanup path');
  fs.rmSync(resolved, { recursive: true, force: true });
}
console.log('World task reward market OK: one group budget, deferred currency accounting, frozen premium, zero-contribution exclusion and persistent once-only claims.');
