'use strict';
const assert = require('node:assert/strict');
const ephemeral = require('../src/server/ephemeral-money');
const ledger = require('../src/server/monetary-ledger');
const rooms = new Map([['one', { id: 'one', enemies: new Map([
  ['local', { id: 'local', marks: 7 }], ['retail', { id: 'retail', marks: 11, custody: 'persistent' }],
  ['unknown', { id: 'unknown', marks: 13, custody: 'unresolved' }], ['empty', { id: 'empty', marks: 0 }]]) }],
  ['two', { id: 'two', enemies: new Map([['local', { id: 'local', marks: 17 }]]) }]]);
const options = { custodyOf: (_room, actor) => actor.custody || 'ephemeral', marksOf: actor => actor.marks, now: 1234 };
const before = structuredClone(rooms);
const snapshot = ephemeral.snapshot(rooms, options);
assert.equal(snapshot.total, 24, 'A restored or unresolved mirror became an ephemeral wallet');
assert.deepEqual(snapshot.wallets, { '["one","local"]': 7, '["two","local"]': 17 });
assert.deepEqual(rooms, before);
const restored = ephemeral.normalize(JSON.parse(JSON.stringify(snapshot)));
assert.deepEqual(restored, snapshot);
const custody = total => ({ total, circulating: total, frozen: 0 });
let state = ledger.initialize(custody(100));
state = ledger.record(state, 'npc-wallet-restart', { burned: restored.total });
const cleared = ephemeral.normalize(null);
assert.equal(ledger.audit(state, custody(76)).lastAudit.gap, 0);
assert.equal(cleared.total, 0);
assert.equal(ledger.record(state, 'npc-wallet-restart', { burned: cleared.total }), state,
  'A second restart repeated the already-cleared wallet burn');
assert.throws(() => ephemeral.normalize({ ...snapshot, total: 1 }), /inconsistent/);
assert.throws(() => ephemeral.normalize({ ...snapshot, wallets: { 'invalid': 1 } }), /owner/);
assert.throws(() => ephemeral.snapshot(rooms, { ...options, marksOf: () => .5 }), /quantity/);
assert.throws(() => ephemeral.snapshot(rooms, { ...options, marksOf: () => Number.MAX_SAFE_INTEGER }), /range/);
assert.throws(() => ephemeral.snapshot(new Map([['one', rooms.get('one')], ['duplicate', rooms.get('one')]]), options), /Duplicate/);
console.log('Ephemeral money OK: exact room/actor ownership, persistent and unknown mirrors excluded, immutable durable snapshot, explicit once-only restart disposal, validation and overflow.');
