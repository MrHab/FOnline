#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const { collectMonetaryCustody, CUSTODY_KEYS } = require('../src/server/monetary-custody');
const auction = require('../src/server/faction-market');
const plots = require('../src/server/crafting-plots');
const caches = require('../src/server/exploration-caches');
const logistics = require('../src/server/wasteland-logistics');
const bags = require('../src/server/loot-bags');
const npcInventory = require('../src/server/npc-inventory');
const now = 1791890000000;
const owner = 'SENSITIVE_OWNER_SENTINEL';
const snapshot = value => JSON.stringify(value, (_, row) => row instanceof Map ? [...row.entries()] : row);
const coin = qty => [{ id: 'silver', qty }];
const empty = collectMonetaryCustody({ now });
assert.equal(empty.total, 0);
assert.equal(empty.pending, 0);
assert.deepEqual(empty.unresolved, []);
assert.deepEqual(empty.excluded, []);
assert.deepEqual(Object.keys(empty.byCustody), CUSTODY_KEYS);
assert.equal(collectMonetaryCustody({ now, saves: { characters: { u: { c: { state: {
  inventory: [{ itemId: 'silver', count: 7 }, { id: 'scrap', itemId: 'silver', qty: 10000 }]
} } } } } }).total, 7, 'legacy count/itemId fields follow the actual inventory adapter precedence');

let journal = caches.stageOpen(caches.normalizeState(), { ownerId: 'character:one',
  locationId: 'test-zone', defId: 'legacy-hidden', loot: coin(151), now }).state;
journal = caches.stageTake(journal, { ownerId: 'character:one', locationId: 'test-zone',
  defId: 'legacy-hidden', rows: coin(10), now: now + 1 }).state;
const worldActor = { id: 'world-one', hp: 10, inventory: coin(83), loot: coin(10000), caps: 10000 };
const archivedActor = { id: 'retired-one', hp: 10, inventory: coin(113) };
const bag = (id, amount) => bags.buildLootBag({ id, kind: 'backpack', rows: coin(amount), now,
  source: { type: 'player', id: owner } });
const fixture = {
  now, accountMarksEnabled: true,
  saves: {
    accounts: { userA: { marks: 100, sin: 10000, ledger: [{ delta: 10000 }] }, userB: { marks: 50 } },
    characters: { userA: {
      charA: { state: { inventory: { silver: 3 }, storage: { silver: 999 },
        factionStorages: { uprava: { silver: 999 } },
        worldState: { enemies: [{ id: owner, inventory: coin(5000) }] },
        locationStates: { privateLab: { enemies: [{ id: owner, inventory: coin(6000) }] } } } },
      charOther: { state: { inventory: { silver: 7 }, storage: { silver: 999 },
        factionStorages: { uprava: coin(2), old_klim: { silver: 3 } } } }
    }, userB: { charB: { state: { inventory: coin(5), storage: { silver: 4 } } } } },
    personalBases: { userA: { inventory: { silver: 43 } } },
    kromkaClans: { clans: { clan: { storage: { silver: 41 }, log: [{ silver: 10000 }] } } },
    markets: { books: { city: { orders: {
      buy: { id: 'buy', side: 'buy', escrow: 11, price: 10000, qty: 3 },
      sell: { id: 'sell', side: 'sell', price: 10000, qty: 4 }
    }, shelves: { one: { silver: 13, sales: 10000 } }, history: { silver: 10000 } } },
    legacyShelves: { one: { silver: 17 } } },
    market: { orders: { buy: { side: 'buy', escrow: 7 } }, shelves: { one: { silver: 19 } } },
    sinExchange: { orders: { buy: { side: 'buy', escrow: 29 } }, shelves: { one: { silver: 23 } } },
    craftingPlots: { plots: { p: { bid: { amount: 31 }, earned: 10000,
      stationCost: { scrap: 20 }, stationRefund: { amount: 10000 } } }, payouts: { one: 37 } },
    kromkaSieges: { events: {
      active: { challengers: [{ pledge: { silver: 47 } }] },
      settled: { challengers: [{ pledge: { silver: 10000 } }], pledgesSettledAt: now }
    } },
    blackMarket: { treasury: 10000, supplyReserve: { medkit: 53 },
      metrics: { pendingIssued: 5, issued: 10000, paid: 10000, supplyReserved: 10000 } },
    activityRewardGroups: { event: { awards: { one: { marks: 5, paidAt: 0 }, old: { marks: 10000, paidAt: now } } } },
    rewardSettlements: { old: { marks: 10000 } },
    explorationCaches: journal,
    lootBags: { roomA: [bag('old', 131)], roomB: [bag('kept', 139), { ...bag('expired', 10000), expiresAt: now }] },
    groundDrops: { roomA: [{ id: 'old', itemId: 'silver', qty: 141, createdAt: now }],
      roomB: [{ id: 'kept', itemId: 'silver', qty: 149, createdAt: now },
        { id: 'expired', itemId: 'silver', qty: 10000, createdAt: now - 1800001 }] }
  },
  players: new Map([['socket', { userId: 'userA', characterId: 'charA', marksOnAccount: true,
    inventory: coin(25), storage: { silver: 888 }, factionStorages: { free_artels: { silver: 4 } } }]]),
  world: {
    sites: { site: { stockpile: { silver: 59 }, retailMarkets: { retail: { key: 'retail', caps: 61, baseCaps: 10000 } } } },
    parties: { party: { cargo: { silver: 71 }, inventory: coin(73),
      actorSnapshots: [{ ...worldActor, inventory: coin(79) }] } },
    worldZones: [{ status: 'active', details: { actors: [worldActor, { id: 'dead', dead: true, inventory: coin(17) }] } },
      { status: 'resolved', details: { actors: [{ ...worldActor, inventory: coin(10000) }] } }],
    retiredWorldSites: {
      sites: { old: { stockpile: { silver: 101 }, retailMarkets: { old: { key: 'retail', caps: 103 } } } },
      parties: { old: { cargo: { silver: 107 }, inventory: coin(109), actorSnapshots: [archivedActor] } },
      worldZones: [{ status: 'resolved', details: { actors: [archivedActor] } }], cargoLedger: { old: { cargo: { silver: 10000 } } }
    }
  },
  rooms: new Map([['roomA', { id: 'roomA', enemies: new Map([
    ['live', { id: 'runtime-id', worldBattleActorId: 'world-one', inventory: coin(89) }],
    ['local', { id: 'local', inventory: coin(97), traderCaps: 10000 }],
    ['trader', { id: 'trader', inventory: coin(67), traderMarketKey: 'retail', traderMarket: { siteId: 'site' } }]
  ]), lootBags: new Map([['new', bag('new', 127)]]),
  groundItems: new Map([['new', { id: 'new', itemId: 'silver', qty: 137, createdAt: now }]]),
  containers: new Map([['author', { loot: coin(10000) }]]) }]])
};
const before = snapshot(fixture);
const result = collectMonetaryCustody(fixture);
const circulating = { accountMarks: 75, characterWallets: 12, characterStorage: 13,
  personalBases: 43, clanStorage: 41, marketEscrow: 47, marketShelves: 72,
  plotEscrow: 31, plotPayouts: 37, siegePledges: 47, supplyReserve: 53,
  siteStockpiles: 59, siteRetail: 61, partyCargo: 71, partyInventory: 73,
  npcWallets: 186, lootBags: 266, groundDrops: 286, explorationRemainders: 141 };
const frozen = { siteStockpiles: 101, siteRetail: 103, partyCargo: 107, partyInventory: 109,
  npcWallets: 130, lootBags: 10000, groundDrops: 10000 };
for (const source of CUSTODY_KEYS) assert.deepEqual(result.byCustody[source], {
  circulating: circulating[source] || 0, frozen: frozen[source] || 0,
  total: (circulating[source] || 0) + (frozen[source] || 0)
}, source);
assert.equal(result.circulating, Object.values(circulating).reduce((sum, value) => sum + value, 0));
assert.equal(result.frozen, 20550);
assert.equal(result.total, result.circulating + result.frozen);
assert.equal(result.pending, 5);
assert.deepEqual(result.unresolved, []);
assert(result.excluded.some(row => row.reason === 'historicalCharacterSnapshot'));
assert(result.excluded.some(row => row.reason === 'historicalWorldMirror'));
assert(result.excluded.some(row => row.reason === 'canonicalRetailMirror' && row.amount === 67));
assert.equal(snapshot(fixture), before, 'collector mutated actual owners or saved images');
assert(!JSON.stringify(result).includes(owner), 'aggregate report leaked an identity');
assert(!JSON.stringify(result).includes('roomA'), 'aggregate report leaked a room identity');

// Saved wallet migration is a transfer, not money creation. Account and live
// mirrors never coexist in the counted balance; a disabled account is frozen.
assert.equal(collectMonetaryCustody({ now, saves: { accounts: { u: { marks: 20 } },
  characters: { u: { c: { state: { inventory: { silver: 7 } } } } } } }).total, 27);
assert.equal(collectMonetaryCustody({ now, saves: { accounts: { u: { marks: 27 } },
  characters: { u: { c: { state: { inventory: {} } } } } } }).total, 27);
const disabled = collectMonetaryCustody({ now, accountMarksEnabled: false,
  saves: { accounts: { u: { marks: 20 } } }, players: [{ userId: 'u', characterId: 'c', inventory: coin(7) }] });
assert.equal(disabled.circulating, 7);
assert.equal(disabled.frozen, 20);
const cleared = collectMonetaryCustody({ ...fixture, rooms: [{ id: 'roomA', enemies: [], lootBags: [], groundItems: [] }] });
assert.equal(cleared.byCustody.lootBags.circulating, 139, 'an empty live bag collection must replace old save contents');
assert.equal(cleared.byCustody.groundDrops.circulating, 149);
// Passing TTL changes availability, not money stock. Only removing custody
// decreases the total, and a live cleared image suppresses the stale save.
const expirationFixture = { now, saves: { lootBags: { expiry: [bag('ttl-bag', 7)] },
  groundDrops: { expiry: [{ id: 'ttl-drop', itemId: 'silver', qty: 11, createdAt: now }] } } };
const fresh = collectMonetaryCustody(expirationFixture);
const expired = collectMonetaryCustody({ ...expirationFixture, now: now + 3600001 });
assert.equal(fresh.total, 18);
assert.equal(expired.total, fresh.total, 'expiry must not create a monetary burn before actual deletion');
assert.equal(expired.circulating, 0);
assert.equal(expired.frozen, 18);
assert.equal(collectMonetaryCustody({ ...expirationFixture, now: now + 3600001,
  rooms: [{ id: 'expiry', lootBags: [], groundItems: [] }] }).total, 0,
  'cleanup clears money once even while the old saved mirror still exists');
const corpseWorld = { parties: { one: { actorSnapshots: [{ id: 'corpse', hp: 100, inventory: coin(17) }] } },
  worldZones: [{ status: 'active', details: { actors: [{ id: 'corpse', dead: true, hp: 0, inventory: coin(17), loot: [] }] } }] };
const storedCorpse = collectMonetaryCustody({ now, world: corpseWorld });
assert.equal(storedCorpse.total, 17);
assert.equal(storedCorpse.circulating, 0);
assert.equal(storedCorpse.frozen, 17, 'active saved corpses must not resurrect money through alive party mirrors');
const emptiedCorpse = collectMonetaryCustody({ now, world: corpseWorld,
  rooms: [{ id: 'corpse-room', enemies: [{ id: 'runtime-corpse', worldBattleActorId: 'corpse', dead: true,
    inventory: [], loot: [], lootBagId: 'corpse-bag' }] }] });
assert.equal(emptiedCorpse.total, 0, 'prepared live corpse replaces its old saved inventory');
const destroyed = collectMonetaryCustody({ now, world: { parties: { one: { destroyed: true, state: 'destroyed',
  cargo: { silver: 7 }, inventory: coin(11) } } } });
assert.equal(destroyed.total, 18);
assert.equal(destroyed.frozen, 18, 'destroyed-but-retained party custody waits for actual removal');

// Exercise real escrow/payout/cargo mutators: moves preserve the actual total.
const book = auction.normalizeMarketStore();
const placed = auction.placeBuyOrder(book, { ownerCharacterId: 'buyer', itemId: 'scrap', qty: 2,
  price: 7, durationMs: 86400000 }, undefined, now);
assert.equal(placed.ok, true);
const held = collectMonetaryCustody({ now, saves: { market: book } });
assert.equal(held.total, 14);
assert.equal(auction.cancelOrder(book, placed.order.id, 'buyer', now + 1).ok, true);
assert.equal(collectMonetaryCustody({ now, saves: { market: book } }).total, held.total);
assert.equal(collectMonetaryCustody({ now, saves: { market: book, sinExchange: book,
  markets: { books: { sameReference: book } } } }).total, held.total, 'reference aliases duplicate the same book');

// Real legacy normalization retains orphan cash separately from unknown
// promises. Re-normalizing cannot move it into an active shelf or double it.
const quarantined = auction.normalizeMarketStore({ orders: {
  orphan: { id: 'orphan', side: 'buy', itemId: 'scrap', qty: 1, price: 37, escrow: 37 },
  unknown: { id: 'unknown', side: 'buy', ownerCharacterId: owner, itemId: 'scrap', qty: 1, price: 9, escrow: null }
} });
const quarantineReport = collectMonetaryCustody({ now, saves: { market: quarantined } });
assert.equal(quarantineReport.total, 37);
assert.equal(quarantineReport.circulating, 0);
assert.equal(quarantineReport.byCustody.marketQuarantine.frozen, 37);
assert.equal(quarantineReport.unresolved.find(row => row.reason === 'unresolved_buy_owner').count, 1,
  'quarantine and its paired diagnostic counted the same incident twice');
assert.equal(quarantineReport.unresolved.find(row => row.reason === 'invalid_buy_escrow').count, 1);
assert(!JSON.stringify(quarantineReport).includes(owner));
assert(!JSON.stringify(quarantineReport).includes('orders.orphan'));
assert.deepEqual(collectMonetaryCustody({ now, saves: { market: auction.normalizeMarketStore(quarantined) } }),
  quarantineReport, 'repeat normalization reactivated or duplicated held money');
const collateralRepair = auction.normalizeMarketStore({ orders: {
  short: { id: 'short', side: 'buy', ownerCharacterId: owner, itemId: 'scrap', qty: 3, price: 4, escrow: 9 }
} });
const repairedReport = collectMonetaryCustody({ now, saves: { market: collateralRepair } });
assert.equal(repairedReport.total, 9);
assert.deepEqual(repairedReport.unresolved, [], 'a proved escrow-to-shelf refund is a resolved migration');
const unknownDiagnostic = collectMonetaryCustody({ now, saves: { market: { monetaryDiagnostics: [
  { code: owner, path: 'private.owner.path', originalValue: owner },
  { code: 'monetary_counter_overflow', path: 'metrics.transferred', unrecordedTransfer: '9007199254740992' }
] } } });
assert(unknownDiagnostic.unresolved.some(row => row.reason === 'unknownMonetaryDiagnostic'));
assert(unknownDiagnostic.unresolved.some(row => row.reason === 'monetary_counter_overflow'));
assert(!JSON.stringify(unknownDiagnostic).includes(owner));
assert(!JSON.stringify(unknownDiagnostic).includes('private.owner.path'));

// The actual adapter converts only the legacy scalar; a current empty wallet
// and a live replacement cannot revive old caps after those marks were spent.
const legacyActor = { id: 'legacy', hp: 10, inventory: [], inventoryVersion: 0, caps: 13, traderCaps: 99 };
const legacyWorld = { worldZones: [{ status: 'active', details: { actors: [legacyActor] } }] };
const legacyOptions = { now, world: legacyWorld, isNaturalCreature: actor => actor.species === 'rat' };
const scalarReport = collectMonetaryCustody(legacyOptions);
assert.equal(scalarReport.total, 13);
assert.deepEqual(scalarReport.unresolved, []);
const adapted = npcInventory.materializeNpcCapsInventory(legacyActor, { naturalCreature: false });
assert.equal(collectMonetaryCustody({ ...legacyOptions, world: { worldZones: [{ status: 'active',
  details: { actors: [{ ...legacyActor, ...adapted }] } }] } }).total, scalarReport.total,
  'converting an existing scalar wallet into rows must be a transfer');
const currentEmpty = collectMonetaryCustody({ ...legacyOptions, world: { worldZones: [{ status: 'active',
  details: { actors: [{ ...legacyActor, inventoryVersion: 1 }] } }] } });
assert.equal(currentEmpty.total, 0);
assert.equal(collectMonetaryCustody({ ...legacyOptions, rooms: [{ id: 'live', enemies: [{
  id: 'runtime', worldBattleActorId: 'legacy', inventory: [], inventoryVersion: 1, caps: 13
}] }] }).total, 0, 'live spent rows replaced the old scalar mirror');
assert.equal(collectMonetaryCustody({ ...legacyOptions, world: { worldZones: [{ status: 'active',
  details: { actors: [{ ...legacyActor, species: 'rat' }] } }] } }).total, 0);
const unclassifiedScalar = collectMonetaryCustody({ now, world: legacyWorld });
assert.equal(unclassifiedScalar.total, 0);
assert(unclassifiedScalar.unresolved.some(row => row.reason === 'unclassifiedLegacyScalarWallet'));
assert.equal(collectMonetaryCustody({ ...legacyOptions, world: { worldZones: [{ status: 'active',
  details: { actors: [{ ...legacyActor, inventory: coin(7) }] } }] } }).total, 7,
  'an existing positive silver row has precedence over a scalar mirror');
const retailWorld = { sites: { site: { stockpile: { silver: 13 },
  retailMarkets: { retail: { key: 'retail', caps: 17 } } } } };
const retailMirror = { id: 'display', inventory: coin(99), traderMarketKey: 'retail', traderMarket: { siteId: 'site' } };
for (const dead of [false, true]) {
  const mirrorReport = collectMonetaryCustody({ now, world: retailWorld,
    rooms: [{ id: 'retail-room', enemies: [{ ...retailMirror, dead, loot: coin(199) }] }] });
  assert.equal(mirrorReport.total, 30, 'display/corpse mirror replaced the canonical retail wallet');
  assert.deepEqual(mirrorReport.unresolved, []);
  assert(mirrorReport.excluded.some(row => row.reason === 'canonicalRetailMirror'));
}
const personalRetail = collectMonetaryCustody({ now, world: retailWorld,
  rooms: [{ id: 'retail-room', enemies: [{ ...retailMirror, personalTrade: true }] }] });
assert.equal(personalRetail.total, 30, 'ambiguous personal pocket was fabricated as a distinct second wallet');
assert(personalRetail.unresolved.some(row => row.reason === 'ambiguousPersonalRetailWallet' && row.amount === 99));
const worldProofDiagnostics = collectMonetaryCustody({ now, world: {
  monetaryDiagnostics: [
    { code: 'actor_burn_wallet_mismatch', actorId: owner, silver: 23 },
    { code: 'retail_snapshot_balance_changed', siteId: owner, marketKey: 'private-market' },
    { code: 'legacy_actor_wallet_unproven', actorId: owner },
    { code: owner, metadata: owner }
  ], monetaryBurnReceipts: { privateReceipt: { actorId: owner, silver: 50000, reason: 'reward_conversion' } }
} });
assert.equal(worldProofDiagnostics.total, 0, 'A burn receipt or diagnostic became an actual wallet');
assert(worldProofDiagnostics.unresolved.some(row => row.reason === 'actor_burn_wallet_mismatch' && row.count === 1));
assert(worldProofDiagnostics.unresolved.some(row => row.reason === 'retail_snapshot_balance_changed'));
assert(worldProofDiagnostics.unresolved.some(row => row.reason === 'legacy_actor_wallet_unproven'));
assert(worldProofDiagnostics.unresolved.some(row => row.reason === 'unknownWorldMonetaryDiagnostic'));
assert(!JSON.stringify(worldProofDiagnostics).includes(owner));
assert(!JSON.stringify(worldProofDiagnostics).includes('private-market'));
const plotState = plots.normalizeCraftingPlotState(null, plots.DEFAULT_CRAFTING_PLOT_CONFIG);
plots.creditPayout(plotState, 'payee', 19);
const player = { userId: 'user', characterId: 'payee', inventory: [] };
const prior = collectMonetaryCustody({ now, saves: { craftingPlots: plotState }, players: [player] });
player.inventory = coin(plots.takePayout(plotState, 'payee', 4));
assert.equal(collectMonetaryCustody({ now, saves: { craftingPlots: plotState }, players: [player] }).total, prior.total);
const cargoParty = { id: 'cargo', cargo: { silver: 23 }, inventory: [] };
const cargoLedger = {};
logistics.registerCargoDeparture(cargoLedger, cargoParty, 'from', 'to', 1);
assert.equal(collectMonetaryCustody({ now, world: { parties: { cargo: cargoParty }, cargoLedger } }).total, 23);
logistics.settleCargoArrival(cargoLedger, cargoParty, 'to', cargoParty.cargo, 2);
cargoParty.cargo = {};
assert.equal(collectMonetaryCustody({ now, world: { sites: { to: { stockpile: { silver: 23 } } },
  parties: { cargo: cargoParty }, cargoLedger } }).total, 23);

for (const invalid of [null, NaN, Infinity, -1, 1.5, '7', Number.MAX_SAFE_INTEGER + 1]) {
  const bad = collectMonetaryCustody({ now, saves: { accounts: { u: { marks: invalid } },
    blackMarket: { supplyReserve: { ammo: invalid }, metrics: { pendingIssued: invalid } } } });
  assert.equal(bad.total, 0);
  assert(bad.unresolved.some(row => row.reason === 'invalidQuantity'));
  assert(!JSON.stringify(bad).includes('"u"'));
}
const conflicted = collectMonetaryCustody({ now, world: { worldZones: [
  { status: 'active', details: { actors: [{ id: 'same', hp: 10, inventory: coin(3) }] } },
  { status: 'active', details: { actors: [{ id: 'same', hp: 10, inventory: coin(9) }] } }
] } });
assert.equal(conflicted.total, 0, 'conflicting authoritative snapshots cannot invent a selected wallet');
assert(conflicted.unresolved.some(row => row.reason === 'conflictingMirrors'));
const resolved = collectMonetaryCustody({ now, world: { worldZones: [
  { status: 'active', details: { actors: [{ id: 'same', hp: 10, inventory: coin(3) }] } },
  { status: 'active', details: { actors: [{ id: 'same', hp: 10, inventory: coin(9) }] } }
] }, rooms: [{ id: 'room', enemies: [{ id: 'runtime', worldBattleActorId: 'same', inventory: coin(12) }] }] });
assert.equal(resolved.total, 12);
assert.deepEqual(resolved.unresolved, [], 'actual live ownership resolves historical conflicts');
const ambiguous = collectMonetaryCustody({ now, world: { worldZones: [
  { status: 'resolved', details: { actors: [{ id: 'unowned', hp: 10, inventory: coin(31) }] } }
] } });
assert.equal(ambiguous.total, 0);
assert(ambiguous.unresolved.some(row => row.reason === 'unownedInactiveActor'));
const missing = collectMonetaryCustody({ now, saves: { market: { orders: { one: { side: 'buy', qty: 10, price: 10 } } } } });
assert.equal(missing.total, 0, 'missing escrow is not manufactured from a price');
assert(missing.unresolved.some(row => row.reason === 'missingEscrow'));
const pending = collectMonetaryCustody({ now, saves: { blackMarket: { treasury: 500, metrics: { pendingIssued: 5 } },
  activityRewardGroups: { one: { awards: { one: { marks: 5 }, paid: { marks: 100, paidAt: now } } } } } });
assert.equal(pending.total, 0);
assert.equal(pending.pending, 5);
assert.deepEqual(pending.unresolved, []);
const mismatch = collectMonetaryCustody({ now, saves: { blackMarket: { metrics: { pendingIssued: 3 } },
  activityRewardGroups: { one: { awards: { one: { marks: 5 } } } } } });
assert.equal(mismatch.pending, 3);
assert(mismatch.unresolved.some(row => row.reason === 'pendingMirrorMismatch'));
const duplicatePlayers = collectMonetaryCustody({ now,
  saves: { accounts: { u: { marks: 100 } }, characters: { u: { c: { state: { inventory: coin(100) } } } } },
  players: [{ userId: 'u', characterId: 'c', marksOnAccount: true, inventory: coin(3) },
    { userId: 'u', characterId: 'c', marksOnAccount: true, inventory: coin(9) }] });
assert.equal(duplicatePlayers.total, 0, 'multiple live owners must not choose a wallet or stale save');
assert(duplicatePlayers.unresolved.some(row => row.reason === 'multipleLiveOwners'));
const duplicateRooms = collectMonetaryCustody({ now, saves: { lootBags: { duplicate: [bag('old', 99)] } },
  rooms: [{ id: 'duplicate', lootBags: [bag('one', 3)] }, { id: 'duplicate', lootBags: [bag('two', 9)] }] });
assert.equal(duplicateRooms.total, 0);
assert(duplicateRooms.unresolved.some(row => row.reason === 'multipleLiveRooms'));
assert.throws(() => collectMonetaryCustody({ now, saves: { accounts: { a: { marks: Number.MAX_SAFE_INTEGER }, b: { marks: 1 } } } }), /safe integer/);
assert.throws(() => collectMonetaryCustody({ now: Infinity }), /timestamp/);

const epochActor = { id: 'reused_actor', hp: 10, inventoryVersion: 3,
  monetaryWalletEpoch: 'actor_new', inventory: coin(7) };
const epochSite = { id: 'site', monetaryEpochs: { treasury: 'site_treasury' }, stockpile: { silver: 13 },
  retailMarkets: { market: { key: 'market', caps: 17, monetaryEpoch: 'retail_epoch' } } };
const epochParty = { id: 'party', monetaryEpochs: { cargo: 'party_cargo' }, cargo: { silver: 11 },
  actorSnapshots: [epochActor] };
const epochs = collectMonetaryCustody({ now,
  world: { sites: { site: epochSite }, parties: { party: epochParty },
    worldZones: [{ status: 'active', details: { actors: [epochActor] } }],
    retiredWorldSites: { sites: { site_old: epochSite }, parties: { party_old: epochParty } },
    monetaryLifecycle: { holdings: {
      actor_new: { silver: 7, status: 'awaitingLiveRelease' },
      actor_old: { silver: 23, status: 'frozen', ownerId: 'reused_actor' }
    }, disposed: { no_longer_money: { silver: 999999 } } } },
  rooms: [{ id: 'room', enemies: [
    { ...epochActor, worldBattleActorId: epochActor.id, inventory: coin(5) },
    { id: 'retail_mirror', traderMarketKey: 'market', wastelandSiteId: 'site', inventory: coin(31) }
  ] }],
  saves: { legacyCurrencyMigration: { holds: { held: { heldMarks: 19 } },
    sourceQuarantine: { raw: { heldMarks: 2, rawSource: { loot: coin(10000) } } },
    receipts: { paid: { originalMarks: 10000 } } },
  worldBosses: { boss: { reward: { contents: { chest: { loot: coin(5) } } } } } },
  dangerEcology: { lairs: new Map([['lair', { loot: coin(3) }]]) } });
assert.equal(epochs.total, 98, 'Wallet epochs deduplicate across archives/holdings but retain older generations');
assert.equal(epochs.byCustody.npcWallets.circulating, 5);
assert.equal(epochs.byCustody.worldRetirementReserves.frozen, 23);
assert.equal(epochs.byCustody.legacyCurrencyReserves.frozen, 21);
assert.equal(epochs.byCustody.siteRetail.total, 17, 'Retail mirror never becomes a personal wallet');
assert.equal(epochs.unresolved.length, 0);

console.log('Monetary custody OK: actual owners, epoch deduplication across archives/live/retirement, old generations, legacy/boss/ecology reserves, receipt exclusion, conservation and aggregate-only diagnostics.');
