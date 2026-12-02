#!/usr/bin/env node
'use strict';

// Real Socket.IO tool drop/transfer during an already-started gather cycle.
// Accounts, saves and two small authored fixtures exist only in guarded DATA_DIR.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const crypto = require('node:crypto');
const childProcess = require('node:child_process');
const ROOT = path.resolve(__dirname, '..');
process.env.COMBAT_RUNTIME_TMPDIR ||= path.join(ROOT, 'Logs', 'game-quality-goal', 'owned-server-temp');
process.env.COMBAT_RUNTIME_PORT = '0';
const h = require('./check-combat-runtime');
const quantity = require('./lib/authoritative-quantity');
const tiers = require('../src/server/kromka-tiers');
const gathering = require('../src/server/gathering');
const { sanitizeKromkaOnboarding } = require('../src/server/kromka-onboarding');
const onboarding = require('../data/kromka/onboarding.json');
const { config, itemCatalog } = tiers.readTieredCatalogs(path.join(ROOT, 'data'));
assert.equal(itemCatalog.items.find(row => row.id === 'pickaxeT1')?.tier, 1);
assert.equal(itemCatalog.items.find(row => row.id === 'pickaxe')?.tier, 2);
const NODE = 'depot_scrap_01', T1 = 'toolLifetimeT1', T2 = 'toolLifetimeT2';
const accounts = {}, children = [], cases = [];
const wait = ms => new Promise(resolve => setTimeout(resolve, ms));
const digest = file => crypto.createHash('sha256').update(fs.readFileSync(file)).digest('hex');
const reportPath = process.env.GATHER_TOOL_LIFETIME_REPORT || path.join(ROOT, 'Logs', 'game-quality-goal',
  `gather-tool-lifetime-${Date.now()}-${crypto.randomUUID()}.json`);
const report = { schema: 'roa.gatherToolLifetimeNetwork.v1', status: 'RUNNING', node: process.version,
  tempDataDirectory: h.DATA_DIR, requestedPort: 0, cases, ownedChildren: children,
  sourceHashesBefore: Object.fromEntries(['server.js', 'src/server/gathering.js', 'tools/check-gather-tool-lifetime-network.js']
    .map(file => [file, digest(path.join(ROOT, file))])), scope: 'Inventory-tool lifecycle only; not all resource placement/respawn/field-kit lifetime or client acceptance.' };
const realSpawn = childProcess.spawn;
childProcess.spawn = function (file, args, options) {
  const proc = realSpawn.call(this, file, args, options);
  if (args.includes(path.join(ROOT, 'server.js')) && options?.env?.DATA_DIR === h.DATA_DIR) {
    const row = { pid: proc.pid, executable: file, server: path.join(ROOT, 'server.js'), dataDirectory: h.DATA_DIR };
    children.push(row); proc.once('exit', (code, signal) => Object.assign(row, { exitCode: code, signal, exited: true }));
  }
  return proc;
};
const persistReport = () => { fs.mkdirSync(path.dirname(reportPath), { recursive: true }); fs.writeFileSync(reportPath, JSON.stringify(report, null, 2) + '\n'); };
const self = async account => (await h.socketAck(account.socket, 'state', { profileOnly: true })).self;
const worldNode = async account => {
  const result = await h.socketAck(account.socket, 'requestWorldState', { reason: 'tool-lifetime-proof' });
  assert.equal(result.ok, true); return result.state.resources.find(row => row.id === NODE);
};
const start = account => h.socketAck(account.socket, 'startGather', { id: NODE });
const harvest = (account, extra = {}) => h.socketAck(account.socket, 'harvestResource', { id: NODE, ...extra });
const stop = account => h.socketAck(account.socket, 'stopGather', {});
const summary = state => ({ ore: itemCatalog.items.filter(row => row.tierGroup === 'ore').reduce((sum, row) => sum + quantity(state, row.id), 0),
  pickaxeT1: quantity(state, 'pickaxeT1'), pickaxe: quantity(state, 'pickaxe'),
  xp: Number(state?.xp || 0), profession: (state?.professions || []).find(row => row.id === 'gatherMetal')?.xp || 0,
  conditions: state?.itemConditions || {} });

async function setup() {
  const health = await h.startServer(); assert.equal(health.ok, true);
  const suffix = crypto.randomBytes(4).toString('hex');
  for (const role of ['owner', 'receiver', 'downgrade']) {
    accounts[role] = await h.registerAccount(`tool${role}`, suffix);
    await h.connectAndJoin(accounts[role]); h.closeSocket(accounts[role]);
  }
  await wait(200); await h.stopServer();
  const source = JSON.parse(fs.readFileSync(path.join(ROOT, 'data', 'locations', 'oldDepot.json'), 'utf8'));
  const node = source.objects.find(row => row.id === NODE); assert(node);
  fs.mkdirSync(path.join(h.DATA_DIR, 'locations'), { recursive: true });
  for (const [id, tier] of [[T1, 1], [T2, 2]]) {
    const fixture = { ...source, id, name: 'Owned gathering tool-lifetime fixture', tier, safe: false,
      pvpMode: 'pvpFullDrop', anomalyDensity: 0, objects: [{ ...node, resourceType: 'ore', tags: ['resource', 'ore'] }] };
    for (const key of ['worldSiteId', 'siteId', 'privateInstance', 'pveArea']) delete fixture[key];
    fs.writeFileSync(path.join(h.DATA_DIR, 'locations', id + '.json'), JSON.stringify(fixture));
  }
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json'), 'utf8'));
  const saves = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'saves.json'), 'utf8'));
  for (const [role, account] of Object.entries(accounts)) {
    h.seedCharacterState(account, { locationId: role === 'downgrade' ? T2 : T1, spawnX: role === 'receiver' ? 2 : 1, spawnZ: 11,
      special: { str: 10, per: 5, end: 5, cha: 5, int: 5, agi: 10, luck: 5 } }, users, saves);
    const state = saves.characters[users.users[account.login].id][account.characterId].state;
    state.inventory = role === 'owner' ? { pickaxe: 1 } : role === 'receiver' ? { pickaxeT1: 2 } : { pickaxeT1: 1, pickaxe: 1 };
    state.equipment = { weapon: 'fists', offhand: '', armor: '', helmet: '', boots: '', backpack: '', artifactBelt: '' };
    state.itemRuntime = {}; state.professionXp = {}; state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
    state.player.itemConditions = { pickaxeT1: 100, pickaxe: 100 };
    state.kromkaOnboarding = sanitizeKromkaOnboarding({ ...state.kromkaOnboarding, phase: 'complete', tutorialCompleted: true, missionCompleted: true,
      completedTutorialSteps: onboarding.tutorial.steps.map(row => row.id), completedMissionSteps: onboarding.firstMission.steps.map(row => row.id) }, onboarding);
  }
  fs.writeFileSync(path.join(h.DATA_DIR, 'saves.json'), JSON.stringify(saves));
  await h.startServer(); report.baseUrl = h.baseUrl(); report.healthStatusCode = (await h.request('/health')).statusCode;
  assert.equal(report.healthStatusCode, 200);
  for (const account of Object.values(accounts)) { await h.connectAndJoin(account); assert.equal(account.socket.connected, true); }
  report.realSocketClients = 3;
  report.initialPlayers = Object.fromEntries(Object.entries(accounts).map(([role, account]) => [role,
    { room: account.join.roomId, self: summary(account.join.self), resource: account.join.worldState.resources.find(row => row.id === NODE) }]));
}

async function missingTool(account, label) {
  const before = summary(await self(account)), resource = await worldNode(account);
  const began = await start(account); assert.equal(began.ok, true); assert.equal(began.tool?.id, 'pickaxe', JSON.stringify(began));
  assert.equal(began.cycleMs, gathering.gatherCycleMs(config, resource.tier, 2));
  const dropped = await h.socketAck(account.socket, 'dropItem', { itemId: 'pickaxe', qty: 1 });
  assert.equal(dropped.ok, true); assert.equal(quantity(dropped.self, 'pickaxe'), 0);
  const afterDrop = summary(await self(account));
  await wait(began.cycleMs + 40);
  const result = await harvest(account, { toolAvailable: true, toolId: 'pickaxe', cycleMs: 1, inventory: { pickaxe: 99 } });
  const after = summary(await self(account)), nextResource = await worldNode(account);
  const row = { name: label, status: 'OBSERVED', fastCycleMs: began.cycleMs, nodeHpBefore: resource.hp, nodeHpAfter: nextResource.hp,
    before, afterDrop, after, actualHarvest: result.ok ? { ok: true, item: result.item, xp: result.xp, profession: result.profession } : result };
  cases.push(row); persistReport();
  assert.equal(result.ok, false, 'Removed helping tool still granted its accelerated cycle');
  assert.equal(result.stop, true); assert.equal(result.reason, 'tool_missing');
  assert.equal(nextResource.hp, resource.hp, 'Refusal spent a resource charge');
  assert.equal(after.ore, afterDrop.ore); assert.equal(after.xp, afterDrop.xp); assert.equal(after.profession, afterDrop.profession);
  assert.deepEqual(after.conditions, afterDrop.conditions, 'Refusal wore missing/fallback tool');
  const replay = await harvest(account); assert.equal(replay.ok, false); assert.equal(replay.stop, true);
  row.status = 'PASS'; return dropped.bag;
}

async function complete(account, label, expectedCycle, expectedWorn) {
  const began = await start(account); assert.equal(began.ok, true); assert.equal(began.cycleMs, expectedCycle);
  const before = summary(await self(account)), resource = await worldNode(account);
  await wait(expectedCycle + 40); const result = await harvest(account); assert.equal(result.ok, true, JSON.stringify(result));
  const after = summary(result.self), nextResource = await worldNode(account);
  assert.equal(itemCatalog.items.find(row => row.id === result.item.id)?.tier, resource.tier, 'Yield must match the actual node tier');
  assert.equal(nextResource.hp, resource.hp - 1); assert.equal(after.ore - before.ore, result.item.qty);
  if (expectedWorn) assert(after.conditions[expectedWorn] < before.conditions[expectedWorn]);
  else assert.deepEqual(after.conditions, before.conditions, 'Unhelping lower-tier tool/bare hands acquired wear');
  await stop(account); cases.push({ name: label, status: 'PASS', cycleMs: expectedCycle, before, after, item: result.item });
}

async function main() {
  let failure;
  try {
    await setup();
    const bag = await missingTool(accounts.owner, 'last-helping-tool-drop-cancels-cycle');
    await complete(accounts.owner, 'fresh-bare-hands-uses-base-cycle', gathering.gatherCycleMs(config, 1, 0), '');
    await missingTool(accounts.downgrade, 'helping-tool-dropped-with-lower-tier-fallback-cancels-old-speed');
    await complete(accounts.downgrade, 'lower-tier-tool-starts-base-cycle-without-wear', gathering.gatherCycleMs(config, 2, 1), '');
    const before = summary(await self(accounts.receiver));
    const began = await start(accounts.receiver); assert.equal(began.ok, true); assert.equal(began.tool.id, 'pickaxeT1');
    const dropped = await h.socketAck(accounts.receiver.socket, 'dropItem', { itemId: 'pickaxeT1', qty: 1 });
    assert.equal(dropped.ok, true); assert.equal(quantity(dropped.self, 'pickaxeT1'), 1);
    const transferred = await h.socketAck(accounts.receiver.socket, 'lootWorldContainer', { containerId: bag.id, mode: 'all', requestId: 'tool_lifetime_transfer' });
    assert.equal(transferred.ok, true, JSON.stringify(transferred)); assert.equal(quantity(transferred.self, 'pickaxe'), 1);
    await wait(began.cycleMs + 40); const received = await harvest(accounts.receiver); assert.equal(received.ok, true);
    const after = summary(received.self); assert(after.conditions.pickaxeT1 < before.conditions.pickaxeT1);
    assert.equal(after.conditions.pickaxe, before.conditions.pickaxe, 'New better tool replaced/wore the bound original tool');
    assert.equal(after.ore - before.ore, received.item.qty);
    const early = await harvest(accounts.receiver); assert.equal(early.ok, false); assert.equal(early.reason, 'early');
    await stop(accounts.receiver);
    cases.push({ name: 'one-of-two-copy-drop-and-better-tool-transfer-retains-original-bound-cycle-wear', status: 'PASS', before, after,
      transferredTool: 'pickaxe', fastCycleMs: began.cycleMs, earlyReplayRefused: true });
    report.status = 'PASS_REAL_SERVER_INVENTORY_TOOL_LIFETIME_ONLY';
  } catch (error) { failure = error; report.status = 'FAIL'; report.error = error.stack; }
  finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await wait(250); await h.stopServer();
    report.serverLogTail = h.serverLogs().slice(-5000);
    report.ownedChildrenAllExited = children.length > 0 && children.every(row => row.exited === true);
    if (!report.ownedChildrenAllExited) { failure ||= new Error('An owned server child remains'); report.status = 'FAIL'; }
    h.cleanupSync(); report.tempDataRemoved = !fs.existsSync(h.DATA_DIR);
    childProcess.spawn = realSpawn;
    report.sourceHashesAfter = Object.fromEntries(Object.keys(report.sourceHashesBefore).map(file => [file, digest(path.join(ROOT, file))]));
    assert.deepEqual(report.sourceHashesAfter, report.sourceHashesBefore, 'Source changed while actual server was running');
    persistReport(); console.log(JSON.stringify({ status: report.status, reportPath, cases: cases.length, ownedChildrenAllExited: report.ownedChildrenAllExited,
      tempDataRemoved: report.tempDataRemoved, node: process.version }));
  }
  if (failure) throw failure;
}
main().catch(error => { console.error(error.message); process.exitCode = 1; });
