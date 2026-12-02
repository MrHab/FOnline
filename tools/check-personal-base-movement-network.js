'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const h = require('./check-combat-runtime');
const { createPersonalBase } = require('../src/server/personal-bases');
const { setTimeout: delay } = require('node:timers/promises');
const accounts = [];
const action = (a, data) => h.socketAck(a.socket, 'personalBaseAction', data);
const ok = r => { assert(r.ok, r.error); return r; };

async function prepare() {
  await h.startServer();
  const suffix = Date.now().toString(36);
  for (const role of ['owner', 'visitor', 'neighbor']) {
    const a = await h.registerAccount(role, suffix);
    accounts.push(a);
    await h.connectAndJoin(a);
    h.closeSocket(a);
    await delay(150);
  }
  await h.stopServer();
  const read = file => JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, file)));
  const users = read('users.json'), saves = read('saves.json');
  saves.personalBases ||= {};
  for (const a of accounts) {
    const uid = users.users[a.login].id;
    h.seedCharacterState(a, { locationId: 'personalBase', spawnX: 0, spawnZ: -3,
      special: { str: 8, per: 5, end: 6, cha: 5, int: 5, agi: 7, luck: 5 },
      carriedItems: [{ id: 'metalBar', qty: 8 }] }, users, saves);
    const state = saves.characters[uid][a.characterId].state;
    state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    users.users[a.login].kromkaTutorialCompletedAt = Date.now();
    const base = createPersonalBase(uid);
    base.rights.granted = true;
    if (a === accounts[0]) base.permissions[accounts[1].characterId] = { visit: true, build: true };
    saves.personalBases[uid] = base;
  }
  fs.writeFileSync(path.join(h.DATA_DIR, 'users.json'), JSON.stringify(users));
  fs.writeFileSync(path.join(h.DATA_DIR, 'saves.json'), JSON.stringify(saves));
  await h.startServer();
  assert.equal((await h.request('/health')).statusCode, 200);
  for (const a of accounts) {
    const { join } = await h.connectAndJoin(a);
    a.position = join.self;
    a.seq = 0;
  }
}

async function walk(a, x, z) {
  for (let i = 0; i < 180; i++) {
    const old = a.position, dx = x - old.x, dz = z - old.z, dist = Math.hypot(dx, dz);
    if (dist < .025) return true;
    await delay(85);
    const step = Math.min(.27, dist);
    const r = ok(await h.socketAck(a.socket, 'state', { seq: ++a.seq,
      x: old.x + dx / dist * step, z: old.z + dz / dist * step,
      vx: dx / dist * 3, vz: dz / dist * 3, moving: true, angle: 0, crouching: false }));
    a.position = r.self;
    if (Math.hypot(r.self.x - old.x, r.self.z - old.z) < .004) return false;
  }
  throw new Error('Movement did not converge for ' + a.role);
}

function watchEvent(a, event, reason) {
  return new Promise((resolve, reject) => {
    const timer = setTimeout(() => { a.socket.off(event, receive); reject(new Error(a.role + ' did not receive ' + reason)); }, 5000);
    function receive(update) {
      if (update.reason !== reason) return;
      clearTimeout(timer); a.socket.off(event, receive); resolve(update);
    }
    a.socket.on(event, receive);
  });
}

async function main() {
  try {
    await prepare();
    const [owner, guest, other] = accounts;
    ok(await action(guest, { action: 'enterGuest', ownerCharacterId: owner.characterId }));
    guest.position = ok(await h.socketAck(guest.socket, 'craftingPlotAction', { action: 'state' })).self;
    for (const a of accounts) assert(await walk(a, 0, -3), a.role + ' could not reach start');
    const occupants = [owner, guest];
    await Promise.all(occupants.map((a, i) => action(a, {
      action: 'build', requestId: 'wall-' + i, typeId: 'wall_scrap', x: i ? 1 : -1, z: 0, rotation: 90
    }).then(ok)));
    for (const a of occupants) {
      const shared = ok(await h.socketAck(a.socket, 'requestPersonalBaseState', {})).state;
      assert.deepEqual(shared.objects.map(o => [o.x, o.rotation]).sort(), [[-1, 90], [1, 90]]);
    }
    // Rotated walls leave a 1.4m aisle. Unrotated boxes would close it.
    for (const a of [owner, guest]) {
      assert(await walk(a, 0, 2.5), a.role + ' could not walk through the aisle');
      assert(await walk(a, 0, 0));
      assert.equal(await walk(a, 1, 0), false, a.role + ' walked into a wall');
      assert(a.position.x >= 0 && a.position.x < .30, 'Unexpected capsule stop: ' + a.position.x);
    }
    assert(await walk(other, 1, 0), 'Wall leaked into a different private room');
    const own = ok(await h.socketAck(owner.socket, 'requestPersonalBaseState', {}));
    const east = own.state.objects.find(o => o.x === 1);
    const [, updated] = await Promise.all([
      action(owner, { action: 'remove', requestId: 'remove-east', objectId: east.id }).then(ok),
      watchEvent(guest, 'personalBaseState', 'remove')
    ]);
    assert(!updated.state.objects.some(o => o.id === east.id));
    for (const a of occupants) {
      assert(await walk(a, 1.4, 0), a.role + ' hit a removed wall');
      assert(await walk(a, 0, 0));
      // The server rate-limits correction pushes to one per 250ms.
      await delay(350);
      const [correction, reply] = await Promise.all([
        watchEvent(a, 'authoritativePlayerState', 'movementCorrection'),
        h.socketAck(a.socket, 'state', {
          seq: ++a.seq, x: -1, z: 0, vx: -3, vz: 0, angle: 0, moving: true
        }).then(ok)
      ]);
      assert(reply.self.x > -.30, 'Remaining wall was lost after neighbor removal');
      assert(Math.abs(correction.x - reply.self.x) < .03,
        a.role + ' received no matching reconciliation for the remaining wall');
    }
    console.log('PASS: /health, simultaneous owner/visitor builds, rotated walls, 1.4m aisle, isolation, removal and authoritative correction on three real sockets.');
  } finally {
    for (const a of accounts) h.closeSocket(a);
    await h.stopServer();
    h.cleanupSync();
  }
}
main().catch(error => { console.error(error); process.exitCode = 1; });
