'use strict';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const income = require('../src/server/reward-income-attribution');
const shard = key => crypto.createHash('sha256').update(JSON.stringify(key)).digest('hex').slice(0, 2);
const now = 1780000000000;
assert.equal(shard('__proto__'), shard('owner_30'), 'Fixture must exercise an actual shared native shard');
for (const owners of [['owner_30', '__proto__'], ['__proto__', 'owner_30']]) {
  let state;
  for (const [index, cashOwnerKey] of owners.entries()) state = income.accountBoundary(state,
    { cashOwnerKey, head: 0, balance: 100 + index, at: now });
  assert.equal(state.accountCount, 2);
  const bucket = state.accounts[shard('__proto__')];
  for (const key of owners) assert.equal(Object.hasOwn(bucket, key), true);
  assert.notEqual(bucket.__proto__, bucket.owner_30);
  const normalized = income.normalizeState(state);
  assert.deepEqual(normalized, state);
  const restored = income.normalizeState(JSON.parse(JSON.stringify(state)));
  assert.deepEqual(restored, state, 'Native account identity/count changed after JSON restart');
  for (const cashOwnerKey of owners) state = income.accountBoundary(state,
    { cashOwnerKey, head: 1, balance: 77, at: now + 1 });
  assert.equal(state.accountCount, 2, 'Existing dictionary-like owner was registered twice');
  for (const key of owners) assert.deepEqual(state.accounts[shard(key)][key], { head: 1, balance: 77, at: now + 1 });
  assert.deepEqual(income.normalizeState(JSON.parse(JSON.stringify(state))), state);
}
console.log('Income owner identity OK: two real same-shard account IDs, both insertion orders, own rows/counts, actual accountBoundary, normalization and JSON restart.');
