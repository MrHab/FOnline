'use strict';

// Reuse only the NPC fixture constructor, not its existing passing scenarios.
// Spawn/deletion/currency generation, custody and restart snapshot are actual
// production functions. Two channels hold distinct disposable NPC purses.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const ephemeral = require('../src/server/ephemeral-money');
const fixtureFile = path.resolve(__dirname, 'check-npc-monetary-lifecycle.js');
const source = fs.readFileSync(fixtureFile, 'utf8');
const boundary = source.indexOf('// Final physical wallet is emitted once');
assert(boundary > 0);
const makeRuntime = vm.runInThisContext(`(function(require){${source.slice(0, boundary)}\nreturn runtime;})`, {
  filename: fixtureFile
})(createRequire(fixtureFile));
const r = makeRuntime();
const rooms = [r.room('same_sector#channel_1'), r.room('same_sector#channel_2')];
const actors = rooms.map(room => r.context.spawnServerEnemy(room, {
  force: true, tx: 4, tz: 4, role: 'raider', faction: 'raiders', caps: 7
}));
for (const actor of actors) Object.assign(actor, { ecologyGroupId: 'shared_health_group', ecologyMemberId: 'm1' });
assert(actors.every(actor => actor && r.context.serverNpcWalletCustody(null, actor) === 'ephemeral'));
const physical = actors.reduce((sum, actor) => sum + r.context.serverNpcWalletMarks(actor), 0);
const restart = ephemeral.snapshot(new Map(rooms.map(room => [room.id, room])), {
  custodyOf: r.context.serverNpcWalletCustody, marksOf: r.context.serverNpcWalletMarks, now: 20
});
const audit = r.audit(rooms);
console.log(JSON.stringify({ distinctBodies: actors.map(actor => actor.id), physical,
  issued: r.savesDb.monetaryLedger.totals.issued, restartHeld: restart.total,
  custody: audit.byCustody.npcWallets.total, gap: audit.gap, unresolved: audit.unresolved }));
assert.equal(physical, 14); assert.equal(restart.total, physical);
assert.equal(r.savesDb.monetaryLedger.totals.issued, physical);
assert.equal(audit.byCustody.npcWallets.total, physical,
  'Shared ecology health identity cannot deduplicate separately issued disposable wallets');
assert.equal(audit.gap, 0);
for (let index = 0; index < rooms.length; index++) r.context.roomEnemyDelete(rooms[index], actors[index].id);
assert.equal(r.audit(rooms).gap, 0);
console.log('Ecology channel wallets OK: independent actual spawned purses, matching issuance/restart custody and exact per-body retirement.');
