'use strict';

const assert = require('assert');
const fs = require('fs');
const os = require('os');
const path = require('path');
const crypto = require('node:crypto');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');

const root = fs.mkdtempSync(path.join(os.tmpdir(), 'kromka-state-store-'));
const usersFile = path.join(root, 'users.json');
const savesFile = path.join(root, 'saves.json');
const journalFile = path.join(root, '.transaction.json');

function writeAtomic(file, value, options = {}) {
  const tmp = `${file}.tmp`;
  if (options.serializedJson !== undefined)
    assert.deepStrictEqual(JSON.parse(options.serializedJson), value, 'Prepared journal bytes differ from the validated intent');
  fs.writeFileSync(tmp, options.serializedJson ?? JSON.stringify(value), 'utf8');
  fs.renameSync(tmp, file);
}

let fixtureNumber = 0;
const oldSnapshot = { world: { marker: 'old-world', cash: 23 }, saves: { marker: 'old-saves', wallet: 0 },
  users: { marker: 'old-users' } };
const nextSnapshot = { world: { marker: 'new-world', cash: 0, burned: 23 },
  saves: { marker: 'new-saves', wallet: 17, issued: 17 }, users: { marker: 'new-users' } };
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
function fixture(options = {}) {
  const directory = path.join(root, `case-${++fixtureNumber}`);
  fs.mkdirSync(directory);
  const files = { world: path.join(directory, 'world.json'), saves: path.join(directory, 'saves.json'),
    users: path.join(directory, 'users.json'), journal: path.join(directory, 'journal.json') };
  for (const key of ['world', 'saves', 'users']) writeAtomic(files[key], oldSnapshot[key]);
  let fault = options.fault || '', journalWrites = 0, existsCalls = 0;
  const replacements = [], callbacks = [];
  const trackedFs = { ...fs, existsSync(file) { existsCalls++; return fs.existsSync(file); } };
  function writer(file, value, writeOptions) {
    const component = Object.keys(files).find(key => files[key] === file);
    replacements.push({ component, marker: value.marker, transactionId: value.transactionId });
    if (fault === `before-${component}`) throw new Error(`failure before ${component}`);
    if (component === 'journal') journalWrites++;
    writeAtomic(file, value, writeOptions);
    if (fault === `after-${component}`) throw new Error(`failure after ${component}`);
  }
  const settings = { fs: trackedFs, writeJsonAtomic: writer, journalFile: files.journal,
    usersFile: files.users, savesFile: files.saves, worldFile: files.world,
    durableIntent: true, onDeferredWriteError(error, metadata) {
      callbacks.push({ message: error.message, ...metadata });
      if (options.failCallback) throw new Error('callback failure');
    } };
  const store = createKromkaStateStore(settings);
  return { files, store, settings, replacements, callbacks, setFault: value => { fault = value; },
    journalWrites: () => journalWrites, existsCalls: () => existsCalls };
}
function assertFiles(f, snapshot) {
  for (const key of ['world', 'saves', 'users']) assert.deepStrictEqual(read(f.files[key]), snapshot[key], key);
}
function assertCached(f, expected) {
  const calls = f.existsCalls();
  for (let packet = 0; packet < 200; packet++) {
    assert.equal(f.store.needsRecovery(), expected);
    assert.equal(f.store.metrics().pendingRecovery, expected);
  }
  assert.equal(f.existsCalls(), calls, 'Packet guards/metrics probe disk instead of their cached state');
}

async function main() {
try {
  const store = createKromkaStateStore({ fs, writeJsonAtomic: writeAtomic, journalFile, usersFile, savesFile });
  store.commit({ users: { version: 1, users: { test: { id: 'u1' } } }, saves: { version: 2, characters: { u1: {} } } }, 'test-both');
  assert.equal(JSON.parse(fs.readFileSync(usersFile, 'utf8')).users.test.id, 'u1');
  assert.equal(JSON.parse(fs.readFileSync(savesFile, 'utf8')).version, 2);
  assert(!fs.existsSync(journalFile), 'successful commit left a recovery journal');

  let failed = false;
  const interrupted = createKromkaStateStore({
    fs,
    journalFile,
    usersFile,
    savesFile,
    writeJsonAtomic(file, value) {
      if (file === savesFile) throw new Error('simulated interruption');
      writeAtomic(file, value);
    }
  });
  try { interrupted.commit({ saves: { version: 2, marker: 'recovered' } }, 'fault-injection'); } catch (_) { failed = true; }
  assert(failed && fs.existsSync(journalFile), 'interrupted commit must preserve its complete journal');

  const restarted = createKromkaStateStore({ fs, writeJsonAtomic: writeAtomic, journalFile, usersFile, savesFile });
  assert(restarted.recover(), 'startup did not replay the interrupted transaction');
  assert.equal(JSON.parse(fs.readFileSync(savesFile, 'utf8')).marker, 'recovered');
  assert(!fs.existsSync(journalFile), 'recovery journal was not cleared after replay');
  assert.equal(restarted.metrics().recoveries, 1);
  // Before journal publication nothing is accepted or partially replaced.
  const beforePrepare = fixture({ fault: 'before-journal' });
  assert.throws(() => beforePrepare.store.commit(nextSnapshot, 'joint'), /failure before journal/);
  assert.equal(beforePrepare.store.metrics().commits, 0);
  assert.equal(beforePrepare.store.metrics().deferredWrites, 0);
  assertCached(beforePrepare, false); assertFiles(beforePrepare, oldSnapshot);
  beforePrepare.setFault(''); assert.equal(beforePrepare.store.commit(nextSnapshot), true);
  assertFiles(beforePrepare, nextSnapshot);

  // The same complete intent is accepted after prepare and at every world,
  // saves or users replacement boundary. Later writes cannot erase it.
  for (const fault of ['after-journal', 'before-world', 'after-world', 'before-saves',
    'after-saves', 'before-users', 'after-users']) {
    const f = fixture({ fault }), domainBefore = JSON.stringify(nextSnapshot);
    assert.equal(f.store.commit(nextSnapshot, 'joint-money'), true, fault);
    assert.equal(JSON.stringify(nextSnapshot), domainBefore, 'Writer mutated the domain snapshot');
    assertCached(f, true);
    const entry = read(f.files.journal);
    assert.equal(entry.schema, 'kromka-state-transaction-v2');
    assert.match(entry.transactionId, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
    assert.deepStrictEqual(entry.components, ['world', 'saves', 'users']);
    for (const component of entry.components) assert.deepStrictEqual(entry[component], nextSnapshot[component]);
    assert.equal(f.store.metrics().commits, 1);
    assert.equal(f.store.metrics().errors, 1);
    assert.equal(f.store.metrics().deferredWrites, 1);
    assert.equal(f.callbacks.length, 1);
    assert.equal(f.callbacks[0].transactionId, entry.transactionId);
    const position = ['world', 'saves', 'users'].findIndex(key => fault.endsWith(key));
    for (const [index, component] of ['world', 'saves', 'users'].entries()) {
      const replaced = fault !== 'after-journal' && (index < position || index === position && fault.startsWith('after-'));
      assert.deepStrictEqual(read(f.files[component]), (replaced ? nextSnapshot : oldSnapshot)[component], fault);
    }
    if (fault !== 'after-journal') {
      const journalBefore = fs.readFileSync(f.files.journal, 'utf8'), writesBefore = f.journalWrites();
      assert.throws(() => f.store.commit({ saves: { marker: 'newer-unaccepted' } }, 'must-not-overwrite'), /failure/);
      assert.equal(fs.readFileSync(f.files.journal, 'utf8'), journalBefore);
      assert.equal(f.journalWrites(), writesBefore);
      assert.equal(f.store.metrics().commits, 1);
      assert.equal(f.store.metrics().recoveryErrors, 1);
    }
    f.setFault('');
    const cold = createKromkaStateStore(f.settings);
    assert(cold.needsRecovery()); assert.equal(cold.recover(), true);
    assert.equal(cold.needsRecovery(), false); assertFiles(f, nextSnapshot);
    assert.equal(cold.recover(), false); assert.equal(cold.metrics().recoveries, 1);
  }

  // Successful recovery precedes preparation of a newer intent in the same
  // store. Each request has a distinct UUID even at an identical clock tick.
  const queued = fixture({ fault: 'before-world' });
  assert.equal(queued.store.commit(nextSnapshot, 'first'), true);
  const firstTxId = read(queued.files.journal).transactionId;
  queued.setFault(''); const replayStart = queued.replacements.length;
  const newer = { ...nextSnapshot, saves: { marker: 'newer-saves', wallet: 18 } };
  assert.equal(queued.store.commit(newer, 'second'), true);
  assert.deepStrictEqual(queued.replacements.slice(replayStart).map(row => row.component),
    ['world', 'saves', 'users', 'journal', 'world', 'saves', 'users']);
  const secondTxId = queued.replacements.slice(replayStart).find(row => row.component === 'journal').transactionId;
  assert.notEqual(secondTxId, firstTxId); assertFiles(queued, newer);
  assert.equal(queued.store.metrics().commits, 2); assert.equal(queued.store.metrics().recoveries, 1);
  assertCached(queued, false);
  const clock = Date.now;
  Date.now = () => 123456;
  try { queued.store.commit({ saves: {} }); queued.store.commit({ saves: {} }); }
  finally { Date.now = clock; }
  const ids = queued.replacements.filter(row => row.component === 'journal').map(row => row.transactionId);
  assert.equal(new Set(ids).size, ids.length);

  // Notification and cleanup failures cannot reverse an accepted intent.
  const callbackFailure = fixture({ fault: 'before-saves', failCallback: true });
  assert.equal(callbackFailure.store.commit(nextSnapshot), true);
  assert.equal(callbackFailure.store.metrics().callbackErrors, 1);
  callbackFailure.setFault(''); assert(callbackFailure.store.recover()); assertFiles(callbackFailure, nextSnapshot);
  const asyncCallbackFixture = fixture({ fault: 'before-world' });
  const asyncCallbackStore = createKromkaStateStore({ ...asyncCallbackFixture.settings,
    onDeferredWriteError: async () => { throw new Error('asynchronous notification failure'); } });
  assert.equal(asyncCallbackStore.commit(nextSnapshot), true);
  await Promise.resolve(); await Promise.resolve();
  assert.equal(asyncCallbackStore.metrics().callbackErrors, 1);
  assert.equal(asyncCallbackStore.metrics().commits, 1); assert(asyncCallbackStore.needsRecovery());
  asyncCallbackFixture.setFault(''); assert(asyncCallbackStore.recover()); assertFiles(asyncCallbackFixture, nextSnapshot);
  for (const afterUnlink of [false, true]) {
    const cleanupFailure = fixture();
    let failUnlink = true;
    const unlinkFs = { ...cleanupFailure.settings.fs, unlinkSync(file) {
      if (afterUnlink || !failUnlink) fs.unlinkSync(file);
      if (failUnlink) throw new Error('unlink failure');
    } };
    const cleaner = createKromkaStateStore({ ...cleanupFailure.settings, fs: unlinkFs });
    assert.equal(cleaner.commit(nextSnapshot), true); assertFiles(cleanupFailure, nextSnapshot);
    assert.equal(cleaner.needsRecovery(), !afterUnlink);
    assert.equal(cleaner.metrics().commits, 1);
    failUnlink = false; assert.equal(cleaner.recover(), !afterUnlink);
    assert.equal(cleaner.needsRecovery(), false);
  }

  // Legacy recovery remains compatible, while unknown/config-incompatible or
  // incomplete intents fail closed without altering any target file.
  const legacy = fixture();
  writeAtomic(legacy.files.journal, { schema: 'kromka-state-transaction-v1', transactionId: 'legacy-1',
    createdAt: 1, scope: 'legacy', saves: nextSnapshot.saves, users: nextSnapshot.users });
  const legacyCold = createKromkaStateStore(legacy.settings);
  assert(legacyCold.recover());
  assert.deepStrictEqual(read(legacy.files.world), oldSnapshot.world);
  assert.deepStrictEqual(read(legacy.files.saves), nextSnapshot.saves);
  assert.deepStrictEqual(read(legacy.files.users), nextSnapshot.users);
  for (const invalid of [
    { schema: 'unknown', saves: {} },
    { schema: 'kromka-state-transaction-v1', world: {} },
    { schema: 'kromka-state-transaction-v2', transactionId: crypto.randomUUID(), createdAt: 1, scope: '',
      components: ['world', 'saves'], saves: {} },
    { schema: 'kromka-state-transaction-v2', transactionId: crypto.randomUUID(), createdAt: 1, scope: '',
      components: ['saves'], saves: {}, privatePath: 'must-not-be-used' }
  ]) {
    const f = fixture(); writeAtomic(f.files.journal, invalid);
    const invalidCold = createKromkaStateStore(f.settings);
    assert.throws(() => invalidCold.recover(), /Unsupported|Incomplete/);
    assertFiles(f, oldSnapshot); assert(invalidCold.needsRecovery());
    const journalBefore = fs.readFileSync(f.files.journal, 'utf8');
    assert.throws(() => invalidCold.commit(nextSnapshot), /Unsupported|Incomplete/);
    assert.equal(fs.readFileSync(f.files.journal, 'utf8'), journalBefore);
  }
  const unconfigured = fixture();
  const noWorld = createKromkaStateStore({ ...unconfigured.settings, worldFile: undefined });
  assert.throws(() => noWorld.commit({ world: {} }), /worldFile/);
  assert.equal(noWorld.needsRecovery(), false); assertFiles(unconfigured, oldSnapshot);
  writeAtomic(unconfigured.files.journal, { schema: 'kromka-state-transaction-v2', transactionId: crypto.randomUUID(),
    createdAt: 1, scope: 'world', components: ['world'], world: {} });
  assert.throws(() => createKromkaStateStore({ ...unconfigured.settings, worldFile: undefined }).recover(), /worldFile/);
  assertFiles(unconfigured, oldSnapshot);

  // A post-rename throw does not prove this request was prepared if the disk
  // contains a different UUID, missing component or altered full snapshot.
  for (const alter of [entry => ({ ...entry, transactionId: crypto.randomUUID() }),
    entry => { const partial = { ...entry }; delete partial.world; return partial; },
    entry => ({ ...entry, world: { ...entry.world, cash: 999 } })]) {
    const f = fixture();
    const ambiguous = createKromkaStateStore({ ...f.settings, writeJsonAtomic(file, value) {
      if (file === f.files.journal) { writeAtomic(file, alter(value)); throw new Error('ambiguous journal publication'); }
      writeAtomic(file, value);
    } });
    assert.throws(() => ambiguous.commit(nextSnapshot), /ambiguous journal publication/);
    assert.equal(ambiguous.metrics().commits, 0); assert.equal(ambiguous.metrics().deferredWrites, 0);
    assertFiles(f, oldSnapshot); assert(ambiguous.needsRecovery());
  }
  const missingPayload = fixture();
  assert.throws(() => missingPayload.store.commit({ saves: undefined }), /Incomplete/);
  const circular = {}; circular.self = circular;
  assert.throws(() => missingPayload.store.commit({ saves: circular }), /circular/i);
  assert.equal(missingPayload.store.needsRecovery(), false); assertFiles(missingPayload, oldSnapshot);
  assert.equal(missingPayload.store.commit({}), false);
  assert.throws(() => createKromkaStateStore({ ...missingPayload.settings, worldFile: missingPayload.files.saves }), /distinct/);
  console.log('Kromka state store OK: legacy recovery, joint world/saves/users journal, UUID/full-component validation, before/after publication and every replacement fault, durable acceptance/callback failure, cold/retry recovery, pending intent protection, strict compatibility and cached packet guard.');
} finally {
  const resolved = fs.realpathSync(root), tempParent = fs.realpathSync(os.tmpdir());
  assert.equal(path.dirname(resolved), tempParent);
  assert(path.basename(resolved).startsWith('kromka-state-store-'));
  fs.rmSync(root, { recursive: true, force: true });
}
}
main().catch(error => { console.error(error.stack || error); process.exitCode = 1; });
