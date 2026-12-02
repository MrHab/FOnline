'use strict';

// Move legacy physical currency into one durable owner. This module never
// credits a live wallet, writes files, creates money or applies premium. The
// caller commits source snapshots, holds, accounts and flow counters together.
const { createHash } = require('node:crypto');
const explorationCaches = require('./exploration-caches');
const npcBagCurrency = require('./npc-loot-bag-currency');
const VERSION = 1;
const NAMESPACE = 'roa.legacyLootCurrency.v1';
const KINDS = new Set(['exploration', 'boss', 'lair', 'bag', 'ground']);
const object = value => value !== null && typeof value === 'object'
  && Object.prototype.toString.call(value) === '[object Object]';
const own = (value, key) => Object.prototype.hasOwnProperty.call(value || {}, key);
const dictionary = value => object(value) ? value : {};
const identifier = value => typeof value === 'string' && value.length > 0 && value.length <= 512
  && !/[\u0000-\u001f\u007f]/u.test(value);
const timestamp = value => Number.isSafeInteger(value) && value >= 0;
const quantity = value => Number.isSafeInteger(value) && value > 0;
const hash = parts => createHash('sha256').update(JSON.stringify(parts)).digest('hex');
const empty = () => ({ version: VERSION, holds: {}, receipts: {}, diagnostics: {}, sourceQuarantine: {}, quarantineReceipts: {} });
const zeroFlow = () => ({ issued: 0, burned: 0, transferred: 0 });
const ownerPathValid = value => Array.isArray(value) && value.length > 1 && value.length <= 8
  && value.every(part => typeof part === 'string' && part.length <= 4096);
function canonicalJson(value, seen = new Set()) {
  if (value === null || ['string', 'boolean'].includes(typeof value)) return JSON.stringify(value);
  if (typeof value === 'number' && Number.isFinite(value)) return JSON.stringify(value);
  if ((!Array.isArray(value) && !object(value)) || seen.has(value)) throw new TypeError('Legacy currency raw source is not JSON evidence');
  seen.add(value);
  const result = Array.isArray(value) ? `[${value.map(row => canonicalJson(row, seen)).join(',')}]`
    : `{${Object.keys(value).sort().map(key => `${JSON.stringify(key)}:${canonicalJson(value[key], seen)}`).join(',')}}`;
  seen.delete(value);
  return result;
}
function physicalCurrencyAmount(rows) {
  if (!Array.isArray(rows)) {
    if (object(rows) && own(rows, 'silver')) {
      if (!quantity(rows.silver)) throw new TypeError('Unquantifiable legacy physical currency before normalization');
      return rows.silver;
    }
    return 0;
  }
  let total = 0;
  for (const row of rows) if (row?.id === 'silver') {
    if (!Number.isSafeInteger(row.qty) || row.qty < 0) throw new TypeError('Unquantifiable legacy physical currency before normalization');
    if (!Number.isSafeInteger(total + row.qty)) throw new RangeError('Legacy currency transfer exceeds the safe range');
    total += row.qty;
  }
  return total;
}

function originId(origin) {
  if (!object(origin) || !KINDS.has(origin.kind) || !identifier(origin.sourceId)
    || !quantity(origin.epoch)) return null;
  for (const key of ['ownerId', 'locationId', 'roomId'])
    if (own(origin, key) && !identifier(origin[key])) return null;
  return hash([NAMESPACE, origin.kind, origin.ownerId || '', origin.locationId || '',
    origin.roomId || '', origin.sourceId, origin.epoch]);
}

// Invalid financial evidence is rejected, never normalized into an empty hold
// or an unpaid receipt. Returning the original valid state preserves COW refs.
function normalizeState(raw) {
  if (raw === undefined || raw === null) return empty();
  if (!object(raw) || raw.version !== VERSION || !object(raw.holds)
    || !object(raw.receipts) || !object(raw.diagnostics))
    throw new TypeError('Invalid legacy currency migration state');
  for (const [id, receipt] of Object.entries(raw.receipts)) {
    if (!object(receipt) || originId(receipt.origin) !== id || !quantity(receipt.originalMarks)
      || !timestamp(receipt.reservedAt) || !timestamp(receipt.releasedAt)
      || receipt.releasedAt > 0 && receipt.releasedAt < receipt.reservedAt
      || own(receipt, 'retiredByProofId') && !identifier(receipt.retiredByProofId))
      throw new TypeError('Invalid legacy currency receipt');
    const hold = raw.holds[id];
    if (receipt.releasedAt || receipt.retiredByProofId) {
      if (hold) throw new TypeError('Released legacy currency still has a hold');
    } else if (!hold) throw new TypeError('Unreleased legacy currency has no owning hold');
  }
  for (const [id, hold] of Object.entries(raw.holds)) {
    const receipt = raw.receipts[id];
    if (!object(hold) || originId(hold.origin) !== id || !quantity(hold.heldMarks)
      || !timestamp(hold.reservedAt) || !receipt || receipt.originalMarks !== hold.heldMarks
      || receipt.reservedAt !== hold.reservedAt || !['frozen', 'payable'].includes(hold.status)
      || hold.status === 'payable' && (!identifier(hold.recipientCharacterId) || !identifier(hold.recipientUserId)))
      throw new TypeError('Invalid legacy currency hold');
  }
  if (own(raw, 'sourceQuarantine') && !object(raw.sourceQuarantine)
    || own(raw, 'quarantineReceipts') && !object(raw.quarantineReceipts)) throw new TypeError('Invalid legacy currency raw quarantine');
  for (const [id, receipt] of Object.entries(dictionary(raw.quarantineReceipts))) {
    if (!object(receipt) || !ownerPathValid(receipt.ownerPath) || !quantity(receipt.originalMarks)
      || !timestamp(receipt.capturedAt) || !/^[a-f0-9]{64}$/.test(receipt.rawSourceHash)
      || id !== hash([NAMESPACE, 'quarantine', receipt.ownerPath, receipt.rawSourceHash]))
      throw new TypeError('Invalid legacy currency quarantine receipt');
    const held = raw.sourceQuarantine?.[id];
    if (!held || held.heldMarks !== receipt.originalMarks || held.capturedAt !== receipt.capturedAt
      || JSON.stringify(held.ownerPath) !== JSON.stringify(receipt.ownerPath))
      throw new TypeError('Legacy currency quarantine has no exact owning reserve');
  }
  for (const [id, held] of Object.entries(dictionary(raw.sourceQuarantine))) {
    const receipt = raw.quarantineReceipts?.[id];
    if (!object(held) || !quantity(held.heldMarks) || !timestamp(held.capturedAt)
      || !object(held.rawOrigin) || !ownerPathValid(held.ownerPath) || !identifier(held.reason) || !receipt
      || hash(['raw', canonicalJson(held.rawSource)]) !== receipt.rawSourceHash)
      throw new TypeError('Invalid legacy currency raw reserve');
    const actual = held.rawOrigin.kind === 'ground'
      ? held.rawSource?.itemId === 'silver' && quantity(held.rawSource.qty) ? held.rawSource.qty : 0
      : physicalCurrencyAmount(held.rawOrigin.kind === 'boss' ? held.rawSource?.content?.loot : held.rawSource?.loot);
    if (!KINDS.has(held.rawOrigin.kind) || actual !== held.heldMarks)
      throw new TypeError('Legacy currency raw reserve does not match its physical evidence');
  }
  return raw;
}

function characterOwnerIndex(saves) {
  const owners = new Map();
  for (const [userId, characters] of Object.entries(dictionary(saves.characters))) {
    if (!identifier(userId) || !object(characters)) continue;
    for (const [characterId, row] of Object.entries(characters)) if (identifier(characterId) && object(row?.state))
      owners.set(characterId, owners.has(characterId) && owners.get(characterId) !== userId ? '' : userId);
  }
  return owners;
}

function savedCharacterOwner(saves, characterId) {
  return identifier(characterId) ? characterOwnerIndex(saves).get(characterId) || '' : '';
}

function pendingCredits(state) {
  const normalized = normalizeState(state);
  return Object.entries(normalized.holds).filter(([, hold]) => hold.status === 'payable')
    .sort(([a], [b]) => a.localeCompare(b)).map(([id, hold]) => ({ id, userId: hold.recipientUserId,
      characterId: hold.recipientCharacterId, marks: hold.heldMarks }));
}

function stageMigration({ saves = {}, world = {}, ecology = null, now,
  convertedAliases = {}, ecologySpeciesIds = null } = {}) {
  if (!object(saves) || !object(world) || !timestamp(now))
    throw new TypeError('Legacy currency migration requires saved owners and a safe timestamp');
  const previous = normalizeState(saves.legacyCurrencyMigration);
  const canonicalNpcBags = npcBagCurrency.provenBags(saves, world, previous, now);
  const owners = characterOwnerIndex(saves);
  const species = ecologySpeciesIds === null ? null : new Set(ecologySpeciesIds);
  const quarantinedPaths = new Set(Object.values(dictionary(previous.quarantineReceipts))
    .map(receipt => JSON.stringify(receipt.ownerPath)));
  let state = previous, nextSaves = saves, nextEcology = ecology, transferred = 0;
  const diagnostics = [];
  const writableState = () => {
    if (state === previous) state = { ...previous, holds: { ...previous.holds },
      receipts: { ...previous.receipts }, diagnostics: { ...previous.diagnostics },
      sourceQuarantine: { ...dictionary(previous.sourceQuarantine) },
      quarantineReceipts: { ...dictionary(previous.quarantineReceipts) } };
    return state;
  };
  function diagnose(code, locator, details = {}) {
    const id = hash([NAMESPACE, 'diagnostic', locator, code]);
    const old = state.diagnostics[id];
    const comparable = { code, locator, ...details };
    if (old && JSON.stringify({ ...old, at: undefined }) === JSON.stringify(comparable)) return;
    const row = { ...comparable, at: now };
    writableState().diagnostics[id] = row;
    diagnostics.push(row);
  }
  function amountOf(rows, locator) {
    return physicalCurrencyAmount(rows);
  }
  function quarantine(reason, origin, amount, debit, source) {
    const pathKey = JSON.stringify(source.ownerPath);
    if (!ownerPathValid(source.ownerPath)) throw new TypeError('Legacy currency source has no complete owning path');
    if (quarantinedPaths.has(pathKey))
      throw new Error('Ambiguous legacy currency raw source reappeared before normalization');
    const raw = canonicalJson(source.rawSource), rawSourceHash = hash(['raw', raw]);
    const id = hash([NAMESPACE, 'quarantine', source.ownerPath, rawSourceHash]);
    if (!Number.isSafeInteger(transferred + amount)) throw new RangeError('Legacy currency transfer exceeds the safe range');
    transferred += amount;
    writableState().sourceQuarantine[id] = { heldMarks: amount,
      rawOrigin: JSON.parse(JSON.stringify(origin)), ownerPath: [...source.ownerPath],
      rawSource: JSON.parse(raw), reason, capturedAt: now };
    state.quarantineReceipts[id] = { ownerPath: [...source.ownerPath], rawSourceHash,
      originalMarks: amount, capturedAt: now };
    quarantinedPaths.add(pathKey);
    diagnose(reason, origin, { observedMarks: amount });
    debit();
  }
  function migrate(origin, amount, debit, recipientCharacterId = '', source) {
    if (!amount) return;
    if (quarantinedPaths.has(JSON.stringify(source.ownerPath)))
      throw new Error('Ambiguous legacy currency raw source reappeared before normalization');
    if (source.unsupportedReason) { quarantine(source.unsupportedReason, origin, amount, debit, source); return; }
    const id = originId(origin);
    if (!id) { quarantine('missing_origin_epoch', origin, amount, debit, source); return; }
    if (origin.epoch > now) { quarantine('future_origin_epoch', origin, amount, debit, source); return; }
    const receipt = state.receipts[id];
    if (receipt) {
      if (receipt.originalMarks !== amount) {
        quarantine('source_amount_conflict', origin, amount, debit, source);
        return;
      }
      // A previous source component can reappear after a restart. Its exact
      // receipt retires only that stale image, without another transfer/hold.
      debit(); return;
    }
    const alias = dictionary(convertedAliases)[id];
    if (alias) {
      const proof = dictionary(world.monetaryBurnReceipts)[alias.proofId];
      if (!object(alias) || !identifier(alias.proofId) || !identifier(alias.actorId)
        || !proof || proof.actorId !== alias.actorId || proof.silver !== amount
        || proof.reason !== 'reward_conversion') {
        quarantine('converted_alias_proof_mismatch', origin, amount, debit, source); return;
      }
      writableState().receipts[id] = { origin: { ...origin }, originalMarks: amount,
        reservedAt: now, releasedAt: 0, retiredByProofId: alias.proofId };
      debit(); return;
    }
    const userId = owners.get(recipientCharacterId) || '';
    const payable = !!userId;
    if (!Number.isSafeInteger(transferred + amount)) throw new RangeError('Legacy currency transfer exceeds the safe range');
    transferred += amount;
    writableState().holds[id] = { origin: { ...origin }, heldMarks: amount,
      reservedAt: now, status: payable ? 'payable' : 'frozen',
      reason: payable ? 'proven_character_owner' : recipientCharacterId ? 'unproven_character_owner' : 'unknown_recipient',
      ...(payable ? { recipientCharacterId, recipientUserId: userId } : {}) };
    state.receipts[id] = { origin: { ...origin }, originalMarks: amount, reservedAt: now, releasedAt: 0 };
    debit();
  }
  const nonCash = rows => Array.isArray(rows) ? rows.filter(row => row?.id !== 'silver')
    : Object.fromEntries(Object.entries(rows).filter(([id]) => id !== 'silver'));
  const sourceWritable = () => { if (nextSaves === saves) nextSaves = { ...saves }; };

  for (const [key, entry] of Object.entries(dictionary(saves.explorationCaches?.entries))) {
    const locator = { kind: 'exploration', sourceId: key };
    const amount = amountOf(entry?.loot, locator);
    if (!amount) continue;
    const source = { ownerPath: ['saves', 'explorationCaches', 'entries', key], rawSource: entry };
    const debit = () => {
      sourceWritable();
      if (nextSaves.explorationCaches === saves.explorationCaches)
        nextSaves.explorationCaches = { ...saves.explorationCaches, entries: { ...saves.explorationCaches.entries } };
      nextSaves.explorationCaches.entries[key] = { ...entry, loot: nonCash(entry.loot) };
    };
    const invalid = !object(entry) || !identifier(entry.ownerId) || !identifier(entry.locationId) || !identifier(entry.defId)
      || !explorationCaches.getEntry(explorationCaches.normalizeState({ entries: { [key]: entry } }),
        entry.ownerId, entry.locationId, entry.defId)
      || !quantity(entry.openedAt) || entry.claimedAt;
    if (invalid) source.unsupportedReason = 'invalid_or_closed_exploration_origin';
    else if (!Array.isArray(entry.loot)) source.unsupportedReason = 'unsupported_currency_container_shape';
    let recipient = '';
    if (!invalid && entry.ownerId.startsWith('character:')) recipient = entry.ownerId.slice('character:'.length);
    else if (!invalid && entry.ownerId.startsWith('event:')) {
      const eventId = entry.ownerId.slice('event:'.length), event = saves.publicEvents?.events?.[eventId];
      if (event?.id === eventId && entry.defId === `${eventId}:event_chest`) recipient = event.chest?.claimedBy || '';
    }
    const origin = { kind: 'exploration', ownerId: entry.ownerId, locationId: entry.locationId,
      sourceId: entry.defId, epoch: entry.openedAt };
    migrate(origin, amount, debit, recipient, source);
  }

  for (const [bossId, boss] of Object.entries(dictionary(saves.worldBosses))) {
    for (const [containerId, content] of Object.entries(dictionary(boss?.reward?.contents))) {
      const locator = { kind: 'boss', sourceId: `${bossId}:${containerId}` };
      const amount = amountOf(content?.loot, locator);
      if (!amount) continue;
      const source = { ownerPath: ['saves', 'worldBosses', bossId, 'reward', 'contents', containerId],
        rawSource: { bossId, containerId, boss, content } };
      const debit = () => {
        sourceWritable();
        if (nextSaves.worldBosses === saves.worldBosses) nextSaves.worldBosses = { ...saves.worldBosses };
        if (nextSaves.worldBosses[bossId] === boss) nextSaves.worldBosses[bossId] = { ...boss,
          reward: { ...boss.reward, contents: { ...boss.reward.contents } } };
        nextSaves.worldBosses[bossId].reward.contents[containerId] = { ...content, loot: nonCash(content.loot) };
      };
      if (!identifier(bossId) || !identifier(containerId) || boss.bossId && boss.bossId !== bossId
        || boss.reward.claimed !== undefined && !Array.isArray(boss.reward.claimed)
        || (boss.reward.claimed || []).includes(containerId)) source.unsupportedReason = 'invalid_or_claimed_boss_origin';
      else if (!Array.isArray(content.loot)) source.unsupportedReason = 'unsupported_currency_container_shape';
      const origin = { kind: 'boss', ownerId: bossId, sourceId: containerId,
        epoch: quantity(boss.defeatedAt) ? boss.defeatedAt : boss.reward.unlockedAt };
      migrate(origin, amount, debit, '', source);
    }
  }

  for (const [index, lair] of (Array.isArray(ecology?.lairs) ? ecology.lairs : []).entries()) {
    const locator = { kind: 'lair', sourceId: String(lair?.id || index) };
    const amount = amountOf(lair?.loot, locator);
    if (!amount) continue;
    const source = { ownerPath: ['dangerEcology', 'lairs', identifier(lair.id) ? `id:${lair.id}` : `index:${index}`], rawSource: lair };
    if (lair.lootClaimed) source.unsupportedReason = 'claimed_lair_origin';
    else if (!identifier(lair.speciesId) || species && !species.has(lair.speciesId)) source.unsupportedReason = 'unsupported_lair_species';
    else if (!Array.isArray(lair.loot)) source.unsupportedReason = 'unsupported_currency_container_shape';
    const origin = { kind: 'lair', sourceId: lair.id, epoch: lair.destroyedAt };
    migrate(origin, amount, () => {
      if (nextEcology === ecology) nextEcology = { ...ecology, lairs: [...ecology.lairs] };
      nextEcology.lairs[index] = { ...lair, loot: nonCash(lair.loot) };
    }, '', source);
  }

  for (const [roomId, bags] of Object.entries(dictionary(saves.lootBags))) {
    if (!Array.isArray(bags)) continue;
    for (const [index, bag] of bags.entries()) {
      if (canonicalNpcBags.has(bag)) continue;
      const locator = { kind: 'bag', roomId, sourceId: String(bag?.id || index) };
      const amount = amountOf(bag?.loot, locator);
      if (!amount) continue;
      const source = { ownerPath: ['saves', 'lootBags', roomId, identifier(bag.id) ? `id:${bag.id}` : `index:${index}`], rawSource: bag };
      if (!Array.isArray(bag.loot)) source.unsupportedReason = 'unsupported_currency_container_shape';
      const origin = { kind: 'bag', roomId, sourceId: bag.id, epoch: bag.createdAt };
      // Player/death and voluntary-drop source IDs are saved character IDs.
      // NPC killerId and old droppedBy fields are socket IDs, never authority.
      const recipient = ['player', 'drop'].includes(bag.sourceType) ? bag.sourceId : '';
      migrate(origin, amount, () => {
        sourceWritable();
        if (nextSaves.lootBags === saves.lootBags) nextSaves.lootBags = { ...saves.lootBags };
        if (nextSaves.lootBags[roomId] === bags) nextSaves.lootBags[roomId] = [...bags];
        nextSaves.lootBags[roomId][index] = { ...bag, loot: nonCash(bag.loot) };
      }, recipient, source);
    }
  }

  for (const [roomId, drops] of Object.entries(dictionary(saves.groundDrops))) {
    if (!Array.isArray(drops)) continue;
    for (const [index, drop] of drops.entries()) if (drop?.itemId === 'silver') {
      const origin = { kind: 'ground', roomId, sourceId: drop.id, epoch: drop.createdAt };
      if (!quantity(drop.qty)) throw new TypeError('Unquantifiable legacy physical currency before normalization');
      const source = { ownerPath: ['saves', 'groundDrops', roomId, identifier(drop.id) ? `id:${drop.id}` : `index:${index}`], rawSource: drop };
      migrate(origin, drop.qty, () => {
        sourceWritable();
        if (nextSaves.groundDrops === saves.groundDrops) nextSaves.groundDrops = { ...saves.groundDrops };
        nextSaves.groundDrops[roomId] = nextSaves.groundDrops[roomId].filter(row => row !== drop);
      }, '', source);
    }
  }
  if (state !== previous) { sourceWritable(); nextSaves.legacyCurrencyMigration = state; }
  return { saves: nextSaves, ecology: nextEcology, changed: nextSaves !== saves || nextEcology !== ecology,
    worldRequests: nextEcology !== ecology ? [{ component: 'dangerEcology', snapshot: nextEcology }] : [],
    credits: pendingCredits(state), flows: { issued: 0, burned: 0, transferred }, diagnostics };
}

// Caller applies the full amount to the proven account/overflow shelf before
// committing this COW release beside that actual credit. No partial write here.
function stageReleaseMany(saves, { ids, now } = {}) {
  if (!object(saves) || !Array.isArray(ids) || ids.some(id => !identifier(id)) || !timestamp(now))
    throw new TypeError('Invalid legacy currency release');
  const state = normalizeState(saves.legacyCurrencyMigration), owners = characterOwnerIndex(saves);
  const credits = [], errors = {}, replayIds = [];
  let transferred = 0;
  for (const id of new Set(ids)) {
    const hold = state.holds[id];
    if (!hold) { if (state.receipts[id]) replayIds.push(id); continue; }
    if (hold.status !== 'payable') { errors[id] = 'recipient_unproven'; continue; }
    if (now < hold.reservedAt) throw new TypeError('Legacy currency release precedes its reserve');
    if (owners.get(hold.recipientCharacterId) !== hold.recipientUserId) { errors[id] = 'owner_changed'; continue; }
    if (!Number.isSafeInteger(transferred + hold.heldMarks)) throw new RangeError('Legacy currency transfer exceeds the safe range');
    transferred += hold.heldMarks;
    credits.push({ id, userId: hold.recipientUserId, characterId: hold.recipientCharacterId, marks: hold.heldMarks });
  }
  if (!credits.length) return { saves, changed: false, credits, errors, replayIds, flows: zeroFlow() };
  const holds = { ...state.holds }, receipts = { ...state.receipts };
  for (const credit of credits) {
    delete holds[credit.id];
    receipts[credit.id] = { ...state.receipts[credit.id], releasedAt: Math.max(1, now) };
  }
  return { saves: { ...saves, legacyCurrencyMigration: { ...state, holds, receipts } }, changed: true,
    credits, errors, replayIds, flows: { issued: 0, burned: 0, transferred } };
}

function stageRelease(saves, { id, now } = {}) {
  const result = stageReleaseMany(saves, { ids: [id], now }), credit = result.credits[0];
  return { saves: result.saves, changed: result.changed,
    ...(credit ? { userId: credit.userId, characterId: credit.characterId, marks: credit.marks } : { marks: 0 }),
    ...(result.errors[id] ? { error: result.errors[id] } : {}),
    ...(result.replayIds.includes(id) ? { replay: true } : {}), flows: result.flows };
}

module.exports = { VERSION, originId, normalizeState, savedCharacterOwner,
  stageMigration, pendingCredits, stageRelease, stageReleaseMany };
