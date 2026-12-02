'use strict';

// A reviewed inventory of reachable cash mutation families. This is a gate for
// claiming source coverage, not a substitute for the ledger's balance audit.
const VERSION = 1;
const REQUIRED_WORLD_MODEL = Object.freeze({
  npcTraders: false, wildTraders: false, npcStations: false, npcGearDrops: false,
  blackMarket: true, cityAuctions: true, accountSin: true, accountMarks: true,
  dangerCells: true, dangerEcology: true
});
const DISABLED_POLICIES = Object.freeze([
  Object.freeze({ id: 'legacy-npc-traders', flag: 'npcTraders', expected: false,
    guard: 'serverNpcTradeOpen' }),
  Object.freeze({ id: 'legacy-wild-traders', flag: 'wildTraders', expected: false,
    guard: 'serverNpcTradeOpen' }),
  Object.freeze({ id: 'legacy-npc-stations', flag: 'npcStations', expected: false,
    guard: 'serverUsesPlayerCraftingPlots' }),
  Object.freeze({ id: 'legacy-npc-gear-drops', flag: 'npcGearDrops', expected: false,
    guard: 'serverNpcGearLootIds' }),
  Object.freeze({ id: 'runtime-site-admin', expected: false,
    guard: 'usesAuthoredWorldSites' })
]);
const OWNERS = Object.freeze([
  'accountMarks', 'characterWallets', 'characterStorage', 'personalBases', 'clanStorage',
  'marketEscrow', 'marketShelves', 'marketQuarantine', 'plotEscrow', 'plotPayouts',
  'siegePledges', 'supplyReserve', 'siteStockpiles', 'siteRetail', 'partyCargo',
  'partyInventory', 'npcWallets', 'lootBags', 'groundDrops', 'explorationRemainders',
  'worldRetirementReserves', 'legacyCurrencyReserves', 'bossRewardRemainders',
  'lairRewardRemainders'
]);
const CUMULATIVE = Object.freeze(['reward-market', 'world-sim', 'crafting-plots',
  'auction:legacy', 'sin-exchange']);
const DIRECT = Object.freeze([
  'legacy-currency-reserve', 'legacy-currency-release', 'npc-wallet-restart',
  'salvage', 'craft-output', 'craft-materials', 'tutorial-crafting', 'site-crafting',
  'npc-wallet-reward-conversion', 'npc-wallet-despawn', 'ground-expiry',
  'npc-loot-bag-transfer', 'loot-bag-removal', 'item-costs', 'item-grants',
  'siege-pledges', 'siege-victory', 'repairman', 'npc-wallet-spawn', 'starter',
  'artifact-stabilization', 'clan-orders', 'clan-weekly', 'base-production',
  'medic', 'sin-exchange-fees', 'station-construction',
  'legacy-corpse-player-transfer', 'legacy-bag-player-transfer'
]);

// `verified` means the available behavioural evidence covers this reachable
// family, including failure/restart and the applicable source/owner transition.
// Arithmetic equality remains a separate necessary condition in the ledger.
const FAMILIES = Object.freeze([
  {
    id: 'startup-and-legacy', entrypoints: ['startup migration', 'legacy reserve/release', 'ephemeral restart'],
    owners: ['accountMarks', 'characterWallets', 'characterStorage', 'marketShelves', 'legacyCurrencyReserves'],
    sources: ['legacy-currency-reserve', 'legacy-currency-release', 'npc-wallet-restart'],
    persistence: 'one accepted startup intent before listen; owning saves/ecology move together',
    replay: 'reserve/release receipts and opening are one-shot',
    evidence: ['check-legacy-loot-currency', 'check-monetary-ledger-persistence',
      'check-legacy-npc-corpse-loot', 'check-legacy-money-release-adapter'],
    verified: true
  },
  {
    id: 'reward-market', entrypoints: ['PvE, quests, world tasks, caches', 'caravan buy/sell'],
    owners: ['accountMarks', 'characterWallets', 'marketShelves', 'supplyReserve',
      'explorationRemainders', 'bossRewardRemainders', 'lairRewardRemainders'],
    sources: ['reward-market'],
    persistence: 'reward, claim receipt, stock, owner and counter head share an economic intent',
    replay: 'per-character claim keys and market transaction receipts suppress duplicate payout',
    evidence: ['check-reward-market', 'check-reward-market-network', 'check-reward-market-crowd-network'],
    verified: true
  },
  {
    id: 'auctions-and-exchange', entrypoints: ['auction order/fill/cancel/claim', 'sin exchange'],
    owners: ['accountMarks', 'characterWallets', 'marketEscrow', 'marketShelves', 'marketQuarantine'],
    sources: ['auction:legacy', 'auction:<book>', 'sin-exchange', 'sin-exchange-fees'],
    persistence: 'book, account wallet and cumulative head share an accepted saves intent',
    replay: 'critical action key/escrow receipt prevents rebooking and duplicate claim',
    evidence: ['check-market-escrow-custody', 'check-monetary-ledger-network'],
    verified: true
  },
  {
    id: 'plots-and-production', entrypoints: ['plot bid/lease/payout', 'craft and station build'],
    owners: ['accountMarks', 'characterWallets', 'plotEscrow', 'plotPayouts', 'siteStockpiles'],
    sources: ['crafting-plots', 'craft-output', 'craft-materials', 'tutorial-crafting',
      'site-crafting', 'station-construction'],
    persistence: 'payer/payee wallets, plot and counter head share the same accepted intent',
    replay: 'bid/lease/compensation and craft receipts survive retry/restart',
    evidence: ['check-plot-payout-persistence', 'check-market-plot-monetary-metrics', 'check-server-monetary-flows'],
    verified: true
  },
  {
    id: 'services-and-base', entrypoints: ['starter', 'repair/medic/salvage/artifact', 'base/clan/weekly actions'],
    owners: ['accountMarks', 'characterWallets', 'personalBases', 'clanStorage'],
    sources: ['starter', 'repairman', 'medic', 'salvage', 'artifact-stabilization',
      'item-costs', 'item-grants', 'clan-orders', 'clan-weekly', 'base-production'],
    persistence: 'owning wallet and direct entry share accepted saves intent',
    replay: 'critical action/production claims are one-shot; failed save retains pending wallet',
    evidence: ['check-server-monetary-flows', 'check-monetary-ledger-network'],
    verified: true
  },
  {
    id: 'sieges', entrypoints: ['pledge', 'settle/refund', 'winner grant'],
    owners: ['accountMarks', 'characterWallets', 'clanStorage', 'siegePledges'],
    sources: ['siege-pledges', 'siege-victory'],
    persistence: 'pledge, clan storage, one-shot resolution and direct entry share saves commit',
    replay: 'pledgesSettledAt and rewardClaims prevent second settlement',
    evidence: ['check-server-monetary-flows'], verified: true
  },
  {
    id: 'npc-and-world', entrypoints: ['NPC spawn/death/despawn', 'world trade/support/raid',
      'party and zone retirement/reform'],
    owners: ['siteStockpiles', 'siteRetail', 'partyCargo', 'partyInventory',
      'npcWallets', 'worldRetirementReserves'],
    sources: ['world-sim', 'npc-wallet-spawn', 'npc-wallet-reward-conversion',
      'npc-wallet-despawn'],
    persistence: 'canonical epoch/receipt, world owner, saved head and player reward share joint intent',
    replay: 'same wallet epoch and burn receipt cannot issue or burn twice',
    evidence: ['check-world-sim-monetary-metrics', 'check-world-sim-wallet-lifecycle',
      'check-world-npc-money-network', 'check-autonomous-world-money'],
    verified: true
  },
  {
    id: 'physical-cash', entrypoints: ['NPC corpse/bag transfer', 'ground/bag expiry and pickup'],
    owners: ['accountMarks', 'characterWallets', 'npcWallets', 'lootBags', 'groundDrops'],
    sources: ['npc-loot-bag-transfer', 'loot-bag-removal', 'ground-expiry',
      'legacy-corpse-player-transfer', 'legacy-bag-player-transfer'],
    persistence: 'bag or ground owner, character wallet, proof and ledger share accepted intent',
    replay: 'per-epoch bag receipt and claim state prevent second physical source',
    evidence: ['check-legacy-npc-corpse-loot', 'check-server-monetary-flows'],
    verified: true
  }
].map(row => Object.freeze({ ...row, entrypoints: Object.freeze(row.entrypoints),
  owners: Object.freeze(row.owners), sources: Object.freeze(row.sources),
  evidence: Object.freeze(row.evidence) })));

const own = (object, key) => Object.prototype.hasOwnProperty.call(object || {}, key);
const amounts = row => ['issued', 'burned', 'transferred'].map(key => row?.[key]);
const validAmounts = row => amounts(row).every(value => Number.isSafeInteger(value) && value >= 0);
function isKnownCumulativeSource(id) {
  return CUMULATIVE.includes(id) || /^auction:[a-zA-Z0-9_-]+$/.test(id) && id !== 'auction:legacy';
}
function isKnownDirectSource(id) { return DIRECT.includes(id); }
function assertKnownDirectSource(id) {
  if (!isKnownDirectSource(id)) throw new Error(`Unknown monetary direct source: ${String(id)}`);
  return id;
}

function assess({ ledger, custody, cumulativeHeads, worldModel, adapters,
  authoredWorldSites, auctionBookIds } = {}) {
  const blockers = [];
  const block = code => { if (!blockers.includes(code)) blockers.push(code); };
  if (!ledger || !ledger.sources || !ledger.opening) block('missing-ledger');
  if (!custody || !custody.byCustody || !Array.isArray(custody.unresolved)) block('missing-custody');
  if (!cumulativeHeads || typeof cumulativeHeads !== 'object') block('missing-cumulative-heads');
  if (!worldModel || typeof worldModel !== 'object') block('missing-world-model');
  if (!adapters || typeof adapters !== 'object') block('missing-adapter-contract');
  if (authoredWorldSites !== true) block('unsupported-admin-site-policy');
  if (!Array.isArray(auctionBookIds)) block('missing-auction-book-contract');
  const approvedBooks = new Set(Array.isArray(auctionBookIds) ? auctionBookIds : []);
  for (const id of approvedBooks)
    if (typeof id !== 'string' || !/^[a-zA-Z0-9_-]+$/.test(id)) block('invalid-auction-book-id');
  for (const [key, expected] of Object.entries(REQUIRED_WORLD_MODEL))
    if (worldModel?.[key] !== expected) block(`unsupported-world-model:${key}`);
  for (const key of Object.keys(worldModel || {}))
    if (!own(REQUIRED_WORLD_MODEL, key)) block(`unknown-world-model:${key}`);
  for (const family of FAMILIES) {
    if (!family.verified) block(`unverified-family:${family.id}`);
    if (adapters?.[family.id] !== VERSION) block(`missing-adapter:${family.id}`);
  }
  for (const id of Object.keys(adapters || {}))
    if (!FAMILIES.some(family => family.id === id)) block(`unknown-adapter:${id}`);
  for (const id of OWNERS) {
    const row = custody?.byCustody?.[id];
    if (!row || !['circulating', 'frozen', 'total'].every(key =>
      Number.isSafeInteger(row[key]) && row[key] >= 0)) block(`missing-owner:${id}`);
    const opening = ledger?.opening?.byCustody?.[id];
    if (!opening || !['circulating', 'frozen', 'total'].every(key =>
      Number.isSafeInteger(opening[key]) && opening[key] >= 0)) block(`missing-opening-owner:${id}`);
  }
  for (const id of Object.keys(custody?.byCustody || {}))
    if (!OWNERS.includes(id)) block(`unknown-owner:${id}`);
  for (const id of Object.keys(ledger?.opening?.byCustody || {}))
    if (!OWNERS.includes(id)) block(`unknown-opening-owner:${id}`);
  if (custody?.unresolved?.length) block('unresolved-custody');
  if (ledger?.opening?.unresolved?.length) block('unresolved-opening');
  const heads = cumulativeHeads || {};
  for (const id of CUMULATIVE) if (!own(heads, id)) block(`missing-head:${id}`);
  for (const bookId of approvedBooks) if (!own(heads, `auction:${bookId}`))
    block(`missing-head:auction:${bookId}`);
  for (const [id, head] of Object.entries(heads)) {
    if (!isKnownCumulativeSource(id)) block(`unknown-cumulative-source:${id}`);
    if (id.startsWith('auction:') && id !== 'auction:legacy'
      && !approvedBooks.has(id.slice('auction:'.length))) block(`unknown-auction-book:${id}`);
    if (!validAmounts(head)) { block(`invalid-head:${id}`); continue; }
    const actual = ledger?.sources?.[id];
    if (!actual || actual.kind !== 'cumulative'
      || amounts(actual.head).some((value, index) => value !== amounts(head)[index]))
      block(`stale-head:${id}`);
  }
  for (const [id, row] of Object.entries(ledger?.sources || {})) {
    if (row.kind === 'direct') {
      if (!isKnownDirectSource(id)) block(`unknown-direct-source:${id}`);
    } else if (row.kind === 'cumulative') {
      if (!isKnownCumulativeSource(id)) block(`unknown-cumulative-source:${id}`);
      if (id.startsWith('auction:') && id !== 'auction:legacy'
        && !approvedBooks.has(id.slice('auction:'.length))) block(`unknown-auction-book:${id}`);
      if (!own(heads, id)) block(`unmapped-ledger-head:${id}`);
    } else block(`unknown-source-kind:${id}`);
  }
  return { registryVersion: VERSION, coverageComplete: blockers.length === 0, blockers };
}

module.exports = { VERSION, REQUIRED_WORLD_MODEL, DISABLED_POLICIES, OWNERS, CUMULATIVE, DIRECT, FAMILIES,
  isKnownCumulativeSource, isKnownDirectSource, assertKnownDirectSource, assess };
