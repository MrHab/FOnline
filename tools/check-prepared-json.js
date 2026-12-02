'use strict';
const assert = require('node:assert/strict');
const { prepareJson, writeAllChunks } = require('../src/server/prepared-json');
const text = (value, key = 'saves') => Buffer.concat(prepareJson(value, key).chunks).toString('utf8');
for (const value of [{}, { n: NaN, absent: undefined, arr: [undefined, Infinity, -0] },
  { characters: { a: undefined, b: { state: { name: 'Створ 🛠', quote: '\n"' } } }, accounts: {} },
  { toJSON(key) { return { context: key }; } }, new Number(1), new String('hello'),
  { sessions: { toJSON(key) { return { context: key }; } } },
  { characters: { a: { toJSON(key) { return { context: key }; } } } }]) {
  assert.equal(text(value), JSON.stringify({ saves: value }).slice(9, -1));
}
const large = { characters: {} };
for (let i = 0; i < 2000; i++) large.characters['owner_' + i] = { id: i, name: 'Кромка🛠'.repeat(100) };
const prepared = prepareJson(large, 'saves');
assert(prepared.chunks.length > 10);
assert.equal(Buffer.concat(prepared.chunks).toString('utf8'), JSON.stringify(large));
assert.equal(prepared.bytes, Buffer.byteLength(JSON.stringify(large)));
large.characters.owner_0.name = 'changed';
assert.notEqual(Buffer.concat(prepared.chunks).toString('utf8'), JSON.stringify(large));
const pieces = [];
writeAllChunks({ writevSync(_fd, chunks) {
  const bytes = Buffer.concat(chunks), count = Math.min(73001, bytes.length);
  pieces.push(bytes.subarray(0, count)); return count;
} }, 1, prepared.chunks);
assert.deepEqual(Buffer.concat(pieces), Buffer.concat(prepared.chunks));
assert.throws(() => writeAllChunks({ writevSync: () => 0 }, 1, prepared.chunks), /progress/);
const cyclic = {}; cyclic.self = cyclic;
assert.throws(() => prepareJson(cyclic), /circular/i);
assert.throws(() => prepareJson({ characters: { bad: 1n } }), /BigInt/);
console.log('Prepared JSON OK: native JSON semantics, Unicode, row toJSON context, immutable chunks, partial writes and prepublication errors.');
