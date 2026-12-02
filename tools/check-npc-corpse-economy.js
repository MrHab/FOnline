'use strict';
const assert = require('node:assert/strict');
const path = require('node:path');
const market = require('../src/server/reward-market');
const ledger = require('../src/server/monetary-ledger');
const npcItemProvenance = require('../src/server/npc-item-provenance');
const premiumRewards = require('../src/server/premium-rewards');
const { creditShelfSilver } = require('../src/server/faction-market');
const { loadWorldEconomy, npcRemnantRows } = require('../src/server/world-economy');
const kromkaTiers = require('../src/server/kromka-tiers');
const { createDeliveryFixture, loadFunctions, catalogs, items, plain } = require('./check-premium-reward-delivery');
const economy = loadWorldEconomy(path.resolve(__dirname, '../data/kromka/economy.json'));
const config = economy.blackMarket;
const now = () => Date.now();
const qty = (rows, id) => (rows || []).filter(row => row.id === id).reduce((sum, row) => sum + row.qty, 0);

function createNpcFixture(stock = []) {
  const f = createDeliveryFixture(), c = f.context;
  const state = market.attachCatalog(market.normalizeState({}, config), items);
  if (stock.length) market.bootstrap(state, config, stock, 'fixture');
  const players = [f.player('a', { x: 0, z: 0, xp: 0 }),
    f.player('b', { x: 0, z: 0, xp: 0, premium: true })];
  Object.assign(c, { npcItemProvenance, serverEconomicMutationFrame: null,
    SERVER_PENDING_PLAYER_PERSISTENCE: new Set(), monetaryLedger: ledger,
    savesDb: { monetaryLedger: ledger.initialize({ total: 0, circulating: 0, frozen: 0 }, {}, 0) },
    WASTELAND_SIM: { state: () => ({ sites: {}, parties: {}, worldZones: [] }),
      itemFlowReceipt: () => null, latestItemFlowReceipt: () => null },
    marketCreditShelfSilver: creditShelfSilver, WORLD_ECONOMY: economy, rewardMarket: market, npcRemnantRows,
    kromkaTiers, KROMKA_TIER_CONFIG: catalogs.config,
    serverBlackMarketStore: () => state,
    serverRecordItemFlow: input => market.recordItemFlow(state, config, input),
    serverBlackMarketItemPrice: id => items.find(item => item.id === id)?.basePrice || 0,
    serverNpcIsNaturalCreature: () => false,
    serverRoomTier: room => room.tier, roomLocation: room => room,
    locationPvpMode: room => room.mode, livePlayersInRoom: room => room.background ? [] : players,
    serverInventoryMergeRows: (left, right) => c.sanitizeServerInventorySnapshot([...left, ...right]),
    serverGrantXp: (player, xp, options) => { assert.equal(options.premiumApplied, true); player.xp += xp; },
    publicAuthoritativePlayerState: () => ({}), io: { to: () => ({ emit: () => {} }) },
    serverMarkBlackMarketDirty: () => {},
    naturalCreatureRetirement: { pending: () => false }
  });
  loadFunctions(c, ['serverQueueEconomicParticipants', 'serverQueueMonetaryRecipient',
    'serverAfterEconomicCommit', 'serverRecordMonetaryFlow', 'serverPayMarketProceeds',
    'serverNpcWalletMarks', 'serverNpcRewardSupplyItem', 'serverStageNpcItemTransition',
    'serverNpcWalletCustody', 'serverBurnNpcRewardWallet', 'serverCheckSettledNpcCurrency', 'serverNpcGearKind',
    'serverApplyNpcCorpseEconomy', 'serverSettleNpcReward', 'serverPrepareNpcCorpseLoot']);
  return { ...f, state, context: c, payees: players,
    room: { locationId: 'settlement', tier: 2, mode: 'pvp', rng: () => .99 } };
}
function enemy(eventId, extra = {}) {
  return { id: eventId, rewardEventId: eventId, dead: true, x: 0, z: 0,
    rewardBaseMarks: 100, rewardBaseXp: 100, loot: [], rewardContributions: {
      a: { damage: 1, at: now() }, b: { damage: 1, at: now() } }, ...extra };
}
function snapshot(f, actor) {
  return JSON.stringify({ state: f.state, players: f.payees, actor, shelves: [...f.shelves] });
}
function world(f, id) { return f.state.itemFlows.byItem[id]?.world || 0; }

function checkExistingSettlement() {
  const f = createNpcFixture([{ id: 'medkit', qty: 2 }]), c = f.context;
  const converted = c.serverApplyNpcCorpseEconomy([{ id: 'pistol', qty: 1 },
    { id: 'silver', qty: 100 }, { id: 'medkit', qty: 2 }], f.room, () => 0);
  assert.equal(qty(converted, 'pistol'), 0, 'NPC manufactured gear escaped the warehouse');
  assert.ok(qty(converted, 'weaponParts')); assert.equal(qty(converted, 'silver'), 100);
  const actor = enemy('corpsefixture', { loot: plain(converted) });
  assert.equal(c.serverSettleNpcReward(actor, f.room), true);
  const expected = Math.floor(100 * config.tierMoney[1] * config.dangerMoney.pvp);
  assert.equal(f.state.metrics.funded, Math.floor(expected * market.treasuryShareForTier(config, 2)));
  const premium = f.state.receipts.npc_corpsefixture.awards.find(row => row.id === 'b');
  assert.equal(qty(f.payees[1].inventory, 'silver'), Math.floor(premium.baseMarks * 1.5));
  assert.equal(f.payees[1].xp, Math.floor(premium.baseXp * 1.5));
  assert.equal(qty(actor.loot, 'silver'), 0); assert.equal(qty(actor.loot, 'medkit'), 2);
  assert.equal(market.stockCount(f.state, 'medkit'), 0, 'consumable reward was manufactured');
  const before = snapshot(f, actor);
  assert.equal(c.serverSettleNpcReward(actor, f.room), false); assert.equal(snapshot(f, actor), before);

  const background = enemy('background', { loot: [{ id: 'silver', qty: 100 }, { id: 'medkit', qty: 1 }] });
  c.serverSettleNpcReward(background, { ...f.room, background: true });
  assert.equal(f.state.metrics.activities, 1); assert.equal(background.loot.length, 0);
  const naturalBackground = enemy('background-natural', {
    generatedNaturalLoot: [{ id: 'trophy_rat', qty: 2 }], loot: [{ id: 'trophy_rat', qty: 2 }] });
  const issuedBefore = f.state.metrics.issued;
  c.serverSettleNpcReward(naturalBackground, { ...f.room, background: true });
  c.serverSettleNpcReward(naturalBackground, { ...f.room, background: true });
  assert.equal(world(f, 'trophy_rat'), 2); assert.equal(f.state.metrics.issued, issuedBefore);
  assert.equal(market.availableOrder(f.state, config, 'trophy_rat').qty, 0);
  const tagged = enemy('tagged', { maxHp: 100, rewardContributions: { a: { damage: 1, at: now() } } });
  c.serverSettleNpcReward(tagged, f.room);
  assert.equal(f.state.receipts.npc_tagged.budget,
    Math.floor(100 * .01 * config.tierMoney[1] * config.dangerMoney.pvp));
  const pockets = enemy('pocket', { rewardBaseMarks: undefined, maxHp: 1,
    loot: [{ id: 'silver', qty: 9999 }], rewardContributions: { a: { damage: 1, at: now() } } });
  c.serverSettleNpcReward(pockets, f.room);
  assert.equal(f.state.receipts.npc_pocket.budget,
    Math.floor(config.activityMarks.enemy * config.tierMoney[1] * config.dangerMoney.pvp));
  const trophies = enemy('trophies', { rewardBaseMarks: 18, rewardActivityKind: 'mutant', maxHp: 2,
    loot: [{ id: 'trophy', qty: 2 }] });
  c.serverSettleNpcReward(trophies, f.room); assert.equal(f.state.orders.trophy.requested, 2);
  c.serverSettleNpcReward(trophies, f.room); assert.equal(f.state.orders.trophy.requested, 2);
  c.serverNpcIsNaturalCreature = () => true;
  for (const species of catalogs.culinaryConfig.species) {
    const bounded = enemy(`bounded_${species.id}`, { creatureTypeId: species.id, tier: 5, maxHp: 1,
      rewardContributions: { a: { damage: 1, at: now() } } });
    c.serverSettleNpcReward(bounded, { ...f.room, tier: 5 });
    assert.equal(f.state.receipts[`npc_bounded_${species.id}`].budget,
      Math.floor(100 * config.tierMoney[kromkaTiers.enemyTier(catalogs.config, species.id, 5) - 1] * config.dangerMoney.pvp),
      `${species.id} earned cash above its allowed tier`);
  }
}

function checkContributionAndSpawnAccounting() {
  const f = createNpcFixture([{ id: 'medkit', qty: 16 }]), c = f.context;
  const generated = [{ id: 'trophy_rat', qty: 16 }];
  // This is the actual spawn accounting contract: generation was recorded
  // before death and its physical corpse remains the original owner.
  c.serverRecordItemFlow({ world: generated });
  const actor = enemy('partial-premium', { maxHp: 8, generatedNaturalLoot: generated,
    naturalFlowRecorded: plain(generated), premiumCorpseRewardLoot: [{ id: 'ore', qty: 16 }],
    loot: [{ id: 'medkit', qty: 16 }, ...generated, { id: 'ore', qty: 16 }],
    rewardContributions: { a: { damage: 3, at: now() }, b: { damage: 1, at: now() } } });
  actor.inventory = plain(actor.loot);
  assert.equal(c.serverSettleNpcReward(actor, f.room), true);
  const receipt = f.state.receipts['npc_partial-premium'];
  const normal = receipt.awards.find(row => row.id === 'a'), premium = receipt.awards.find(row => row.id === 'b');
  assert.deepEqual(plain(normal.bonusLoot.loot), []);
  assert.deepEqual(plain(premium.bonusLoot.loot).sort((a, b) => a.id.localeCompare(b.id)),
    [{ id: 'medkit', qty: 1 }, { id: 'ore', qty: 1 }, { id: 'trophy_rat', qty: 1 }]);
  for (const id of ['medkit', 'ore', 'trophy_rat']) {
    assert.equal(qty(f.payees[0].inventory, id), 0, 'personal premium leaked to a group member');
    assert.equal(qty(f.payees[1].inventory, id), 1, 'participation or contribution was applied twice');
  }
  assert.equal(qty(actor.loot, 'medkit'), 8); assert.equal(market.stockCount(f.state, 'medkit'), 7);
  assert.equal(qty(actor.loot, 'trophy_rat'), 16); assert.equal(qty(actor.loot, 'ore'), 16);
  assert.equal(world(f, 'trophy_rat'), 17, 'spawned natural rows were reissued at death');
  assert.equal(world(f, 'ore'), 1); assert.equal(world(f, 'medkit'), 0);
  assert.equal(f.state.metrics.issued, receipt.awards.reduce((sum, row) => sum + row.marks, 0));
  const frozen = JSON.stringify(receipt), before = snapshot(f, actor);
  f.payees[1].premium = false;
  const afterExpiry = snapshot(f, actor);
  assert.equal(c.serverSettleNpcReward(actor, f.room), false);
  assert.equal(snapshot(f, actor), afterExpiry); assert.equal(JSON.stringify(receipt), frozen);
  f.payees[1].premium = true; assert.equal(snapshot(f, actor), before);
  // Receipt restore is authoritative even if the calling NPC loses its local
  // settled hint; it cannot pay or draw that already frozen personal bonus.
  const restarted = market.attachCatalog(market.normalizeState(plain(f.state), config), items);
  c.serverBlackMarketStore = () => restarted;
  const inventories = JSON.stringify(f.payees);
  const stockBefore = JSON.stringify(restarted.stock), metricsBefore = JSON.stringify(restarted.metrics);
  actor.rewardMarketSettled = false;
  assert.equal(c.serverSettleNpcReward(actor, f.room), false);
  assert.equal(JSON.stringify(f.payees), inventories); assert.equal(JSON.stringify(restarted.stock), stockBefore);
  assert.equal(JSON.stringify(restarted.metrics), metricsBefore);
}

function checkRemainingNaturalAndUntrustedLoot() {
  const f = createNpcFixture(), c = f.context;
  const generated = [{ id: 'trophy_rat', qty: 16 }];
  c.serverRecordItemFlow({ world: generated });
  let eventId;
  for (let index = 0; index < 1000; index++) {
    const candidate = `remaining_${index}`;
    const roll = premiumRewards.roll({ eventId: `npc_${candidate}`, ownerId: 'b', namespace: 'activity-natural', itemId: 'trophy_rat' });
    if (roll >= .25 && roll < .5) { eventId = candidate; break; }
  }
  assert.ok(eventId);
  const actor = enemy(eventId, { maxHp: 8, generatedNaturalLoot: generated, naturalFlowRecorded: generated,
    loot: [{ id: 'trophy_rat', qty: 8 }, { id: 'ore', qty: 16 }],
    rewardContributions: { a: { damage: 3, at: now() }, b: { damage: 1, at: now() } } });
  c.serverSettleNpcReward(actor, f.room);
  assert.equal(qty(f.payees[1].inventory, 'trophy_rat'), 1,
    'remaining source qty or uniform participation was scaled twice');
  assert.equal(world(f, 'trophy_rat'), 17);
  assert.equal(qty(f.payees[1].inventory, 'ore'), 0, 'arbitrary corpse contents were treated as authored premium source');
  assert.equal(world(f, 'ore'), 0);
  const absent = enemy('already-removed', { generatedNaturalLoot: generated, naturalFlowRecorded: generated,
    loot: [], rewardContributions: { b: { damage: 1, at: now() } } });
  c.serverSettleNpcReward(absent, f.room);
  assert.equal(qty(f.payees[1].inventory, 'trophy_rat'), 1, 'previously removed natural loot was copied');
  assert.equal(world(f, 'trophy_rat'), 17);
}

function checkTrustedConversionAndShortage() {
  const f = createNpcFixture(), c = f.context;
  // Eight real firearms deterministically convert to four weapon parts and
  // eight ore. The preexisting eight ore are not a new authored source.
  const actor = enemy('trusted-remnants', { maxHp: 1,
    inventory: [{ id: 'pistol', qty: 8 }, { id: 'ore', qty: 8 }],
    rewardContributions: { b: { damage: 1, at: now() } } });
  c.serverPrepareNpcCorpseLoot(actor, { ...f.room, rng: () => 0 });
  assert.deepEqual(plain(actor.premiumCorpseRewardLoot), [{ id: 'ore', qty: 8 }, { id: 'weaponParts', qty: 4 }]);
  assert.equal(qty(actor.loot, 'pistol'), 0); assert.equal(qty(actor.loot, 'ore'), 16);
  assert.equal(qty(f.payees[1].inventory, 'ore'), 4); assert.equal(qty(f.payees[1].inventory, 'weaponParts'), 2);
  assert.equal(f.state.itemFlows.byItem.pistol.destroyed, 8);
  assert.equal(f.state.itemFlows.byItem.ore.recycled, 8); assert.equal(world(f, 'ore'), 4);
  const before = snapshot(f, actor);
  c.serverPrepareNpcCorpseLoot(actor, { ...f.room, rng: () => 0 });
  assert.equal(snapshot(f, actor), before, 'trusted conversion or premium was repeated');

  const short = createNpcFixture(), s = short.context;
  const shortage = enemy('shortage', { maxHp: 1, rewardAllowGear: false,
    loot: [{ id: 'medkit', qty: 8 }], rewardContributions: { b: { damage: 1, at: now() } } });
  s.serverSettleNpcReward(shortage, short.room);
  const award = short.state.receipts.npc_shortage.awards[0];
  assert.deepEqual(plain(award.bonusLoot.loot), []); assert.equal(qty(shortage.loot, 'medkit'), 0);
  assert.equal(qty(short.payees[1].inventory, 'medkit'), 0);
  assert.equal(short.state.orders.medkit.requested, 12, 'shortage omitted base or personal premium demand');
  assert.equal(world(short, 'medkit'), 0);
  assert.equal(qty(short.payees[1].inventory, 'silver'), award.marks, 'missing stock was compensated with money');
  const emptyBefore = snapshot(short, shortage);
  s.serverSettleNpcReward(shortage, short.room); assert.equal(snapshot(short, shortage), emptyBefore);
}

module.exports = { createNpcFixture, enemy };
if (require.main === module) {
  checkExistingSettlement();
  checkContributionAndSpawnAccounting();
  checkRemainingNaturalAndUntrustedLoot();
  checkTrustedConversionAndShortage();
  console.log('NPC corpse economy OK: native settlement/delivery, personal contribution and participation, spawn-recorded natural bonus once, trusted conversion only, stock shortage/demand, bounded species tiers and replay/restart.');
}
