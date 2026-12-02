'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const money = require('../src/server/world-money-retirement');
const { createWastelandSimulation } = require('../src/server/wasteland-sim');
const parent = fs.realpathSync(os.tmpdir());
const directory = fs.mkdtempSync(path.join(parent, 'roa-npc-bag-drop-'));
const map = { worldRevision: 'kromka-1', sitePlacement: 'unity-authored', nodes: [
  { id: 'settlement', locationId: 'settlement', x: 10, y: 10 }
] };
const clone = value => structuredClone(value), purse = amount => amount ? [{ id: 'silver', qty: amount }] : [];
let live = [];
const create = (name, options = {}) => createWastelandSimulation({ stateFile: path.join(directory, `${name}.json`),
  getGlobalMap: () => map, getLiveMonetaryActors: () => live, worldSimulationConfig: {}, sharedRewardMarket: true, ...options });
function corpse(sim, id, amount = 7, extra = {}) {
  const zone = sim.upsertWorldZone({ id: `zone_${id}`, kind: 'battle', locationId: 'randomAshGrove',
    x: 10, y: 10, expiresHour: 1000, details: { partyEncounter: true, actors: [{
      id, faction: 'old_klim', role: 'guard', hp: 0, dead: true, maxHp: 40,
      inventoryVersion: 3, inventory: [...purse(amount), { id: 'water', qty: 1 }],
      loot: [...purse(amount), { id: 'water', qty: 1 }], ...extra
    }] } });
  return { zone, actor: zone.details.actors[0] };
}
function request(actor, bagId) {
  return { actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch,
    lootBagId: bagId, silverBefore: money.inventoryAmount(actor.inventory) };
}
function deathSnapshot(actor, extra = {}) {
  return { actorId: actor.id, id: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch,
    inventory: clone(actor.inventory), inventoryVersion: actor.inventoryVersion,
    hp: 0, maxHp: actor.maxHp, dead: true, loot: clone(actor.loot || []), looted: !!actor.looted,
    corpseLootPrepared: !!actor.corpseLootPrepared, rewardMarketSettled: !!actor.rewardMarketSettled,
    ...(actor.monetaryBurnProof ? { monetaryBurnProof: clone(actor.monetaryBurnProof) } : {}), ...extra };
}
try {
  for (const amount of [0, 7]) {
    const name = `drop_${amount}`, sim = create(name), { zone, actor } = corpse(sim, name, amount);
    // A resolved scene and its dead saved party alias remain valid owners.
    zone.status = 'resolved';
    sim.state().parties.p = { id: 'p', kind: 'patrol', faction: 'old_klim', state: 'moving',
      inventory: [], cargo: {}, actorSnapshots: [clone(actor)] };
    money.adoptOwnerEpochs(sim.state());
    const alias = sim.state().parties.p.actorSnapshots[0], input = request(actor, `bag_${amount}`);
    const before = clone(sim.state().monetaryMetrics);
    const realBag = { id: input.lootBagId, items: clone(actor.loot) };
    assert.equal(money.inventoryAmount(realBag.items), amount);
    const sequence = sim.deferredPersistenceRequestSequence();
    assert.deepEqual(sim.withDeferredPersistence(() => sim.finishNpcLootBagDrop(input)), { ok: true, changed: true });
    assert.equal(sim.deferredPersistenceRequestSequence(), sequence + 1);
    for (const row of [actor, alias]) {
      assert.deepEqual(row.inventory, []); assert.deepEqual(row.loot, []);
      assert.equal(row.looted, true); assert.equal(row.corpseLootPrepared, true);
      assert.equal(row.lootBagId, realBag.id);
    }
    assert.equal(money.inventoryAmount(actor.inventory) + money.inventoryAmount(realBag.items), amount);
    assert.deepEqual(sim.state().monetaryMetrics, before, 'Root records actual one-way transfer; module must not emit or burn');
    assert.deepEqual(sim.finishNpcLootBagDrop(input), { ok: true, changed: false });
    assert.equal(sim.deferredPersistenceRequestSequence(), sequence + 1);
    assert.equal(sim.finishNpcLootBagDrop({ ...input, lootBagId: 'second_bag' }).error, 'npc_loot_bag_already_dropped');
    assert.deepEqual(sim.state().monetaryMetrics, before);
    sim.save(true);
    const restored = create(name), savedActor = restored.state().worldZones.find(row => row.id === zone.id)?.details.actors[0];
    // Ordinary expiry may discard a resolved empty corpse. Recreate neither
    // money nor a bag: its already dropped generation is gone/disposed.
    if (savedActor) {
      assert.equal(savedActor.lootBagId, realBag.id); assert.equal(savedActor.looted, true);
      assert.deepEqual(savedActor.inventory, []); assert.deepEqual(savedActor.loot, []);
      assert.deepEqual(restored.finishNpcLootBagDrop(input), { ok: true, changed: false });
    } else assert.equal(restored.finishNpcLootBagDrop(input).ok, false);
    assert.deepEqual(restored.state().monetaryMetrics, before);
  }
  // An active corpse persists its exact tombstone through normal actor sync
  // and restart, so a cold spawn cannot expose the old loot a second time.
  {
    const sim = create('active'), { zone, actor } = corpse(sim, 'active_corpse', 7);
    const input = request(actor, 'active_bag');
    assert.equal(sim.finishNpcLootBagDrop(input).ok, true);
    sim.syncOnsitePartyActors({ worldZoneId: zone.id, actors: [{ actorId: actor.id,
      monetaryWalletEpoch: actor.monetaryWalletEpoch, hp: 0, dead: true,
      inventory: [], inventoryVersion: 3, loot: [], looted: true, corpseLootPrepared: true,
      rewardMarketSettled: true, lootBagId: 'unexpected_runtime_relabel' }] });
    assert.equal(zone.details.actors[0].lootBagId, input.lootBagId);
    sim.save(true);
    const restored = create('active'), saved = restored.state().worldZones.find(row => row.id === zone.id).details.actors[0];
    assert.equal(saved.lootBagId, input.lootBagId); assert.equal(saved.corpseLootPrepared, true);
    assert.equal(saved.rewardMarketSettled, true); assert.deepEqual(saved.loot, []);
    assert.equal(restored.finishNpcLootBagDrop({ ...input, lootBagId: 'restart_second_bag' }).error, 'npc_loot_bag_already_dropped');
  }
  // Every preflight failure leaves all actual cash/body metadata unchanged.
  {
    const sim = create('preflight'), { actor } = corpse(sim, 'guarded_corpse', 7);
    const input = request(actor, 'guarded_bag');
    for (const invalid of [{ ...input, monetaryWalletEpoch: 'old_generation' }, { ...input, silverBefore: 8 },
      { ...input, silverBefore: Number.MAX_SAFE_INTEGER + 1 }, { ...input, lootBagId: '' }]) {
      const before = clone(sim.state());
      assert.equal(sim.finishNpcLootBagDrop(invalid).ok, false); assert.deepEqual(sim.state(), before);
    }
    actor.monetaryBurnProof = { id: 'unaccepted', silver: 7, reason: 'reward_conversion', walletEpoch: actor.monetaryWalletEpoch };
    const pending = clone(sim.state());
    assert.equal(sim.finishNpcLootBagDrop(input).error, 'npc_loot_bag_pending_burn_proof');
    assert.deepEqual(sim.state(), pending);
    sim.state().monetaryBurnReceipts.unaccepted = { actorId: actor.id, walletEpoch: 'older_generation',
      silver: 7, reason: 'reward_conversion' };
    const wrongEpochReceipt = clone(sim.state());
    assert.equal(sim.finishNpcLootBagDrop(input).error, 'npc_loot_bag_pending_burn_proof');
    assert.deepEqual(sim.state(), wrongEpochReceipt);
    delete actor.monetaryBurnProof;
    actor.dead = false; actor.hp = 1;
    assert.equal(sim.finishNpcLootBagDrop(input).error, 'npc_loot_bag_actor_not_dead');
    assert.equal(money.inventoryAmount(actor.inventory), 7);
  }
  // An accepted canonical death proof burns old reward cash once. Its later
  // empty physical bag has no second burn and no new issuance.
  {
    const sim = create('proof'), { zone, actor } = corpse(sim, 'reward_corpse', 7), epoch = actor.monetaryWalletEpoch;
    const proof = { id: 'reward_conversion_once', silver: 7, reason: 'reward_conversion', walletEpoch: epoch };
    sim.syncOnsitePartyActors({ worldZoneId: zone.id, actors: [{ actorId: actor.id, monetaryWalletEpoch: epoch,
      hp: 0, dead: true, inventory: [], inventoryVersion: 3, monetaryBurnProof: proof }] });
    assert.equal(sim.monetaryBurnReceipt(proof.id).walletEpoch, epoch);
    const before = clone(sim.state().monetaryMetrics);
    assert.equal(sim.finishNpcLootBagDrop({ actorId: actor.id, monetaryWalletEpoch: epoch,
      lootBagId: 'reward_zero_cash_bag', silverBefore: 0 }).ok, true);
    assert.deepEqual(sim.state().monetaryMetrics, before);
  }
  // No reward produces no bag identity. Only an actually empty canonical
  // corpse can become terminal; repeated calls do not request another write.
  {
    const sim = create('empty'), { actor } = corpse(sim, 'empty_corpse', 0, { inventory: [], loot: [] });
    const input = request(actor, '');
    const heads = clone(sim.state().monetaryMetrics), sequence = sim.deferredPersistenceRequestSequence();
    assert.equal(sim.withDeferredPersistence(() => sim.finishNpcLootBagDrop(input)).changed, true);
    assert.equal(actor.lootBagId, undefined); assert.equal(actor.looted, true); assert.equal(actor.corpseLootPrepared, true);
    assert.equal(sim.deferredPersistenceRequestSequence(), sequence + 1);
    assert.equal(sim.withDeferredPersistence(() => sim.finishNpcLootBagDrop(input)).changed, false);
    assert.equal(sim.deferredPersistenceRequestSequence(), sequence + 1);
    assert.deepEqual(sim.state().monetaryMetrics, heads);
    const goods = corpse(sim, 'goods_corpse', 0);
    assert.equal(sim.finishNpcLootBagDrop(request(goods.actor, '')).error, 'npc_loot_bag_empty_terminal_invalid');
    sim.save(true); const restored = create('empty').state().worldZones.find(row => row.id === 'zone_empty_corpse').details.actors[0];
    assert.equal(restored.lootBagId, undefined); assert.equal(restored.looted, true); assert.deepEqual(restored.loot, []);
  }
  // A pending holding is backed by the exact live dead generation. A living
  // or different generation observer never authorizes the source clear.
  {
    const sim = create('holding'), { zone, actor } = corpse(sim, 'held_corpse', 7), input = request(actor, 'held_bag');
    live = [{ actorId: actor.id, walletEpoch: actor.monetaryWalletEpoch, inventory: clone(actor.inventory), dead: false }];
    sim.removeWorldZone(zone.id);
    const held = sim.state().monetaryLifecycle.holdings[actor.monetaryWalletEpoch]; assert.equal(held.silver, 7);
    assert.equal(sim.finishNpcLootBagDrop(input).error, 'npc_loot_bag_actor_not_dead');
    live[0].dead = true; live[0].inventory = purse(6);
    assert.equal(sim.finishNpcLootBagDrop(input).error, 'npc_loot_bag_previous_amount_mismatch');
    live[0].inventory = clone(actor.inventory);
    assert.equal(sim.finishNpcLootBagDrop(input).ok, true);
    assert.equal(held.silver, 0); assert.equal(held.lootBagId, input.lootBagId);
    const before = clone(sim.state().monetaryMetrics); live = [];
    sim.settleRetiringMonetaryOwners(); assert.deepEqual(sim.state().monetaryMetrics, before);
  }
  // A real writer failure before acceptance restores the owning balance,
  // goods and every receipt flag; no incomplete source-empty receipt remains.
  {
    let fail = false;
    const sim = create('failure', { persistSnapshot: () => { if (fail) throw new Error('test bag writer failure'); return true; } });
    const { actor } = corpse(sim, 'failed_corpse', 7), input = request(actor, 'failed_bag');
    const before = clone(sim.state()); fail = true;
    assert.throws(() => sim.finishNpcLootBagDrop(input), /test bag writer failure/);
    assert.deepEqual(sim.state(), before);
    fail = false; assert.equal(sim.finishNpcLootBagDrop(input).ok, true);
  }
  // A late kill can belong to an already resolved scene or only to its
  // returning party roster. Stage that exact generation's death before bag
  // creation; zero/unchanged cash needs no burn, whole proof burns once.
  for (const mode of ['resolved', 'party_only']) for (const amount of [0, 7]) for (const useProof of [false, true]) {
    if (!amount && useProof) continue;
    const name = `late_${mode}_${amount}_${useProof}`, sim = create(name);
    const { zone, actor } = corpse(sim, name, amount, { hp: 40, dead: false });
    let ownedActor = actor;
    if (mode === 'resolved') zone.status = 'resolved';
    else {
      sim.state().parties.p = { id: 'p', kind: 'patrol', faction: 'old_klim', state: 'moving',
        inventory: [], cargo: {}, actorSnapshots: [clone(actor)], actorRosterVersion: 1 };
      money.adoptOwnerEpochs(sim.state());
      sim.removeWorldZone(zone.id); ownedActor = sim.state().parties.p.actorSnapshots[0];
    }
    const proof = { id: `${name}_proof`, silver: amount, reason: 'reward_conversion', walletEpoch: actor.monetaryWalletEpoch };
    const snapshot = deathSnapshot(ownedActor, { rewardMarketSettled: true,
      ...(useProof ? { inventory: [], monetaryBurnProof: proof, loot: [{ id: 'water', qty: 1 }] } : {}) });
    const input = { actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch, actor: snapshot };
    const heads = clone(sim.state().monetaryMetrics), sequence = sim.deferredPersistenceRequestSequence();
    assert.deepEqual(sim.withDeferredPersistence(() => sim.syncNpcCorpseActor(input)), { ok: true, changed: true });
    assert.equal(sim.deferredPersistenceRequestSequence(), sequence + 1);
    assert.equal(ownedActor.dead, true); assert.equal(ownedActor.hp, 0);
    assert.equal(money.inventoryAmount(ownedActor.inventory), useProof ? 0 : amount);
    assert.equal(sim.state().monetaryMetrics.burned - heads.burned, useProof ? amount : 0);
    assert.equal(sim.state().monetaryMetrics.issued, heads.issued);
    assert.equal(sim.state().monetaryMetrics.transferred, heads.transferred);
    assert.equal(sim.withDeferredPersistence(() => sim.syncNpcCorpseActor(input)).changed, false);
    assert.equal(sim.deferredPersistenceRequestSequence(), sequence + 1);
    if (useProof) assert.equal(sim.monetaryBurnReceipt(proof.id).walletEpoch, actor.monetaryWalletEpoch);
    assert.equal(sim.finishNpcLootBagDrop(request(ownedActor, `${name}_bag`)).ok, true);
    const completed = clone(sim.state());
    const stale = deathSnapshot(ownedActor, { inventory: [{ id: 'water', qty: 1 }],
      loot: [{ id: 'water', qty: 1 }], looted: false, corpseLootPrepared: false });
    assert.equal(sim.syncNpcCorpseActor({ ...input, actor: stale }).error, 'npc_corpse_already_dropped_nonempty');
    assert.deepEqual(sim.state(), completed);
    assert.equal(sim.syncNpcCorpseActor({ ...input, actor: deathSnapshot(ownedActor) }).changed, false);
    sim.save(true); const restart = create(name);
    assert.deepEqual(restart.state().monetaryMetrics, sim.state().monetaryMetrics);
    assert.equal(restart.finishNpcLootBagDrop(request(ownedActor, `${name}_new_bag`)).ok, false);
  }
  // A mismatched proof or a cash delta without one refuses the complete
  // death mutation. It cannot update HP first, or leave a burn diagnostic
  // pretending that ownership/cash was successfully changed.
  {
    const sim = create('late_refusal'), { actor } = corpse(sim, 'late_guard', 7, { hp: 40, dead: false });
    const input = { actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch };
    for (const snapshot of [deathSnapshot(actor, { inventory: [] }),
      deathSnapshot(actor, { inventory: [], monetaryBurnProof: { id: 'wrong_whole_amount', silver: 8,
        reason: 'reward_conversion', walletEpoch: actor.monetaryWalletEpoch } }),
      deathSnapshot(actor, { monetaryWalletEpoch: 'old_generation' })]) {
      const before = clone(sim.state());
      assert.equal(sim.syncNpcCorpseActor({ ...input, actor: snapshot }).ok, false);
      assert.deepEqual(sim.state(), before);
    }
  }
  // A holding-only late death relies on the trusted live observer; it may
  // accept unchanged cash without writing, while a new proof is durable.
  for (const useProof of [false, true]) {
    const sim = create(`late_held_${useProof}`), { zone, actor } = corpse(sim, `late_held_${useProof}`, 7, { hp: 40, dead: false });
    const proof = { id: `late_held_proof_${useProof}`, silver: 7, reason: 'reward_conversion', walletEpoch: actor.monetaryWalletEpoch };
    const snapshot = deathSnapshot(actor, { ...(useProof ? { inventory: [], monetaryBurnProof: proof } : {}) });
    live = [{ ...snapshot, walletEpoch: actor.monetaryWalletEpoch }];
    sim.removeWorldZone(zone.id);
    const input = { actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch, actor: snapshot };
    const result = sim.syncNpcCorpseActor(input); assert.equal(result.ok, true); assert.equal(result.changed, useProof);
    const held = sim.state().monetaryLifecycle.holdings[actor.monetaryWalletEpoch];
    assert.equal(held.silver, useProof ? 0 : 7);
    assert.equal(sim.finishNpcLootBagDrop({ ...request(actor, 'held_late_bag'), silverBefore: held.silver }).ok, true);
    live = []; sim.settleRetiringMonetaryOwners();
  }
  // Late-death write failure restores all aliases, HP, wallet, cumulative
  // burn head and nonce together, then the exact retry succeeds once.
  {
    let fail = false;
    const sim = create('late_writer_failure', { persistSnapshot: () => { if (fail) throw new Error('late corpse writer failure'); return true; } });
    const { zone, actor } = corpse(sim, 'late_failed_actor', 7, { hp: 40, dead: false }); zone.status = 'resolved';
    sim.state().parties.p = { id: 'p', kind: 'patrol', inventory: [], cargo: {}, actorSnapshots: [clone(actor)] };
    money.adoptOwnerEpochs(sim.state());
    const proof = { id: 'late_writer_proof', silver: 7, reason: 'reward_conversion', walletEpoch: actor.monetaryWalletEpoch };
    const input = { actorId: actor.id, monetaryWalletEpoch: actor.monetaryWalletEpoch,
      actor: deathSnapshot(actor, { inventory: [], monetaryBurnProof: proof }) };
    const before = clone(sim.state()); fail = true;
    assert.throws(() => sim.syncNpcCorpseActor(input), /late corpse writer failure/);
    assert.deepEqual(sim.state(), before); assert.equal(sim.monetaryBurnReceipt(proof.id), null);
    fail = false; assert.equal(sim.syncNpcCorpseActor(input).ok, true);
    assert.equal(sim.state().monetaryMetrics.burned - before.monetaryMetrics.burned, 7);
    assert.equal(sim.state().parties.p.actorSnapshots[0].hp, 0);
  }
} finally {
  live = [];
  const resolved = fs.realpathSync(directory);
  assert.equal(path.dirname(resolved), parent); assert(path.basename(resolved).startsWith('roa-npc-bag-drop-'));
  fs.rmSync(resolved, { recursive: true, force: true });
}
console.log('World NPC loot bag drop OK: one-way player loot bags, exact dead epoch/cash, zero+legacy purses, all aliases source-empty, replay/restart tombstone, pending proof/observer guards, resolved/party-only/holding late death, strict whole burn/no-proof cash guard, stale dropped-body refusal, deferred write and complete writer rollback; no NPC pickup API.');
