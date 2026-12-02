'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), path = require('node:path'), vm = require('node:vm');
const { createRuntime, clone } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function production(name) {
  const start = source.indexOf('\nfunction ' + name + '('), end = source.indexOf('\n}', start);
  assert(start >= 0 && end > start); return source.slice(start + 1, end + 2);
}
for (const mode of ['verify', '1']) {
  const r = createRuntime({ ownerJsonCacheMode: mode }), c = r.context;
  try {
    vm.runInContext(production('ensureUserCharacterStore')+'\n'+production('setServerSocialStateForRecord'), c);
    c.sanitizeServerSocialState = clone;
    const versions = c.persistSaves.characterJsonVersions;
    versions.enable();
    const check = () => {
      c.persistSaves();
      assert.deepEqual(r.read('saves').characters, clone(r.savesDb.characters));
      assert.equal(r.store.metrics().ownerJsonCache.mismatches, 0, 'An actual saved-owner adapter missed a revision');
    };
    check(); check(); assert(r.store.metrics().ownerJsonCache.hits > 0);
    const store = c.ensureUserCharacterStore(r.player.userId), row = store[r.player.characterId];
    row.state.deepQuest = { completed: ['q1'], claim: { id: 'proof', amount: 2 } }; check();
    const ownerToken = versions.version(store);
    c.serverRunWorldEconomicMutation([r.player], () => {
      assert.notStrictEqual(versions.version(store), ownerToken, 'Initial economic participants were not invalidated');
      row.state.deepQuest.claim.amount = 3; c.persistSaves();
    }); check();
    c.setServerSocialStateForRecord({ userId: r.player.userId, characterId: r.player.characterId, row }, { friends: [{ id: 'friend' }] }); check();
    // The production staging adapter rewrites state on the same saved row.
    // A rejected prepare restores it and must invalidate the prepared bytes.
    const previous = clone(r.savesDb.characters), before = versions.version(store);
    r.fault('before-journal', true);
    assert.throws(() => c.persistActivePlayerStates([r.player]), /Injected/);
    assert.deepEqual(clone(r.savesDb.characters), previous);
    assert.notStrictEqual(versions.version(store), before);
    r.clearFault(); check();
    // In-place row deletion and a recreated owner cannot retain deleted data.
    c.ensureUserCharacterStore(r.player.userId).temporary = { id: 'temporary', state: { inventory: {} } }; check();
    delete c.ensureUserCharacterStore(r.player.userId).temporary; check();
    const replacement = structuredClone(store); r.savesDb.characters[r.player.userId] = replacement; check();
    // A-Life claims keep their row references across merge/prepare/retry.
    // Exercise the adapter's explicit rollback invalidation with real bytes.
    vm.runInContext(production('serverAlifeApplyCaptureAwards'), c);
    const awards = { capture: { characterId: r.player.characterId, xp: 5, premiumApplied: true, appliedAt: 0 } };
    c.serverAlifeCaptureAwardLedger = () => awards;
    c.pendingAlifeCaptureAwards = require('../src/server/alife-capture-awards').pendingAwards;
    c.serverGrantXp = (player, xp) => { player.xp = Number(player.xp || 0) + xp; };
    c.mergeAuthoritativeCharacterState = (state, _old, player) => ({ ...state, xp: player.xp, inventory: clone(player.inventory) });
    c.socketIsLive = () => false; c.console = { error() {} };
    const oldXp = Number(r.player.xp || 0);
    r.fault('before-journal', true);
    assert.equal(c.serverAlifeApplyCaptureAwards(r.player), 0);
    assert.equal(Number(r.player.xp || 0), oldXp); assert.equal(awards.capture.appliedAt, 0);
    r.clearFault(); check();
    assert.equal(c.serverAlifeApplyCaptureAwards(r.player), 1);
    assert.equal(r.read('saves').characters[r.player.userId][r.player.characterId].state.xp, oldXp + 5);
    check();
    assert.equal(r.store.metrics().ownerJsonCache.mismatches, 0);
  } finally { r.cleanup(); }
}
console.log('Character JSON revisions PASS: production owner access, initial/nested economic participants, offline social changes, staging failure/rollback, deletion and owner replacement preserve exact real journal snapshots in verify/cached modes.');
