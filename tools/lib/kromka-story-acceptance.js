'use strict';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const quantity = require('./authoritative-quantity');
const rewardMarket = require('../../src/server/reward-market');
const economy = require('../../src/server/world-economy').loadWorldEconomy('data/kromka/economy.json').blackMarket;
const rightsCatalog = require('../../data/kromka/base-building.json').rightsQuest;
const boltCatalog = require('../../data/anomalies.json').bolt;

const FIXED_IDS = [
  'campaign_ch1_water_owes_none', 'campaign_ch2_right_to_ruins', 'campaign_ch3_inventory_living',
  'campaign_ch4_future_entitlement', 'campaign_final_rain',
  'uprava_ration_unit', 'uprava_tunnel_closed', 'uprava_price_of_silence',
  'artels_one_person_one_vote', 'artels_free_labor', 'artels_scheduled_raid',
  'contour_volunteer_zero', 'contour_until_next_quarter', 'contour_safety_truth',
  'league_cargo_has_no_smell', 'league_limited_route', 'league_insured_event',
  'seconds_resilience_confirmed', 'seconds_scout_after_report', 'seconds_common_water',
  'committee_temporary_clearance', 'committee_surplus_population', 'committee_final_census',
  'side_quiet_squeak', 'side_iron_argument',
  'personal_versta_route_price', 'personal_velskaya_signature', 'personal_reznik_election',
  'personal_arsenyev_optimism', 'personal_sych_war_price', 'personal_koval_chalk_names',
  'personal_severov_future_interview', 'personal_aktov_air_rights', 'personal_menshova_clear_voice',
  'personal_kartsev_missing_order'
];
const plain = value => JSON.parse(JSON.stringify(value));
const stableEconomy = snapshot => ({ marks: snapshot.account.marks, inventory: snapshot.state.inventory,
  level: snapshot.state.player.level, xp: snapshot.state.player.xp, xpNeeded: snapshot.state.player.xpNeeded,
  reputation: snapshot.state.worldFactionReputation,
  magneticBoltClaimed: !!snapshot.state.kromkaQuestState.completed.side_iron_argument,
  claims: snapshot.state.kromkaQuestState.rewardClaims, settlements: snapshot.settlements,
  rights: snapshot.personalBase?.rights, shelves: snapshot.shelfItems });
const shelfQty = (snapshot, id) => snapshot.shelfItems.filter(row => row.itemId === id)
  .reduce((sum, row) => sum + Number(row.qty || 0), 0);

module.exports = async function storyAcceptance(driver) {
  const { catalog } = driver;
  const all = ['campaign', 'factionQuests', 'mechanicQuests', 'personalQuests'].flatMap(key => catalog[key])
    .filter(quest => quest.id !== 'campaign_prologue_twelfth');
  assert.deepEqual(all.map(q => q.id).sort(), [...FIXED_IDS].sort(), 'The frozen 35-quest acceptance scope changed.');
  assert.equal(all.reduce((sum, q) => sum + q.objectives.length, 0), 99);
  assert.equal(all.reduce((sum, q) => sum + q.objectives.reduce((n, id) => n + Number(catalog.objectiveBindings[id].required || 1), 0), 0), 129);
  const row = id => driver.questRow(driver.self(), id);
  const completedObjectives = new Set((driver.resumeEvidence?.events || []).flatMap(event =>
    (event.progressed || []).map(row => `${row.questId}:${row.objectiveId}`)));
  const completed = (driver.resumeEvidence?.quests || []).map(result => ({ quest: all.find(q => q.id === result.id),
    payload: { mode: result.outcomeId ? 'outcome' : 'turnin', questId: result.id, enemyId: result.actorId,
      requestId: `acceptance_${result.outcomeId ? 'outcome' : 'turnin'}_${result.id}`, outcomeId: result.outcomeId } }));
  const checkpointed = new Set([
    ...(driver.resumeEvidence?.events || []).filter(event => event.kind === 'checkpoint').flatMap(event => event.questIds),
    ...(driver.resumeEvidence?.restarts || []).map(restart => restart.label).filter(id => FIXED_IDS.includes(id))
  ]);
  const request = (quest, mode, actor, extra = {}) => ({ mode, questId: quest.id, enemyId: actor.id,
    requestId: `acceptance_${mode}_${quest.id}`, ...extra });
  const assertMagneticBolt = async stage => {
    assert.equal(driver.self().boltRangeMeters, boltCatalog.magneticRangeMeters, 'Authoritative magnetic bolt range is absent.');
    // The client cannot downgrade/upgrade the throw: the completed quest is the
    // durable authority, and the production action reports its actual mode.
    const result = await driver.call('throwBolt', { x: driver.self().x, z: driver.self().z, magnetic: false });
    assert(result.ok && result.magnetic === true, 'Completed Iron Argument did not enable an actual magnetic throw.');
    await driver.ipc('evidence', { event: { kind: 'magneticBoltUnlock', stage,
      boltRangeMeters: driver.self().boltRangeMeters, actualMagneticThrow: true, clientModeIgnored: true } });
  };
  const observe = () => Object.fromEntries(all.map(q => [q.id, plain(row(q.id) || { status: 'hidden' })]));
  let lastObserved = observe();
  const observeProgress = async (before, event) => {
    await driver.refresh();
    // Include automatic arrival/dialogue progress during the preceding travel,
    // even when that travel was preparing the next quest's giver interaction.
    before = lastObserved;
    const progressed = [];
    for (const quest of all) {
      const prior = before[quest.id], after = row(quest.id);
      if (prior?.status !== 'active' || !after) continue;
      const to = ['choice', 'turnin', 'completed'].includes(after.status) ? quest.objectives.length : after.objectiveIndex;
      for (let index = prior.objectiveIndex; index < to; index++) {
        const objectiveId = quest.objectives[index]; completedObjectives.add(`${quest.id}:${objectiveId}`);
        progressed.push({ questId: quest.id, objectiveId });
      }
    }
    lastObserved = observe();
    await driver.ipc('evidence', { event: { ...event, progressed } });
  };
  const start = async quest => {
    if (['active', 'choice', 'turnin', 'completed'].includes(row(quest.id)?.status)) return;
    const npc = driver.questGiverNpc(quest);
    await driver.travelTo(npc.homeLocationId);
    const initial = observe();
    const wrong = await driver.call('kromkaQuestAction', request(quest, 'start', { id: 'not_a_giver' }));
    assert.equal(wrong.ok, false, `${quest.id}: wrong giver accepted`);
    await driver.startQuest(quest.id, npc.id);
    const forged = await driver.call('kromkaQuestAction', request(quest, 'record', { id: 'not_a_giver' }));
    assert.equal(forged.ok, false, `${quest.id}: forged record accepted`);
    await observeProgress(initial, { kind: 'start', questId: quest.id, npcId: npc.id,
      position: { x: driver.self().x, z: driver.self().z }, wrongGiverDenied: true, forgedRecordDenied: true });
  };
  const performOne = async quest => {
    const active = row(quest.id);
    if (active.status !== 'active') return;
    const objectiveId = active.currentObjective, binding = catalog.objectiveBindings[objectiveId];
    const index = Number(active.objectiveProgressCurrent || 0);
    const tokens = (await driver.snapshot()).state.kromkaQuestState.objectiveProgress[`${quest.id}:${objectiveId}`] || [];
    const remaining = targets => targets.find(target => !tokens.includes(target));
    const before = observe();
    let target, result;
    if (binding.type === 'location') {
      target = remaining([binding.locationId, ...(binding.locationIds || [])].filter(Boolean));
      await driver.arriveForQuest(target);
    } else if (['dialogue', 'allies'].includes(binding.type)) {
      target = remaining(binding.npcIds);
      const npc = require('../../data/kromka/npcs.json').npcs.find(n => n.id === target);
      await driver.travelTo(npc.homeLocationId);
      result = await driver.talkTo(target, objectiveId);
    } else if (['object', 'objects'].includes(binding.type)) {
      target = remaining(binding.objectIds); await driver.travelTo(binding.locationId);
      result = await driver.useQuestObject(binding.locationId, target, objectiveId,
        index < Number(binding.required || 1) - 1);
    } else if (binding.type === 'anomaly') {
      // Same production action helper as the original full journey; its targeting
      // is corrected independently after preserving the original failing run.
      target = 'authoritative_chime';
      await driver.completeConditionedObjective(quest.id, objectiveId);
    } else assert.fail(`${quest.id}/${objectiveId}: unsupported actual condition ${binding.type}`);
    await observeProgress(before, { kind: 'objective', questId: quest.id, objectiveId,
      type: binding.type, target, position: { x: driver.self().x, z: driver.self().z },
      ...(result?.enemy ? { actorId: result.enemy.id, actorDistance: Math.hypot(driver.self().x - result.enemy.x, driver.self().z - result.enemy.z) } : {}) });
    const current = row(quest.id);
    assert(current.status !== 'active' || current.currentObjective !== objectiveId
      || Number(current.objectiveProgressCurrent || 0) > index, `${quest.id}/${objectiveId}: no authoritative contribution`);
    // Real duplicate input while a multi-target objective is still partial.
    if (index === 0 && Number(binding.required || 1) > 1 && current.currentObjective === objectiveId && current.status === 'active') {
      const partial = Number(current.objectiveProgressCurrent), duplicateBefore = observe();
      if (binding.type === 'location') await driver.arriveForQuest(target);
      else if (['dialogue', 'allies'].includes(binding.type)) await driver.talkTo(target, objectiveId);
      else await driver.useQuestObject(binding.locationId, target, objectiveId, true);
      await observeProgress(duplicateBefore, { kind: 'duplicateContribution', questId: quest.id, objectiveId, target });
      assert.equal(row(quest.id).objectiveProgressCurrent, partial, `${quest.id}: duplicate contributor counted twice`);
    }
  };
  const checkpoint = async (label, quests) => {
    await driver.travelTo('settlement'); await driver.refresh();
    const before = await driver.snapshot();
    for (const quest of quests) {
      const active = before.state.kromkaQuestState.active[quest.id];
      assert(active, `${quest.id}: checkpoint lost active quest`);
      assert(active.objectiveIndex > 0 || Object.keys(before.state.kromkaQuestState.objectiveProgress)
        .some(key => key.startsWith(quest.id + ':')), `${quest.id}: checkpoint contains no real intermediate progress`);
      checkpointed.add(quest.id);
    }
    await driver.restart(label);
    const after = await driver.snapshot();
    assert.deepEqual(after.state.kromkaQuestState, before.state.kromkaQuestState, `${label}: process restart lost quest state`);
    assert.deepEqual(stableEconomy(after), stableEconomy(before), `${label}: process restart changed settled economy`);
    await observeProgress(lastObserved, { kind: 'checkpoint', label, questIds: quests.map(q => q.id) });
    console.log(`CHECKPOINT ${label}: ${quests.length} active quests and prior rewards restored`);
  };
  const complete = async quest => {
    while (row(quest.id).status === 'active') await performOne(quest);
    const npc = driver.questGiverNpc(quest); await driver.travelTo(npc.homeLocationId);
    const beforeFocus = observe(), { actor } = await driver.openNpcDialogue(npc.id, `resolve ${quest.id}`);
    await observeProgress(beforeFocus, { kind: 'resolutionFocus', questId: quest.id, npcId: npc.id });
    const outcome = quest.outcomes?.[0], outcomeId = typeof outcome === 'string' ? outcome : outcome?.id || '';
    const mode = outcome ? 'outcome' : 'turnin';
    assert.equal(row(quest.id).status, outcome ? 'choice' : 'turnin');
    if (driver.unlockOverflow) {
      // The harmless empty refund action and its receipt replay expose the
      // real server carry snapshot without accepting a client capacity.
      const probe = { action: 'claimWeaponModRefund', requestId: 'unlock_overflow_carry_probe' };
      const emptyRefund = await driver.call('inventoryItemAction', probe);
      assert.equal(emptyRefund.ok, true); assert.deepEqual(emptyRefund.returned, {});
      const carry = (await driver.call('inventoryItemAction', probe)).carry;
      assert.equal(carry?.capacity, 114); assert.equal(carry?.weight, 113.225);
      assert(carry.weight <= carry.capacity && carry.capacity - carry.weight < 0.8);
      await driver.ipc('evidence', { event: { kind: 'unlockOverflowCarry', carry,
        emptyRefundDeliveredNothing: true, canonicalCargoWithinCapacity: true } });
    }
    const authored = { ...(quest.reward || {}), ...(typeof outcome === 'object' ? outcome.reward : {}) };
    const cost = quest.id === 'personal_aktov_air_rights'
      ? rightsCatalog.outcomes.find(o => o.id === outcomeId).cost : {};
    const beforeSelf = plain(driver.self()), before = await driver.snapshot(quest.id);
    assert.equal(before.settlements[`kromkaQuest:${quest.id}`], undefined, `${quest.id}: paid before completion`);
    await driver.ipc('snapshotFixture', { questId: quest.id });
    const payload = request(quest, mode, actor, { outcomeId });
    if (driver.scope === 'quest_unlock_acceptance') {
      assert.deepEqual(before.unlockStock, { artifactDetectorMk1: 0, artifactContainer: 0 }, 'The regression requires actual empty warehouse stock.');
      Object.assign(payload, { nonEconomic: true, items: [{ id: 'rifle', qty: 99, nonEconomic: true }],
        reward: { silver: 999999, xp: 999999, items: { rifle: 99 } }, lootMultiplier: 999 });
    }
    const result = await driver.call('kromkaQuestAction', payload);
    assert(result.ok && result.result.completed, `${quest.id}: ${result.error || 'completion denied'}`);
    const afterSelf = plain(driver.self()), after = await driver.snapshot(quest.id);
    const receipt = after.receipt;
    assert(receipt && receipt.awards.length === 1, `${quest.id}: no durable economic receipt`);
    const claim = after.settlements[`kromkaQuest:${quest.id}`];
    assert.equal(claim?.sequence, 1, `${quest.id}: settlement sequence is not one`);
    assert.equal(claim.eventId, crypto.createHash('sha256').update(`${driver.characterId}:kromkaQuest:${quest.id}:1`).digest('hex'));
    assert.equal(after.state.kromkaQuestState.rewardClaims.filter(id => id === `quest:${quest.id}`).length, 1);
    const authoredBudget = rewardMarket.activityMoneyBudget(economy, { baseMarks: authored.silver || 0,
      tier: receipt.tier, mode: receipt.mode });
    assert.equal(receipt.authoredBudget ?? receipt.budget, authoredBudget, `${quest.id}: wrong canonical money budget`);
    assert(receipt.budget >= 0 && receipt.budget <= authoredBudget, `${quest.id}: funding policy exceeds authored money`);
    const expectedFunding = Math.floor(receipt.budget * rewardMarket.treasuryShareForTier(economy, receipt.tier) + before.fundingRemainder);
    assert.equal(receipt.funding, expectedFunding, `${quest.id}: wrong treasury share`);
    const award = receipt.awards[0];
    const premiumMultiplier = Number(before.account.premiumUntil || 0) > Date.now() ? 1.5 : 1;
    assert.equal(award.marks, Math.floor((receipt.budget - expectedFunding) * premiumMultiplier));
    const expectedXp = Math.floor(Math.floor(Number(authored.xp || 0) * economy.tierXp[receipt.tier - 1]
      * (economy.dangerXp[receipt.mode] || 1)) * premiumMultiplier);
    assert.equal(award.xp, expectedXp, `${quest.id}: incorrect canonical XP reward`);
    assert.equal(afterSelf.account.marks - beforeSelf.account.marks, award.marks - Number(cost.silver || 0), `${quest.id}: wrong wallet delta`);
    let xp = beforeSelf.xp + expectedXp, needed = beforeSelf.xpNeeded, level = beforeSelf.level;
    while (xp >= needed && level < 200) { xp -= needed; level++; needed = Math.floor(needed * 1.45); }
    assert.equal(afterSelf.xp, xp); assert.equal(afterSelf.level, level); assert.equal(afterSelf.xpNeeded, needed);
    for (const [id, count] of Object.entries(authored.items || {}))
      assert.equal(quantity(afterSelf, id) + shelfQty(after, id) - quantity(beforeSelf, id) - shelfQty(before, id), count,
        `${quest.id}: ${id} reward was lost or duplicated`);
    if (driver.unlockOverflow) for (const id of ['artifactDetectorMk1', 'artifactContainer']) {
      assert.equal(quantity(afterSelf, id), 0, `${id}: expected exact-package carry overflow`);
      assert.equal(shelfQty(after, id), 1);
      assert.equal(after.shelvesByHub.settlement.filter(row => row.itemId === id).reduce((sum, row) => sum + row.qty, 0), 1);
    }
    if (driver.scope === 'quest_unlock_acceptance') {
      assert.equal(quantity(afterSelf, 'rifle'), quantity(beforeSelf, 'rifle'), 'Client reward/nonEconomic fields created equipment.');
      assert.equal(receipt.awards[0].lootMultiplier, premiumMultiplier, 'Client overrode the server premium multiplier.');
    }
    for (const [id, count] of Object.entries(cost).filter(([id]) => id !== 'silver'))
      assert.equal(quantity(afterSelf, id), quantity(beforeSelf, id) - count);
    if (quest.factionId && authored.reputation) assert.equal(afterSelf.worldFactionReputation[quest.factionId],
      Number(beforeSelf.worldFactionReputation[quest.factionId] || 0) + authored.reputation);
    if (authored.unlock === 'magnetic_bolt') await assertMagneticBolt('completion');
    if (authored.unlock === 'personal_base') {
      const base = await driver.call('requestPersonalBaseState');
      assert(base.ok && base.state.rights.granted && base.state.rights.outcomeId === outcomeId);
    }
    const replay = await driver.call('kromkaQuestAction', payload);
    assert.equal(replay.ok, true, `${quest.id}: identical request did not replay`);
    const duplicate = await driver.call('kromkaQuestAction', { ...payload, requestId: payload.requestId + '_new' });
    assert.equal(duplicate.ok, false, `${quest.id}: new request paid completed quest twice`);
    assert.deepEqual(stableEconomy(await driver.snapshot(quest.id)), stableEconomy(after), `${quest.id}: duplicate changed economy`);
    assert.equal(row(quest.id).status, 'completed');
    assert.equal(row(quest.id).dialogue, catalog.questDialogues[quest.id].after);
    await driver.call('npcDialogueFocus', { enemyId: actor.id, active: false });
    completed.push({ quest, payload });
    await driver.ipc('evidence', { quest: { id: quest.id, status: 'PASS', outcomeId,
      actorId: actor.id, npcId: npc.id, actorDistance: Math.hypot(afterSelf.x - actor.x, afterSelf.z - actor.z),
      rewardContext: { locationId: before.state.currentLocationId, serverLocationContext: before.state.serverLocationContext },
      authoredReward: authored, cost, marks: award.marks, xp: award.xp, receipt, settlement: claim,
      sameRequestReplay: true, freshRequestDenied: true } });
    console.log(`QUEST ${completed.length}/35 PASS ${quest.id}: real conditions, ${mode}, reward ${award.marks} marks/${award.xp} XP, replay denied`);
  };

  if (driver.scope === 'quest_unlock_acceptance') {
    const quest = all.find(q => q.id === 'side_quiet_squeak');
    if (row(quest.id)?.status !== 'completed') {
      await start(quest); await performOne(quest); await checkpoint('unlock-in-progress', [quest]); await complete(quest);
      await checkpoint('unlock-complete', []);
    }
    assert.equal(completed.length, 1, 'Completed unlock must have its actual reward PASS record.');
    const before = await driver.snapshot(quest.id), { payload } = completed[0];
    assert.equal((await driver.call('kromkaQuestAction', payload)).ok, true);
    const { actor: currentActor } = await driver.openNpcDialogue(driver.questGiverNpc(quest).id, 'completed unlock after restart');
    const duplicate = await driver.call('kromkaQuestAction', { ...payload, enemyId: currentActor.id,
      requestId: payload.requestId + '_restart_current_giver' });
    assert.equal(duplicate.ok, false);
    assert.equal(duplicate.error, 'Сдача этого дела сейчас недоступна.', 'Fresh request was denied before the completed-quest guard.');
    assert.deepEqual(stableEconomy(await driver.snapshot(quest.id)), stableEconomy(before));
    await driver.ipc('evidence', { event: { kind: 'completedUnlockCurrentGiverAfterRestart',
      actorId: currentActor.id, actorDistance: Math.hypot(driver.self().x - currentActor.x, driver.self().z - currentActor.z),
      freshRequestDeniedByCompletedQuest: true, error: duplicate.error } });
    await driver.call('npcDialogueFocus', { enemyId: currentActor.id, active: false });
    if (driver.unlockOverflow) {
      await driver.refresh();
      let market, auctioneer;
      for (let attempt = 0; attempt < 12; attempt++) {
        auctioneer = driver.actors().find(actor => !actor.dead && actor.service === 'auction');
        assert(auctioneer, 'Current Keys auctioneer missing.');
        const angle = (attempt - 1) * Math.PI * 2 / 11;
        const target = attempt === 0 ? { x: auctioneer.x, z: auctioneer.z }
          : { x: auctioneer.x + Math.cos(angle) * 3.2, z: auctioneer.z + Math.sin(angle) * 3.2 };
        try { await driver.moveNear(target.x, target.z, attempt === 0 ? 4 : 0.85, 'visible Keys auctioneer approach'); }
        catch (error) { if (attempt === 11) throw error; else continue; }
        market = await driver.call('auctionAction', { action: 'state' });
        if (market.ok) break;
        assert.equal(market.error, 'Аукционер должен быть рядом.');
      }
      assert.equal(market?.ok, true, market?.error || 'No reachable visible Keys auctioneer approach.');
      await driver.ipc('evidence', { event: { kind: 'auctionShelfPhysicalApproach', actorId: auctioneer.id,
        actorDistance: Math.hypot(driver.self().x - auctioneer.x, driver.self().z - auctioneer.z),
        position: { x: driver.self().x, z: driver.self().z }, serverServiceProximityAndLosAccepted: true } });
      const fullClaim = await driver.call('auctionAction', { action: 'claim', requestId: 'unlock_shelf_full_denied' });
      assert.equal(fullClaim.ok, false);
      assert.equal(fullClaim.error, 'Нет места или грузоподъёмности, чтобы забрать полку.');
      assert.deepEqual(stableEconomy(await driver.snapshot(quest.id)), stableEconomy(before));
      const dropped = await driver.call('dropItem', { itemId: 'ore', qty: 46 });
      assert.equal(dropped.ok, true, dropped.error); assert.equal(quantity(driver.self(), 'ore'), 0);
      const claimPayload = { action: 'claim', requestId: 'unlock_exact_package_claim' };
      const claimed = await driver.call('auctionAction', claimPayload);
      assert.equal(claimed.ok, true, claimed.error);
      assert.deepEqual(claimed.claimedItems.sort((a, b) => a.itemId.localeCompare(b.itemId)),
        ['artifactContainer', 'artifactDetectorMk1'].map(itemId => ({ itemId, qty: 1 })));
      const afterClaim = await driver.snapshot(quest.id);
      for (const id of ['artifactDetectorMk1', 'artifactContainer']) {
        assert.equal(quantity(driver.self(), id), 1); assert.equal(shelfQty(afterClaim, id), 0);
      }
      assert.equal((await driver.call('auctionAction', claimPayload)).ok, true);
      const duplicateClaim = await driver.call('auctionAction', { ...claimPayload, requestId: claimPayload.requestId + '_new' });
      assert.equal(duplicateClaim.ok, false); assert.equal(duplicateClaim.error, 'Полка пуста.');
      assert.equal((await driver.call('kromkaQuestAction', payload)).ok, true);
      assert.deepEqual(stableEconomy(await driver.snapshot(quest.id)), stableEconomy(afterClaim));
      await driver.ipc('evidence', { summary: { exactPackageOverflowToKeysAuctionShelf: true,
        exactPackageShelfSurvivedRestart: true, fullCarryClaimDenied: true, realCargoDropReleasedCapacity: true,
        exactOneEachClaimed: true, claimReplayNoDuplicate: true, currentLiveGiverCompletedGuardAfterRestart: true } });
    }
    await driver.ipc('evidence', { summary: { completedQuests: 1, fixedQuestIds: [quest.id], emptyStockGuaranteed: true,
      clientRewardSpoofDenied: true, premiumExactOnePackage: true, replayAfterRestart: true } });
    console.log('QUEST UNLOCK NETWORK PASS: authored empty stock, real NPC/object inputs, premium exact-one package, client mint spoof denied, replay/restart.');
    return;
  }

  for (const quest of catalog.campaign.filter(q => q.id !== 'campaign_prologue_twelfth')) {
    if (row(quest.id).status === 'completed') continue;
    await start(quest); await performOne(quest); await checkpoint(quest.id, [quest]); await complete(quest);
  }
  const factionWaves = [0, 1, 2].map(index => Object.values(catalog.factionChains).map(ids => all.find(q => q.id === ids[index])));
  factionWaves[0].push(...catalog.mechanicQuests, ...catalog.personalQuests);
  for (let wave = 0; wave < factionWaves.length; wave++) {
    const quests = factionWaves[wave].filter(q => row(q.id).status !== 'completed');
    if (!quests.length) continue;
    for (const quest of quests) { await start(quest); await performOne(quest); }
    if (quests.some(quest => !checkpointed.has(quest.id))) await checkpoint(`conditioned-wave-${wave + 1}`, quests);
    for (const quest of quests) await complete(quest);
  }
  await checkpoint('all-35-complete', []);
  const final = await driver.snapshot();
  assert.deepEqual(Object.keys(final.state.kromkaQuestState.completed).filter(id => id !== 'campaign_prologue_twelfth').sort(), [...FIXED_IDS].sort());
  assert.equal(checkpointed.size, 35, 'Every quest must survive a process restart with real intermediate progress.');
  assert.equal(completedObjectives.size, 99, 'Every objective must be observed progressing from actual world actions.');
  assert.equal(completed.length, 35, 'Every completed quest must have a successful reward/replay evidence record.');
  assert.deepEqual(completed.map(({ quest }) => quest.id).sort(), [...FIXED_IDS].sort(), 'Reward evidence must cover the exact 35 unique quests.');
  await assertMagneticBolt('final-process-restart');
  for (const { quest, payload } of completed) {
    const before = await driver.snapshot(quest.id);
    const replay = await driver.call('kromkaQuestAction', payload);
    assert.equal(replay.ok, true, `${quest.id}: persisted receipt replay rejected`);
    assert.equal((await driver.call('kromkaQuestAction', { ...payload, requestId: payload.requestId + '_after_restart' })).ok, false);
    assert.deepEqual(stableEconomy(await driver.snapshot(quest.id)), stableEconomy(before), `${quest.id}: restart replay changed economy`);
  }
  await driver.ipc('evidence', { summary: { fixedQuestIds: FIXED_IDS, completedQuests: completed.length,
    observedObjectives: completedObjectives.size, conditionContributionsRequired: 129, intermediateRestartQuestCount: checkpointed.size,
    selectedTerminalOutcomes: 35, all92BranchesPlayed: false, replayAfterRestart: true,
    limitations: ['Prior tutorial/prologue and canonical loadout were seeded only in disposable DATA_DIR.',
      'qaTravel bypasses travel between places; local NPC/object approaches use real movement and LOS.',
      'Unity desktop/mobile playthroughs and alternative authored outcomes remain separate acceptance.'] } });
  console.log('STORY NETWORK ACCEPTANCE PASS: all 35 quests, 99 observed objectives, all rewards/replays and nine grouped process restarts.');
};
