'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createRuntime } = require('./check-world-economic-mutation');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8').replace(/\r\n/g, '\n');
const start = source.indexOf("app.delete('/api/characters/:characterId'");
const end = source.indexOf('\n});', start);
assert(start >= 0 && end > start);
const ownerJsonCacheMode = process.argv.includes('--owner-cache') ? 'verify' : false;
const r = createRuntime({ ownerJsonCacheMode });
try {
  const c = r.context;
  if (ownerJsonCacheMode) c.persistSaves.characterJsonVersions.enable();
  let handler, socialMutations = 0;
  Object.assign(c, { requireAuth: () => {}, app: { delete(_route, _auth, callback) { handler = callback; } },
    getActiveCharacterLock: () => null,
    // A social cleanup may save another owner before deletion resumes. Warm
    // the same-character cache here to prove deletion advances it again.
    removeDeletedCharacterSocialReferences: () => { socialMutations++; if (ownerJsonCacheMode) c.persistSaves(); },
    activeCharacterSockets: new Map(), recentCharacterLeases: new Map(),
    listStoredUserCharacters: store => Object.keys(store) });
  vm.runInContext(source.slice(start, end + 4), c);
  r.fault('before-journal', true);
  assert.throws(() => c.serverRunWorldEconomicMutation([r.player], () => {
    r.player.inventory[0].qty += 10;
    c.serverRecordMonetaryFlow('fixture-award', { issued: 10 });
    c.persistActivePlayerState(r.player);
  }), /Injected/);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.has(r.player), true);
  r.players.delete(r.player.id);
  const req = { params: { characterId: r.player.characterId },
    body: { confirmCharacterId: r.player.characterId }, auth: { user: { id: r.player.userId } } };
  function call() {
    let status = 200, result;
    const res = { status(code) { status = code; return this; }, json(body) { result = body; return this; } };
    handler(req, res);
    return { status, result };
  }
  const rejected = call();
  assert.equal(rejected.status, 503);
  assert.equal(socialMutations, 0, 'Pending guard must precede social/world deletion');
  assert(r.savesDb.characters.user_one.char_one);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 1);
  r.clearFault();
  const accepted = call();
  assert.equal(accepted.status, 200);
  assert.equal(accepted.result.ok, true);
  assert.equal(socialMutations, 1);
  assert.equal(r.read('saves').accounts.user_one.marks, 110);
  assert.equal(r.read('saves').characters.user_one.char_one, undefined);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
  c.persistSaves({ audit: true });
  assert.equal(r.savesDb.monetaryLedger.lastAudit.gap, 0);
  if (ownerJsonCacheMode) assert.equal(r.store.metrics().ownerJsonCache.mismatches, 0);
} finally { r.cleanup(); }
console.log('Pending wallet deletion OK: registered DELETE rejects before mutation during failed save, retries detached account110, removes only the character and preserves monetary conservation.');
