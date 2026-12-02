#!/usr/bin/env node
'use strict';

// Execute production mutators. The VM exposes private autonomous operations and
// injects a failed disk write; no business rule or economic balance is mocked.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js');
const moduleRequire = createRequire(modulePath);
const realUtils = moduleRequire('./wasteland-sim-utils');
const copy = value => JSON.parse(JSON.stringify(value));
const map = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', x: 10, y: 10, label: 'Ключи' }
] };
const parent = fs.realpathSync(os.tmpdir());
const temporary = fs.mkdtempSync(path.join(parent, 'roa-world-money-'));
let failWrites = false;
let source = fs.readFileSync(modulePath, 'utf8');
source = source.replace('state: () => state', `state: () => state,
  privateOperations: { takeWorldStockpile, completeSiteSupportArrival, deleteWorldParty,
    applyExpiredWorldTaskConsequences, reformDestroyedParties, retireWorldCaravans }`);
const mod = { exports: {} };
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${source}\n})`, {
  filename: modulePath
})(id => id === './wasteland-sim-utils' ? { ...realUtils, writeJsonAtomic(...args) {
  if (failWrites) throw new Error('Injected isolated atomic-write failure');
  return realUtils.writeJsonAtomic(...args);
} } : moduleRequire(id), mod, mod.exports, modulePath, path.dirname(modulePath));
const create = name => mod.exports.createWastelandSimulation({
  stateFile: path.join(temporary, `${name}.json`), getGlobalMap: () => map,
  worldSimulationConfig: {}, sharedRewardMarket: true,
  itemIds: new Set(['silver', 'water', 'ore', 'scrap'])
});
const metrics = sim => copy(sim.state().monetaryMetrics);
const treasury = site => site.stockpile.silver + Object.values(site.retailMarkets || {})
  .reduce((sum, market) => sum + market.caps, 0);
const actorMoney = actor => (actor.inventory || []).filter(row => row.id === 'silver')
  .reduce((sum, row) => sum + row.qty, 0);
const actor = (id, extra = {}) => ({ id, faction: 'uprava', role: 'guard', hp: 60, maxHp: 60, ...extra });
const zone = (id, actors) => ({ id, kind: 'battle', status: 'active', x: 10, y: 10,
  locationId: 'randomAshGrove', details: { simBattle: true, actors } });

try {
  const sim = create('retail'), state = sim.state(), site = state.sites.settlement;
  assert.deepEqual(metrics(sim), { issued: 0, burned: 0, transferred: 0 });
  site.stockpile = { silver: 1000, water: 20 };
  const before = treasury(site);
  const offer = sim.applyTraderSupply('test', { caps: 50, stock: [{ id: 'water', qty: 4, price: 6 }] },
    { siteId: site.id, role: 'trader' });
  assert(offer.caps > 0 && offer.caps <= 1000);
  assert.equal(treasury(site), before, 'Restocking a cash target issued currency');
  assert.deepEqual(metrics(sim), { issued: 0, burned: 0, transferred: offer.caps });
  const quoted = metrics(sim);
  sim.applyTraderSupply('test', { caps: 50, stock: [{ id: 'water', qty: 4, price: 6 }] },
    { siteId: site.id, role: 'trader' });
  assert.deepEqual(metrics(sim), quoted, 'An unchanged quote repeated a transfer');
  let wallet = 200;
  const combined = wallet + treasury(site);
  const purchase = sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey,
    buys: [{ id: 'water', qty: 1 }], silverDelta: 6 });
  assert(purchase.ok); wallet -= 6;
  assert.equal(wallet + treasury(site), combined);
  assert.equal(metrics(sim).transferred, quoted.transferred + 6);
  const sale = sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey,
    sells: [{ id: 'water', qty: 1 }], silverDelta: -3 });
  assert(sale.ok); wallet += 3;
  assert.equal(wallet + treasury(site), combined);
  assert.deepEqual(metrics(sim), { issued: 0, burned: 0, transferred: quoted.transferred + 9 });
  let previous = copy(state);
  assert.equal(sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey,
    buys: [{ id: 'water', qty: 999 }], silverDelta: 6 }).ok, false);
  assert.deepEqual(copy(state), previous, 'Rejected stock mutation changed owning state/heads');
  assert.equal(sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey,
    silverDelta: -Number.MAX_SAFE_INTEGER }).ok, false);
  assert.deepEqual(copy(state), previous);
  for (const value of [1.5, Infinity, NaN, Number.MAX_SAFE_INTEGER + 1]) {
    assert.throws(() => sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey, silverDelta: value }), /Invalid/);
    assert.deepEqual(copy(state), previous);
  }
  state.monetaryMetrics.transferred = Number.MAX_SAFE_INTEGER;
  previous = copy(state);
  assert.throws(() => sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey,
    sells: [{ id: 'water', qty: 1 }], silverDelta: -1 }), /safe integer/);
  assert.deepEqual(copy(state), previous, 'Counter overflow mutated cash/stock before failing');
  state.monetaryMetrics.transferred = quoted.transferred + 9;
  previous = copy(state);
  failWrites = true;
  assert.throws(() => sim.applyRetailTransaction(site.id, { marketKey: offer.marketKey,
    sells: [{ id: 'water', qty: 1 }], silverDelta: -1 }), /atomic-write/);
  failWrites = false;
  assert.deepEqual(copy(state), previous, 'Failed world write did not restore cash, stock and counters');
  assert.throws(() => sim.reset(), /administrative monetary epoch/);
  assert.deepEqual(copy(state), previous, 'Reset silently discarded cumulative heads');
  sim.save(true);
  const resumed = create('retail');
  assert.deepEqual(metrics(resumed), metrics(sim));
  assert.equal(treasury(resumed.state().sites.settlement), treasury(site));

  const migration = create('bootstrap'), migratedSite = migration.state().sites.settlement;
  migratedSite.stockpile = { silver: 10, water: 10 };
  const first = migration.applyTraderSupply('migrate', { caps: 1, stock: [] }, { siteId: migratedSite.id });
  const legacy = migratedSite.retailMarkets[first.marketKey];
  legacy.caps = 117; legacy.bootstrapVersion = 0; migratedSite.stockpile.silver = 10;
  const migrationHead = metrics(migration), migrationTotal = treasury(migratedSite);
  const restored = migration.applyTraderSupply('migrate', { caps: 0, stock: [] }, { siteId: migratedSite.id });
  assert.equal(treasury(migratedSite), migrationTotal, 'Retail bootstrap lost its actual previous cash');
  assert.equal(metrics(migration).transferred - migrationHead.transferred, 117 + restored.caps);
  assert.equal(metrics(migration).issued, migrationHead.issued);
  migration.save(true);
  const restarted = create('bootstrap');
  assert.equal(treasury(restarted.state().sites.settlement), migrationTotal);
  assert.deepEqual(metrics(restarted), metrics(migration));
  const empty = create('empty'), emptySite = empty.state().sites.settlement;
  emptySite.stockpile = { silver: 0 }; emptySite.retailMarkets = {};
  assert.equal(empty.applyTraderSupply('none', { caps: 500, stock: [] }, { siteId: emptySite.id }).caps, 0);
  assert.deepEqual(metrics(empty), { issued: 0, burned: 0, transferred: 0 });

  const births = create('births'), bornState = births.state();
  const born = births.upsertWorldZone(zone('fresh', [actor('unique_guard')]));
  const seeded = actorMoney(born.details.actors[0]);
  assert(seeded > 0);
  assert.equal(metrics(births).issued, seeded, 'Actual first world actor insertion lacked provenance');
  born.details.actors[0].inventory = [{ id: 'silver', qty: 1 }];
  const alias = births.upsertWorldZone(zone('fresh', [actor('unique_guard')]));
  assert.equal(actorMoney(alias.details.actors[0]), 1, 'Template rematerialized a spent purse');
  assert.equal(metrics(births).issued, seeded, 'Same active actor was issued twice');
  bornState.parties.walletAlias = { id: 'walletAlias', kind: 'patrol', faction: 'uprava',
    hp: 60, homeSiteId: 'settlement', x: 10, y: 10,
    actorSnapshots: [copy(alias.details.actors[0])] };
  const secondAlias = births.upsertWorldZone(zone('alias', [actor('unique_guard')]));
  assert.equal(actorMoney(secondAlias.details.actors[0]), 1);
  assert.equal(metrics(births).issued, seeded, 'Party↔zone mirror was a second source');
  births.upsertWorldZone(zone('empty_current', [actor('already_spent', { inventory: [], inventoryVersion: 1 })]));
  births.upsertWorldZone(zone('saved_scalar', [actor('scalar', { caps: 17, inventoryVersion: 0 })]));
  assert.equal(metrics(births).issued, seeded, 'Known saved scalar/empty current purse was reissued');
  bornState.worldZones.push(zone('missing_legacy', [actor('legacy_missing')]));
  bornState.monetaryMetrics.futureCounter = 42;
  births.save(true);
  const restoreBirths = create('births');
  assert.deepEqual(metrics(restoreBirths), metrics(births));
  assert.equal(actorMoney(restoreBirths.state().worldZones.find(row => row.id === 'fresh').details.actors[0]), 1);
  assert.equal(actorMoney(restoreBirths.state().worldZones.find(row => row.id === 'saved_scalar').details.actors[0]), 17);
  assert.equal(actorMoney(restoreBirths.state().worldZones.find(row => row.id === 'missing_legacy').details.actors[0]), 0);
  assert(restoreBirths.state().monetaryDiagnostics.some(row => row.code === 'legacy_actor_wallet_unproven'));
  restoreBirths.save(true);
  assert.deepEqual(metrics(create('births')), metrics(restoreBirths), 'Second restart repeated source issuance');
  const savedPath = path.join(temporary, 'births.json'), saved = JSON.parse(fs.readFileSync(savedPath, 'utf8'));
  delete saved.sites.settlement;
  fs.writeFileSync(savedPath, JSON.stringify(saved), 'utf8');
  assert.equal(create('births').state().sites.settlement.stockpile.silver, 0,
    'A missing persistent site was replenished with default starting money');

  const losses = create('losses'), lossState = losses.state(), ops = losses.privateOperations;
  const pile = { silver: 25, ore: 15 };
  assert.deepEqual(copy(ops.takeWorldStockpile(pile, { silver: 80, ore: 2 })), { silver: 25, ore: 2 });
  assert.equal(pile.silver, 0); assert.equal(metrics(losses).burned, 25);
  ops.takeWorldStockpile(pile, { silver: 80 });
  assert.equal(metrics(losses).burned, 25, 'Empty stockpile loss burned a requested notional amount');
  const support = { id: 'support', kind: 'support', faction: 'uprava', supportSiteId: 'settlement',
    homeSiteId: 'settlement', cargo: { silver: 8, water: 2 }, supportWorkers: [], members: 1 };
  lossState.parties.support = support;
  const supportSite = lossState.sites.settlement, supportBefore = supportSite.stockpile.silver;
  assert(ops.completeSiteSupportArrival(support, supportSite));
  assert.equal(supportSite.stockpile.silver, supportBefore + 8);
  assert.equal(metrics(losses).transferred, 8);
  assert.equal(ops.completeSiteSupportArrival(support, supportSite), false, 'Support arrival could deposit the same cargo again');
  lossState.parties.expiring = { id: 'expiring', kind: 'caravan', cargo: { silver: 100, ore: 30 },
    members: 3, strength: 50, homeSiteId: 'settlement' };
  const expiryHead = metrics(losses).burned;
  ops.applyExpiredWorldTaskConsequences({ id: 'escort', type: 'escort_caravan', partyId: 'expiring', priority: 2 });
  assert.equal(lossState.parties.expiring.cargo.silver, 80);
  assert.equal(metrics(losses).burned - expiryHead, 20);
  lossState.parties.expiring.inventory = [{ id: 'silver', qty: 7 }];
  const deletionHead = metrics(losses).burned;
  assert(ops.deleteWorldParty('expiring'));
  assert.equal(metrics(losses).burned - deletionHead, 87);
  assert.equal(ops.deleteWorldParty('expiring'), false);
  assert.equal(metrics(losses).burned - deletionHead, 87);
  const held = actor('held_alias', { inventory: [{ id: 'silver', qty: 9 }], inventoryVersion: 1 });
  losses.upsertWorldZone(zone('holds', [held]));
  lossState.parties.snapshotAlias = { id: 'snapshotAlias', inventory: [], cargo: {}, actorSnapshots: [copy(held)] };
  const aliasHead = metrics(losses).burned;
  assert(ops.deleteWorldParty('snapshotAlias'));
  assert.equal(metrics(losses).burned, aliasHead, 'Removing a party mirror burned the active zone purse');
  losses.save(true);
  assert.deepEqual(metrics(create('losses')), metrics(losses));

  const death = create('death'), deathState = death.state();
  const cashActor = actor('proof_guard', { side: 'defender', inventory: [{ id: 'silver', qty: 17 }], inventoryVersion: 1 });
  const proofZone = death.upsertWorldZone(zone('proof_zone', [cashActor,
    actor('living_defender', { side: 'defender', inventory: [], inventoryVersion: 1 }),
    actor('living_attacker', { side: 'attacker', inventory: [], inventoryVersion: 1 })]));
  death.upsertWorldZone(zone('proof_alias', [copy(cashActor)]));
  deathState.parties.proofParty = { id: 'proofParty', kind: 'patrol', faction: 'uprava',
    homeSiteId: 'settlement', actorSnapshots: [copy(cashActor)], cargo: {}, inventory: [] };
  death.save(true);
  const proof = { id: 'test_world_death_1', silver: 17, reason: 'reward_conversion' };
  const snapshot = { actorId: cashActor.id, hp: 0, dead: true, inventory: [], inventoryVersion: 1,
    monetaryBurnProof: proof };
  assert(death.syncBattleZoneActors({ worldZoneId: proofZone.id, actors: [snapshot] }));
  assert.equal(metrics(death).burned, 17);
  assert.deepEqual(death.monetaryBurnReceipt(proof.id), { actorId: cashActor.id,
    walletEpoch: proofZone.details.actors.find(row => row.id === cashActor.id).monetaryWalletEpoch,
    silver: 17, reason: proof.reason });
  for (const holder of [deathState.parties.proofParty.actorSnapshots[0],
    ...deathState.worldZones.filter(row => ['proof_zone', 'proof_alias'].includes(row.id))
      .flatMap(row => row.details.actors).filter(row => row.id === cashActor.id)]) assert.equal(actorMoney(holder), 0);
  const durable = JSON.parse(fs.readFileSync(path.join(temporary, 'death.json'), 'utf8'));
  assert.equal(durable.monetaryMetrics.burned, 17, 'Accepted proof head was not saved with its purse');
  assert.equal(actorMoney(durable.worldZones.find(row => row.id === proofZone.id).details.actors[0]), 0);
  assert.deepEqual(durable.monetaryBurnReceipts[proof.id], death.monetaryBurnReceipt(proof.id));
  const replayHead = metrics(death);
  death.syncBattleZoneActors({ worldZoneId: proofZone.id, actors: [snapshot] });
  assert.deepEqual(metrics(death), replayHead);
  const afterDeathRestart = create('death');
  assert.deepEqual(metrics(afterDeathRestart), replayHead);
  afterDeathRestart.syncBattleZoneActors({ worldZoneId: proofZone.id, actors: [snapshot] });
  assert.deepEqual(metrics(afterDeathRestart), replayHead, 'Restart repeated a consumed burn receipt');
  const view = afterDeathRestart.monetaryBurnReceipt(proof.id); view.silver = 999;
  assert.equal(afterDeathRestart.monetaryBurnReceipt(proof.id).silver, 17);

  const unproven = actor('unproven_guard', { side: 'defender', inventory: [{ id: 'silver', qty: 11 }], inventoryVersion: 1 });
  afterDeathRestart.upsertWorldZone(zone('unproven_zone', [unproven,
    actor('unproven_defender', { side: 'defender', inventory: [], inventoryVersion: 1 }),
    actor('unproven_attacker', { side: 'attacker', inventory: [], inventoryVersion: 1 })]));
  afterDeathRestart.syncBattleZoneActors({ worldZoneId: 'unproven_zone', actors: [{ actorId: unproven.id,
    inventory: [], inventoryVersion: 1, hp: 60 }] });
  assert.deepEqual(metrics(afterDeathRestart), replayHead, 'An inventory delta without proof was inferred as a burn');
  const mismatch = actor('mismatched_guard', { side: 'defender', inventory: [{ id: 'silver', qty: 12 }], inventoryVersion: 1 });
  afterDeathRestart.upsertWorldZone(zone('mismatch_zone', [mismatch,
    actor('mismatch_defender', { side: 'defender', inventory: [], inventoryVersion: 1 }),
    actor('mismatch_attacker', { side: 'attacker', inventory: [], inventoryVersion: 1 })]));
  afterDeathRestart.syncBattleZoneActors({ worldZoneId: 'mismatch_zone', actors: [{ actorId: mismatch.id,
    inventory: [], inventoryVersion: 1, hp: 0, dead: true,
    monetaryBurnProof: { id: 'wrong_amount', silver: 9, reason: 'reward_conversion' } }] });
  assert.equal(afterDeathRestart.monetaryBurnReceipt('wrong_amount'), null);
  assert.equal(actorMoney(afterDeathRestart.state().worldZones.find(row => row.id === 'mismatch_zone').details.actors[0]), 12);
  assert(afterDeathRestart.state().monetaryDiagnostics.some(row => row.code === 'actor_burn_wallet_mismatch'));
  assert.deepEqual(metrics(afterDeathRestart), replayHead);
  afterDeathRestart.syncBattleZoneActors({ worldZoneId: 'mismatch_zone', actors: [{ actorId: mismatch.id,
    inventory: [], inventoryVersion: 1, hp: 0, dead: true, monetaryBurnProof: proof }] });
  assert.equal(actorMoney(afterDeathRestart.state().worldZones.find(row => row.id === 'mismatch_zone').details.actors[0]), 12);
  assert(afterDeathRestart.state().monetaryDiagnostics.some(row => row.code === 'actor_burn_receipt_conflict'));
  assert.deepEqual(metrics(afterDeathRestart), replayHead, 'A nonce owned by another actor was accepted');

  const pendingActor = actor('pending_guard', { side: 'defender', inventory: [{ id: 'silver', qty: 19 }], inventoryVersion: 1 });
  afterDeathRestart.upsertWorldZone(zone('failed_death', [pendingActor,
    actor('pending_defender', { side: 'defender', inventory: [], inventoryVersion: 1 }),
    actor('pending_attacker', { side: 'attacker', inventory: [], inventoryVersion: 1 })]));
  afterDeathRestart.save(true);
  const failedPrevious = copy(afterDeathRestart.state());
  const failedProof = { id: 'failed_death_proof', silver: 19, reason: 'reward_conversion' };
  const failedSnapshot = { actorId: pendingActor.id, inventory: [], inventoryVersion: 1, hp: 0,
    dead: true, monetaryBurnProof: failedProof };
  failWrites = true;
  assert.throws(() => afterDeathRestart.syncBattleZoneActors({ worldZoneId: 'failed_death', actors: [failedSnapshot] }), /atomic-write/);
  failWrites = false;
  assert.deepEqual(copy(afterDeathRestart.state()), failedPrevious, 'Failed death save did not restore the complete world draft');
  assert.equal(afterDeathRestart.monetaryBurnReceipt(failedProof.id), null);
  afterDeathRestart.state().monetaryMetrics.burned = Number.MAX_SAFE_INTEGER;
  const overflowPrevious = copy(afterDeathRestart.state());
  assert.throws(() => afterDeathRestart.syncBattleZoneActors({ worldZoneId: 'failed_death', actors: [failedSnapshot] }), /safe integer/);
  assert.deepEqual(copy(afterDeathRestart.state()), overflowPrevious, 'Failed burn preflight removed a purse/registered a receipt');
  afterDeathRestart.state().monetaryMetrics.burned = replayHead.burned;
  assert(afterDeathRestart.syncBattleZoneActors({ worldZoneId: 'failed_death', actors: [failedSnapshot] }));
  assert.equal(metrics(afterDeathRestart).burned, replayHead.burned + 19);

  const meeting = create('meeting');
  meeting.upsertWorldZone({ ...zone('ordinary_meeting', []), details: { partyEncounter: true, actors: [
    actor('meeting_guard', { side: 'defender', inventory: [{ id: 'silver', qty: 7 }], inventoryVersion: 1 })
  ] } });
  assert(meeting.syncOnsitePartyActors({ worldZoneId: 'ordinary_meeting', actors: [{ actorId: 'meeting_guard',
    inventory: [], inventoryVersion: 1, hp: 0, dead: true,
    monetaryBurnProof: { id: 'meeting_death', silver: 7, reason: 'reward_conversion' } }] }));
  assert.equal(metrics(meeting).burned, 7, 'An ordinary party encounter could not settle its persistent purse');
  assert.equal(create('meeting').monetaryBurnReceipt('meeting_death').silver, 7);

  console.log('World monetary metrics OK: safe cumulative heads/restart, finite retail and bootstrap cash, actual trade legs and rollback, explicit reset epoch, canonical actor issuance/restore/aliases, no treasury remint, stockpile/escort burns, support once, party deletion, death proof/nonce/alias settlement with same-file durability and complete rollback, replay/restart, mismatches rejected, no-proof delta remains a transfer, ordinary party meetings. Cross-file wallet commits and remaining autonomous lifecycle paths are separate contracts.');
} finally {
  failWrites = false;
  const resolved = path.resolve(temporary);
  if (path.dirname(resolved) !== parent || !path.basename(resolved).startsWith('roa-world-money-'))
    throw new Error('Unexpected isolated test cleanup path');
  fs.rmSync(resolved, { recursive: true, force: true });
}
