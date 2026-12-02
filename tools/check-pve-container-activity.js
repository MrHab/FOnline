#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const { createHash } = require('node:crypto');
const activity = require('../src/server/pve-container-activity');
const sourceId = 'lab-ember:shared';
const locationId = 'lab-ember';
const requiredIds = ['guard-5', 'guard-1', 'guard-2', 'guard-3', 'guard-4'];
const options = { sourceId, locationId, requiredIds, now: 0 };
const clone = value => JSON.parse(JSON.stringify(value));
const saved = value => activity.normalizeState(clone(value));

const empty = activity.normalizeState(null);
const initial = activity.stageEnsure(empty, options);
assert.equal(initial.changed, true);
assert.equal(initial.newCycle, true);
assert.equal(initial.activity.cycle, 1);
assert.equal(initial.activity.createdAt, 0, 'time zero is a valid start');
assert.equal(initial.activity.completedAt, null);
assert.equal(initial.activity.resetAt, null);
assert.equal(initial.activity.eventId, createHash('sha256')
  .update(JSON.stringify([sourceId, 1])).digest('hex'));
assert.deepEqual(initial.activity.requiredIds, [...requiredIds].sort());
assert.deepEqual(empty, { version: 1, activities: {} }, 'creation does not mutate the original');
assert.equal(activity.canClaim(initial.activity), false, 'creation is not completion');

for (const invalid of [[], null, [''], [null, {}, 42], ['guard-1', {}]]) {
  const attempt = activity.stageEnsure(empty, { ...options, requiredIds: invalid });
  assert.equal(attempt.changed, false);
  assert.equal(attempt.activity, null, 'an empty required set cannot grant clearance');
}
for (const now of [NaN, Infinity, -1, '0', null, undefined]) {
  assert.equal(activity.stageEnsure(empty, { ...options, now }).changed, false);
  assert.equal(activity.stageDefeat(initial.state,
    { sourceId, npcId: requiredIds[0], now }).changed, false);
}
for (const resetMs of [0, -1, NaN, Infinity, '300000'])
  assert.equal(activity.stageEnsure(empty, { ...options, resetMs }).changed, false);

const withOther = activity.stageEnsure(initial.state,
  { sourceId: 'lab-frost:private:player-2', locationId: 'lab-frost',
    requiredIds: ['private-guard'], now: 0 });
const other = withOther.activity;
const original = clone(withOther.state);
const first = activity.stageDefeat(withOther.state,
  { sourceId, npcId: 'guard-1', now: 1, participantIds: ['player-1', 'player-1'] });
assert.equal(first.changed, true);
assert.equal(first.completed, false);
assert.deepEqual(first.activity.defeatedIds, ['guard-1']);
assert.deepEqual(first.activity.participantIds, ['player-1']);
assert.equal(first.state.activities[other.sourceId], other,
  'only the changed activity is copied');
assert.deepEqual(withOther.state, original, 'progress leaves the original untouched');
const resumed = saved(first.state);
assert.deepEqual(resumed, first.state, 'partial kills survive a save and restart');
const rejoin = activity.stageEnsure(resumed, { ...options, requiredIds: ['replacement'], now: 999999 });
assert.equal(rejoin.state, resumed, 'unfinished work does not reset after any deadline');
assert.deepEqual(rejoin.activity.requiredIds, [...requiredIds].sort(), 'required NPCs remain frozen');
assert.equal(rejoin.activity.eventId, initial.activity.eventId);

for (const npcId of ['guard-1', 'unknown', '', null]) {
  const attempt = activity.stageDefeat(resumed,
    { sourceId, npcId, now: 999999, participantIds: ['intruder'] });
  assert.equal(attempt.state, resumed, 'duplicate or unknown deaths are no-ops');
  assert.equal(attempt.completed, false);
  assert.deepEqual(attempt.activity.participantIds, ['player-1']);
}
assert.equal(activity.stageDefeat(resumed,
  { sourceId, npcId: 'guard-2', now: 0 }).changed, false, 'a backward clock cannot progress');

let state = resumed;
for (let i = 2; i <= 5; i += 1) {
  const before = clone(state);
  const defeated = activity.stageDefeat(state,
    { sourceId, npcId: `guard-${i}`, now: i, participantIds: [`player-${i}`] });
  assert.equal(defeated.changed, true);
  assert.equal(defeated.completed, i === 5, 'all five authored NPCs are required');
  assert.equal(activity.canClaim(defeated.activity), i === 5);
  assert.deepEqual(state, before, 'each kill uses copy-on-write');
  state = saved(defeated.state);
}
const completed = activity.getActivity(state, sourceId);
assert.equal(completed.completedAt, 5);
assert.equal(completed.resetAt, 300005);
assert.equal(completed.resetMs, 300000);
assert.equal(completed.participantIds.length, 5);
assert.equal(activity.stageDefeat(state,
  { sourceId, npcId: 'guard-5', now: 20 }).state, state, 'completion cannot be counted twice');
assert.equal(activity.stageEnsure(state, { ...options, now: 300004 }).state, state);
assert.equal(activity.stageEnsure(state, { ...options, now: 5, resetMs: 1 }).state, state,
  'a data reload cannot shorten the frozen cooldown');

for (const invalid of [
  { now: NaN }, { now: Infinity }, { now: -1 }, { requiredIds: [] },
  { locationId: '' }, { locationId: 'different-lab' }, { resetMs: 0 },
  { requiredIds: ['new-guard', null] }
]) {
  const attempt = activity.stageEnsure(state, { ...options, now: 400000, ...invalid });
  assert.equal(attempt.state, state, 'invalid data or time cannot erase a completed receipt');
  assert.equal(activity.canClaim(attempt.activity), true);
}

const next = activity.stageEnsure(state,
  { ...options, now: 300005, requiredIds: ['new-guard'], resetMs: 60000 });
assert.equal(next.changed, true);
assert.equal(next.newCycle, true);
assert.equal(next.activity.cycle, 2);
assert.notEqual(next.activity.eventId, completed.eventId);
assert.deepEqual(next.activity.requiredIds, ['new-guard'], 'new author data applies next cycle');
assert.deepEqual(next.activity.defeatedIds, []);
assert.deepEqual(next.activity.participantIds, []);
assert.equal(next.activity.completedAt, null);
assert.equal(next.activity.resetMs, 60000);
assert.equal(activity.canClaim(next.activity), false);
assert.equal(activity.getActivity(state, sourceId), completed, 'reset leaves the previous receipt intact');
const completedNext = activity.stageDefeat(next.state,
  { sourceId, npcId: 'new-guard', now: 300005 });
assert.equal(completedNext.activity.resetAt, 360005);
assert.equal(activity.canClaim(completedNext.activity), true);

const zero = activity.stageEnsure(empty,
  { sourceId: 'zero', locationId, requiredIds: ['guard'], now: 0 });
const zeroCompleted = activity.stageDefeat(zero.state, { sourceId: 'zero', npcId: 'guard', now: 0 });
assert.equal(zeroCompleted.activity.completedAt, 0);
assert.equal(activity.canClaim(zeroCompleted.activity), true, 'completion at time zero is claimable');
assert.equal(activity.canClaim(saved(zeroCompleted.state).activities.zero), true);

for (const damage of [
  { eventId: 'unexpected' }, { cycle: 0 }, { completedAt: 'bad-time' },
  { requiredIds: [] }, { requiredIds: ['guard-1', null] },
  { defeatedIds: ['guard-1'] }, { createdAt: NaN },
  { resetMs: 0 }, { resetAt: NaN }, { resetAt: 4 }, { updatedAt: NaN }
]) {
  const raw = clone(state);
  Object.assign(raw.activities[sourceId], damage);
  const repaired = activity.normalizeState(raw);
  const damaged = activity.getActivity(repaired, sourceId);
  assert.equal(damaged.invalid, true, 'damaged records fail closed');
  assert.equal(activity.canClaim(damaged), false);
  assert.equal(activity.stageEnsure(repaired, { ...options, now: 400000 }).state, repaired,
    'a corrupt receipt cannot become a new reward cycle');
}
const untrustedDeaths = clone(initial.state);
untrustedDeaths.activities[sourceId].defeatedIds = ['unknown', 'guard-1', 'guard-1'];
assert.deepEqual(saved(untrustedDeaths).activities[sourceId].defeatedIds, ['guard-1']);
assert.equal(activity.getActivity(empty, 'constructor'), null);
const special = activity.stageEnsure(empty,
  { sourceId: '__proto__', locationId, requiredIds: ['guard'], now: 0 });
assert.equal(activity.getActivity(special.state, '__proto__'), special.activity,
  'source IDs remain exact and do not alter the object prototype');
assert.equal(Object.getPrototypeOf(special.state.activities), Object.prototype);
assert.notEqual(special.activity.eventId, zero.activity.eventId, 'private/shared source scopes have separate receipts');
console.log('PvE container activity checks passed: durable five-guard clearance, restart, frozen cycles, no-op deaths, COW and fail-closed receipts.');
