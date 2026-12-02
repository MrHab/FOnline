#!/usr/bin/env node
'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const legacy = require('../src/server/legacy-loot-currency');
const caches = require('../src/server/exploration-caches');
const ecologyModule = require('../src/server/danger-ecology');
const lootBags = require('../src/server/loot-bags');
const { createKromkaStateStore } = require('../src/server/kromka-state-store');
const clone = value => JSON.parse(JSON.stringify(value));
const NOW = 10000;
function freeze(value) {
  if (value && typeof value === 'object') { Object.freeze(value); for (const row of Object.values(value)) freeze(row); }
  return value;
}
function entry(ownerId, defId, marks) {
  const value = { ownerId, locationId: 'lab_location', defId, openedAt: 1000, claimedAt: 0,
    loot: [{ id: 'silver', qty: marks }, { id: 'pistol', qty: 2 }],
    itemRecords: { pistol: [{ id: 'gun_one', weaponMods: { optic: 'scope' } }, { id: 'gun_two' }] },
    itemConditions: { pistol: [86, 100] }, security: { locked: false, terminalHacked: true } };
  const staged = caches.stageOpen(caches.normalizeState(), { ...value, now: 1000 });
  return [Object.keys(staged.state.entries)[0], value];
}
const cacheKey = (ownerId, defId) => entry(ownerId, defId, 1)[0];
function bag(id, sourceType, sourceId, marks) {
  return { id, sourceType, sourceId, killerId: 'char_one', createdAt: 1000, expiresAt: 2000,
    loot: [{ id: 'silver', qty: marks }, { id: 'scrap', qty: 2 }], itemRuntimeRecords: {} };
}
function fixture() {
  const entries = Object.fromEntries([entry('character:char_one', 'personal', 15),
    entry('event:event_one', 'event_one:event_chest', 11), entry('activity:lab_cycle', 'lab_cycle:vault', 7)]);
  return {
    saves: { accounts: { user_one: { marks: 10, premiumUntil: 999999 }, user_two: { marks: 20 } },
      characters: { user_one: { char_one: { state: { inventory: {} } } }, user_two: { char_two: { state: { inventory: {} } } } },
      explorationCaches: { version: 1, entries },
      publicEvents: { events: { event_one: { id: 'event_one', chest: { claimedBy: 'char_two' } } } },
      worldBosses: { zero: { bossId: 'zero', defeatedAt: 1000, respawnAt: 3000,
        reward: { unlockedAt: 1000, claimed: [], contents: { vault: {
          loot: [{ id: 'silver', qty: 23 }, { id: 'medicine', qty: 3 }], itemRuntimeRecords: { knife: [{ id: 'knife_instance' }] }
        } } } } },
      lootBags: { room: [bag('npc_bag', 'npc', 'npc', 5), bag('player_bag', 'player', 'char_one', 13),
        bag('drop_bag', 'drop', 'char_two', 17), bag('unknown_bag', 'drop', 'socket_unknown', 3)] },
      groundDrops: { room: [{ id: 'money_drop', itemId: 'silver', qty: 2, createdAt: 1000,
        droppedBy: 'char_one', killerId: 'char_two' }, { id: 'scrap_drop', itemId: 'scrap', qty: 3, createdAt: 1000 }] },
      legacyLootCurrency: { obsolete_diagnostic: { amount: 999, status: 'unresolved' } },
      unrelated: { preserve: 'same-reference' } },
    world: { monetaryBurnReceipts: {} },
    ecology: { mapRevision: 'authored-map', nextId: 42, groups: [{ id: 'living_group', wallet: 'unchanged' }],
      lairs: [{ id: 'lair_one', speciesId: 'raider', destroyedAt: 1000, refillAt: 3000, lootClaimed: false,
        loot: [{ id: 'silver', qty: 20000 }, { id: 'trophy', qty: 3 }],
        itemRuntimeRecords: { weapon: [{ id: 'exact_lair_record' }] } }] }
  };
}
const cashRows = rows => (rows || []).filter(row => row.id === 'silver').reduce((sum, row) => sum + row.qty, 0);
function physical(saves, ecology) {
  return Object.values(saves.explorationCaches?.entries || {}).reduce((n, row) => n + cashRows(row.loot), 0)
    + Object.values(saves.worldBosses || {}).reduce((n, boss) => n + Object.values(boss.reward.contents)
      .reduce((sum, content) => sum + cashRows(content.loot), 0), 0)
    + Object.values(saves.lootBags || {}).flat().reduce((n, row) => n + cashRows(row.loot), 0)
    + Object.values(saves.groundDrops || {}).flat().filter(row => row.itemId === 'silver').reduce((n, row) => n + row.qty, 0)
    + (ecology?.lairs || []).reduce((n, row) => n + cashRows(row.loot), 0);
}
const held = saves => Object.values(saves.legacyCurrencyMigration?.holds || {}).reduce((n, row) => n + row.heldMarks, 0);
const quarantined = saves => Object.values(saves.legacyCurrencyMigration?.sourceQuarantine || {}).reduce((n, row) => n + row.heldMarks, 0);
const balances = saves => Object.values(saves.accounts || {}).reduce((n, row) => n + row.marks, 0);

// Real source identity, COW, finite transfer and exact noncurrency metadata.
{
  const raw = freeze(fixture()), before = clone(raw);
  const initial = physical(raw.saves, raw.ecology), staged = legacy.stageMigration({ ...raw, now: NOW });
  assert(staged.changed);
  assert.deepEqual(clone(raw), before, 'COW migration mutated the previous owners');
  assert.equal(physical(staged.saves, staged.ecology), 0);
  assert.equal(held(staged.saves), initial);
  assert.deepEqual(staged.flows, { issued: 0, burned: 0, transferred: initial });
  assert.equal(staged.saves.accounts, raw.saves.accounts, 'Pure staging wrote live/offline balances');
  assert.equal(staged.saves.unrelated, raw.saves.unrelated);
  assert.equal(staged.ecology.groups, raw.ecology.groups);
  assert.equal(staged.saves.legacyLootCurrency, raw.saves.legacyLootCurrency, 'A diagnostic became another money owner');
  assert.equal(staged.worldRequests.length, 1);
  assert.equal(staged.worldRequests[0].component, 'dangerEcology');
  assert.equal(staged.worldRequests[0].snapshot, staged.ecology);
  const personalKey = cacheKey('character:char_one', 'personal');
  const personal = staged.saves.explorationCaches.entries[personalKey];
  assert.equal(personal.itemRecords, raw.saves.explorationCaches.entries[personalKey].itemRecords);
  assert.equal(personal.itemConditions, raw.saves.explorationCaches.entries[personalKey].itemConditions);
  assert.equal(personal.security, raw.saves.explorationCaches.entries[personalKey].security);
  assert.deepEqual(personal.loot, [{ id: 'pistol', qty: 2 }]);
  assert.equal(personal.openedAt, 1000); assert.equal(personal.claimedAt, 0);
  assert.equal(staged.saves.worldBosses.zero.reward.contents.vault.itemRuntimeRecords,
    raw.saves.worldBosses.zero.reward.contents.vault.itemRuntimeRecords);
  assert.equal(staged.ecology.lairs[0].itemRuntimeRecords, raw.ecology.lairs[0].itemRuntimeRecords);
  assert.equal(staged.saves.lootBags.room[0].expiresAt, 2000, 'Item TTL was changed by money migration');
  const pending = staged.credits;
  assert.equal(pending.length, 4);
  assert.equal(pending.reduce((n, row) => n + row.marks, 0), 15 + 11 + 13 + 17);
  assert(pending.every(row => row.userId === (row.characterId === 'char_one' ? 'user_one' : 'user_two')));
  const holds = Object.values(staged.saves.legacyCurrencyMigration.holds);
  assert(holds.filter(row => row.status === 'frozen').some(row => row.origin.kind === 'lair' && row.heldMarks === 20000),
    'Raw ecology was clamped before its actual currency moved');
  assert(holds.filter(row => row.status === 'frozen').some(row => row.origin.sourceId === 'npc_bag'),
    'The NPC killer socket or matching-looking CID was guessed as entitlement');
  assert(holds.filter(row => row.status === 'frozen').some(row => row.origin.kind === 'ground'),
    'Ground droppedBy was guessed as entitlement');
  const normalized = legacy.normalizeState(clone(staged.saves.legacyCurrencyMigration));
  assert.equal(legacy.pendingCredits(normalized).length, 4);
  const repeated = legacy.stageMigration({ saves: staged.saves, world: raw.world, ecology: staged.ecology, now: NOW + 100000000 });
  assert.equal(repeated.changed, false); assert.equal(repeated.saves, staged.saves);
  assert.equal(repeated.ecology, staged.ecology); assert.deepEqual(repeated.flows, { issued: 0, burned: 0, transferred: 0 });
  assert.equal(held(repeated.saves), initial, 'Frozen currency expired');

  let paid = staged.saves;
  for (const credit of pending) {
    // Root is responsible for routing an online holder or overflow shelf. The
    // pure module returns a staged release beside this explicit owning credit.
    const account = { ...paid.accounts[credit.userId], marks: paid.accounts[credit.userId].marks + credit.marks };
    const trial = { ...paid, accounts: { ...paid.accounts, [credit.userId]: account } };
    const release = legacy.stageRelease(trial, { id: credit.id, now: NOW });
    assert(release.changed); assert.equal(release.marks, credit.marks);
    assert.deepEqual(release.flows, { issued: 0, burned: 0, transferred: credit.marks });
    paid = release.saves;
    assert.equal(legacy.stageRelease(paid, { id: credit.id, now: NOW + 1 }).changed, false);
  }
  assert.equal(balances(paid) + held(paid), balances(raw.saves) + initial);
  assert.equal(legacy.pendingCredits(paid.legacyCurrencyMigration).length, 0);
  const frozenId = Object.keys(paid.legacyCurrencyMigration.holds)[0];
  assert.equal(legacy.stageRelease(paid, { id: frozenId, now: NOW }).error, 'recipient_unproven');
}

// An exact old source image retires debit-only; changed qty cannot mint a new
// hold. Epoch reuse is prevented, while a genuinely new epoch is independent.
{
  const raw = fixture(), first = legacy.stageMigration({ ...raw, now: NOW });
  const stale = { ...raw.saves, legacyCurrencyMigration: first.saves.legacyCurrencyMigration };
  const replay = legacy.stageMigration({ saves: stale, world: raw.world, ecology: raw.ecology, now: NOW + 1 });
  assert.equal(physical(replay.saves, replay.ecology), 0);
  assert.equal(held(replay.saves), held(first.saves));
  assert.equal(replay.flows.transferred, 0);
  const sourceKey = cacheKey('character:char_one', 'personal');
  const changedAmount = clone(stale);
  changedAmount.explorationCaches.entries[sourceKey].loot[0].qty = 14;
  const conflict = legacy.stageMigration({ saves: changedAmount, world: raw.world, ecology: first.ecology, now: NOW });
  assert.equal(cashRows(conflict.saves.explorationCaches.entries[sourceKey].loot), 0);
  assert.equal(quarantined(conflict.saves), 14);
  assert(conflict.diagnostics.some(row => row.code === 'source_amount_conflict'));
  assert.equal(held(conflict.saves), held(first.saves));
  assert.equal(conflict.flows.transferred, 14);
  assert.equal(legacy.stageMigration({ saves: conflict.saves, world: raw.world, ecology: first.ecology,
    now: NOW + 1 }).changed, false, 'Repeated conflicting source caused another write/hold');
  const fresh = clone(first.saves);
  fresh.explorationCaches.entries[sourceKey].openedAt++;
  fresh.explorationCaches.entries[sourceKey].loot.push({ id: 'silver', qty: 4 });
  const renewed = legacy.stageMigration({ saves: fresh, world: raw.world, ecology: first.ecology, now: NOW });
  assert.equal(renewed.flows.transferred, 4);
  assert.equal(held(renewed.saves), held(first.saves) + 4);
}

// Do not guess malformed/closed sources, ambiguous accounts or proof bindings.
{
  const raw = fixture();
  raw.saves.characters.user_two.char_one = { state: {} };
  const ambiguous = legacy.stageMigration({ ...raw, now: NOW });
  assert(!ambiguous.credits.some(row => row.characterId === 'char_one'));
  const invalid = fixture(), [key, source] = entry('character:char_one', 'invalid_quantity', 1);
  source.loot[0].qty = '5'; invalid.saves.explorationCaches.entries[key] = source;
  assert.throws(() => legacy.stageMigration({ ...invalid, now: NOW }), /Unquantifiable legacy physical currency/);
  source.loot = { silver: 5, scrap: 2 };
  invalid.ecology.lairs[0].destroyedAt = 0;
  invalid.saves.lootBags.room[0].createdAt = NOW + 1;
  const closed = entry('character:char_one', 'closed', 9); closed[1].claimedAt = 1001;
  invalid.saves.explorationCaches.entries[closed[0]] = closed[1];
  const result = legacy.stageMigration({ ...invalid, now: NOW });
  assert.equal(result.saves.explorationCaches.entries[key].loot.silver, undefined);
  assert.equal(cashRows(result.saves.explorationCaches.entries[closed[0]].loot), 0);
  assert.equal(cashRows(result.ecology.lairs[0].loot), 0);
  assert.equal(cashRows(result.saves.lootBags.room[0].loot), 0);
  assert.equal(quarantined(result.saves), 5 + 9 + 20000 + 5);
  assert(result.diagnostics.some(row => row.code === 'unsupported_currency_container_shape'));
  assert(result.diagnostics.some(row => row.code === 'missing_origin_epoch'));
  assert(result.diagnostics.some(row => row.code === 'future_origin_epoch'));
  assert.throws(() => legacy.stageMigration({ ...invalid, now: -1 }), /safe timestamp/);
  const corrupt = clone(ambiguous.saves.legacyCurrencyMigration);
  const receiptId = Object.keys(corrupt.receipts)[0]; corrupt.receipts[receiptId].releasedAt = 'broken';
  assert.throws(() => legacy.normalizeState(corrupt), /Invalid legacy currency receipt/);
  assert.equal(corrupt.receipts[receiptId].releasedAt, 'broken');
  const oldOwner = clone(ambiguous.saves);
  const credit = ambiguous.credits[0];
  delete oldOwner.characters[credit.userId][credit.characterId];
  assert.equal(legacy.stageRelease(oldOwner, { id: credit.id, now: NOW }).error, 'owner_changed');
  assert.throws(() => legacy.stageRelease(ambiguous.saves, { id: credit.id, now: NOW - 1 }), /precedes its reserve/);
}

// Overflow/invalid clocks fail before a staged snapshot can replace any owner.
{
  const saves = { characters: {}, lootBags: { room: [bag('huge', 'npc', 'npc', Number.MAX_SAFE_INTEGER),
    bag('one', 'npc', 'npc', 1)] } };
  const previous = clone(saves);
  assert.throws(() => legacy.stageMigration({ saves, world: {}, now: NOW }), /exceeds the safe range/);
  assert.deepEqual(saves, previous);
  const initial = {}, zero = legacy.stageMigration({ saves: initial, world: {}, now: 0 });
  assert.equal(zero.saves, initial); assert.equal(zero.changed, false);
}

// A raw source flag is not proof. Explicit trusted origin binding is checked
// against the real canonical receipt, exact amount and conversion reason.
{
  const raw = { saves: { lootBags: { room: [bag('alias', 'npc', 'npc', 19)] } },
    world: { monetaryBurnReceipts: { proof: { actorId: 'actor', silver: 19, reason: 'reward_conversion' } } } };
  const origin = { kind: 'bag', roomId: 'room', sourceId: 'alias', epoch: 1000 }, id = legacy.originId(origin);
  const valid = legacy.stageMigration({ ...raw, now: NOW, convertedAliases: { [id]: { proofId: 'proof', actorId: 'actor' } } });
  assert.equal(valid.saves.lootBags.room[0].loot.length, 1);
  assert.equal(held(valid.saves), 0); assert.equal(valid.flows.transferred, 0);
  assert.equal(valid.saves.legacyCurrencyMigration.receipts[id].retiredByProofId, 'proof');
  legacy.normalizeState(valid.saves.legacyCurrencyMigration);
  for (const altered of [ { actorId: 'other' }, { silver: 20 }, { reason: 'despawn' } ]) {
    const wrong = clone(raw); Object.assign(wrong.world.monetaryBurnReceipts.proof, altered);
    const rejected = legacy.stageMigration({ ...wrong, now: NOW, convertedAliases: { [id]: { proofId: 'proof', actorId: 'actor' } } });
    assert.equal(cashRows(rejected.saves.lootBags.room[0].loot), 0);
    assert.equal(held(rejected.saves), 0);
    assert.equal(quarantined(rejected.saves), 19);
    assert(rejected.diagnostics.some(row => row.code === 'converted_alias_proof_mismatch'));
  }
  raw.saves.lootBags.room[0].monetaryBurnProof = { id: 'proof', silver: 19, actorId: 'actor' };
  const unknown = legacy.stageMigration({ ...raw, now: NOW });
  assert.equal(held(unknown.saves), 19, 'Raw source flags bypassed trusted origin binding');
}

// Raw data must move before normalizers discard unknown IDs/species, clamp a
// 20000 stack or ignore currency beyond their sixteen-row limit. No fake epoch.
{
  const cashLate = [...Array.from({ length: 18 }, (_, index) => ({ id: `goods_${index}`, qty: 1 })),
    { id: 'silver', qty: 20000 }];
  const closed = entry('character:char_one', 'claimed_raw', 22); closed[1].claimedAt = { malformed: true };
  const malformedEntry = { ...entry('character:char_one', 'bad_key', 13)[1], notes: { exact: 'preserve' } };
  const saves = { characters: { user_one: { char_one: { state: {} } } },
    explorationCaches: { version: 1, entries: { [closed[0]]: closed[1], invalid_key: malformedEntry } },
    worldBosses: { zero: { bossId: 'zero', defeatedAt: 1000,
      reward: { claimed: { malformed: true }, contents: { vault: { loot: [{ id: 'silver', qty: 23 }], annotation: 'rawboss' } } } } },
    lootBags: { room: [{ ...bag('', 'player', 'char_one', 8), createdAt: 0, annotation: 'rawbody' }] },
    groundDrops: { room: [{ id: '', itemId: 'silver', qty: 120, createdAt: 0, droppedBy: 'char_one', annotation: 'rawdrop' }] } };
  const ecology = { lairs: [
    { id: 'epoch_missing', speciesId: 'raider', destroyedAt: 0, loot: cashLate, annotation: 'rawlate' },
    { id: 'unknown_species', speciesId: 'obsolete_species', destroyedAt: 1000, loot: [{ id: 'silver', qty: 9 }] },
    { id: '', speciesId: 'raider', destroyedAt: 1000, loot: [{ id: 'silver', qty: 7 }] }] };
  const before = clone({ saves, ecology }), result = legacy.stageMigration({ saves: freeze(saves), ecology: freeze(ecology),
    world: {}, now: NOW, ecologySpeciesIds: new Set(['raider']) });
  assert.deepEqual(clone({ saves, ecology }), before);
  const total = 20000 + 9 + 7 + 22 + 13 + 23 + 8 + 120;
  assert.equal(quarantined(result.saves), total);
  assert.equal(held(result.saves), 0); assert.deepEqual(result.credits, []);
  assert.deepEqual(result.flows, { issued: 0, burned: 0, transferred: total });
  const rawHolds = Object.values(result.saves.legacyCurrencyMigration.sourceQuarantine);
  assert(rawHolds.some(row => row.rawOrigin.epoch === 0 && row.heldMarks === 20000
    && row.rawSource.loot[18].qty === 20000 && row.rawSource.annotation === 'rawlate'));
  assert(rawHolds.some(row => row.reason === 'unsupported_lair_species' && row.rawSource.speciesId === 'obsolete_species'));
  assert(rawHolds.some(row => row.rawSource.annotation === 'rawbody'));
  assert(rawHolds.some(row => row.rawSource.annotation === 'rawdrop'));
  assert(rawHolds.some(row => row.rawSource.boss?.reward?.claimed?.malformed === true));
  legacy.normalizeState(clone(result.saves.legacyCurrencyMigration));
  const config = ecologyModule.normalizeEcologyConfig({ species: [{ id: 'raider', members: [{ type: 'raider', min: 1, max: 1 }],
    habitat: { pvp: 1 } }] });
  const normalizedEco = ecologyModule.normalizeEcologyState(result.ecology, config);
  assert.equal([...normalizedEco.lairs.values()].reduce((n, row) => n + cashRows(row.loot), 0), 0);
  assert.equal(normalizedEco.lairs.has('unknown_species'), false);
  assert.equal(lootBags.restoreLootBag(result.saves.lootBags.room[0], { now: NOW }), null);
  assert.equal(Object.keys(caches.normalizeState(result.saves.explorationCaches).entries).length, 1);
  assert.equal(quarantined(result.saves), total, 'Destructive source normalization reduced reserved money');
  const stable = legacy.stageMigration({ saves: result.saves, ecology: result.ecology, world: {}, now: NOW + 1,
    ecologySpeciesIds: ['raider'] });
  assert.equal(stable.changed, false);
  for (const metadataChange of [false, true]) {
    const repeated = { ...result.saves, lootBags: { room: [{ ...before.saves.lootBags.room[0],
      annotation: metadataChange ? 'different metadata' : 'rawbody' }] } };
    assert.throws(() => legacy.stageMigration({ saves: repeated, ecology: result.ecology, world: {}, now: NOW + 1,
      ecologySpeciesIds: ['raider'] }), /Ambiguous legacy currency raw source reappeared/);
  }
  const broken = clone(result.saves.legacyCurrencyMigration);
  delete broken.sourceQuarantine[Object.keys(broken.sourceQuarantine)[0]];
  assert.throws(() => legacy.normalizeState(broken), /no exact owning reserve/);
  const mismatched = clone(result.saves.legacyCurrencyMigration), alteredId = Object.keys(mismatched.sourceQuarantine)[0];
  mismatched.sourceQuarantine[alteredId].heldMarks++;
  mismatched.quarantineReceipts[alteredId].originalMarks++;
  assert.throws(() => legacy.normalizeState(mismatched), /does not match its physical evidence/);
}

// Actual journal v2 saves+ecology faults, accepted prepared intent, recovery and
// restart: reserve/release and each source subtraction are one committed image.
{
  const tempParent = fs.realpathSync(os.tmpdir()), directory = fs.mkdtempSync(path.join(tempParent, 'roa-legacy-currency-'));
  const files = Object.fromEntries(['saves', 'ecology', 'users', 'journal'].map(id => [id, path.join(directory, `${id}.json`)]));
  let fault = '', once = false;
  const writer = (file, value) => {
    const kind = Object.keys(files).find(id => files[id] === file);
    if (!once && fault === `before-${kind}`) { once = true; throw new Error(`Injected ${fault}`); }
    fs.writeFileSync(`${file}.tmp`, JSON.stringify(value)); fs.renameSync(`${file}.tmp`, file);
  };
  const createStore = () => createKromkaStateStore({ fs, writeJsonAtomic: writer, journalFile: files.journal,
    savesFile: files.saves, usersFile: files.users, dangerEcologyFile: files.ecology, durableIntent: true });
  try {
    const raw = fixture(), store = createStore();
    raw.ecology.lairs[0].destroyedAt = 0;
    store.commit({ saves: raw.saves, dangerEcology: raw.ecology }, 'legacy-fixture-opening');
    const stage = legacy.stageMigration({ ...raw, now: NOW }), diskBefore = fs.readFileSync(files.saves, 'utf8');
    fault = 'before-journal'; once = false;
    assert.throws(() => store.commit({ saves: stage.saves, dangerEcology: stage.ecology }), /before-journal/);
    assert.equal(fs.readFileSync(files.saves, 'utf8'), diskBefore);
    assert.equal(physical(JSON.parse(diskBefore), raw.ecology), physical(raw.saves, raw.ecology));
    fault = 'before-saves'; once = false;
    assert.equal(store.commit({ saves: stage.saves, dangerEcology: stage.ecology }), true);
    assert(store.needsRecovery());
    const intent = JSON.parse(fs.readFileSync(files.journal, 'utf8'));
    assert.deepEqual(intent.components, ['dangerEcology', 'saves']);
    assert.equal(physical(intent.saves, intent.dangerEcology), 0);
    assert.equal(held(intent.saves) + quarantined(intent.saves), physical(raw.saves, raw.ecology));
    assert.equal(quarantined(intent.saves), 20000, 'Prepared joint intent lost epoch-zero raw reserve');
    fault = ''; const restarted = createStore(); assert(restarted.recover());
    const saves = JSON.parse(fs.readFileSync(files.saves, 'utf8')), ecology = JSON.parse(fs.readFileSync(files.ecology, 'utf8'));
    assert.equal(legacy.stageMigration({ saves, world: raw.world, ecology, now: NOW + 1 }).changed, false);
    const credit = legacy.pendingCredits(saves.legacyCurrencyMigration)[0];
    const trial = clone(saves); trial.accounts[credit.userId].marks += credit.marks;
    const release = legacy.stageRelease(trial, { id: credit.id, now: NOW + 1 });
    fault = 'before-saves'; once = false;
    assert.equal(restarted.commit({ saves: release.saves }), true);
    fault = ''; const afterRelease = createStore(); assert(afterRelease.recover());
    const paid = JSON.parse(fs.readFileSync(files.saves, 'utf8'));
    assert.equal(paid.accounts[credit.userId].marks, saves.accounts[credit.userId].marks + credit.marks);
    assert.equal(legacy.stageRelease(paid, { id: credit.id, now: NOW + 2 }).changed, false);
    assert.equal(held(paid) + quarantined(paid) + balances(paid), held(saves) + quarantined(saves) + balances(saves));
    assert.equal(quarantined(paid), 20000);
  } finally {
    const resolved = fs.realpathSync(directory);
    assert.equal(path.dirname(resolved), tempParent); assert(path.basename(resolved).startsWith('roa-legacy-currency-'));
    fs.rmSync(resolved, { recursive: true, force: true });
  }
}

// A large startup migration and release scan saved ownership once per batch,
// rather than once for every currency source/recipient. Duplicate IDs pay once.
{
  const count = 2000, characters = {}, bags = [];
  let ownerReads = 0;
  for (let index = 0; index < count; index++) {
    const cid = `char_${index}`, row = { [cid]: { state: {} } };
    Object.defineProperty(characters, `user_${index}`, { enumerable: true, get() { ownerReads++; return row; } });
    bags.push(bag(`bag_${index}`, 'drop', cid, 1));
  }
  const saves = { characters, lootBags: { room: bags } };
  const staged = legacy.stageMigration({ saves, world: {}, now: NOW });
  assert.equal(staged.credits.length, count); assert.equal(ownerReads, count);
  ownerReads = 0;
  const ids = staged.credits.map(row => row.id);
  const released = legacy.stageReleaseMany(staged.saves, { ids: [...ids, ids[0]], now: NOW });
  assert.equal(released.credits.length, count); assert.equal(released.flows.transferred, count);
  assert.equal(ownerReads, count, 'Ownership was rescanned once per recipient');
  assert.equal(held(released.saves), 0);
  assert.equal(legacy.stageReleaseMany(released.saves, { ids, now: NOW + 1 }).changed, false);
  assert.equal(held(staged.saves), count, 'Batch release mutated its previous holds');
}

console.log('Legacy loot currency OK: exact COW source custody, personal/event/player-drop ownership, indefinite unknown reserves, raw ecology before clamps, two gross transfers without issue/burn/premium, no recipient guessing, stable epoch replay/conflicts, strict conversion proofs and real joint saves+ecology journal failure/restart/release conservation.');
