'use strict';
const assert = require('node:assert/strict');
const { OwnerJsonCache, OwnerJsonVersions } = require('../src/server/owner-json-cache');
const { prepareJson } = require('../src/server/prepared-json');
const versions = new OwnerJsonVersions(), cache = new OwnerJsonCache();
const value = { characters: { u1: { c1: { state: { inventory: { cloth: 2 }, profile: { name: 'Створ 🛠' } } } }, u2: { c2: { state: { hp: 50 } } } } };
const options = { ownerCache: cache, ownerVersion: (key, _partition, _owner, row) => key === 'characters' ? versions.version(row) : undefined };
const text = () => Buffer.concat(prepareJson(value, 'saves', options).chunks).toString('utf8');
assert.equal(text(), JSON.stringify(value)); assert.equal(cache.metrics().entries, 0, 'Startup populated a cache without revisions');
versions.enable();
assert.equal(text(), JSON.stringify(value));
const first = cache.metrics(); assert.equal(first.entries, 2);
assert.equal(text(), JSON.stringify(value)); assert.equal(cache.metrics().hits, 2);
for (const mutate of [
  () => value.characters.u1.c1.state.inventory.cloth++,
  () => value.characters.u1.c1.state.profile.name = 'Кромка',
  () => value.characters.u1.c3 = { state: { inventory: { ore: 1 } } },
  () => delete value.characters.u1.c3
]) {
  versions.touch(value.characters.u1); mutate();
  assert.equal(text(), JSON.stringify(value));
}
// Replacement/root identity, equal revision values in other partitions, and
// a rollback after a failed publication may never reuse another snapshot.
value.characters.u1 = { c1: { state: { inventory: { cloth: 99 } } } };
assert.equal(text(), JSON.stringify(value));
const previous = value.characters.u1.c1.state;
versions.touch(value.characters.u1); value.characters.u1.c1.state = { inventory: { cloth: 100 } };
text(); value.characters.u1.c1.state = previous; versions.invalidate();
assert.equal(text(), JSON.stringify(value));
value.characters = structuredClone(value.characters); assert.equal(text(), JSON.stringify(value));
const other = { characters: { u1: { c1: { state: { inventory: { cloth: 7 } } } } } };
assert.equal(Buffer.concat(prepareJson(other, 'saves', options).chunks).toString('utf8'), JSON.stringify(other));
// Unknown owners/custom serializers keep native context and live output.
let rendered = 0;
value.accounts = { dynamic: { toJSON(key) { return { key, rendered: ++rendered }; } } };
text(); text(); assert.equal(rendered, 2);
// The audit mode detects an intentionally missed revision and publishes fresh
// bytes instead of accepting stale output. Production rollout requires zero.
const audit = new OwnerJsonCache({ verify: true });
const token = {}, partition = {}, row = { value: 1 };
const encode = () => JSON.stringify({ row }).slice(1, -1);
audit.field(partition, 'row', row, token, encode); row.value = 2;
assert.equal(audit.field(partition, 'row', row, token, encode), encode());
assert.equal(audit.metrics().mismatches, 1);
assert.equal(audit.field(partition, 'row', row, token, encode), encode());
assert.equal(audit.metrics().mismatches, 1);
// Bounded LRU, large-row bypass, and errors before publication are explicit.
const bounded = new OwnerJsonCache({ maxEntries: 2, maxBytes: 32 });
for (const key of ['a', 'b', 'c']) bounded.field(partition, key, row, token, () => '"'+key+'":1');
assert.equal(bounded.metrics().entries, 2); assert.equal(bounded.metrics().evictions, 1);
bounded.field(partition, 'large', row, token, () => 'x'.repeat(33)); assert(bounded.metrics().bytes <= 32);
assert.throws(() => bounded.field(partition, 'bad', row, token, () => { throw new Error('encode'); }), /encode/);
assert.equal(bounded.metrics().entries, 2);
assert.throws(() => new OwnerJsonCache({ maxBytes: 0 }), /Positive/);
const cyclic = {}; cyclic.self = cyclic;
assert.throws(() => prepareJson({ characters: { u: cyclic } }, 'saves', options), /circular/i);
assert.throws(() => prepareJson({ characters: { u: { value: 1n } } }, 'saves', options), /BigInt/);
// Prepared outputs never expose the cache's reusable byte buffers. Combine
// Unicode fragments and ordinary JSON fields before/after the owner table.
const byteVersions = new OwnerJsonVersions(), byteCache = new OwnerJsonCache(); byteVersions.enable();
const large = { before: { name: 'Створ 🛠' }, characters: {}, after: { text: 'медпункт'.repeat(12000) } };
for (let i = 0; i < 700; i++) large.characters['u_'+i] = { c: { name: 'Кромка 🛠'.repeat(100), id: i } };
const byteOptions = { ownerCache: byteCache,
  ownerVersion: (key, _partition, _owner, row) => key === 'characters' ? byteVersions.version(row) : undefined };
const expected = Buffer.from(JSON.stringify(large));
const cold = prepareJson(large, 'saves', byteOptions), warm = prepareJson(large, 'saves', byteOptions);
assert.deepEqual(Buffer.concat(cold.chunks), expected); assert.deepEqual(Buffer.concat(warm.chunks), expected);
assert.equal(warm.bytes, expected.length);
assert(warm.chunks.length < 70, 'Reusable owner bytes produced a tiny file-write buffer per owner');
assert(byteCache.metrics().utf8Bytes > 0); assert(byteCache.metrics().utf8Bytes <= byteCache.metrics().bytes);
for (const chunk of warm.chunks) chunk.fill(0);
assert.deepEqual(Buffer.concat(prepareJson(large, 'saves', byteOptions).chunks), expected,
  'A returned journal/component chunk mutated future cached bytes');
assert.deepEqual(Buffer.concat(cold.chunks), expected, 'Later preparations mutated an earlier snapshot');
const pieces = [];
require('../src/server/prepared-json').writeAllChunks({ writevSync(_fd, chunks) {
  const bytes = Buffer.concat(chunks), count = Math.min(73001, bytes.length); pieces.push(bytes.subarray(0, count)); return count;
} }, 1, cold.chunks);
assert.deepEqual(Buffer.concat(pieces), expected);
const byteBounded = new OwnerJsonCache({ maxEntries: 2, maxBytes: 32 });
for (const key of ['a', 'b', 'c']) byteBounded.field(partition, key, row, token, () => '"'+key+'":1', true);
assert.equal(byteBounded.metrics().utf8Bytes, byteBounded.metrics().bytes);
const byteAudit = new OwnerJsonCache({ verify: true });
const mutable = { n: 1 }, encodeMutable = () => JSON.stringify({ mutable }).slice(1, -1);
byteAudit.field(partition, 'mutable', mutable, token, encodeMutable, true); mutable.n = 2;
assert.equal(byteAudit.field(partition, 'mutable', mutable, token, encodeMutable, true).toString('utf8'), encodeMutable());
assert.equal(byteAudit.metrics().mismatches, 1);
console.log('Owner JSON cache PASS: native Unicode bytes, startup bypass, exact revisions, nested updates, addition/deletion, identity/partition changes, rollback invalidation, unknown toJSON context, audit mismatch repair, bounded LRU and prepublication errors.');
