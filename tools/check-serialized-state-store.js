'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const crypto = require('node:crypto');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const preparedMode = process.argv.includes('--prepared');

// Exercise the real production atomic writer with immutable prepared bytes.
const source = fs.readFileSync(require.resolve('../server'), 'utf8');
const start = source.indexOf('function writeJsonAtomic(');
const writerContext = vm.createContext({ fs });
vm.runInContext(source.slice(start, source.indexOf('\nfunction ', start + 1)), writerContext);
const root = fs.mkdtempSync(path.join(os.tmpdir(), 'roa-serialized-store-'));
const keys = ['world', 'dangerEcology', 'saves', 'users'];
const old = Object.fromEntries(keys.map(key => [key, { marker: 'old-' + key, marks: 30 }]));
const next = Object.fromEntries(keys.map(key => [key, { marker: 'new-' + key, marks: 17, name: 'Створ 🛠' }]));
const clone = value => JSON.parse(JSON.stringify(value));
let number = 0;
function fixture() {
  const dir = path.join(root, String(++number)); fs.mkdirSync(dir);
  const files = Object.fromEntries([...keys, 'journal'].map(key => [key, path.join(dir, key + '.json')]));
  for (const key of keys) writerContext.writeJsonAtomic(files[key], old[key]);
  const read = key => JSON.parse(fs.readFileSync(files[key], 'utf8'));
  let fault = '', alteration = null, duringWrite = null;
  const writes = [], notifications = [];
  function writeSerialized(file, json) {
    const key = Object.keys(files).find(key => files[key] === file);
    if (fault === 'before-' + key) throw new Error('Injected ' + fault);
    if (duringWrite) duringWrite(key);
    if (key === 'journal' && alteration) json = JSON.stringify(alteration(JSON.parse(json)));
    writerContext.writeJsonAtomic(file, null, { serializedJson: json });
    writes.push({ key, json });
    if (fault === 'after-' + key) throw new Error('Injected ' + fault);
  }
  const settings = { fs: { ...fs, unlinkSync(file) {
    if (file === files.journal && fault === 'before-unlink') throw new Error('Injected unlink');
    fs.unlinkSync(file);
    if (file === files.journal && fault === 'after-unlink') throw new Error('Injected unlink');
  } }, writeJsonAtomic: (file, value, options = {}) => writeSerialized(file, options.serializedJson ?? JSON.stringify(value)),
    writeSerializedJsonAtomic: writeSerialized,
    ...(preparedMode ? { writePreparedJsonAtomic: (file, chunks) => writeSerialized(file, Buffer.concat(chunks).toString('utf8')) } : {}),
    journalFile: files.journal, usersFile: files.users, savesFile: files.saves,
    worldFile: files.world, dangerEcologyFile: files.dangerEcology,
    durableIntent: true, onDeferredWriteError: (error, meta) => notifications.push({ message: error.message, ...meta }) };
  return { files, read, settings, store: createKromkaStateStore(settings), writes, notifications,
    fault: value => { fault = value; }, alter: fn => { alteration = fn; }, during: fn => { duringWrite = fn; } };
}
try {
  const f = fixture();
  const snapshot = clone(next);
  let serializations = 0;
  snapshot.world = { toJSON(key) { serializations++; return { ...next.world, context: key }; } };
  const expected = { ...next, world: { ...next.world, context: 'world' } };
  // Mutation during the journal write cannot leak into any component file.
  f.during(key => { if (key === 'journal') snapshot.saves.marks = 999; });
  let parses = 0; const parse = JSON.parse;
  JSON.parse = function (...args) { parses++; return parse.apply(this, args); };
  try { assert.equal(f.store.commit(snapshot), true); } finally { JSON.parse = parse; }
  assert.equal(parses, 0, 'The normal byte-writer path parsed a complete JSON snapshot');
  assert.equal(serializations, 1, 'A prepared component was encoded again');
  for (const key of keys) assert.deepEqual(f.read(key), expected[key]);
  const journal = JSON.parse(f.writes[0].json);
  assert.deepEqual(journal.components, keys);
  for (const key of keys) assert.deepEqual(journal[key], expected[key]);
  assert.equal(f.store.metrics().serializedCommits, 1); assert(!f.store.needsRecovery());

  // Each replacement boundary retains the exact complete durable intent.
  for (const fault of ['before-journal', 'after-journal', ...keys.flatMap(key => ['before-' + key, 'after-' + key]),
    'before-unlink', 'after-unlink']) {
    const f = fixture(); f.fault(fault);
    if (fault === 'before-journal') {
      assert.throws(() => f.store.commit(next), /Injected/);
      assert.equal(f.store.metrics().commits, 0); assert.equal(f.store.metrics().serializedCommits, 0);
      for (const key of keys) assert.deepEqual(f.read(key), old[key]);
      assert(!f.store.needsRecovery()); continue;
    }
    assert.equal(f.store.commit(next), true, fault);
    assert.equal(f.store.metrics().commits, 1); assert.equal(f.store.metrics().serializedCommits, 1);
    assert.equal(f.notifications.length, 1);
    if (fault !== 'after-unlink') {
      const prepared = fs.readFileSync(f.files.journal, 'utf8');
      for (const key of keys) assert.deepEqual(JSON.parse(prepared)[key], next[key]);
      if (fault !== 'after-journal') {
        assert.throws(() => f.store.commit({ saves: { marks: 999 } }), /Injected/);
        assert.equal(fs.readFileSync(f.files.journal, 'utf8'), prepared, 'A newer intent erased pending recovery');
      }
    }
    f.fault('');
    // Restart with the object-only writer, proving journal compatibility.
    const cold = createKromkaStateStore({ ...f.settings, writeSerializedJsonAtomic: undefined, writePreparedJsonAtomic: undefined });
    assert.equal(cold.recover(), fault !== 'after-unlink');
    for (const key of keys) assert.deepEqual(f.read(key), next[key]);
    assert.equal(cold.recover(), false);
  }

  // A throw after rename requires UUID AND exact normalized payload equality.
  for (const alter of [entry => ({ ...entry, transactionId: crypto.randomUUID() }),
    entry => { delete entry.world; return entry; },
    entry => ({ ...entry, world: { ...entry.world, marks: 999 } })]) {
    const f = fixture(); f.alter(alter); f.fault('after-journal');
    assert.throws(() => f.store.commit(next), /Injected/);
    assert.equal(f.store.metrics().commits, 0); assert.equal(f.notifications.length, 0);
    for (const key of keys) assert.deepEqual(f.read(key), old[key]);
  }
  for (const value of [undefined, null, [], 1, 'text', true,
    { toJSON() { return undefined; } }, { toJSON() { return []; } }, { toJSON() { return null; } },
    { toJSON() { return 'text'; } }]) {
    const f = fixture();
    assert.throws(() => f.store.commit({ saves: value }), /Incomplete/);
    assert.equal(f.writes.length, 0); assert(!f.store.needsRecovery());
  }
  const invalid = fixture(), circular = {}; circular.self = circular;
  assert.throws(() => invalid.store.commit({ saves: circular }), /circular/i);
  assert.throws(() => invalid.store.commit({ saves: { value: 1n } }), /BigInt/);
  assert.throws(() => createKromkaStateStore({ ...invalid.settings, writeSerializedJsonAtomic: true }), /function/);
  assert.throws(() => createKromkaStateStore({ ...invalid.settings, worldFile: undefined }).commit({ world: {} }), /worldFile/);
  assert.equal(invalid.writes.length, 0);
  const corrupt = fixture();
  fs.writeFileSync(corrupt.files.journal, '{"schema":');
  assert.throws(() => corrupt.store.recover(), /JSON|Unexpected/);
  for (const key of keys) assert.deepEqual(corrupt.read(key), old[key]);
  assert(corrupt.store.needsRecovery());
  console.log('Serialized state store OK: zero normal JSON parses, toJSON context, immutable bytes, all4 components, every prepare/replace/unlink fault, exact post-rename proof, cold object-writer recovery and invalid inputs.');
} finally {
  const resolved = fs.realpathSync(root);
  assert.equal(path.dirname(resolved), fs.realpathSync(os.tmpdir()));
  assert(path.basename(resolved).startsWith('roa-serialized-store-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}
