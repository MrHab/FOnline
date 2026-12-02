'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const path = require('node:path');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8').replace(/\r\n/g, '\n');
const start = source.indexOf('function serverSaveEcology(');
const end = source.indexOf('\n}\n', start);
assert(start >= 0 && end > start);

for (const fault of ['before-journal', 'before-dangerEcology', 'after-dangerEcology', 'before-saves', 'after-saves']) {
  const r = createRuntime();
  try {
    const c = r.context;
    c.dangerEcologyState = { dirty: false, lairs: [{ id: 'lair', loot: [{ id: 'silver', qty: 15 }] }] };
    c.dangerEcologySavedAt = 0;
    c.serverEcologyPersistenceReady = true;
    c.serializeEcologyState = clone;
    vm.runInContext(source.slice(start, end + 2), c);
    c.serverSaveEcology(true);
    const before = clone(r.read('saves')), beforeEcology = r.read('dangerEcology');
    r.writes.length = 0;
    r.fault(fault);
    const action = () => c.serverRunWorldEconomicMutation([r.player], () => {
      c.dangerEcologyState.lairs[0].loot = [];
      c.dangerEcologyState.dirty = true;
      r.player.inventory[0].qty += 15;
      assert.equal(c.serverSaveEcology(true), true);
      assert.equal(c.dangerEcologyState.dirty, true, 'Deferred ecology was acknowledged before commit');
      assert.equal(r.writes.length, 0, 'Ecology escaped the economic mutation frame');
      return { ok: true };
    });
    if (fault === 'before-journal') {
      assert.throws(action, /Injected/);
      assert.deepEqual(r.read('saves'), before);
      assert.deepEqual(r.read('dangerEcology'), beforeEcology);
      assert.equal(c.dangerEcologyState.dirty, true);
      assert.equal(c.serverEcologyPersistenceRequested, true);
      r.clearFault();
      c.persistSaves();
    } else {
      assert.equal(action().ok, true);
      assert.equal(c.dangerEcologyState.dirty, false);
      const journal = r.read('journal');
      assert(journal.components.includes('dangerEcology') && journal.components.includes('saves'));
      assert.equal(journal.dangerEcology.lairs[0].loot.length, 0);
      assert.equal(journal.saves.accounts.user_one.marks, 115);
      r.clearFault();
      const cold = createKromkaStateStore({ fs, writeJsonAtomic(file, value) {
        fs.writeFileSync(`${file}.tmp`, JSON.stringify(value)); fs.renameSync(`${file}.tmp`, file);
      }, journalFile: r.files.journal, usersFile: r.files.users, savesFile: r.files.saves,
      worldFile: r.files.world, dangerEcologyFile: r.files.dangerEcology, durableIntent: true });
      assert.equal(cold.recover(), true);
      assert.equal(cold.recover(), false);
    }
    assert.equal(r.read('saves').accounts.user_one.marks, 115);
    assert.equal(r.read('dangerEcology').lairs[0].loot.length, 0);
    assert.equal(fs.existsSync(r.files.journal), false);
  } finally { r.cleanup(); }
}
console.log('Ecology joint persistence OK: deferred source, pre-prepare retry, every ecology/saves replacement boundary and cold recovery.');
