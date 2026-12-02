'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), os = require('node:os'), path = require('node:path'), vm = require('node:vm');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const { OwnerJsonVersions } = require('../src/server/owner-json-cache');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const start = source.indexOf('function writeJsonAtomic('), end = source.indexOf('\nfunction ', start + 1);
assert(start >= 0 && end > start);
const writer = vm.createContext({ fs, require: require('node:module').createRequire(path.join(__dirname, '../server.js')) });
vm.runInContext(source.slice(start, end), writer);
const parent = fs.realpathSync(os.tmpdir()), root = fs.mkdtempSync(path.join(parent, 'roa-owner-json-store-'));
const clone = value => JSON.parse(JSON.stringify(value));
let cases = 0;
try {
  for (const verify of [false, true]) for (const fault of ['before-journal', 'after-journal',
    'before-world', 'after-world', 'before-dangerEcology', 'after-dangerEcology',
    'before-saves', 'after-saves', 'before-users', 'after-users', 'before-unlink']) {
    const dir = path.join(root, String(++cases)); fs.mkdirSync(dir);
    const files = Object.fromEntries(['journal', 'world', 'dangerEcology', 'saves', 'users'].map(key => [key, path.join(dir, key+'.json')]));
    const versions = new OwnerJsonVersions(); versions.enable();
    let injected = '', mutate = null;
    function beforeWrite(file) {
      const key = Object.keys(files).find(key => files[key] === file);
      if (injected === 'before-'+key) throw new Error('Injected '+injected);
      if (key === 'journal' && mutate) { const fn = mutate; mutate = null; fn(); }
      return key;
    }
    function afterWrite(key) { if (injected === 'after-'+key) throw new Error('Injected '+injected); }
    const settings = { fs: { ...fs, unlinkSync(file) {
      if (file === files.journal && injected === 'before-unlink') throw new Error('Injected unlink'); fs.unlinkSync(file);
    } }, journalFile: files.journal, usersFile: files.users, savesFile: files.saves,
      worldFile: files.world, dangerEcologyFile: files.dangerEcology, durableIntent: true,
      writeJsonAtomic(file, value) { const key = beforeWrite(file); writer.writeJsonAtomic(file, value); afterWrite(key); },
      writePreparedJsonAtomic(file, chunks) { const key = beforeWrite(file); writer.writeJsonAtomic(file, null, { serializedChunks: chunks }); afterWrite(key); },
      ownerJsonVersion: (component, key, _partition, _owner, value) => component === 'saves' && key === 'characters' ? versions.version(value) : undefined,
      verifyOwnerJsonCache: verify };
    const store = createKromkaStateStore(settings);
    const snapshot = { world: { stock: 10 }, dangerEcology: { lairs: [] }, users: { users: { a: { name: 'Створ' } } },
      saves: { before: 'Кромка 🛠', characters: {
        u1: { c1: { state: { inventory: { cloth: 2 }, text: 'Створ 🛠'.repeat(15000) } } },
        u2: { c2: { state: { inventory: { cloth: 3 } } } }
      }, after: { name: 'медпункт' } } };
    store.commit(snapshot); store.commit(snapshot);
    assert(store.metrics().ownerJsonCache.hits >= 2); assert(store.metrics().ownerJsonCache.utf8Bytes > 0);
    const old = Object.fromEntries(['world', 'dangerEcology', 'saves', 'users'].map(key => [key, JSON.parse(fs.readFileSync(files[key], 'utf8'))]));
    versions.touch(snapshot.saves.characters.u1); snapshot.saves.characters.u1.c1.state.inventory.cloth = 7;
    snapshot.world.stock = 5; snapshot.dangerEcology.lairs.push({ id: 'lair', loot: [] }); snapshot.users.users.a.name = 'Кромка';
    const expected = clone(snapshot);
    // Mutate the live source after preparation. The journal, component files
    // and cold recovery must all retain the captured owner bytes.
    mutate = () => { versions.touch(snapshot.saves.characters.u1); snapshot.saves.characters.u1.c1.state.inventory.cloth = 999; };
    injected = fault;
    if (fault === 'before-journal') {
      assert.throws(() => store.commit(snapshot), /Injected/);
      for (const key of Object.keys(old)) assert.deepEqual(JSON.parse(fs.readFileSync(files[key], 'utf8')), old[key]);
      assert.equal(store.needsRecovery(), false);
    } else {
      assert.equal(store.commit(snapshot), true); assert.equal(store.needsRecovery(), true);
      injected = ''; mutate = null;
      const cold = createKromkaStateStore(settings);
      assert.equal(cold.recover(), true); assert.equal(cold.needsRecovery(), false);
      for (const key of Object.keys(expected)) assert.deepEqual(JSON.parse(fs.readFileSync(files[key], 'utf8')), expected[key]);
    }
    assert.equal(store.metrics().ownerJsonCache.mismatches, 0);
  }
} finally {
  const resolved = fs.realpathSync(root); assert.equal(path.dirname(resolved), parent);
  assert(path.basename(resolved).startsWith('roa-owner-json-store-')); fs.rmSync(resolved, { recursive: true, force: true });
}
console.log(`Owner JSON store PASS: ${cases} fast/verify atomic writer scenarios; cached UTF8, live mutation after preparation, every journal/component/unlink fault and exact cold recovery.`);
