'use strict';

// Read actual custodians, never prices, reward budgets or transaction receipts.
// The report contains only aggregate categories; identities stay internal.
const explorationCaches = require('./exploration-caches');
const worldRetirement = require('./world-money-retirement');
const { createHash } = require('node:crypto');
const LEGACY_CAPS_STACK_LIMIT = require('../../data/kromka/items.json').items.find(item => item.id === 'silver').stackLimit;
const KEYS = Object.freeze(['accountMarks', 'characterWallets', 'characterStorage',
  'personalBases', 'clanStorage', 'marketEscrow', 'marketShelves', 'marketQuarantine', 'plotEscrow',
  'plotPayouts', 'siegePledges', 'supplyReserve', 'siteStockpiles', 'siteRetail',
  'partyCargo', 'partyInventory', 'npcWallets', 'lootBags', 'groundDrops', 'explorationRemainders',
  'worldRetirementReserves', 'legacyCurrencyReserves', 'bossRewardRemainders', 'lairRewardRemainders']);
const STORAGE_ALIASES = Object.freeze({ uprava: ['uprava', 'old_klim'],
  free_artels: ['free_artels', 'scrap_union'], contour: ['contour', 'relay_order'],
  tract_league: ['tract_league', 'caravans'], seconds: ['seconds'],
  continuity: ['continuity'], city: ['city'] });
const object = value => value && typeof value === 'object' && !Array.isArray(value) && !(value instanceof Map);
const own = (value, key) => Object.prototype.hasOwnProperty.call(value || {}, key);
const id = value => typeof value === 'string' && value.length > 0 ? value : '';
const entries = value => value instanceof Map ? [...value.entries()]
  : Array.isArray(value) ? value.map((row, index) => [id(row?.id) || String(index), row])
    : object(value) ? Object.entries(value) : [];
const values = value => entries(value).map(([, row]) => row);
const key = (...parts) => JSON.stringify(parts);

function collectMonetaryCustody({ saves = {}, world = {}, players = [], rooms = [],
  dangerEcology = {}, accountMarksEnabled = true, isNaturalCreature = null, now = 0 } = {}) {
  if (!Number.isSafeInteger(now) || now < 0) throw new TypeError('Custody requires a safe observation timestamp');
  const byCustody = Object.fromEntries(KEYS.map(name => [name, { circulating: 0, frozen: 0, total: 0 }]));
  const unresolvedRows = new Map(), excludedRows = new Map();
  const sum = (a, b) => {
    const result = a + b;
    if (!Number.isSafeInteger(result)) throw new RangeError('Monetary custody total exceeds the safe integer range');
    return result;
  };
  function diagnostic(rows, source, reason, amount) {
    const token = key(source, reason);
    const previous = rows.get(token) || { source, reason, count: 0, amount: 0, hasAmount: false, overflow: false };
    previous.count = sum(previous.count, 1);
    if (Number.isSafeInteger(amount) && amount >= 0) {
      previous.hasAmount = true;
      if (!Number.isSafeInteger(previous.amount + amount)) previous.overflow = true;
      else previous.amount += amount;
    }
    rows.set(token, previous);
  }
  const unresolved = (source, reason, amount) => diagnostic(unresolvedRows, source, reason, amount);
  const excluded = (source, reason, amount) => diagnostic(excludedRows, source, reason, amount);
  function quantity(value, source) {
    if (value === undefined) return 0;
    if (!Number.isSafeInteger(value) || value < 0) { unresolved(source, 'invalidQuantity'); return null; }
    return value;
  }
  function currency(inventory, source) {
    let total = 0;
    if (Array.isArray(inventory)) {
      for (const row of inventory) if ((row?.id || row?.itemId) === 'silver') {
        const amount = quantity(row.qty ?? row.count ?? 0, source);
        if (amount !== null) total = sum(total, amount);
      }
    } else if (object(inventory) && own(inventory, 'silver')) total = quantity(inventory.silver, source) || 0;
    return total;
  }
  function add(source, amount, frozen = false) {
    if (!Number.isSafeInteger(amount) || amount < 0) { unresolved(source, 'invalidQuantity'); return; }
    const bucket = byCustody[source], field = frozen ? 'frozen' : 'circulating';
    bucket[field] = sum(bucket[field], amount);
    bucket.total = sum(bucket.total, amount);
  }
  const livePlayers = values(players).filter(object), liveRooms = values(rooms).filter(object);
  const characterRows = [];
  for (const [userId, store] of entries(saves.characters)) for (const [characterId, row] of entries(store))
    if (object(row?.state)) characterRows.push({ userId, characterId, state: row.state });
  const liveCharacters = new Map(), accountPlayers = new Map(), seenLivePlayers = new WeakSet();
  for (const player of livePlayers) {
    if (seenLivePlayers.has(player)) continue;
    seenLivePlayers.add(player);
    let userId = id(player.userId), characterId = id(player.characterId);
    if (!userId && characterId) {
      const matching = characterRows.filter(row => row.characterId === characterId);
      if (matching.length === 1) userId = matching[0].userId;
    }
    if (!userId || !characterId) {
      if (currency(player.inventory, 'characterWallets')) unresolved('characterWallets', 'missingOwnerIdentity');
      continue;
    }
    const token = key(userId, characterId);
    if (liveCharacters.has(token)) {
      if (liveCharacters.get(token)) unresolved('characterWallets', 'multipleLiveOwners');
      liveCharacters.set(token, null);
      if (accountPlayers.has(userId) || accountMarksEnabled && player.marksOnAccount === true) {
        if (accountPlayers.get(userId)) unresolved('accountMarks', 'multipleLiveOwners');
        accountPlayers.set(userId, null);
      }
      continue;
    }
    liveCharacters.set(token, player);
    if (accountMarksEnabled && player.marksOnAccount === true) {
      if (accountPlayers.has(userId)) { unresolved('accountMarks', 'multipleLiveOwners'); accountPlayers.set(userId, null); }
      else accountPlayers.set(userId, player);
    }
  }
  for (const userId of new Set([...entries(saves.accounts).map(([name]) => name), ...accountPlayers.keys()])) {
    if (accountPlayers.has(userId)) {
      const player = accountPlayers.get(userId);
      if (player) add('accountMarks', currency(player.inventory, 'accountMarks'));
    } else add('accountMarks', quantity(saves.accounts?.[userId]?.marks, 'accountMarks') || 0, !accountMarksEnabled);
  }
  function storage(state) {
    if (object(state.factionStorages)) {
      const aliases = new Set(Object.values(STORAGE_ALIASES).flat());
      for (const [name, rows] of Object.entries(state.factionStorages)) if (!aliases.has(name)) {
        const amount = currency(rows, 'characterStorage');
        if (amount) unresolved('characterStorage', 'unrecognizedStorageOwner', amount);
      }
      for (const aliases of Object.values(STORAGE_ALIASES)) for (const alias of aliases)
        add('characterStorage', currency(state.factionStorages[alias], 'characterStorage'));
    } else add('characterStorage', currency(state.storage, 'characterStorage'));
  }
  const seenCharacters = new Set();
  for (const row of characterRows) {
    const token = key(row.userId, row.characterId), live = liveCharacters.get(token);
    seenCharacters.add(token);
    if (!liveCharacters.has(token) || live) {
      const state = live || row.state;
      if (!(accountMarksEnabled && live?.marksOnAccount === true))
        add('characterWallets', currency(state.inventory, 'characterWallets'));
      storage(state);
    }
    // The current server generates authoritative room actors on join. These
    // historical character snapshots are never restored as NPC custody.
    for (const snapshot of [row.state, row.state.worldState, ...values(row.state.locationStates)])
      if (Array.isArray(snapshot?.enemies) && snapshot.enemies.length)
        excluded('npcWallets', 'historicalCharacterSnapshot');
  }
  for (const [token, player] of liveCharacters) if (!seenCharacters.has(token)) {
    if (!player) continue;
    if (!(accountMarksEnabled && player.marksOnAccount === true))
      add('characterWallets', currency(player.inventory, 'characterWallets'));
    storage(player);
  }
  for (const base of values(saves.personalBases)) add('personalBases', currency(base?.inventory, 'personalBases'));
  for (const clan of values(saves.kromkaClans?.clans)) add('clanStorage', currency(clan?.storage, 'clanStorage'));
  const seenBooks = new WeakSet();
  function book(row) {
    if (!object(row) || seenBooks.has(row)) return;
    seenBooks.add(row);
    for (const order of values(row.orders)) if (order?.side === 'buy') {
      if (!own(order, 'escrow')) unresolved('marketEscrow', 'missingEscrow');
      else add('marketEscrow', quantity(order.escrow, 'marketEscrow') || 0);
    }
    for (const shelf of values(row.shelves)) {
      add('marketShelves', quantity(shelf?.silver, 'marketShelves') || 0);
      add('marketShelves', currency(shelf?.items, 'marketShelves'));
    }
    // The paired diagnostic describes the same quarantine incident. Private
    // paths, original rows and owner identities stay internal to this book.
    const seenDiagnostics = new Set();
    const resolvedCodes = new Set(['buy_escrow_reconciled', 'invalid_buy_order_refunded']);
    const unresolvedCodes = new Set(['invalid_buy_escrow', 'invalid_shelf_money',
      'unresolved_buy_owner', 'shelf_capacity_excess', 'monetary_counter_overflow']);
    function marketDiagnostic(entry) {
      const code = unresolvedCodes.has(entry?.code) ? entry.code : 'unknownMonetaryDiagnostic';
      const token = key(code, entry?.path);
      if (!seenDiagnostics.has(token)) { seenDiagnostics.add(token); unresolved('marketQuarantine', code); }
    }
    for (const held of values(row.monetaryQuarantine)) {
      if (own(held, 'heldSilver')) add('marketQuarantine', quantity(held.heldSilver, 'marketQuarantine') || 0, true);
      marketDiagnostic(held);
    }
    for (const diagnostic of values(row.monetaryDiagnostics))
      if (!resolvedCodes.has(diagnostic?.code)) marketDiagnostic(diagnostic);
    for (const faction of values(row.factions)) book(faction);
  }
  book(object(saves.market) ? saves.market : saves.factionAuctions);
  for (const row of values(saves.markets?.books)) book(row);
  for (const shelf of values(saves.markets?.legacyShelves)) {
    add('marketShelves', quantity(shelf?.silver, 'marketShelves') || 0);
    add('marketShelves', currency(shelf?.items, 'marketShelves'));
  }
  book(saves.sinExchange);
  for (const plot of values(saves.craftingPlots?.plots)) add('plotEscrow', quantity(plot?.bid?.amount, 'plotEscrow') || 0);
  for (const amount of values(saves.craftingPlots?.payouts)) add('plotPayouts', quantity(amount, 'plotPayouts') || 0);
  for (const event of values(saves.kromkaSieges?.events)) if (!event?.pledgesSettledAt)
    for (const challenger of values(event?.challengers)) add('siegePledges', currency(challenger?.pledge, 'siegePledges'));
  for (const amount of values(saves.blackMarket?.supplyReserve)) add('supplyReserve', quantity(amount, 'supplyReserve') || 0);

  // Pick the newest authoritative representation of an actual wallet. A
  // conflict at the same priority is unresolved rather than silently choosing.
  const custodians = new Map(), historicalActors = [], retailKeys = new Map(), retailOwners = new Map();
  const observedNaturalRetirements = new Set();
  const walletToken = (epoch, fallback) => id(epoch) ? key('walletEpoch', epoch) : fallback;
  const actorToken = (row, namespace) => walletToken(row.monetaryWalletEpoch,
    id(row.actorId || row.id) ? key(namespace, 'actor', row.actorId || row.id) : '');
  function candidate(token, source, amount, priority, frozen = false) {
    if (!token) { if (amount) unresolved(source, 'missingOwnerIdentity', amount); return; }
    const previous = custodians.get(token);
    if (!previous || priority > previous.priority) custodians.set(token, { source, amount, priority, frozen, conflict: false });
    else if (priority === previous.priority && (previous.amount !== amount || previous.source !== source || previous.frozen !== frozen))
      previous.conflict = true;
  }
  function actor(row, namespace, priority, frozen = false, liveRoom = null) {
    if (!object(row)) return;
    const actorId = id(row.worldBattleActorId) || id(row.actorId) || id(row.id);
    const marketKey = id(row.traderMarketKey);
    if (marketKey) {
      const siteId = id(row.traderMarket?.siteId) || id(row.wastelandSiteId);
      const found = retailKeys.get(key(namespace, marketKey)) || [];
      const owner = siteId ? key(namespace, 'retail', siteId, marketKey) : '';
      const token = owner ? retailOwners.get(owner) || owner : found.length === 1 ? found[0] : '';
      const canonical = token ? custodians.get(token) : null;
      const amount = currency(row.inventory, 'siteRetail');
      if (canonical?.source === 'siteRetail') {
        // Accepted retail transactions change the saved site's cash first.
        // Its visible NPC carries a display mirror, including a stale one
        // after background restocking or death; it cannot replace the purse.
        if (row.personalTrade === true && amount > 0)
          unresolved('siteRetail', 'ambiguousPersonalRetailWallet', amount);
        else if (amount !== canonical.amount) excluded('siteRetail', 'canonicalRetailMirror', amount);
        return;
      }
      if (amount) unresolved('siteRetail', 'ambiguousRetailMirror', amount);
      return;
    }
    const marker = row.legacyNaturalRetirement;
    const receipt = marker?.sourceId && own(world.itemRetirementReceipts, marker.sourceId)
      ? world.itemRetirementReceipts[marker.sourceId] : null;
    const pendingNaturalRetirement = !!liveRoom && marker?.version === 1
      && marker.source === 'legacy_natural_strip'
      && (marker.pendingProof === true || !receipt || receipt.actorId !== actorId
        || receipt.walletEpoch !== row.monetaryWalletEpoch);
    const amount = liveRoom && row.dead && Array.isArray(row.loot)
      && !(pendingNaturalRetirement && row.corpseLootPrepared !== true)
      ? currency(row.loot, 'npcWallets') : actorWallet(row);
    if (pendingNaturalRetirement) {
      unresolved('npcWallets', 'naturalRetirementOwnerUnproven', amount);
      if (id(marker.sourceId)) observedNaturalRetirements.add(marker.sourceId);
    }
    let token;
    if (row.worldBattleActorId || row.actorId || !liveRoom) token = actorId ? key(namespace, 'actor', actorId) : '';
    else token = actorId && id(liveRoom.id) ? key(namespace, 'localActor', liveRoom.id, actorId) : '';
    candidate(walletToken(row.monetaryWalletEpoch, token), 'npcWallets', amount, priority, frozen || pendingNaturalRetirement);
  }
  function actorWallet(row) {
    const amount = currency(row.inventory, 'npcWallets');
    if (amount > 0 || !Array.isArray(row.inventory)
      || !(Math.max(0, Math.floor(Number(row.inventoryVersion || 0))) < 1)) return amount;
    if (row.inventory.some(item => (item?.id || item?.itemId) === 'silver'
      && (!Number.isSafeInteger(item.qty ?? item.count ?? 0) || (item.qty ?? item.count ?? 0) < 0))) return amount;
    const scalar = row.caps ?? row.traderCaps;
    if (scalar === undefined || scalar === null) return amount;
    const number = Number(scalar);
    // Version-0 snapshots can restore their scalar. An explicit current empty
    // inventory is final, and natural creatures never restore a cash wallet.
    if (typeof isNaturalCreature !== 'function') {
      if (number > 0) unresolved('npcWallets', 'unclassifiedLegacyScalarWallet');
      return amount;
    }
    if (isNaturalCreature(row) === true) return amount;
    const restored = Math.floor(number);
    if (!Number.isSafeInteger(restored) || restored < 0) { unresolved('npcWallets', 'invalidLegacyScalarQuantity'); return amount; }
    if (restored > LEGACY_CAPS_STACK_LIMIT) { unresolved('npcWallets', 'legacyScalarExceedsStackLimit'); return amount; }
    return restored;
  }
  function worldBranch(branch, namespace, frozen) {
    const diagnosticCodes = new Set(['legacy_actor_wallet_unproven', 'retail_snapshot_balance_changed',
      'invalid_actor_burn_proof', 'actor_burn_receipt_conflict', 'actor_burn_wallet_mismatch',
      'actor_burn_replay_with_cash', 'actor_burn_alias_conflict']);
    for (const diagnostic of values(branch.monetaryDiagnostics))
      unresolved('world-sim', diagnosticCodes.has(diagnostic?.code) ? diagnostic.code : 'unknownWorldMonetaryDiagnostic');
    for (const [siteId, site] of entries(branch.sites)) {
      candidate(walletToken(site?.monetaryEpochs?.treasury, key(namespace, 'siteStockpile', siteId)),
        'siteStockpiles', currency(site?.stockpile, 'siteStockpiles'), frozen ? 3 : 10, frozen);
      for (const [entryKey, market] of entries(site?.retailMarkets)) {
        const marketKey = id(market?.key) || entryKey;
        const owner = key(namespace, 'retail', siteId, marketKey);
        const token = walletToken(market?.monetaryEpoch, owner);
        retailOwners.set(owner, token);
        candidate(token, 'siteRetail', quantity(market?.caps, 'siteRetail') || 0, frozen ? 3 : 10, frozen);
        const index = key(namespace, marketKey);
        retailKeys.set(index, [...(retailKeys.get(index) || []), token]);
      }
    }
    for (const [partyId, party] of entries(branch.parties)) {
      const inactive = party?.destroyed === true || ['destroyed', 'forming'].includes(party?.state);
      candidate(walletToken(party?.monetaryEpochs?.cargo, key(namespace, 'partyCargo', partyId)),
        'partyCargo', currency(party?.cargo, 'partyCargo'), frozen ? 3 : 10, frozen || inactive);
      candidate(walletToken(party?.monetaryEpochs?.inventory, key(namespace, 'partyInventory', partyId)),
        'partyInventory', currency(party?.inventory, 'partyInventory'), frozen ? 3 : 10, frozen || inactive);
      for (const row of values(party?.actorSnapshots)) actor(row, namespace, frozen ? 3 : 5, frozen || inactive);
    }
    for (const zone of values(branch.worldZones)) for (const row of values(zone?.details?.actors)) {
      // A finished scene still owns its actual purse. An epoch establishes
      // that this is a retained generation, until a real retirement removes it.
      if (zone.status !== 'active' && !frozen && worldRetirement.validEpoch(row?.monetaryWalletEpoch)) {
        if (world.monetaryLifecycle?.disposed?.[row.monetaryWalletEpoch]) {
          const amount = actorWallet(row);
          if (amount) unresolved('npcWallets', 'disposedActorCashAlias', amount);
        } else actor(row, namespace, 3, true);
        continue;
      }
      if (row?.dead || Number(row?.hp) <= 0) {
        // Active world-zone corpses are restored from their saved inventory.
        // Keep their pocket frozen until actual restoration/loot preparation
        // removes it or transfers it to a live body/bag.
        if (zone.status === 'active' || frozen) actor(row, namespace, zone.status === 'active' ? 10 : 3, true);
        else if (Array.isArray(row?.inventory) && row.inventory.some(item => item?.id === 'silver')
          || object(row?.inventory) && own(row.inventory, 'silver')) excluded('npcWallets', 'defeatedActorSnapshot');
        continue;
      }
      if (zone.status === 'active' || frozen) actor(row, namespace, zone.status === 'active' ? 10 : 3, frozen);
      else historicalActors.push({ row, namespace });
    }
    for (const task of [...values(branch.worldTasks), ...values(branch.worldTaskHistory)])
      if (task?.details?.rewardFunding !== 'shared_reward_market' && task?.details?.rewardCapsTotal > 0)
        unresolved('siteStockpiles', 'legacyDeferredTaskFunding', quantity(task.details.rewardCapsTotal, 'siteStockpiles'));
  }
  worldBranch(world, 'world', false);
  if (object(world.retiredWorldSites)) worldBranch(world.retiredWorldSites, 'retiredWorld', true);
  for (const [epoch, held] of entries(world.monetaryLifecycle?.holdings)) {
    candidate(walletToken(epoch, ''), 'worldRetirementReserves',
      quantity(held?.silver, 'worldRetirementReserves') || 0, 15, true);
  }
  for (const diagnostic of values(world.monetaryLifecycle?.diagnostics))
    unresolved('worldRetirementReserves', id(diagnostic?.code) || 'unknownLifecycleDiagnostic');
  for (const row of values(world.monetaryLifecycle?.quarantine))
    unresolved('worldRetirementReserves', id(row?.reason) || 'invalidRetirementWallet');
  for (const room of liveRooms) for (const row of values(room.enemies)) actor(row, 'world', 20, false, room);
  const naturalEvidence = saves.naturalCreatureRetirementEvidence;
  if (naturalEvidence != null) {
    if (naturalEvidence.version !== 1 || !object(naturalEvidence.entries))
      unresolved('npcWallets', 'invalidNaturalRetirementEvidence');
    else {
      if (naturalEvidence.overflow) unresolved('npcWallets', 'naturalRetirementEvidenceCapacity');
      if (naturalEvidence.conflict) unresolved('npcWallets', 'naturalRetirementEvidenceConflict');
      for (const [sourceId, entry] of entries(naturalEvidence.entries)) {
        const receipt = own(world.itemRetirementReceipts, sourceId) ? world.itemRetirementReceipts[sourceId] : null;
        const resolved = entry?.status === 'resolved' && receipt
          && entry.sourceId === sourceId && receipt.sourceId === sourceId
          && receipt.actorId === entry.actorId && receipt.walletEpoch === entry.walletEpoch
          && entry.receiptDigest === createHash('sha256').update(JSON.stringify(receipt)).digest('hex');
        if (resolved || observedNaturalRetirements.has(sourceId)) continue;
        // These rows are forensic evidence. Their original cash is never
        // restored or added to custody when the live owner is absent.
        unresolved('npcWallets', 'naturalRetirementOwnerUnproven');
      }
    }
  }
  for (const { row, namespace } of historicalActors) {
    const actorId = id(row.actorId) || id(row.id);
    if (actorId && custodians.has(actorToken(row, namespace))) excluded('npcWallets', 'historicalWorldMirror');
    else {
      const amount = actorWallet(row);
      if (amount) unresolved('npcWallets', 'unownedInactiveActor', amount);
    }
  }

  // Ground custody is scoped by room identity. A loaded collection, including
  // an empty collection, replaces its saved image rather than adding to it.
  const roomById = new Map();
  for (const room of liveRooms) if (id(room.id)) {
    if (roomById.has(room.id) && roomById.get(room.id) !== room) {
      if (roomById.get(room.id)) unresolved('lootBags', 'multipleLiveRooms');
      roomById.set(room.id, null);
    }
    else roomById.set(room.id, room);
  }
  for (const roomId of new Set([...entries(saves.lootBags).map(([name]) => name), ...roomById.keys()])) {
    if (roomById.has(roomId) && !roomById.get(roomId)) continue;
    const room = roomById.get(roomId);
    const bags = room && own(room, 'lootBags') ? room.lootBags : saves.lootBags?.[roomId];
    for (const bag of values(bags)) {
      const amount = currency(bag?.loot, 'lootBags');
      if (!amount) continue;
      if (!id(bag.id)) { unresolved('lootBags', 'missingOwnerIdentity', amount); continue; }
      const invalidExpiry = !Number.isSafeInteger(bag.expiresAt) || bag.expiresAt <= 0;
      if (invalidExpiry) unresolved('lootBags', 'invalidExpiry', amount);
      // Expiry disables retrieval; only actual cleanup destroys stored cash.
      // Keep it frozen so the subsequent deletion can register exactly one burn.
      candidate(key('bag', roomId, bag.id), 'lootBags', amount, 10, invalidExpiry || now >= bag.expiresAt);
    }
  }
  for (const roomId of new Set([...entries(saves.groundDrops).map(([name]) => name), ...roomById.keys()])) {
    if (roomById.has(roomId) && !roomById.get(roomId)) continue;
    const room = roomById.get(roomId);
    const drops = room && own(room, 'groundItems') ? room.groundItems : saves.groundDrops?.[roomId];
    for (const drop of values(drops)) if (drop?.itemId === 'silver') {
      const amount = quantity(drop.qty, 'groundDrops');
      if (!amount) continue;
      if (!id(drop.id)) { unresolved('groundDrops', 'missingOwnerIdentity', amount); continue; }
      const invalidExpiry = !Number.isSafeInteger(drop.createdAt) || drop.createdAt <= 0;
      if (invalidExpiry) unresolved('groundDrops', 'invalidExpiry', amount);
      candidate(key('drop', roomId, drop.id), 'groundDrops', amount, 10,
        invalidExpiry || now - drop.createdAt > 30 * 60 * 1000);
    }
  }
  const journal = explorationCaches.normalizeState(saves.explorationCaches);
  for (const [entryKey, raw] of entries(saves.explorationCaches?.entries)) {
    const entry = journal.entries[entryKey];
    if (!entry) { if (currency(raw?.loot, 'explorationRemainders')) unresolved('explorationRemainders', 'invalidJournalIdentity'); continue; }
    const amount = entry.openedAt && !raw.claimedAt ? currency(raw.loot, 'explorationRemainders') : 0;
    if (entry.openedAt && !entry.claimedAt) add('explorationRemainders', amount);
  }
  for (const held of values(saves.legacyCurrencyMigration?.holds))
    add('legacyCurrencyReserves', quantity(held?.heldMarks, 'legacyCurrencyReserves') || 0, true);
  for (const held of values(saves.legacyCurrencyMigration?.sourceQuarantine))
    add('legacyCurrencyReserves', quantity(held?.heldMarks, 'legacyCurrencyReserves') || 0, true);
  for (const diagnostic of values(saves.legacyCurrencyMigration?.diagnostics))
    unresolved('legacyCurrencyReserves', id(diagnostic?.code) || 'unknownLegacyCurrencyDiagnostic');
  for (const boss of values(saves.worldBosses)) for (const reward of values(boss?.reward?.contents))
    add('bossRewardRemainders', currency(reward?.loot, 'bossRewardRemainders'), true);
  for (const lair of values(dangerEcology.lairs))
    add('lairRewardRemainders', currency(lair?.loot, 'lairRewardRemainders'), true);
  for (const row of custodians.values()) {
    if (row.conflict) unresolved(row.source, 'conflictingMirrors', row.amount);
    else add(row.source, row.amount, row.frozen);
  }
  let pendingFromGroups = 0;
  for (const group of values(saves.activityRewardGroups)) for (const award of values(group?.awards))
    if (!award?.paidAt) pendingFromGroups = sum(pendingFromGroups, quantity(award?.marks, 'pendingRewards') || 0);
  const recordedPending = quantity(saves.blackMarket?.metrics?.pendingIssued, 'pendingRewards');
  const pending = recordedPending === null ? pendingFromGroups
    : own(saves.blackMarket?.metrics, 'pendingIssued') ? recordedPending : pendingFromGroups;
  if (pendingFromGroups !== pending) unresolved('pendingRewards', 'pendingMirrorMismatch');
  let circulating = 0, frozen = 0;
  for (const row of Object.values(byCustody)) { circulating = sum(circulating, row.circulating); frozen = sum(frozen, row.frozen); }
  const diagnostics = rows => [...rows.values()].map(row => ({ source: row.source, reason: row.reason, count: row.count,
    ...(row.hasAmount && !row.overflow ? { amount: row.amount } : {}) }))
    .sort((a, b) => a.source.localeCompare(b.source) || a.reason.localeCompare(b.reason));
  return { total: sum(circulating, frozen), circulating, frozen, pending, byCustody,
    unresolved: diagnostics(unresolvedRows), excluded: diagnostics(excludedRows) };
}

module.exports = { CUSTODY_KEYS: KEYS, collectMonetaryCustody };
