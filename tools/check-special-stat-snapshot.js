'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const { createSpecialStatSnapshot } = require('../src/server/special-stat-snapshot');
const { normalizeCharacterProgressionCatalog } = require('../src/server/kromka-character-progression');
const special = normalizeCharacterProgressionCatalog(require('../data/kromka/character-progression.json')).special;
const keys = special.stats.map(row => row.id);
const source = fs.readFileSync(require.resolve('../server'), 'utf8');
const start = source.indexOf('function sanitizeSpecial('), end = source.indexOf('\nfunction ', start + 1);
const context = vm.createContext({ SERVER_SPECIAL_KEYS: keys, SERVER_SPECIAL_MIN: special.min,
  SERVER_SPECIAL_MAX: special.max, SERVER_SPECIAL_TOTAL: special.budget,
  clamp: (value, min, max) => Math.max(min, Math.min(max, value)) });
vm.runInContext(source.slice(start, end), context);
const sanitize = context.sanitizeSpecial;
let calls = 0;
const snapshot = createSpecialStatSnapshot(keys, input => { calls++; return sanitize(input); });
const input = Object.fromEntries(keys.map(key => [key, 5]));
const first = snapshot(input);
for (let i = 0; i < 10000; i++) assert.strictEqual(snapshot(input), first);
assert.equal(calls, 1, 'Unchanged repeated stat queries normalized SPECIAL again');
assert(Object.isFrozen(first));
for (const value of [10, 1, '7', NaN, null, undefined, Infinity]) for (const key of keys) {
  input[key] = value;
  assert.deepEqual(JSON.parse(JSON.stringify(snapshot(input))), JSON.parse(JSON.stringify(sanitize(input))),
    'In-place edits must keep the original per-stat clamp and total budget policy');
}
const overBudget = Object.fromEntries(keys.map(key => [key, 10]));
assert.deepEqual(JSON.parse(JSON.stringify(snapshot(overBudget))), JSON.parse(JSON.stringify(sanitize(overBudget))));
snapshot(input); const before = calls;
snapshot({ ...input }); assert.equal(calls, before + 1, 'Replacement state must be normalized independently');
for (const value of [null, 0, 'invalid'])
  assert.deepEqual(JSON.parse(JSON.stringify(snapshot(value))), JSON.parse(JSON.stringify(sanitize(value))));
console.log('SPECIAL stat snapshot OK: production normalization/budget, 10,000 unchanged reads, in-place edits, replacement, non-finite and invalid values.');
