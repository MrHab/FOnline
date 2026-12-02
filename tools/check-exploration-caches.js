'use strict';

const assert = require('node:assert/strict');
const caches = require('../src/server/exploration-caches');

const now = 1791880000000;
const identity = { ownerId: 'account:one', locationId: 'zone_08_10', defId: 'hidden-cellar-171' };
const open = (state, overrides = {}) => caches.stageOpen(state, { ...identity,
  loot: [{ id: 'scrap', qty: 6 }, { id: 'shotgun', qty: 2 }],
  itemRecords: { shotgun: [
    { id: 'gun-first', baseId: 'shotgun', condition: 100, loaded: 3, weaponMods: { muzzle: 'suppressor' } },
    { id: 'gun-second', baseId: 'shotgun', condition: 96, loaded: 1, weaponMods: { sight: 'optic' } }
  ] }, itemConditions: { shotgun: [100, 96] }, now, ...overrides });
const take = (state, rows, overrides = {}) => caches.stageTake(state, { ...identity, rows, now: now + 1000, ...overrides });
const snapshot = value => JSON.stringify(value);
function freeze(value) {
  if (value && typeof value === 'object') {
    Object.freeze(value);
    for (const row of Object.values(value)) freeze(row);
  }
  return value;
}

const empty = freeze(caches.normalizeState());
const original = snapshot(empty);
const first = open(empty);
assert.equal(first.created, true);
assert.equal(first.entry.openedAt, now, 'current epoch was truncated');
assert.equal(first.entry.claimedAt, 0);
assert.equal(snapshot(empty), original, 'opening mutated the previous save');
assert.deepEqual(first.entry.loot, [{ id: 'scrap', qty: 6 }, { id: 'shotgun', qty: 2 }]);
assert.equal(caches.getEntry(first.state, 'account:other', identity.locationId, identity.defId), null);

const sameCache = open(first.state, { roomId: 'different-channel', socketId: 'new-socket', x: 99, z: 4,
  loot: [{ id: 'silver', qty: 99999 }], now: now + 2000 });
assert.equal(sameCache.created, false, 'channel or coordinates renewed the hidden cache');
assert.strictEqual(sameCache.state, first.state);
assert.strictEqual(sameCache.entry, first.entry);

const other = open(first.state, { ownerId: 'account:other', loot: [{ id: 'scrap', qty: 1 }] });
assert.equal(other.created, true);
assert.equal(other.entry.loot[0].qty, 1);
assert.equal(caches.getEntry(other.state, ...Object.values(identity)).loot[0].qty, 6,
  'another owner changed existing personal contents');
assert.equal(take(first.state, [{ id: 'scrap', qty: 1 }], { ownerId: 'account:other' }).error, 'not_found');

freeze(first.state);
const beforePartial = snapshot(first.state);
const partial = take(first.state, [{ id: 'shotgun', qty: 1 }, { id: 'scrap', qty: 2 }, { id: 'scrap', qty: 1 }]);
assert.equal(partial.ok, true);
assert.equal(partial.claimed, false);
assert.deepEqual(partial.taken, [{ id: 'shotgun', qty: 1 }, { id: 'scrap', qty: 3 }]);
assert.equal(partial.itemRecords.shotgun[0].id, 'gun-first');
assert.deepEqual(partial.itemRecords.shotgun[0].weaponMods, { muzzle: 'suppressor' });
assert.equal(partial.itemRecords.shotgun[0].loaded, 3);
assert.deepEqual(partial.itemConditions.shotgun, [100]);
assert.equal(partial.entry.itemRecords.shotgun[0].id, 'gun-second');
assert.deepEqual(partial.entry.itemConditions.shotgun, [96]);
assert.equal(snapshot(first.state), beforePartial, 'partial withdrawal mutated the original journal');
partial.itemRecords.shotgun[0].weaponMods.muzzle = 'changed-after-delivery';
assert.equal(first.entry.itemRecords.shotgun[0].weaponMods.muzzle, 'suppressor',
  'returned item instances share mutable storage with the old save');

const restartedPartial = caches.normalizeState(JSON.parse(snapshot(partial.state)));
const reopenPartial = open(restartedPartial, { loot: [{ id: 'scrap', qty: 10000 }], now: now + 4000 });
assert.equal(reopenPartial.created, false, 'restart redrew a partial cache');
assert.deepEqual(reopenPartial.entry.loot, [{ id: 'scrap', qty: 3 }, { id: 'shotgun', qty: 1 }]);
assert.equal(reopenPartial.entry.itemRecords.shotgun[0].id, 'gun-second');

for (const rows of [
  [{ id: 'scrap', qty: 4 }],
  [{ id: 'scrap', qty: 1 }, { id: 'shotgun', qty: 2 }],
  [{ id: 'missing', qty: 1 }],
  [{ id: 'scrap', qty: 2 }, { id: 'scrap', qty: 2 }]
]) {
  const before = snapshot(restartedPartial);
  const denied = take(restartedPartial, rows);
  assert.equal(denied.ok, false);
  assert.equal(denied.error, 'quantity_unavailable');
  assert.strictEqual(denied.state, restartedPartial);
  assert.deepEqual(denied.taken, []);
  assert.equal(snapshot(restartedPartial), before, 'failed all-or-nothing withdrawal consumed a valid row');
}
for (const rows of [[], null, [{ id: 'scrap', qty: Infinity }], [{ id: 'scrap', qty: NaN }],
  [{ id: 'scrap', qty: 1.5 }], [{ id: 'scrap', qty: -1 }],
  [{ id: 'scrap', qty: Number.MAX_SAFE_INTEGER }, { id: 'scrap', qty: 1 }]])
  assert.equal(take(restartedPartial, rows).error, 'invalid_rows');

const completed = take(restartedPartial, [{ id: 'scrap', qty: 3 }, { id: 'shotgun', qty: 1 }], { now: now + 5000 });
assert.equal(completed.ok, true);
assert.equal(completed.claimed, true);
assert.equal(completed.entry.claimedAt, now + 5000);
assert.deepEqual(completed.entry.loot, []);
assert.deepEqual(completed.entry.itemRecords, {});
assert.deepEqual(completed.entry.itemConditions, {});
assert.equal(completed.itemRecords.shotgun[0].id, 'gun-second');
assert.deepEqual(completed.itemConditions.shotgun, [96]);
const restartedComplete = caches.normalizeState(JSON.parse(snapshot(completed.state)));
assert.equal(take(restartedComplete, [{ id: 'scrap', qty: 1 }]).error, 'claimed');
const reopenedComplete = open(restartedComplete, { loot: [{ id: 'scrap', qty: 999 }], now: now + 6000 });
assert.equal(reopenedComplete.created, false, 'full withdrawal was reseeded on restart');
assert.strictEqual(reopenedComplete.state, restartedComplete);
assert.equal(reopenedComplete.entry.claimedAt, now + 5000);

let many = restartedComplete;
for (let i = 0; i < 256; i++)
  many = open(many, { defId: `another-cache-${i}`, loot: [] }).state;
assert.equal(open(many).created, false, 'a permanent claim was evicted like a bounded activity receipt');
assert.equal(Object.keys(many.entries).length, 257);

const secured = caches.stageSecurity(empty, { ...identity, now,
  patch: { locked: true, terminalLocked: true, lockCooldownUntil: now + 60000,
    terminalCooldownUntil: now + 90000, loot: [{ id: 'silver', qty: 10 }], ownerId: 'account:other' } });
assert.equal(secured.changed, true);
assert.equal(secured.entry.openedAt, 0);
assert.deepEqual(secured.entry.loot, []);
assert.deepEqual(secured.entry.security, { locked: true, terminalLocked: true,
  lockCooldownUntil: now + 60000, terminalCooldownUntil: now + 90000 });
assert.equal(take(secured.state, [{ id: 'scrap', qty: 1 }]).error, 'not_opened');
const unlocked = caches.stageSecurity(secured.state, { ...identity, now: now + 100000,
  patch: { locked: false, terminalLocked: false, terminalHacked: true, progressionLootApplied: true,
    lockCooldownUntil: 0, terminalCooldownUntil: 0 } });
const persistedSecurity = caches.normalizeState(JSON.parse(snapshot(unlocked.state)));
assert.equal(caches.getEntry(persistedSecurity, ...Object.values(identity)).openedAt, 0);
const openedAfterUnlock = open(persistedSecurity, { now: now + 101000 });
assert.equal(openedAfterUnlock.created, true, 'a security-only checkpoint prevented the actual first draw');
assert.equal(openedAfterUnlock.entry.security.terminalHacked, true);
assert.equal(openedAfterUnlock.entry.security.locked, false);
assert.equal(open(persistedSecurity, { now: now + 101000 }).entry.loot[0].qty, 6);
const cannotRelock = caches.stageSecurity(openedAfterUnlock.state, { ...identity, now: now + 102000,
  patch: { locked: true, terminalLocked: true, terminalHacked: false, progressionLootApplied: false } });
assert.equal(cannotRelock.changed, false);
assert.strictEqual(cannotRelock.state, openedAfterUnlock.state);
const closedSecurity = caches.stageSecurity(restartedComplete, { ...identity, now: now + 103000,
  patch: { openedAt: 0, claimedAt: 0, loot: [{ id: 'scrap', qty: 9 }], progressionLootApplied: true } });
assert.equal(open(closedSecurity.state).created, false, 'security patch reopened a claimed cache');

let namespaces = caches.normalizeState();
for (const [ownerId, locationId, defId] of [
  ['a:b', 'c', 'd'], ['a', 'b:c', 'd'], ['a', 'b', 'c:d'],
  ['x'.repeat(200) + 'a', 'c', 'd'], ['x'.repeat(200) + 'b', 'c', 'd'],
  ['Игрок', '№171', '__proto__'], ['__proto__', 'constructor', 'toString']
]) namespaces = open(namespaces, { ownerId, locationId, defId }).state;
assert.equal(Object.keys(namespaces.entries).length, 7, 'identity concatenation, truncation or prototype aliased distinct caches');
assert.ok(caches.getEntry(namespaces, '__proto__', 'constructor', 'toString'));
assert.equal(Object.getPrototypeOf(namespaces.entries), Object.prototype);

const entryKey = Object.keys(first.state.entries)[0];
const migration = caches.normalizeState({ version: 0, entries: {
  [entryKey]: { ...first.entry, loot: [{ id: 'scrap', qty: Infinity }, { id: 'shotgun', qty: 2 },
    { id: 'scrap', qty: 2.7 }, { id: 'scrap', qty: 3 }, { id: 'no', qty: -1 }],
  itemRecords: { shotgun: [...first.entry.itemRecords.shotgun, first.entry.itemRecords.shotgun[0]],
    missing: [{ id: 'not-owned' }] }, itemConditions: { shotgun: [96, NaN, Infinity, -1, 100, 500] },
  security: { locked: true, terminalCooldownUntil: Infinity, arbitrary: 'remove' } },
  forgedHash: first.entry,
  invalidIdentity: { ownerId: {}, locationId: identity.locationId, defId: identity.defId, claimedAt: Infinity }
} });
assert.equal(migration.version, 1);
assert.equal(Object.keys(migration.entries).length, 1);
assert.deepEqual(migration.entries[entryKey].loot, [{ id: 'shotgun', qty: 2 }, { id: 'scrap', qty: 5 }]);
assert.deepEqual(migration.entries[entryKey].itemConditions.shotgun, [96, 100]);
assert.equal(migration.entries[entryKey].itemRecords.shotgun.length, 2);
assert.equal(migration.entries[entryKey].itemRecords.missing, undefined);
assert.equal(migration.entries[entryKey].security.terminalCooldownUntil, 0);
assert.equal(migration.entries[entryKey].security.arbitrary, undefined);
const emptyPersisted = caches.normalizeState({ entries: { [entryKey]: { ...first.entry, loot: [], claimedAt: 0 } } });
assert.ok(emptyPersisted.entries[entryKey].claimedAt > 0, 'empty historical cache was reopened by normalization');
assert.equal(open(emptyPersisted).created, false);
const falselyFilledClaim = caches.normalizeState({ entries: { [entryKey]: { ...completed.entry,
  loot: [{ id: 'scrap', qty: 100 }], itemRecords: first.entry.itemRecords } } });
assert.deepEqual(falselyFilledClaim.entries[entryKey].loot, [], 'claimed tombstone retained injected loot');
assert.deepEqual(falselyFilledClaim.entries[entryKey].itemRecords, {});
const malformedClaim = caches.normalizeState({ entries: { [entryKey]: { ...first.entry, claimedAt: Infinity } } });
assert.equal(malformedClaim.entries[entryKey].claimedAt, 1, 'malformed claim date erased the permanent receipt');
assert.deepEqual(malformedClaim.entries[entryKey].loot, []);
assert.equal(open(malformedClaim).created, false);
const malformedOpening = caches.normalizeState({ entries: { [entryKey]: { ...first.entry, openedAt: Infinity } } });
assert.equal(malformedOpening.entries[entryKey].openedAt, 1);
assert.equal(open(malformedOpening).created, false, 'malformed opening date redrew warehouse contents');

assert.throws(() => open(empty, { ownerId: '' }), /complete trusted/);
assert.throws(() => open(empty, { loot: [{ id: 'scrap', qty: Infinity }] }), /finite quantities/);
assert.throws(() => open(empty, { now: Infinity }), /finite quantities/);
const source = { ...identity, now, loot: [{ id: 'shotgun', qty: 1 }],
  itemRecords: { shotgun: [{ id: 'detached', baseId: 'shotgun', weaponMods: { sight: 'optic' } }] } };
const detached = caches.stageOpen(empty, source);
source.itemRecords.shotgun[0].weaponMods.sight = 'edited-after-save';
source.loot[0].qty = 99;
assert.equal(detached.entry.itemRecords.shotgun[0].weaponMods.sight, 'optic');
assert.equal(detached.entry.loot[0].qty, 1);
const large = open(empty, { loot: [{ id: 'scrap', qty: 10000000 }], itemRecords: {}, itemConditions: {} });
assert.ok(snapshot(large.state).length < 1024, 'stack quantity expanded into per-unit metadata');

console.log('Exploration caches OK: permanent personal claims, full stable identities, partial restart, exact instances and conditions, immutable all-or-nothing withdrawals, security checkpoints, namespace isolation, migration and bounded stack storage.');
