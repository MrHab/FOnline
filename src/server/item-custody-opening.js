'use strict';

// One finite observation at the migration boundary. It is deliberately not a
// flow event, a price sample, proof of acquisition cost, or a periodic ledger.
const { createHash } = require('node:crypto');
const decimal = require('./world-item-flows');
const exploration = require('./exploration-caches');
const VERSION = 1;
const PROVENANCE = 'cutover-unknown-acquisition';
const object = value => value && typeof value === 'object' && !Array.isArray(value) && !(value instanceof Map);
const own = (value, key) => Object.hasOwn(value || {}, key);
const entries = value => value instanceof Map ? [...value.entries()]
  : Array.isArray(value) ? value.map((row, index) => [String(row?.id || index), row])
    : object(value) ? Object.entries(value) : [];
const values = value => entries(value).map(([, row]) => row);
const keyOf = (...parts) => JSON.stringify(parts);
const copy = value => structuredClone(value);
const sorted = value => Array.isArray(value) ? value.map(sorted)
  : object(value) ? Object.fromEntries(Object.keys(value).sort().map(key => [key, sorted(value[key])])) : value;
const hash = value => createHash('sha256').update(JSON.stringify(sorted(value))).digest('hex');
function freeze(value) {
  if (value && typeof value === 'object' && !Object.isFrozen(value)) {
    for (const child of Object.values(value)) freeze(child);
    Object.freeze(value);
  }
  return value;
}
const validated = new WeakSet();
function retain(raw) {
  if (validated.has(raw)) return raw;
  if (!object(raw) || raw.version !== VERSION || raw.scopeVersion !== VERSION || raw.provenance !== PROVENANCE
    || !Number.isSafeInteger(raw.capturedAt) || raw.capturedAt <= 0
    || !object(raw.byItem) || !object(raw.byCustody) || !object(raw.flowHeads)
    || !Array.isArray(raw.unresolved) || !object(raw.excluded)
    || !Number.isSafeInteger(raw.ownerCount) || raw.ownerCount < 0 || !/^[a-f0-9]{64}$/.test(raw.ownerDigest || ''))
    throw new Error('Invalid immutable item custody opening');
  const { integrity, ...body } = raw;
  if (typeof integrity !== 'string' || integrity !== hash(body)) throw new Error('Item custody opening integrity mismatch');
  freeze(raw); validated.add(raw); return raw;
}

function capture(existing, input) {
  if (existing !== undefined) return retain(existing);
  const { saves = {}, world = {}, dangerEcology = {}, players = [], rooms = [], now = Date.now(),
    baseIdOf = id => id, ammoTypeOf = () => '', runtimeAmmo = () => null, isItem = () => true } = input || {};
  if (!Number.isSafeInteger(now) || now <= 0) throw new TypeError('Item custody opening requires a safe cutover time');
  const candidates = new Map(), diagnosticGroups = new Map(), excluded = {};
  function exclude(reason) { excluded[reason] = (excluded[reason] || 0) + 1; }
  function issue(owner, reason, details = {}) {
    const group = diagnosticGroups.get(reason) || { reason, count: 0, examples: [] };
    group.count++;
    if (group.examples.length < 3) {
      const evidence = JSON.stringify(sorted(details));
      group.examples.push({ owner, evidence: evidence.length <= 1024 ? evidence : `${evidence.slice(0, 1024)}…` });
    }
    diagnosticGroups.set(reason, group);
  }
  function candidate(token, kind, rows, records = {}, options = {}) {
    const next = { kind, rows, records, priority: options.priority || 10, frozen: !!options.frozen,
      inventoryAmmo: !!options.inventoryAmmo, emptyMagazines: !!options.emptyMagazines,
      named: !!options.named, namedOwned: options.namedOwned || [] };
    const previous = candidates.get(token);
    if (!previous || next.priority > previous.priority) {
      if (previous) exclude('lowerPriorityOwnerMirror');
      candidates.set(token, next);
    } else if (next.priority < previous.priority) exclude('lowerPriorityOwnerMirror');
    else if (hash(previous) === hash(next)) exclude('identicalOwnerMirror');
    else {
      issue(token, 'conflictingOwnerMirrors', { candidates: [previous, next] });
      candidates.set(token, { ...previous, conflict: true });
    }
  }
  function inventoryRows(rows) {
    return Array.isArray(rows) ? rows.map(row => ({ ...row, id: row?.id || row?.itemId }))
      : entries(rows).map(([id, value]) => ({ id, qty: object(value) ? value.qty : value }));
  }
  function actor(row, path, priority, frozen = false, room = null) {
    if (!object(row)) return;
    const actorId = String(row.worldBattleActorId || row.actorId || row.id || '');
    const persistent = !room || row.worldBattleActorId || row.actorId;
    const epoch = row.monetaryWalletEpoch;
    const token = epoch ? keyOf('worldEpoch', epoch) : persistent ? keyOf('worldActor', actorId) : keyOf('localActor', room.id, actorId);
    if (!actorId) issue(path, 'missingActorIdentity');
    if (persistent && !epoch) issue(path, 'missingActorGeneration');
    const prepared = row.dead && (row.corpseLootPrepared || row.corpseEconomyApplied || row.rewardMarketSettled);
    const rows = prepared ? row.loot || [] : row.inventory || [];
    if (row.lootBagId && inventoryRows(rows).some(item => item.qty > 0)) {
      issue(path, 'nonemptyTransferredCorpse', { lootBagId: row.lootBagId, rows });
      return;
    }
    if (row.legacyNaturalRetirement?.pendingProof) issue(path, 'unprovenNaturalRetirement');
    candidate(token, 'worldActors', rows, row.itemRuntimeRecords || {}, { priority, frozen, inventoryAmmo: true });
    if (row.equipment || row.traderStock) exclude('npcEquipmentAndTradeProjection');
  }
  const live = new Map();
  for (const player of values(players)) {
    const token = keyOf('character', player.userId, player.characterId);
    if (!player.userId || !player.characterId) { issue(token, 'missingCharacterIdentity'); continue; }
    if (live.has(token) && live.get(token) !== player) issue(token, 'multipleLiveCharacterOwners');
    else live.set(token, player);
  }
  function character(state, token, isLive) {
    let rows = inventoryRows(state.inventory || []);
    const equipment = state.equipment || {};
    // Persisted inventory already includes equipped items. Live inventory is
    // bag-only; artifact belt records/quickbar are references to these goods.
    if (isLive) {
      for (const [slot, id] of entries(equipment)) if (id && id !== 'fists') rows.push({ id, qty: 1, slot });
    } else exclude('savedEquipmentProjection');
    const runtime = isLive ? state.serverCombat?.weapons || {} : state.itemRuntime || {};
    const owned = new Set(rows.filter(row => Number(row.qty) > 0).map(row => row.id));
    const equippedKeys = Object.entries(equipment).map(([slot, id]) => isLive ? state.equipmentRuntime?.[slot] || id : id);
    const namedOwned = [...new Set([...owned, ...equippedKeys.filter(Boolean)])];
    let records = runtime;
    if (isLive) {
      // The live bag groups equal base weapons. Select the same finite set of
      // known records, preferring equipped/explicit IDs. Extra stale records
      // cannot contribute magazines merely because a base type is present.
      records = {};
      const counts = new Map();
      for (const row of rows) {
        const base = baseIdOf(row.id);
        if (ammoTypeOf(base)) counts.set(base, (counts.get(base) || 0) + Number(row.qty || 0));
      }
      for (const [base, qty] of counts) {
        const matching = entries(runtime).filter(([id, row]) => baseIdOf(row?.weaponId || row?.baseId || id) === base);
        const explicit = matching.filter(([id]) => namedOwned.includes(id));
        const selected = matching.length <= qty ? matching : explicit;
        if (matching.length > qty) issue(token, 'ambiguousLiveWeaponRecords', { itemId: base });
        for (const [id, row] of selected) records[id] = row;
      }
    }
    candidate(token, 'characters', rows, records, { named: true, namedOwned: isLive ? Object.keys(records) : namedOwned, emptyMagazines: true });
    if (object(state.factionStorages)) {
      for (const [faction, stock] of entries(state.factionStorages)) candidate(keyOf(token, 'storage', faction), 'characterStorage', stock,
        state.factionStorageRuntime?.[faction] || state.itemRuntime || {}, { named: true,
          namedOwned: object(state.factionStorageRuntime?.[faction]) ? Object.keys(state.factionStorageRuntime[faction])
            : inventoryRows(stock).map(row => row.id), emptyMagazines: true });
      if (state.storage) exclude('activeStorageProjection');
    } else candidate(keyOf(token, 'storage'), 'characterStorage', state.storage || {}, state.itemRuntime || {},
      { named: true, namedOwned: inventoryRows(state.storage || {}).map(row => row.id), emptyMagazines: true });
    if (state.artifactRecords || state.artifactSlots) exclude('artifactInventoryMetadata');
    if (state.enemies || state.worldState || state.locationStates) exclude('historicalCharacterWorldSnapshot');
  }
  const seenCharacters = new Set();
  for (const [userId, characters] of entries(saves.characters)) for (const [characterId, row] of entries(characters)) {
    const token = keyOf('character', userId, characterId), player = live.get(token);
    seenCharacters.add(token); character(player || row.state || {}, token, !!player);
    if (player) exclude('savedCharacterMirror');
  }
  for (const [token, player] of live) if (!seenCharacters.has(token)) character(player, token, true);
  for (const [id, base] of entries(saves.personalBases)) candidate(keyOf('base', id), 'personalBases', base.inventory || {},
    base.inventoryRuntime || {}, { named: true, namedOwned: Object.keys(base.inventoryRuntime || {}), emptyMagazines: true });
  for (const [id, clan] of entries(saves.kromkaClans?.clans)) candidate(keyOf('clan', id), 'clans', clan.storage || {},
    clan.storageRuntime || {}, { named: true, namedOwned: Object.keys(clan.storageRuntime || {}), emptyMagazines: true });
  const seenBooks = new WeakSet();
  function book(book, path) {
    if (!object(book) || seenBooks.has(book)) return;
    seenBooks.add(book);
    for (const [id, order] of entries(book.orders)) if (order?.side === 'sell') candidate(keyOf(path, 'order', id), 'auctionEscrow',
      [{ id: order.itemId, qty: order.qty }], { [order.itemId]: order.records || [] });
    for (const [owner, shelf] of entries(book.shelves)) shelfItems(shelf, keyOf(path, 'shelf', owner));
    for (const [faction, child] of entries(book.factions)) bookWalk(child, keyOf(path, 'faction', faction));
  }
  const bookWalk = book;
  function shelfItems(shelf, path) {
    for (const [index, row] of entries(shelf?.items)) candidate(keyOf(path, index), 'auctionShelves',
      [{ id: row.itemId || row.id, qty: row.qty }], { [row.itemId || row.id]: row.records || [] });
  }
  if (saves.markets?.migratedAt) exclude('migratedLegacyAuction');
  else book(saves.market || saves.factionAuctions, 'legacyAuction');
  for (const [id, row] of entries(saves.markets?.books)) book(row, keyOf('auction', id));
  for (const [owner, shelf] of entries(saves.markets?.legacyShelves)) shelfItems(shelf, keyOf('legacyShelf', owner));
  for (const [id, lots] of entries(saves.blackMarket?.stock)) for (const [index, lot] of entries(lots)) candidate(keyOf('rewardStock', id, index),
    'rewardStock', [{ id, qty: lot.qty }], { [id]: lot.record ? [lot.record] : [] });
  for (const [ledgerId, group] of entries(saves.activityRewardGroups)) for (const [characterId, award] of entries(group?.awards)) {
    if (!award?.bonusLoot) continue;
    // Paid awards retain the draw as immutable receipt evidence. Its actual
    // goods already belong to the character or auction shelf.
    if (award.paidAt) { exclude('paidGroupBonusProof'); continue; }
    const drawn = award.bonusLoot, token = keyOf('groupReward', group.eventId || ledgerId, characterId);
    if (!object(drawn) || !Array.isArray(drawn.loot) || !object(drawn.itemRuntimeRecords || {})) {
      issue(token, 'invalidPendingGroupBonus', { drawn }); continue;
    }
    for (const [id, records] of entries(drawn.itemRuntimeRecords)) if (!drawn.loot.some(row => baseIdOf(row?.id) === id && row.qty > 0))
      issue(token, 'unownedPendingGroupRuntimeRecords', { itemId: id, records });
    candidate(token, 'pendingGroupRewards', drawn.loot, drawn.itemRuntimeRecords || {}, { frozen: true });
  }
  function worldBranch(branch, name, archived) {
    for (const [id, site] of entries(branch?.sites)) {
      candidate(site.monetaryEpochs?.treasury ? keyOf('worldEpoch', site.monetaryEpochs.treasury) : keyOf(name, 'site', id),
        'worldStockpiles', site.stockpile || {}, {}, { priority: archived ? 3 : 10, frozen: archived });
      for (const [marketId, market] of entries(site.retailMarkets)) candidate(market.monetaryEpoch ? keyOf('worldEpoch', market.monetaryEpoch)
        : keyOf(name, 'retail', id, marketId), 'worldRetail', market.stock || [], {}, { priority: archived ? 3 : 10, frozen: archived, inventoryAmmo: true });
    }
    for (const [id, party] of entries(branch?.parties)) {
      const frozen = archived || party.destroyed || ['destroyed', 'forming'].includes(party.state);
      candidate(party.monetaryEpochs?.cargo ? keyOf('worldEpoch', party.monetaryEpochs.cargo) : keyOf(name, 'cargo', id),
        'partyCargo', party.cargo || {}, {}, { priority: archived ? 3 : 10, frozen });
      candidate(party.monetaryEpochs?.inventory ? keyOf('worldEpoch', party.monetaryEpochs.inventory) : keyOf(name, 'inventory', id),
        'partyInventory', party.inventory || [], party.itemRuntimeRecords || {}, { priority: archived ? 3 : 10, frozen, inventoryAmmo: true });
      for (const row of values(party.actorSnapshots)) actor(row, keyOf(name, 'partyActor', id, row.id), archived ? 3 : 5, frozen);
    }
    for (const zone of values(branch?.worldZones)) for (const row of values(zone.details?.actors))
      actor(row, keyOf(name, 'zoneActor', zone.id, row.id), archived ? 3 : zone.status === 'active' ? 10 : 2,
        archived || zone.status !== 'active');
  }
  worldBranch(world, 'world', false); worldBranch(world.retiredWorldSites, 'retiredWorld', true);
  for (const [epoch, hold] of entries(world.itemRetirementHoldings)) candidate(keyOf('worldEpoch', epoch), 'worldRetirement',
    hold.goods || [], hold.itemRuntimeRecords || {}, { priority: 15, frozen: true, inventoryAmmo: true });
  const liveRooms = new Map();
  for (const room of values(rooms)) {
    if (liveRooms.has(room.id) && liveRooms.get(room.id) !== room) issue(keyOf('room', room.id), 'multipleLiveRooms');
    else liveRooms.set(room.id, room);
    for (const row of values(room.enemies)) actor(row, keyOf('roomActor', room.id, row.id), 20, false, room);
  }
  for (const roomId of new Set([...entries(saves.lootBags).map(([id]) => id), ...entries(saves.groundDrops).map(([id]) => id), ...liveRooms.keys()])) {
    const room = liveRooms.get(roomId);
    const bags = room && own(room, 'lootBags') ? room.lootBags : saves.lootBags?.[roomId];
    const drops = room && own(room, 'groundItems') ? room.groundItems : saves.groundDrops?.[roomId];
    for (const [index, bag] of entries(bags)) candidate(keyOf('bag', roomId, bag.id || index), 'lootBags', bag.loot || [], bag.itemRuntimeRecords || {},
      { frozen: !Number.isSafeInteger(bag.expiresAt) || now >= bag.expiresAt, inventoryAmmo: bag.sourceType === 'npc' });
    for (const [index, drop] of entries(drops)) candidate(keyOf('drop', roomId, drop.id || index), 'groundDrops',
      [{ id: drop.itemId, qty: drop.qty }], { [drop.itemId]: drop.itemRuntimeRecords || [] }, { frozen: now - drop.createdAt > 1800000 });
    if (room?.containers) exclude('roomContainerProjectionsAndTemplates');
  }
  for (const [id, entry] of entries(saves.explorationCaches?.entries)) {
    if (!entry.openedAt || entry.claimedAt) continue;
    if (!exploration.normalizeState({ entries: { [id]: entry } }).entries[id]) issue(keyOf('cache', id), 'invalidCacheIdentity');
    else candidate(keyOf('cache', id), 'explorationRemainders', entry.loot || [], entry.itemRecords || {});
  }
  for (const [id, boss] of entries(saves.worldBosses)) for (const [containerId, content] of entries(boss.reward?.contents))
    candidate(keyOf('bossReward', id, containerId), 'bossRemainders', content.loot || [], content.itemRuntimeRecords || {},
      { frozen: (boss.reward.claimed || []).includes(containerId) });
  for (const [id, lair] of entries(dangerEcology.lairs)) candidate(keyOf('lairReward', id), 'lairRemainders', lair.loot || [],
    lair.itemRuntimeRecords || {}, { frozen: !!lair.lootClaimed });
  const claimedArtifacts = new Set(saves.claimedArtifactIds || []);
  for (const [, characters] of entries(saves.characters)) for (const [, row] of entries(characters))
    for (const record of row.state?.artifactRecords || []) if (record.id) claimedArtifacts.add(record.id);
  for (const [locationId, location] of entries(saves.anomalyBirths?.locations)) for (const [fieldId, artifact] of entries(location.artifacts)) {
    if (claimedArtifacts.has(artifact.id)) { exclude('claimedFieldArtifactProjection'); continue; }
    candidate(keyOf('artifact', artifact.id || keyOf(locationId, fieldId)), 'fieldArtifacts', [{ id: artifact.itemId, qty: 1 }]);
  }
  for (const [id, artifact] of entries(saves.anomalyBirths?.npcClaims)) if (!artifact.consumedAt)
    candidate(keyOf('artifact', id), 'npcArtifacts', [{ id: artifact.itemId, qty: 1 }]);
  for (const [id, event] of entries(saves.kromkaSieges?.events)) if (!event.pledgesSettledAt)
    for (const [index, challenge] of entries(event.challengers)) candidate(keyOf('siegePledge', id, challenge.clanId || index),
      'siegePledges', challenge.pledge || {}, {}, { frozen: true });
  if (saves.ephemeralItemCustody) exclude('ephemeralRetirementWitness');
  if (saves.artifactMarketRuntime) exclude('artifactMarketMetadata');
  if (saves.sinExchange || saves.accounts) exclude('accountCurrenciesAndExchange');
  const owners = {}, byItem = {}, byCustody = {}, instanceOwners = new Map();
  function add(target, id, qty) { target[id] = decimal.add(target[id] || '0', qty); }
  for (const [token, holding] of [...candidates].sort(([a], [b]) => a.localeCompare(b))) {
    if (holding.conflict) continue;
    const amounts = {}, counts = new Map(), rawOwned = new Set(), instances = [];
    for (const row of inventoryRows(holding.rows)) {
      const rawId = String(row.id || ''), id = baseIdOf(rawId, row);
      if (id === 'silver' || id === 'fists') continue;
      let qty;
      if (row.qty === undefined && row.count === undefined) { issue(token, 'missingItemQuantity', { row }); continue; }
      try { qty = decimal.quantity(row.qty ?? row.count); }
      catch { issue(token, 'invalidItemQuantity', { row }); continue; }
      if (qty === '0') continue;
      if (typeof id !== 'string' || !/^[a-zA-Z0-9_:-]{1,128}$/.test(id) || ['__proto__', 'constructor', 'prototype'].includes(id)) {
        issue(token, 'invalidItemIdentity', { row }); continue;
      }
      if (!isItem(id)) issue(token, 'unknownItem', { itemId: id, qty });
      add(amounts, id, qty); counts.set(id, decimal.add(counts.get(id) || '0', qty)); rawOwned.add(rawId);
    }
    const usedRecords = new Set();
    function magazine(record, base, identity) {
      if (!object(record)) { issue(token, 'invalidRuntimeRecord', { itemId: base }); return; }
      const namedId = String(record.id || identity || '');
      if (!namedId || !holding.named && namedId === base
        || holding.named && record.id && identity && record.id !== identity) {
        issue(token, 'unprovenRuntimeIdentity', { itemId: base, record }); return;
      }
      if (usedRecords.has(namedId)) { issue(token, 'duplicateRuntimeRecord', { itemId: base, instanceId: namedId }); return; }
      usedRecords.add(namedId);
      if (namedId && namedId !== base) {
        instances.push(namedId);
        if (instanceOwners.has(namedId) && instanceOwners.get(namedId) !== token)
          issue(token, 'instanceHasMultipleOwners', { instanceId: namedId, otherOwner: instanceOwners.get(namedId) });
        else instanceOwners.set(namedId, token);
      }
      try {
        const ammo = runtimeAmmo(record, base);
        if (ammo && ammo.qty > 0) add(amounts, ammo.id, decimal.quantity(ammo.qty));
      } catch { issue(token, 'unprovenLoadedMagazine', { itemId: base, instanceId: namedId, record }); }
    }
    if (holding.named) {
      const perBase = new Map();
      for (const [identity, record] of entries(holding.records)) {
        const base = baseIdOf(record?.baseId || record?.weaponId || identity, record);
        if (!counts.has(base) || !holding.namedOwned.includes(identity)) { exclude('unownedRuntimeMetadata'); continue; }
        const records = perBase.get(base) || [];
        records.push([identity, record]); perBase.set(base, records);
      }
      for (const [base, records] of perBase) {
        if (records.length > Number(counts.get(base))) {
          issue(token, 'tooManyOwnedRuntimeRecords', { itemId: base }); continue;
        }
        for (const [identity, record] of records) magazine(record, base, identity);
      }
    } else for (const [base, qty] of counts) if (ammoTypeOf(base)) {
      const records = holding.records[base];
      if (!Array.isArray(records) || records.length !== Number(qty)) {
        if (!holding.inventoryAmmo && !holding.emptyMagazines) issue(token, 'unprovenMagazineOwnership', { itemId: base, qty });
        if (!Array.isArray(records)) continue;
        if (records.length > Number(qty)) {
          issue(token, 'tooManyOwnedRuntimeRecords', { itemId: base }); continue;
        }
      }
      const ids = records.map(record => record?.id);
      if (new Set(ids).size !== ids.length) {
        issue(token, 'duplicateRuntimeRecord', { itemId: base }); continue;
      }
      for (const record of records) magazine(record, base, record?.id);
    }
    if (!Object.keys(amounts).length) continue;
    owners[token] = { kind: holding.kind, frozen: holding.frozen, items: sorted(amounts), ...(instances.length ? { instances: instances.sort() } : {}) };
    const category = byCustody[holding.kind] ||= {};
    for (const [id, qty] of Object.entries(amounts)) { add(byItem, id, qty); add(category, id, qty); }
  }
  const flowHeads = {
    market: { startedAt: saves.blackMarket?.itemFlows?.startedAt || 0, byItem: copy(saves.blackMarket?.itemFlows?.byItem || {}) },
    world: world.itemFlowMetrics ? decimal.snapshot(world.itemFlowMetrics) : null,
    bridgedWorld: copy(saves.worldItemFlowHead || null), siteInteger: copy(saves.worldSiteItemOpeningHead || {}),
    siteFraction: copy(world.siteItemOpening?.fractionalHead || {})
  };
  const opening = sorted({ version: VERSION, scopeVersion: VERSION, capturedAt: now, provenance: PROVENANCE,
    ownerCount: Object.keys(owners).length, ownerDigest: hash(owners), byItem, byCustody, flowHeads,
    unresolved: [...diagnosticGroups.values()].sort((a, b) => a.reason.localeCompare(b.reason)), excluded, reconciliation: 'not-performed' });
  opening.integrity = hash(opening);
  return retain(opening);
}

module.exports = { VERSION, capture, retain };
