'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const vm = require('node:vm');
const { createRequire } = require('node:module');
const { inventoryAmount } = require('../src/server/world-money-retirement');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const modulePath = path.resolve(__dirname, '../src/server/wasteland-sim.js'), loaded = { exports: {} };
const source = fs.readFileSync(modulePath, 'utf8').replace('state: () => state', `state: () => state,
  supportIdentityOperations: { beginPartyOnsiteVisit, dispatchSiteSupportFromCapital }`);
vm.runInThisContext(`(function(require,module,exports,__filename,__dirname){${source}\n})`, { filename: modulePath })
  (createRequire(modulePath), loaded, loaded.exports, modulePath, path.dirname(modulePath));
const parent = fs.realpathSync(os.tmpdir()), directory = fs.mkdtempSync(path.join(parent, 'roa-support-wallet-identity-'));
const map = { worldRevision: 'legacy', nodes: [], cells: {}, grid: { cols: 40, rows: 40, cellPoints: 30, cellKm: 10 } };
const create = name => loaded.exports.createWastelandSimulation({ stateFile: path.join(directory, `${name}.json`),
  sharedRewardMarket: true, worldSimulationConfig: {}, getGlobalMap: () => map });
const wallets = actors => actors.map(actor => [actor.id, actor.monetaryWalletEpoch, inventoryAmount(actor.inventory)]);
try {
  const sim = create('world');
  // A finite noncash fixture supplies the normal production support kits.
  Object.assign(sim.state().sites.settlement.stockpile, { water: 100, food: 100, medicine: 100, weaponParts: 100, ammo556: 1000 });
  const prefix = 's'.repeat(63), sites = ['a', 'b'].map((last, index) => ({
    id: `${prefix}${last}`, owner: 'raiders', type: 'resource', security: 40, workers: [],
    locationId: index ? 'randomDryBasin' : 'randomAshGrove', x: 1000 + index * 10, y: 1000, stockpile: {} }));
  sites.forEach(site => { sim.state().sites[site.id] = site; });
  assert.equal(sim.claimClearedSite({ siteId: sites[0].id, playerFaction: 'old_klim' }).ok, true);
  const firstId = sites[0].supportDispatch.partyId, firstParty = sim.state().parties[firstId];
  assert(firstParty);
  const zone = sim.supportIdentityOperations.beginPartyOnsiteVisit(firstParty, sites[0]); assert(zone);
  assert.equal(sim.completeOnsitePartyDeparture({ worldZoneId: zone.id }).ok, true);
  const firstMoney = firstParty.actorSnapshots.reduce((sum, actor) => sum + inventoryAmount(actor.inventory), 0);
  assert(firstMoney > 0); assert.equal(sim.removeWorldZone(zone.id), true);
  const before = collectMonetaryCustody({ world: sim.state(), accountMarksEnabled: false }).total;
  const heads = structuredClone(sim.state().monetaryMetrics);
  assert.equal(sim.claimClearedSite({ siteId: sites[1].id, playerFaction: 'old_klim' }).ok, true);
  const secondId = sites[1].supportDispatch.partyId;
  const after = collectMonetaryCustody({ world: sim.state(), accountMarksEnabled: false }).total;
  console.log(JSON.stringify({ firstId, secondId, firstMoney, custodyDelta: after - before,
    issuedDelta: sim.state().monetaryMetrics.issued - heads.issued,
    burnedDelta: sim.state().monetaryMetrics.burned - heads.burned,
    firstPartyRetained: sim.state().parties[firstId] === firstParty }));
  assert.notEqual(secondId, firstId, 'Separate long site parents must not overwrite a support party and its real wallets');
  assert.equal(sim.state().parties[firstId], firstParty);
  assert.equal(after, before);
  const expected = wallets(firstParty.actorSnapshots); sim.save(true);
  const restored = create('world');
  assert.deepEqual(wallets(restored.state().parties[firstId].actorSnapshots), expected);
  assert.notEqual(restored.state().sites[sites[0].id].supportDispatch.partyId,
    restored.state().sites[sites[1].id].supportDispatch.partyId);
  const restoredFirst = restored.state().parties[firstId], beforeReuse = structuredClone(restored.state().sites.settlement.stockpile);
  const reuse = restored.supportIdentityOperations.dispatchSiteSupportFromCapital(restored.state(), restored.state().sites[sites[0].id], 'old_klim');
  assert.equal(reuse.reason, 'already_in_transit'); assert.equal(reuse.party, restoredFirst);
  assert.deepEqual(restored.state().sites.settlement.stockpile, beforeReuse);
  // A known short historical live ID keeps the exact roster and pocket epochs,
  // even when the new bounded builder would give this long site another ID.
  {
    const oldSite = { ...sites[0], id: 'legacy_site', supportDispatch: { partyId: 'known_saved_support' } };
    const owner = { ...restoredFirst, id: 'known_saved_support', supportSiteId: oldSite.id, destroyed: false, state: 'moving' };
    restored.state().sites[oldSite.id] = oldSite; restored.state().parties[owner.id] = owner;
    const keep = restored.supportIdentityOperations.dispatchSiteSupportFromCapital(restored.state(), oldSite, 'old_klim');
    assert.equal(keep.party, owner); assert.deepEqual(wallets(keep.party.actorSnapshots), expected);
    delete restored.state().parties[owner.id]; delete restored.state().sites[oldSite.id];
  }
  // Explicit same-hour replacement of a destroyed owner freezes actual old
  // cash, preserving its epoch, and actual subsequent birth gets new epochs.
  {
    const oldEpochs = expected.map(row => row[1]), treasury = collectMonetaryCustody({ world: restored.state(), accountMarksEnabled: false }).total;
    restoredFirst.destroyed = true; restoredFirst.state = 'destroyed';
    const sourceSite = restored.state().sites[sites[0].id], previousHeads = structuredClone(restored.state().monetaryMetrics);
    const replacement = restored.supportIdentityOperations.dispatchSiteSupportFromCapital(restored.state(), sourceSite, 'old_klim');
    assert.equal(replacement.ok, true); assert.notEqual(replacement.party, restoredFirst);
    assert.equal(replacement.party.id, firstId);
    expected.forEach((row, index) => {
      const held = restored.state().monetaryLifecycle.holdings[oldEpochs[index]];
      assert(held); assert.equal(held.status, 'frozen'); assert.equal(held.silver, row[2]);
    });
    assert.equal(restored.state().monetaryMetrics.burned, previousHeads.burned);
    assert.equal(restored.state().monetaryMetrics.transferred - previousHeads.transferred, firstMoney);
    assert.equal(collectMonetaryCustody({ world: restored.state(), accountMarksEnabled: false }).total, treasury);
    const issued = restored.state().monetaryMetrics.issued;
    const born = restored.supportIdentityOperations.beginPartyOnsiteVisit(replacement.party, sourceSite); assert(born);
    assert(born.details.actors.every(actor => !oldEpochs.includes(actor.monetaryWalletEpoch)));
    const bornMoney = born.details.actors.reduce((sum, actor) => sum + inventoryAmount(actor.inventory), 0);
    assert.equal(restored.state().monetaryMetrics.issued - issued, bornMoney);
    const beforeOwnedRefusal = structuredClone(restored.state().sites.settlement.stockpile);
    replacement.party.destroyed = true; replacement.party.state = 'destroyed';
    const refused = restored.supportIdentityOperations.dispatchSiteSupportFromCapital(restored.state(), sourceSite, 'old_klim');
    assert.equal(refused.reason, 'support_party_generation_still_owned');
    assert.equal(restored.state().parties[firstId], replacement.party);
    assert.deepEqual(restored.state().sites.settlement.stockpile, beforeOwnedRefusal);
    restored.save(true); const restarted = create('world');
    expected.forEach(row => assert.equal(restarted.state().monetaryLifecycle.holdings[row[1]].silver, row[2]));
  }
  // A forged/stale dispatch owner is rejected before any kit debit or party
  // assignment, preserving the concrete preexisting roster and money.
  {
    const guarded = create('guard'), site = { ...sites[0], id: 'short_support_site', supportDispatch: null };
    Object.assign(guarded.state().sites.settlement.stockpile, { water: 100, food: 100, medicine: 100, weaponParts: 100, ammo556: 1000 });
    guarded.state().sites[site.id] = site;
    const dispatch = guarded.supportIdentityOperations.dispatchSiteSupportFromCapital(guarded.state(), site, 'old_klim');
    assert.equal(dispatch.ok, true);
    const original = dispatch.party, beforeStock = structuredClone(guarded.state().sites.settlement.stockpile);
    original.supportSiteId = 'another_actual_owner'; site.supportDispatch = null;
    const beforeOwner = JSON.stringify(original), beforeMetrics = structuredClone(guarded.state().monetaryMetrics);
    const refusal = guarded.supportIdentityOperations.dispatchSiteSupportFromCapital(guarded.state(), site, 'old_klim');
    assert.equal(refusal.reason, 'support_party_owner_collision');
    assert.equal(JSON.stringify(guarded.state().parties[original.id]), beforeOwner);
    assert.deepEqual(guarded.state().sites.settlement.stockpile, beforeStock);
    assert.deepEqual(guarded.state().monetaryMetrics, beforeMetrics);
  }
} finally {
  const resolved = fs.realpathSync(directory); assert.equal(path.dirname(resolved), parent);
  assert(path.basename(resolved).startsWith('roa-support-wallet-identity-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}
console.log('Support-party identity preserves the actual previously materialized pockets when another site is claimed.');
