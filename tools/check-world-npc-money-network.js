#!/usr/bin/env node
'use strict';

// Saved fixtures are prepared before the first ledger activation. A real
// Socket.IO kill then crosses the world-wallet/player-reward persistence path.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { createPasswordHasher } = require('../src/server/password-hashing');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const { ZONE_FRAME_REVISION } = require('../src/server/zone-migration');
const onboarding = require('../src/server/kromka-onboarding');
const onboardingCatalog = require('../data/kromka/onboarding.json');
const monetaryLedger = require('../src/server/monetary-ledger');
const monetaryCoverage = require('../src/server/monetary-coverage');
const h = require('./check-combat-runtime');

const LOCATION = 'worldNpcMoneyArena', ZONE = 'money_world_zone', VICTIM = 'money_victim';
const USER = 'u_money_fixture', CHARACTER = 'c_money_fixture', INITIAL_WALLET = 23;
const jointFault = process.argv.find(arg => arg.startsWith('--joint-fault='))?.split('=')[1] || '';
assert(['', 'world', 'saves'].includes(jointFault), 'Use --joint-fault=world or --joint-fault=saves');
const JOURNAL = '.kromka-state-transaction.json';
const originalNodeOptions = process.env.NODE_OPTIONS;
const account = { role: 'cash', login: 'npcmoney_fixture', password: 'fixture-password-world-money',
  deviceId: 'money_fixture_device', clientInstanceId: 'money_fixture_client',
  characterId: CHARACTER, name: 'Боецcash' };
const file = name => path.join(h.DATA_DIR, name);
const read = name => JSON.parse(fs.readFileSync(file(name), 'utf8'));
const write = (name, data) => fs.writeFileSync(file(name), JSON.stringify(data), 'utf8');
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const qty = require('./lib/authoritative-quantity');
const cash = actor => qty(actor, 'silver');
const ok = (result, action) => { assert.equal(result.ok, true, `${action}: ${result.error || 'rejected'}`); return result; };
const totals = (book, source) => book.monetaryLedger.sources[source]?.totals || { issued: 0, burned: 0, transferred: 0 };
let opening;

function installJointFault() {
  if (!jointFault) return;
  // A test-only preload intercepts the real production atomic writer. It is
  // restricted to this isolated directory and only arms for a complete kill
  // intent containing both canonical-world state and the recipient reward.
  const preload = file('joint-journal-fault-preload.cjs');
  const target = file(jointFault === 'world' ? 'wasteland-sim.json' : 'saves.json');
  fs.writeFileSync(preload, `'use strict';
const fs = require('node:fs'), path = require('node:path');
const rename = fs.renameSync;
const target = ${JSON.stringify(target)}, journal = ${JSON.stringify(file(JOURNAL))};
const armed = ${JSON.stringify(file('joint-journal-fault-armed'))};
const evidence = ${JSON.stringify(file('joint-journal-fault-evidence.json'))};
const victimId = ${JSON.stringify(VICTIM)}, zoneId = ${JSON.stringify(ZONE)}, userId = ${JSON.stringify(USER)};
let blockedTransaction = '';
fs.renameSync = function (from, to) {
  if (path.resolve(String(to)) === path.resolve(target) && fs.existsSync(armed) && fs.existsSync(journal)) {
    const entry = JSON.parse(fs.readFileSync(journal, 'utf8'));
    const actor = entry.world?.worldZones?.find(zone => zone.id === zoneId)?.details?.actors?.find(row => row.id === victimId);
    const proof = actor?.monetaryBurnProof;
    if (entry.schema === 'kromka-state-transaction-v2'
      && entry.components?.includes('world') && entry.components?.includes('saves')
      && actor?.dead === true && proof?.silver === ${INITIAL_WALLET}
      && entry.world.monetaryBurnReceipts?.[proof.id]?.silver === ${INITIAL_WALLET}
      && entry.saves?.accounts?.[userId]?.marks > 0) {
      if (blockedTransaction && blockedTransaction !== entry.transactionId)
        throw new Error('Fault fixture detected overwrite of pending joint intent');
      blockedTransaction = entry.transactionId;
      const previous = fs.existsSync(evidence) ? JSON.parse(fs.readFileSync(evidence, 'utf8')) : null;
      fs.writeFileSync(evidence, JSON.stringify({ transactionId: blockedTransaction,
        components: entry.components, target: path.basename(target), attempts: (previous?.attempts || 0) + 1 }));
      const error = new Error('Isolated joint-journal replacement fault: ' + path.basename(target));
      error.code = 'EIO'; throw error;
    }
  }
  return rename.apply(this, arguments);
};
`, 'utf8');
  process.env.NODE_OPTIONS = `${originalNodeOptions || ''} --require ${JSON.stringify(preload)}`.trim();
}

function restoreNodeOptions() {
  if (originalNodeOptions === undefined) delete process.env.NODE_OPTIONS;
  else process.env.NODE_OPTIONS = originalNodeOptions;
}

function preparedKillSnapshot(rewardMarks) {
  const evidence = read('joint-journal-fault-evidence.json');
  const entry = read(JOURNAL);
  assert.equal(entry.schema, 'kromka-state-transaction-v2');
  assert.deepEqual(entry.components, ['world', 'saves']);
  assert.match(entry.transactionId, /^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$/i);
  assert.equal(evidence.transactionId, entry.transactionId, 'Pending kill intent was replaced');
  assert(evidence.attempts >= 1, 'Production replacement was not fault-injected');
  assert.equal(evidence.target, jointFault === 'world' ? 'wasteland-sim.json' : 'saves.json');
  assert.equal(entry.saves.accounts[USER].marks, rewardMarks, 'Prepared recipient reward differs from the accepted ACK');
  return entry;
}

function audit(book, stage) {
  const state = monetaryLedger.normalize(book.monetaryLedger);
  assert.deepEqual({ initializedAt: state.initializedAt, opening: state.opening }, opening, `${stage}: changed opening`);
  assert.equal(state.lastAudit.gap, 0, `${stage}: ${JSON.stringify({ gap: state.lastAudit.gap,
    custody: state.lastAudit.byCustody, totals: state.totals, unresolved: state.lastAudit.unresolved })}`);
  assert.deepEqual(state.lastAudit.unresolved, []);
  assert.equal(state.lastAudit.reconciled, true);
  assert.equal(state.lastAudit.coverageComplete, monetaryCoverage.FAMILIES.every(row => row.verified),
    `${stage}: complete custody must agree with the current reviewed source registry`);
  return state;
}

async function prepareBeforeActivation() {
  assert.equal(fs.existsSync(file('saves.json')), false, 'Fixture must precede all ledger activations');
  const now = Date.now(), password = await createPasswordHasher().hashPassword(account.password);
  const users = { users: { [account.login]: { id: USER, login: account.login,
    email: 'npcmoney_fixture@example.test', salt: password.salt, passwordHash: password.hash,
    createdAt: now, lastLoginAt: now } }, sessions: {} };
  const progress = onboarding.initialKromkaOnboarding(onboardingCatalog, { now });
  Object.assign(progress, { phase: 'complete', stepId: '', tutorialCompleted: true, missionCompleted: true,
    completedTutorialSteps: onboardingCatalog.tutorial.steps.map(row => row.id),
    completedMissionSteps: onboardingCatalog.firstMission.steps.map(row => row.id) });
  const state = { version: 4, worldRevision: 'kromka-1', zoneFrameRevision: ZONE_FRAME_REVISION, savedAt: now,
    characterProfile: { name: account.name, traits: ['trainedEye'], taggedSkills: ['lightWeapons'],
      special: {}, serverCharacterId: CHARACTER, createdAt: now,
      appearance: { schema: 'realm.character-appearance.v1', sex: 'male', hairId: 'short_crop',
        skinToneId: 'skin_03', hairColorId: 'hair_03' } },
    inventory: {}, itemRuntime: {}, equipment: { weapon: 'fists' }, storage: {}, factionStorages: {},
    skillRanks: {}, talentRanks: {}, progressionLedger: { version: 1, skillSteps: {} },
    kromkaOnboarding: progress, locationStates: {}, worldTaskAccepted: [], worldTaskRewardClaims: [],
    criticalActionLedger: [], inventoryMutationLedger: [] };
  const saves = { characters: { [USER]: { [CHARACTER]: {
    id: CHARACTER, login: account.login, createdAt: now, updatedAt: now, state,
    summary: { name: account.name, level: 1, locationId: LOCATION }
  } } }, accounts: { [USER]: { marks: 0 } } };
  h.seedCharacterState(account, { locationId: LOCATION, spawnX: 0, spawnZ: -22,
    special: { str: 4, per: 10, end: 4, cha: 4, int: 4, agi: 10, luck: 4 },
    weapon: 'laserPistol', ammoType: 'energyCell', loaded: 8, reserveAmmo: 16 }, users, saves);
  state.serverLocationContext = { locationId: LOCATION, worldZoneId: ZONE, pvpMode: 'pvp' };
  assert.equal(Number(state.inventory.silver || 0), 0);
  write('users.json', users); write('saves.json', saves);
  fs.mkdirSync(file('locations'), { recursive: true });
  write(`locations/${LOCATION}.json`, { schema: 'realm.location.v1', version: 1, id: LOCATION,
    name: 'World NPC money fixture', safe: false, pvpMode: 'pvp', noRespawn: true,
    enemyCap: 0, spawnCount: 0, map: { width: 80, depth: 80, origin: 'center' },
    ground: { preset: 'dryDirt' }, spawn: { x: 0, z: -22 }, objects: [] });
  const globalMap = JSON.parse(fs.readFileSync(path.resolve(__dirname, '../data/global-map.json'), 'utf8'));
  const sim = createWastelandSimulation({ stateFile: file('wasteland-sim.json'),
    getGlobalMap: () => globalMap, sharedRewardMarket: true });
  const actor = { id: VICTIM, side: 'attacker', faction: 'raiders', role: 'raider',
    name: 'Кошелёк', visual: 'wastelandSettler', modelKey: 'wastelandSettler',
    hp: 55, maxHp: 55, atk: 0, speed: 0.1, stationary: true, canDialogue: false,
    tx: 21, tz: 8, equipment: { weapon: 'fists' },
    inventoryVersion: 3, inventory: [{ id: 'silver', qty: INITIAL_WALLET }], loot: [] };
  const witness = (id, side, faction, tx) => ({ ...actor, id, side, faction, name: 'Свидетель',
    hp: 400, maxHp: 400, tx, tz: 31, inventory: [] });
  sim.state().worldZones.push({ id: ZONE, kind: 'battle', status: 'active',
    locationId: LOCATION, roomId: LOCATION, pvpMode: 'pvp', x: 100, y: 100,
    sourceType: 'fixture', encounterId: 'money_fixture_empty', createdHour: 0, expiresHour: 10000,
    details: { simBattle: true, realTimeBattle: true, simulationDisabled: true,
      actors: [actor, witness('money_attacker_witness', 'attacker', 'raiders', 4),
        witness('money_defender_witness', 'defender', 'uprava', 34)] } });
  sim.save(true);
  assert.equal(read('saves.json').monetaryLedger, undefined);
}

async function main() {
  try {
    await prepareBeforeActivation();
    installJointFault();
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    const initial = read('saves.json');
    opening = { initializedAt: initial.monetaryLedger.initializedAt,
      opening: structuredClone(initial.monetaryLedger.opening) };
    audit(initial, 'activation');
    assert.equal(initial.monetaryLedger.opening.byCustody.npcWallets.total, INITIAL_WALLET,
      'Initial saved canonical wallet was absent or doubled in opening');
    const loginResponse = await h.request('/api/auth/login', { method: 'POST', json: {
      login: account.login, password: account.password, deviceId: account.deviceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse' } });
    assert.equal(loginResponse.statusCode, 200);
    const login = JSON.parse(loginResponse.body);
    assert(login.ok && login.token, 'Fixture authentication failed'); account.token = login.token;
    await h.connectAndJoin(account);
    assert.equal(account.join.locationId, LOCATION); assert.equal(account.join.roomId, LOCATION);
    assert.equal(qty(account.join.self, 'silver'), 0);
    assert((account.join.self.inventory || []).every(row => row.id !== 'silver'), 'Player join exposed a currency item');
    assert.equal(account.join.combat.loaded, 8);
    let victim = account.join.worldState.enemies.find(actor => actor.name === 'Кошелёк');
    assert(victim, 'Canonical world actor did not materialize in the shared arena');
    assert(victim.hp > 0); assert.equal(cash(victim), INITIAL_WALLET);
    assert(Math.hypot(victim.x - account.join.self.x, victim.z - account.join.self.z) < 8,
      `Fixture is outside combat range: ${JSON.stringify({ player: { x: account.join.self.x, z: account.join.self.z },
        victim: { x: victim.x, z: victim.z } })}`);
    const preDeath = read('saves.json'), preWorld = read('wasteland-sim.json');
    const issuedBefore = totals(preDeath, 'reward-market').issued;
    const burnedBefore = preWorld.monetaryMetrics.burned;
    if (jointFault) fs.writeFileSync(file('joint-journal-fault-armed'), 'armed', 'utf8');
    let hit, attack;
    const shotDiagnostics = [];
    for (let attempt = 0; attempt < 24; attempt++) {
      attack = { weapon: 'laserPistol', mode: 'single', attackToken: `money-death-${attempt}`,
        enemyId: victim.id, targetX: victim.x, targetZ: victim.z,
        shotDirX: victim.x - account.join.self.x, shotDirZ: victim.z - account.join.self.z };
      hit = await h.socketAck(account.socket, 'enemyHit', attack);
      shotDiagnostics.push({ ok: hit.ok, error: hit.error, hit: hit.hit, damage: hit.damage,
        killed: hit.killed, chance: hit.chance, enemyHp: hit.enemy?.hp, loaded: hit.combat?.loaded });
      if (hit.ok && hit.killed) break;
      if (!hit.ok && /патрон|разряж|магазин/.test(hit.error || ''))
        ok(await h.socketAck(account.socket, 'reloadWeapon', { weapon: 'laserPistol' }), 'reload');
      await delay(Math.max(400, Number(hit.retryAfterMs || 0)));
      const fresh = ok(await h.socketAck(account.socket, 'requestWorldState', {}), 'refresh shot target').state;
      victim = fresh.enemies.find(actor => actor.id === victim.id);
      assert(victim && !victim.dead, 'NPC died without the verified player kill acknowledgement');
    }
    assert(hit?.ok && hit.killed, `Real player could not kill the world actor: ${JSON.stringify(shotDiagnostics)}`);
    const rewardMarks = qty(hit.self, 'silver');
    assert(rewardMarks > 0, 'PvE kill paid no actual player marks');
    assert.equal(hit.self.account.marks, rewardMarks, 'Accepted kill did not immediately credit the account before corpse pickup');
    assert((hit.self.inventory || []).every(row => row.id !== 'silver'), 'PvE reward became a backpack currency item');
    const prepared = jointFault ? preparedKillSnapshot(rewardMarks) : null;
    // Terminate with the socket still joined immediately after its committed
    // kill ACK, without waiting for periodic saves or an orderly disconnect.
    await h.stopServer(); h.closeSocket(account);
    if (jointFault) {
      assert.equal(preparedKillSnapshot(rewardMarks).transactionId, prepared.transactionId,
        'Blocked recovery overwrote the accepted kill intent before shutdown');
      assert.equal(read('saves.json').accounts[USER].marks, 0,
        'Fault did not leave a genuinely incomplete recipient-file replacement');
      const diskActor = read('wasteland-sim.json').worldZones.find(zone => zone.id === ZONE)
        .details.actors.find(actor => actor.id === VICTIM);
      assert.equal(cash(diskActor), jointFault === 'world' ? INITIAL_WALLET : 0,
        'Fault did not leave the expected incomplete world/saves pair');
    }
    const killed = prepared ? prepared.saves : read('saves.json');
    const killedWorld = prepared ? prepared.world : read('wasteland-sim.json');
    const canonical = killedWorld.worldZones.find(zone => zone.id === ZONE).details.actors.find(actor => actor.id === VICTIM);
    assert(canonical.dead); assert.equal(cash(canonical), 0);
    assert.equal(canonical.monetaryBurnProof.silver, INITIAL_WALLET);
    const proofId = canonical.monetaryBurnProof.id;
    assert.deepEqual(killedWorld.monetaryBurnReceipts[proofId], {
      actorId: VICTIM, silver: INITIAL_WALLET, reason: 'reward_conversion', walletEpoch: canonical.monetaryWalletEpoch });
    assert.equal(canonical.monetaryBurnProof.walletEpoch, canonical.monetaryWalletEpoch);
    assert.equal(killedWorld.monetaryMetrics.burned - burnedBefore, INITIAL_WALLET);
    assert.equal(totals(killed, 'world-sim').burned - totals(preDeath, 'world-sim').burned, INITIAL_WALLET);
    assert.equal(totals(killed, 'npc-wallet-reward-conversion').burned,
      totals(preDeath, 'npc-wallet-reward-conversion').burned, 'Canonical burn was also counted as a local burn');
    assert.equal(totals(killed, 'reward-market').issued - issuedBefore, rewardMarks);
    assert.equal(killed.accounts[USER].marks, rewardMarks);
    assert.equal(Number(killed.characters[USER][CHARACTER].state.inventory.silver || 0), 0);
    const rewardReceipts = Object.keys(killed.blackMarket.receipts);
    assert.equal(rewardReceipts.length - Object.keys(preDeath.blackMarket.receipts).length, 1);

    restoreNodeOptions();
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    assert.equal(fs.existsSync(file(JOURNAL)), false, 'Cold recovery did not clear the complete v2 intent');
    const restarted = read('saves.json'); audit(restarted, 'immediate kill restart');
    assert.equal(restarted.accounts[USER].marks, rewardMarks);
    assert.deepEqual(totals(restarted, 'reward-market'), totals(killed, 'reward-market'));
    assert.equal(read('wasteland-sim.json').monetaryMetrics.burned, killedWorld.monetaryMetrics.burned);
    await h.connectAndJoin(account);
    assert.equal(qty(account.join.self, 'silver'), rewardMarks);
    const body = account.join.worldState.enemies.find(actor => actor.name === 'Кошелёк');
    assert(!body || body.dead, 'Restart resurrected the killed canonical actor');
    if (body) assert.equal(cash(body), 0, 'Restart restored a spent canonical wallet');
    // Repeated actual refresh/snapshot synchronization cannot consume the
    // same burn proof or reward again, even if the dead actor is materialized.
    for (let iteration = 0; iteration < 3; iteration++)
      ok(await h.socketAck(account.socket, 'requestWorldState', {}), 'repeat world sync');
    h.closeSocket(account); await delay(350); await h.stopServer();
    const synced = read('saves.json'), syncedWorld = read('wasteland-sim.json');
    assert.equal(synced.accounts[USER].marks, rewardMarks);
    assert.deepEqual(totals(synced, 'reward-market'), totals(killed, 'reward-market'));
    assert.equal(syncedWorld.monetaryMetrics.burned, killedWorld.monetaryMetrics.burned);
    assert.deepEqual(syncedWorld.monetaryBurnReceipts[proofId], killedWorld.monetaryBurnReceipts[proofId]);
    assert.equal(cash(syncedWorld.worldZones.find(zone => zone.id === ZONE).details.actors.find(actor => actor.id === VICTIM)), 0);
    await h.startServer(); audit(read('saves.json'), 'repeated sync restart');
    console.log('World NPC money network OK' + (jointFault ? ` (joint replacement fault: ${jointFault})` : '')
      + ': saved wallet23 present once in first opening, real shared-room player kill, one reward payment, canonical inventory0 with durable burn23 receipt, abrupt restart before periodic save, repeated real sync/restart without reissue or double burn, audited gap0.'
      + (jointFault ? ' Accepted v2 intent survived blocked file replacement; cold recovery completed world+saves and cleared the journal.'
        : ' Cross-file fault recovery is checked separately with --joint-fault=world|saves.'));
  } finally {
    restoreNodeOptions();
    h.closeSocket(account); await h.stopServer(); h.cleanupSync();
  }
}
main().catch(error => {
  console.error(error.stack || error);
  const logs = h.serverLogs().trim(); if (logs) console.error(logs.slice(-3000));
  process.exitCode = 1;
});
