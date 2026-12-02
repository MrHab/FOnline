'use strict';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');

if (process.argv.length > 2) {
  if (process.argv.length === 3 && ['--help', '-h'].includes(process.argv[2])) {
    console.log('Usage: npm run check:weapon-storage-runtime (Node.js 22)\n'
      + 'Uses two sequential loopback servers, a random port and a new private DATA_DIR.\n'
      + 'Temporary accounts, saves and logs are removed on completion.\n'
      + 'Set OWN_WALK_SLOT_DIRECTORY explicitly to retain QA evidence.\n'
      + 'Default readiness timeout is 120000 ms; COMBAT_RUNTIME_WAIT_MS overrides it.\n'
      + '--help starts no server.');
    process.exit(0);
  }
  console.error('Unsupported option. Use --help.');
  process.exit(2);
}
assert.equal(process.versions.node.split('.')[0], '22', 'Pinned Node22 required');

// These are synthetic closed fixtures, not a lawful character or quest run.
const retainEvidence = Boolean(process.env.OWN_WALK_SLOT_DIRECTORY);
const out = retainEvidence
  ? path.resolve(process.env.OWN_WALK_SLOT_DIRECTORY)
  : fs.mkdtempSync(path.join(os.tmpdir(), 'roa-weapon-storage-'));
if (retainEvidence) fs.mkdirSync(out, { recursive: true });
process.env.COMBAT_RUNTIME_PORT = '0';
process.env.COMBAT_RUNTIME_TMPDIR = out;
process.env.COMBAT_RUNTIME_EXPOSE_GC = '1';
if (process.env.COMBAT_RUNTIME_WAIT_MS === undefined) process.env.COMBAT_RUNTIME_WAIT_MS = '120000';
delete process.env.KROMKA_TEST_TRAVEL;
const h = require('./check-combat-runtime');

const report = {
  schema: 'roa.weaponStorageRuntimeNetworkRegression.v1',
  syntheticFixtures: true,
  checks: []
};
const record = () => {
  if (retainEvidence) {
    fs.writeFileSync(path.join(out, 'storage-regression.json'), JSON.stringify(report, null, 2) + '\n');
  }
};
const check = (name, data = {}) => {
  report.checks.push({ name, ...data });
  record();
};
const qty = (rows, id) => (rows || []).filter(row => row.id === id)
  .reduce((sum, row) => sum + row.qty, 0);
const view = row => ({
  id: row.id, baseId: row.baseId, loaded: row.loaded,
  condition: row.condition, weaponMods: row.weaponMods
});
const weapons = rows => (rows || []).map(view).sort((a, b) => a.id.localeCompare(b.id));
const requestId = () => crypto.randomUUID();
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
let account;
let self;

async function action(event, data) {
  const result = await h.socketAck(account.socket, event, data);
  if (result.self) self = result.self;
  return result;
}

async function rejoin() {
  const logout = await h.request('/api/auth/logout', {
    method: 'POST',
    headers: {
      Authorization: 'Bearer ' + account.token,
      'X-Device-Id': account.deviceId,
      'X-Client-Instance-Id': account.clientInstanceId || '',
      'X-Device-Type': 'desktop',
      'X-Control-Type': 'keyboard_mouse'
    },
    json: {}
  });
  assert.equal(logout.statusCode, 200);
  h.closeSocket(account);
  await pause(150);
  account.clientInstanceId = requestId();
  const login = await h.request('/api/auth/login', {
    method: 'POST',
    json: {
      login: account.login, password: account.password, deviceId: account.deviceId,
      clientInstanceId: account.clientInstanceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse'
    }
  });
  assert.equal(login.statusCode, 200);
  account.token = JSON.parse(login.body).token;
  await h.connectAndJoin(account);
  self = account.join.self;
}

async function prepareFixture() {
  await h.startServer();
  assert.equal((await h.request('/health')).statusCode, 200);
  account = await h.registerAccount('storage_runtime', Date.now().toString(36));
  account.name = 'Хранилище';
  await h.connectAndJoin(account);
  h.closeSocket(account);
  await pause(300);
  const served = await h.request('/api/locations/settlement');
  assert.equal(served.statusCode, 200);
  const town = JSON.parse(served.body).location;
  assert(town.storage);
  const point = town.storage;
  const x = Number.isFinite(point.x) ? point.x : (point.tx - town.map.width / 4 + .5) * 2;
  const z = Number.isFinite(point.z) ? point.z : (point.tz - town.map.depth / 4 + .5) * 2;
  await h.stopServer();

  // Only this closed synthetic world is seeded, before its next server starts.
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const file = path.join(h.DATA_DIR, 'saves.json');
  const db = JSON.parse(fs.readFileSync(file));
  h.seedCharacterState(account, {
    locationId: 'settlement', spawnX: x, spawnZ: z - 2.5,
    special: { str: 10, per: 5, end: 5, cha: 5, int: 5, agi: 10, luck: 5 },
    weapon: 'assaultRifle', weaponRuntimeId: 'ui_assaultRifle_storage_1',
    ammoType: 'ammo556', loaded: 8, reserveAmmo: 11,
    additionalWeapons: [{ baseId: 'pistol', runtimeId: 'pistol', loaded: 1 }]
  }, users, db);
  const state = db.characters[users.users[account.login].id][account.characterId].state;
  state.inventory.pistol = 3;
  state.itemRuntime.pistol.condition = 73;
  state.player.itemConditions.pistol = 41;
  state.itemRuntime.ui_assaultRifle_storage_1.condition = 89;
  state.itemRuntime.ui_assaultRifle_storage_1.weaponMods = {
    barrel: 'barrel_suppressor', scope: 'scope_reflex'
  };
  state.player.itemConditions.assaultRifle = 20;
  fs.writeFileSync(file, JSON.stringify(db));
  report.fixture = {
    point: { x, z: z - 2.5 },
    legacy: { count: 3, knownLoaded: 1, knownCondition: 73, genericCondition: 41 },
    modern: {
      id: 'ui_assaultRifle_storage_1', loaded: 8, condition: 89,
      weaponMods: state.itemRuntime.ui_assaultRifle_storage_1.weaponMods
    }
  };
  record();
}

async function assertLegacyDeposits() {
  const known = self.weaponInventoryRuntime.find(row => row.id === 'pistol');
  assert(known);
  assert.equal(known.condition, 73);
  assert.equal(known.loaded, 1);
  for (let index = 0; index < 3; index++) {
    const payload = {
      direction: 'deposit', rows: [{ id: 'pistol', qty: 1 }], requestId: requestId()
    };
    const deposited = await action('storageTransfer', payload);
    assert(deposited.ok, deposited.error);
    assert.equal(qty(self.inventory, 'pistol'), 2 - index);
    assert.equal(qty(self.storage, 'pistol'), index + 1);
    const captured = weapons(self.storageWeaponRuntime);
    assert.equal(captured.length, index + 1);
    assert.equal(new Set(captured.map(row => row.id)).size, index + 1);
    report.currentStep = { n: index, captured, bag: self.weaponInventoryRuntime };
    record();
    // Public selection deliberately takes generic empty copies before the known magazine.
    assert.equal(captured.filter(row => row.condition === 73 && row.loaded === 1).length,
      index === 2 ? 1 : 0, 'Known legacy runtime must transfer exactly once after generic copies');
    assert.equal(captured.filter(row => row.condition === 41 && row.loaded === 0).length,
      Math.min(index + 1, 2), 'Generic copies must not duplicate the known magazine');
    const replay = await action('storageTransfer', payload);
    assert(replay.ok);
    assert.deepEqual(weapons(self.storageWeaponRuntime), captured);
    assert.equal(qty(self.inventory, 'pistol'), 2 - index);
    await rejoin();
    assert.deepEqual(weapons(self.storageWeaponRuntime), captured);
    assert.equal(qty(self.inventory, 'pistol'), 2 - index);
    check('legacy-single-deposit-and-replay-' + index, { captured });
  }
  const refused = await action('storageTransfer', {
    direction: 'deposit', rows: [{ id: 'pistol', qty: 1 }], requestId: requestId()
  });
  assert.equal(refused.ok, false);
  assert.equal(qty(self.storage, 'pistol'), 3);
  check('fourth-legacy-deposit-refused-no-inventory');
}

async function assertModernDepositAndWithdrawals() {
  const unequipped = await action('equipmentAction', {
    slot: 'weapon', itemRuntimeId: '',
    expectedRevision: self.equipmentRevision, requestId: requestId()
  });
  assert(unequipped.ok, unequipped.error);
  const modern = self.weaponInventoryRuntime.find(row => row.id === 'ui_assaultRifle_storage_1');
  assert(modern);
  assert.equal(modern.loaded, 8);
  assert.equal(modern.condition, 89);
  assert.deepEqual(modern.weaponMods, report.fixture.modern.weaponMods);
  const deposited = await action('storageTransfer', {
    direction: 'deposit',
    rows: [{ id: 'assaultRifle', qty: 1, itemRuntimeIds: [modern.id] }],
    requestId: requestId()
  });
  assert(deposited.ok, deposited.error);
  assert.deepEqual(view(self.storageWeaponRuntime.find(row => row.id === modern.id)), view(modern));
  const expected = weapons(self.storageWeaponRuntime);
  check('modern-loaded-condition-modifications-preserved', { modern: view(modern) });
  await rejoin();
  assert.deepEqual(weapons(self.storageWeaponRuntime), expected);
  assert.equal(qty(self.storage, 'pistol'), 3);
  assert.equal(qty(self.storage, 'assaultRifle'), 1);
  check('deposit-rejoin-preserves-all-four-distinct-records');

  const ids = expected.filter(row => row.baseId === 'pistol').map(row => row.id);
  const selectedWeapons = () => weapons(self.weaponInventoryRuntime)
    .filter(row => ids.includes(row.id) || row.id === modern.id);
  const payload = {
    direction: 'withdraw',
    rows: [
      { id: 'pistol', qty: 3, itemRuntimeIds: ids },
      { id: 'assaultRifle', qty: 1, itemRuntimeIds: [modern.id] }
    ],
    requestId: requestId()
  };
  const withdrawn = await action('storageTransfer', payload);
  assert(withdrawn.ok, withdrawn.error);
  assert.equal(qty(self.inventory, 'pistol'), 3);
  assert.equal(qty(self.inventory, 'assaultRifle'), 1);
  assert.deepEqual(selectedWeapons(), expected);
  assert.equal(self.storageWeaponRuntime.length, 0);
  const replay = await action('storageTransfer', payload);
  assert(replay.ok);
  assert.equal(qty(self.inventory, 'pistol'), 3);
  assert.equal(qty(self.inventory, 'assaultRifle'), 1);
  const again = await action('storageTransfer', { ...payload, requestId: requestId() });
  assert.equal(again.ok, false);
  check('withdraw-all-exact-records-replay-no-duplication');
  await rejoin();
  assert.equal(qty(self.inventory, 'pistol'), 3);
  assert.equal(qty(self.inventory, 'assaultRifle'), 1);
  assert.deepEqual(selectedWeapons(), expected);
  assert.equal(self.storageWeaponRuntime.length, 0);
  check('withdrawn-runtime-rejoin-exact');
}

function retainClosedFixture() {
  fs.writeFileSync(path.join(out, 'storage-regression-server.log'), h.serverLogs());
  const copy = path.join(out, 'closed-fixture-world');
  fs.cpSync(h.DATA_DIR, copy, { recursive: true });
  report.closedFixtureFiles = fs.readdirSync(copy, { recursive: true, withFileTypes: true })
    .filter(entry => entry.isFile()).map(entry => {
      const file = path.join(entry.parentPath, entry.name);
      return {
        path: path.relative(copy, file),
        sha256: crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex')
      };
    });
}

async function main() {
  try {
    await prepareFixture();
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    await h.connectAndJoin(account);
    self = account.join.self;
    assert.equal(self.locationId, 'settlement');
    assert.equal(self.storageFaction, 'city');
    assert.equal(qty(self.inventory, 'pistol'), 3);
    await assertLegacyDeposits();
    await assertModernDepositAndWithdrawals();
    report.status = 'PASS_REAL_NETWORK_LEGACY_MULTIPLE_MODERN_CHARGES_MODIFICATIONS_REPLAY_REJOIN';
    console.log('Weapon storage runtime OK: legacy copies, magazines, condition, modifications, replay and reconnect.');
  } catch (error) {
    report.status = 'FAIL';
    report.error = error.message;
    throw error;
  } finally {
    if (account) h.closeSocket(account);
    await pause(250);
    await h.stopServer();
    try {
      if (retainEvidence && fs.existsSync(h.DATA_DIR)) retainClosedFixture();
    } finally {
      h.cleanupSync();
      report.privateWorkingCopyRemoved = !fs.existsSync(h.DATA_DIR);
      record();
      if (!retainEvidence) {
        const resolved = path.resolve(out);
        assert(resolved.startsWith(path.resolve(os.tmpdir()) + path.sep));
        assert(path.basename(resolved).startsWith('roa-weapon-storage-'));
        fs.rmSync(resolved, { recursive: true, force: true });
      }
    }
  }
}

main().catch(error => {
  console.error(error.message);
  process.exitCode = 1;
});

