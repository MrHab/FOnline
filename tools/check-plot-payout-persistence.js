'use strict';

// Production payout, inventory, batching, persistence and ledger adapters with
// an injected atomic writer. Only runtime transport/geometry are substituted.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const vm = require('node:vm');
const plots = require('../src/server/crafting-plots');
const monetaryLedger = require('../src/server/monetary-ledger');
const monetaryCoverage = require('../src/server/monetary-coverage');
const { usesAuthoredWorldSites } = require('../src/server/authored-world-sites');
const rewardBudgetControl = require('../src/server/reward-budget-control');
const crypto = require('node:crypto');
const economyObservation = require('../src/server/economy-observation');
const ephemeralMoney = require('../src/server/ephemeral-money');
const ephemeralItems = require('../src/server/ephemeral-items');
const { collectMonetaryCustody } = require('../src/server/monetary-custody');
const { loadWorldEconomy } = require('../src/server/world-economy');
const source = fs.readFileSync('server.js', 'utf8');
const economy = loadWorldEconomy('data/kromka/economy.json');
const plain = value => JSON.parse(JSON.stringify(value));
function production(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, name);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}
function runtime({ payeeMarks = 20 } = {}) {
  const players = new Map(), rooms = new Map(), notifications = [], errors = [];
  const actors = [ ['payer', 1000], ['payee', payeeMarks], ['idle', 7] ].map(([name, marks]) => ({
    id: `socket_${name}`, userId: `user_${name}`, characterId: `char_${name}`,
    marksOnAccount: true, inventory: [{ id: 'silver', qty: marks }, { id: 'scrap', qty: 10 }],
    roomId: 'settlement', locationId: 'settlement', x: 0, z: 0
  }));
  actors.forEach(actor => players.set(actor.id, actor));
  const savesDb = { accounts: {}, characters: {}, craftingPlots: plots.normalizeCraftingPlotState({}, economy.plots) };
  for (const actor of actors) {
    savesDb.accounts[actor.userId] = { marks: actor.inventory[0].qty, sin: 0 };
    savesDb.characters[actor.userId] = { [actor.characterId]: { state: { inventory: { scrap: 10 } }, updatedAt: 1, summary: {} } };
  }
  const world = { sites: {}, worldZones: [], parties: {}, monetaryMetrics: { issued: 0, burned: 0, transferred: 0 } };
  savesDb.monetaryLedger = monetaryLedger.initialize(collectMonetaryCustody({ saves: savesDb, players, rooms, world,
    now: Date.now() }), { 'crafting-plots': savesDb.craftingPlots.metrics, 'world-sim': world.monetaryMetrics }, Date.now());
  let disk = plain(savesDb), reject = false, rejectNotice = false, attempts = 0, writes = 0;
  const loc = { id: 'settlement', safe: true, objects: [{ id: 'bench', interactive: { plotId: 'bench' } }] };
  const room = { id: 'settlement', locationId: 'settlement', enemies: new Map() };
  rooms.set(room.id, room);
  const context = vm.createContext({ Object, Number, String, Array, Map, Set, WeakMap, WeakSet, Math, Date,
    structuredClone, performance, console: { error: (...args) => errors.push(args.join(' ')) },
    players, rooms, savesDb, WORLD_ECONOMY: economy, monetaryLedger, monetaryCoverage, usesAuthoredWorldSites,
    serverRewardBudgetPolicyReady: false,
    GLOBAL_MAP: {}, ZONE_RUNTIME: { cities: () => [] }, rewardBudgetControl, crypto,
    SERVER_REWARD_BUDGET_AUDITS: new WeakMap(),
    economyObservation, ephemeralMoney, ephemeralItems, collectMonetaryCustody,
    SERVER_DEFERRED_PLOT_PAYOUTS: new WeakMap(), SERVER_DEFERRED_PLOT_PAYERS: new WeakMap(),
    SERVER_PENDING_PLAYER_PERSISTENCE: new Set(), serverMonetaryReady: true, serverMonetaryAuditAt: 0,
    serverEconomicMutationFrame: null, serverWorldPersistenceReady: false,
    serverEcologyPersistenceReady: false, serverEcologyPersistenceRequested: false,
    dangerEcologyState: null,
    WASTELAND_SIM: { state: () => world, save: () => true },
    serverAccountMarksActive: () => true, serverSinAccountFor: actor => savesDb.accounts[actor.userId],
    serverEnsureCombatState: actor => actor.serverCombat ||= { weapons: {} },
    // This fixture verifies money custody/persistence; budget proof is exercised
    // with the real telemetry book in check-player-reward-telemetry.js.
    serverRecordRewardTelemetry: () => false,
    serverNpcIsNaturalCreature: () => false, serverNpcWalletCustody: () => 'ephemeral', serverNpcWalletMarks: () => 0,
    activePlayerPersistenceMetrics: { writeAttempts: 0, writeFailures: 0, rowsStaged: 0,
      coalescedWritesAvoided: 0, writeTotalMs: 0, writeMaxMs: 0 },
    normalizeCharacterId: id => String(id || ''), ensureUserCharacterStore: id => savesDb.characters[id] || {},
    mergeAuthoritativeCharacterState: (old, _client, actor) => ({ ...old, inventory: plain(actor.inventory) }),
    summarizeState: state => ({ inventory: plain(state.inventory) }),
    serverBaseItemId: id => String(id || ''), SERVER_ITEM_IDS: new Set(['silver', 'scrap', 'knife']),
    serverItemStackLimit: () => 1e9, clamp: (value, min, max) => Math.max(min, Math.min(max, value)),
    serverCraftingPlotStore: () => savesDb.craftingPlots, takePlotPayout: plots.takePayout,
    creditPlotPayout: plots.creditPayout, scheduleServerPublicEventPersist: () => {},
    emitAuthoritativePlayerState: (actor, options) => {
      if (rejectNotice) throw new Error('Injected notification failure');
      notifications.push({ id: actor.id, ...options, marks: savesDb.accounts[actor.userId].marks });
    }, serverRecordItemFlow: () => {},
    KROMKA_STATE_STORE: { commit: ({ saves }) => {
      attempts++;
      if (reject) throw new Error('Injected atomic save failure');
      assert.equal(saves.monetaryLedger.lastAudit.gap, 0, 'A committed plot transaction lost or created cash');
      disk = plain(saves); writes++; return true;
    } },
    SERVER_CRAFT_RECIPE_STATIONS: { fixture: 'weapon_bench' }, SERVER_CRAFT_RECIPE_COSTS: { fixture: { scrap: 1 } },
    SERVER_CRAFT_RECIPE_OUTPUTS: { fixture: { id: 'knife', qty: 1 } }, SERVER_ITEM_BASE_PRICES: { knife: 100 },
    SERVER_REPAIRABLE_ITEM_IDS: new Set(), SERVER_WEAPONS: {}, SERVER_ARMOR_ITEMS: {},
    KROMKA_FIELD_RECIPE_INDEXES: { byId: {} }, serverCraftStationFeeForRecipe: () => 10,
    // The synthetic currency fixture has a T1 output; use the real building
    // effect gate while its inventory/prices remain the fixture's unit scope.
    KROMKA_ITEM_INDEXES: { byId: { knife: { tier: 1 } } }, stationEffects: plots.stationEffects,
    serverPlotsActive: () => true, normalizeLocationId: id => id, roomLocation: () => loc,
    serverCraftingObjectMatchesStation: () => true, serverLocationObjectWorldPoint: () => ({ x: 0, z: 0 }),
    locationTileDims: () => ({ w: 10, h: 10 }), serverInteractionHasLineOfSight: () => true,
    serverLocationHasPlots: () => true, ensurePlot: plots.ensurePlot, plotCraftFee: plots.plotCraftFee,
    wastelandSitesForLocation: () => [], wastelandSiteIsEconomic: () => true,
    syncServerActionProgressionPlayer: actor => actor, syncServerInventorySnapshot: actor => actor.inventory,
    serverCraftOutputQty: () => 1, serverClanBaseContextForPlayer: () => null,
    serverInventoryWeightWithEquipment: () => 0, serverCarryCapacity: () => 100,
    sanitizeCarrySnapshot: () => ({}), serverCraftFocusCost: () => 0,
    rollPlotReturns: plots.rollPlotReturns, plotReturnRate: plots.plotReturnRate,
    serverCityRefinesRecipe: () => false, serverSpendCraftFocus: () => true,
    economicItemFlows: { netConsumed: rows => rows }, serverItemTierGroup: () => '',
    recordUnleasedPlotCraftFee: plots.recordUnleasedCraftFee, publicPlot: plots.publicPlot,
    publicAuthoritativePlayerState: actor => actor
  });
  for (const name of ['serverReplacePlayerInventory', 'serverWithItemBasis', 'serverItemBasisActive', 'serverCraftItemBasisAction',
    'serverPlayerUseTelemetryId',
    'sanitizeServerInventorySnapshot', 'serverInventoryQty', 'serverInventoryAdd', 'serverInventoryRemove',
    'serverInventorySetRows', 'serverInventoryMergeRows', 'serverInventoryEnsureMinimumRows', 'serverConsumeCost',
    'serverStateInventoryWithout', 'serverApplyPlotPayout', 'serverDeliverPlotPayout', 'serverMonetaryCounterSources',
    'serverMonetaryCustody', 'serverMonetaryAdapterContract', 'serverSyncMonetaryLedger', 'serverRecordMonetaryFlow', 'persistSaves',
    'persistActivePlayerStates', 'persistActivePlayerState', 'serverCraftInventoryRequirements',
    'serverInventoryHasRequirements', 'serverInventoryApplyCraftTransaction', 'recordWastelandCraftingStationFee']) {
    vm.runInContext(production(name), context);
  }
  const [payer, payee, idle] = actors;
  return { context, savesDb, players, payer, payee, idle, notifications, errors,
    disk: () => disk, attempts: () => attempts, writes: () => writes,
    reject: value => { reject = value; }, rejectNotice: value => { rejectNotice = value; },
    marks: actor => context.serverInventoryQty(actor.inventory, 'silver') };
}

// Execute the real craft adapter: paying another online lessee must not write
// the recipient before the payer. The outer commit stages exactly both rows.
{
  const r = runtime(), c = r.context;
  const plot = plots.ensurePlot(r.savesDb.craftingPlots, economy.plots,
    { locationId: 'settlement', objectId: 'bench', station: 'weapon_bench' });
  Object.assign(plot, { lessee: { characterId: r.payee.characterId, name: 'Payee' }, leaseEndsAt: Date.now() + 1000000,
    feePct: .1 });
  const result = c.recordWastelandCraftingStationFee({ recipeId: 'fixture', station: 'weapon_bench',
    stationObjectId: 'bench', fee: 1000 }, r.payer);
  assert.equal(result.ok, true);
  assert.ok(result.fee > 0);
  assert.equal(r.writes(), 0, 'Craft payout published an earlier recipient-only save');
  assert.equal(r.notifications.length, 0);
  assert.equal(c.persistActivePlayerState(r.payer), true);
  assert.equal(r.writes(), 1);
  assert.equal(r.disk().accounts[r.payer.userId].marks, 1000 - result.fee);
  assert.equal(r.disk().accounts[r.payee.userId].marks, 20 + result.fee);
  assert.equal(c.activePlayerPersistenceMetrics.rowsStaged, 2, 'An untouched online player was saved');
  assert.equal(r.notifications.length, 1);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
}

// Failed save leaves live money/queue available for one later receiver commit,
// even after it disconnected. Queue retry does not repeat a monetary leg.
{
  const r = runtime(), c = r.context;
  c.serverInventoryRemove(r.payer, 'silver', 10);
  plots.creditPayout(r.savesDb.craftingPlots, r.payee.characterId, 10);
  assert.equal(c.serverDeliverPlotPayout(r.payee.characterId, { deferFor: r.payer }), 10);
  const head = plain(r.savesDb.craftingPlots.metrics), oldPayer = r.savesDb.characters[r.payer.userId][r.payer.characterId].state;
  r.reject(true);
  assert.throws(() => c.persistActivePlayerState(r.payer), /atomic save/);
  assert.equal(r.savesDb.characters[r.payer.userId][r.payer.characterId].state, oldPayer);
  assert.equal(r.disk().accounts[r.payer.userId].marks, 1000);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 2);
  assert.equal(r.notifications.length, 0);
  r.players.delete(r.payee.id);
  r.reject(false);
  assert.equal(c.persistActivePlayerState(r.payee), true);
  assert.equal(r.disk().accounts[r.payer.userId].marks, 990);
  assert.equal(r.disk().accounts[r.payee.userId].marks, 30);
  assert.deepEqual(plain(r.savesDb.craftingPlots.metrics), head);
  assert.equal(r.notifications.length, 1);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
}

// A timer or unrelated character must flush all pending touched wallets too.
for (const trigger of ['timer', 'unrelated']) {
  const r = runtime(), c = r.context;
  c.serverInventoryRemove(r.payer, 'silver', 10);
  plots.creditPayout(r.savesDb.craftingPlots, r.payee.characterId, 10);
  c.serverDeliverPlotPayout(r.payee.characterId, { deferFor: r.payer });
  r.reject(true);
  assert.throws(() => c.persistActivePlayerState(r.payer), /atomic save/);
  r.reject(false);
  if (trigger === 'timer') c.persistSaves(); else c.persistActivePlayerState(r.idle);
  assert.equal(r.writes(), 1);
  assert.equal(r.disk().accounts[r.payer.userId].marks, 990);
  assert.equal(r.disk().accounts[r.payee.userId].marks, 30);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
  assert.equal(r.notifications.length, 1);
}

// Real plot outbid moves the old escrow to its online owner's wallet, while
// the new bidder's debit and replacement escrow share the same atomic write.
{
  const r = runtime({ payeeMarks: 1000 }), c = r.context, store = r.savesDb.craftingPlots;
  const plot = plots.ensurePlot(store, economy.plots, { locationId: 'settlement', objectId: 'bench' });
  const first = plots.placePlotBid(store, economy.plots, plot.id,
    { characterId: r.payee.characterId, name: 'Payee' }, plots.minNextBid(plot, economy.plots), Date.now());
  assert(first.ok);
  c.serverInventoryRemove(r.payee, 'silver', first.plot.bid.amount);
  c.persistActivePlayerState(r.payee);
  const beforeWrites = r.writes(), amount = plots.minNextBid(plot, economy.plots);
  const placed = plots.placePlotBid(store, economy.plots, plot.id,
    { characterId: r.payer.characterId, name: 'Payer' }, amount, Date.now());
  assert(placed.ok && placed.refunded);
  c.serverInventoryRemove(r.payer, 'silver', amount);
  c.serverDeliverPlotPayout(placed.refunded.characterId, { deferFor: r.payer });
  assert.equal(r.writes(), beforeWrites);
  r.reject(true); assert.throws(() => c.persistActivePlayerState(r.payer), /atomic save/);
  r.reject(false); c.persistSaves();
  assert.equal(r.writes(), beforeWrites + 1);
  assert.equal(r.disk().accounts[r.payer.userId].marks, 1000 - amount);
  assert.equal(r.disk().accounts[r.payee.userId].marks, 1000);
  assert.equal(r.disk().craftingPlots.plots[plot.id].bid.amount, amount);
}

// Generic failed clan cost is registered only for the actual live actor; a
// timer commits its debited wallet and burn, preserving the untouched actor.
{
  const r = runtime(), c = r.context;
  assert.equal(c.serverConsumeCost(r.payer, { silver: 180 }), true);
  r.reject(true); assert.throws(() => c.persistActivePlayerState(r.payer), /atomic save/);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 1);
  r.reject(false); c.persistSaves();
  assert.equal(r.disk().accounts[r.payer.userId].marks, 820);
  assert.equal(r.disk().monetaryLedger.sources['item-costs'].totals.burned, 180);
  assert.equal(c.activePlayerPersistenceMetrics.rowsStaged, 2, 'Timer staged actors outside the failed operation');
}

// Standalone payout remains immediate, and committed notifications cannot roll
// back a successful save. A fake COW actor is never retained in global retry.
{
  const r = runtime(), c = r.context;
  c.serverInventoryRemove(r.payer, 'silver', 10);
  plots.creditPayout(r.savesDb.craftingPlots, r.payee.characterId, 10);
  // Persist the already debited payer for this standalone transfer fixture.
  c.persistActivePlayerState(r.payer);
  assert.equal(c.serverDeliverPlotPayout(r.payee.characterId), 10);
  assert.equal(r.notifications.length, 1);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
  c.serverInventoryRemove(r.payer, 'silver', 10);
  plots.creditPayout(r.savesDb.craftingPlots, r.payee.characterId, 10);
  c.serverDeliverPlotPayout(r.payee.characterId, { deferFor: r.payer });
  r.rejectNotice(true);
  assert.equal(c.persistActivePlayerState(r.payer), true);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0);
  assert.equal(r.errors.length, 1);
  r.rejectNotice(false);
  const trial = { ...r.idle, inventory: plain(r.idle.inventory) };
  r.reject(true); assert.throws(() => c.persistActivePlayerState(trial), /atomic save/);
  assert.equal(c.SERVER_PENDING_PLAYER_PERSISTENCE.size, 0, 'Rolled-back trial actor leaked into a later global save');
}

console.log('Plot payout persistence OK: actual craft, outbid, one touched-wallet commit, failed save/retry from either side/timer, disconnected payee, generic clan cost and post-commit notifications.');
