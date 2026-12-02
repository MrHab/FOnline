'use strict';

const assert = require('assert');
const fs = require('fs');
const path = require('path');
const {
  deathLootPolicy,
  persistedDeathState,
  persistedDownedState,
  restoreDeathState,
  restoreDownedState,
  resolveDeathLootTransaction,
  selectBagDropRows,
  splitTrashRows,
  trashScrapQty
} = require('../src/server/kromka-death-loot');
const { sanitizeArtifactLoadout } = require('../src/server/artifact-effects');
const { loadWorldEconomy } = require('../src/server/world-economy');

const root = path.resolve(__dirname, '..');
const read = relative => fs.readFileSync(path.join(root, relative), 'utf8');
const readJson = relative => JSON.parse(read(relative));

assert.deepStrictEqual(deathLootPolicy('peaceful'), { mode: 'peaceful', loss: 'none' });
assert.deepStrictEqual(deathLootPolicy('pve'), { mode: 'pve', loss: 'none' });
assert.deepStrictEqual(deathLootPolicy('pvpEvent'), { mode: 'pvpEvent', loss: 'none' });
// Жёлтая зона ничего не роняет: износ надетого считает сервер.
assert.deepStrictEqual(deathLootPolicy('pvp'), { mode: 'pvp', loss: 'none' });
assert.deepStrictEqual(deathLootPolicy('pvpBlack'), { mode: 'pvpBlack', loss: 'all', loadedMagazines: true, trash: true });
assert.deepStrictEqual(deathLootPolicy('pvpFullDrop'), {
  mode: 'pvpFullDrop', loss: 'inventory', loadedMagazines: true, keepEquipment: true, keepInstalledArtifacts: true
});
assert.deepStrictEqual(deathLootPolicy('unknown'), { mode: 'peaceful', loss: 'none' });

// Частичная потеря: экипировка и установленные артефакты защищены по
// экземплярам, всё содержимое рюкзака (в том числе такой же артефакт в
// инвентаре, запасные контейнеры и детекторы) выпадает; валюта защищена по id.
const catalog = readJson('data/artifacts.json');
const target = {
  characterId: 'char-a',
  equipment: { artifactBelt: 'artifactBelt2', detector: 'artifactDetectorMk1' },
  inventory: [
    { id: 'artifactSpring', qty: 2 },
    { id: 'artifactVein', qty: 1 },
    { id: 'artifactBelt2', qty: 1 },
    { id: 'artifactDetectorMk1', qty: 1 },
    { id: 'medkit', qty: 3 },
    { id: 'silver', qty: 40 },
    { id: 'quest_relay_key', qty: 1 }
  ],
  artifactRecords: [
    { id: 'rec-spring-installed', itemId: 'artifactSpring', typeId: 'spring', hot: false, stabilized: true },
    { id: 'rec-spring-spare', itemId: 'artifactSpring', typeId: 'spring', hot: false, stabilized: true },
    { id: 'rec-vein-spare', itemId: 'artifactVein', typeId: 'vein', hot: false, stabilized: true }
  ],
  artifactSlots: ['rec-spring-installed']
};
sanitizeArtifactLoadout(target, catalog);
const installedCounts = new Map();
for (const recordId of target.artifactSlots) {
  const record = target.artifactRecords.find(row => row.id === recordId);
  installedCounts.set(record.itemId, (installedCounts.get(record.itemId) || 0) + 1);
}
const bag = selectBagDropRows(target.inventory, {
  installedCounts,
  isProtected: id => id === 'silver' || /(?:^|_)(?:quest|story|key)(?:_|$)/i.test(id)
});
assert.deepStrictEqual(bag.drops.map(row => [row.id, row.qty]), [
  ['artifactSpring', 1], ['artifactVein', 1], ['artifactBelt2', 1], ['artifactDetectorMk1', 1], ['medkit', 3]
], 'the spare artifact of the installed kind, spare container, detector and consumables drop');
assert.deepStrictEqual(bag.kept.map(row => [row.id, row.qty]), [
  ['artifactSpring', 1], ['silver', 40], ['quest_relay_key', 1]
], 'only the installed artifact instance, currency and story items stay');
assert.deepStrictEqual(selectBagDropRows([{ id: 'ammo9', qty: 0 }, { id: '', qty: 3 }]).drops, []);

// Надетый рюкзак — это экипировка: сам он остаётся на персонаже, а всё, что
// в нём лежит, выпадает. Быстрые слоты защиты не дают: они только ссылаются
// на предметы инвентаря.
{
  const carrier = {
    characterId: 'char-bag',
    equipment: { backpack: 'backpack', armor: 'leatherArmor' },
    inventory: [
      { id: 'medkit', qty: 2 },
      { id: 'ammo9', qty: 30 },
      { id: 'backpack', qty: 1 },
      { id: 'silver', qty: 15 }
    ],
    quickbar: ['medkit', 'ammo9'],
    artifactRecords: [],
    artifactSlots: []
  };
  const carried = selectBagDropRows(carrier.inventory, {
    installedCounts: new Map(),
    isProtected: id => id === 'silver'
  });
  assert.deepStrictEqual(carried.drops.map(row => row.id), ['medkit', 'ammo9', 'backpack'],
    'the contents of the bag and a spare bag drop, quick slots protect nothing');
  assert.deepStrictEqual(carried.kept.map(row => row.id), ['silver'], 'only currency stays in the bag');
  for (const id of carrier.quickbar) {
    assert(carried.drops.some(row => row.id === id), `quick slot ${id} does not protect the item`);
  }
  assert.equal(carrier.equipment.backpack, 'backpack', 'the worn bag itself stays on the character');
  assert.equal(carrier.equipment.armor, 'leatherArmor', 'worn armour stays too');
}

// Чёрная зона: каждая единица бросается отдельно; уцелевшее падает,
// уничтоженное не создаёт нового сырья по действующему authored правилу.
{
  const rolls = [0.1, 0.9, 0.5, 0.2, 0.95];
  let cursor = 0;
  const random = () => rolls[cursor++ % rolls.length];
  const split = splitTrashRows([{ id: 'pistol', qty: 2 }, { id: 'ammo9', qty: 3 }, { id: 'ghost', qty: 0 }], 0.33, random);
  assert.deepStrictEqual(split.kept, [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 2 }]);
  assert.deepStrictEqual(split.trashed, [{ id: 'pistol', qty: 1 }, { id: 'ammo9', qty: 1 }]);
  assert.deepStrictEqual(splitTrashRows([{ id: 'medkit', qty: 4 }], 0).trashed, [], 'without a chance nothing is destroyed');
  assert.strictEqual(splitTrashRows([{ id: 'medkit', qty: 4 }], 1).kept.length, 0, 'a certain chance destroys everything');
  const prices = { pistol: 40, ammo9: 1 };
  const black = loadWorldEconomy(path.join(root, 'data/kromka/economy.json')).zones.blackDrop;
  assert.equal(black.trashItemId, 'ore'); assert.equal(black.trashValueShare, 0);
  assert.strictEqual(trashScrapQty(split.trashed, id => prices[id] || 0, 3, black.trashValueShare), 0,
    'destroyed PvP gear manufactured replacement materials');
  assert.strictEqual(trashScrapQty([{ id: 'ammo9', qty: 5 }], id => prices[id] || 0, 3, black.trashValueShare), 0);
}

let mutations = 0;
const victim = { id: 'socket-a', characterId: 'char-a', diedAt: 1700000000000 };
const first = resolveDeathLootTransaction(victim, 'pvpFullDrop', victim.diedAt, () => {
  mutations++;
  return [{ id: 'drop-1', itemId: 'pistol', itemRuntimeRecords: [{ loadedAmmo: 7 }] }];
});
const replay = resolveDeathLootTransaction(victim, 'pvpFullDrop', victim.diedAt, () => {
  mutations++;
  return [{ id: 'duplicate' }];
});
assert.strictEqual(mutations, 1, 'one death must mutate inventory exactly once');
assert.strictEqual(first.reused, false);
assert.strictEqual(replay.reused, true);
assert.deepStrictEqual(replay.result, first.result);

// Reconnect после смерти: идентификатор транзакции восстанавливается из
// сохранения, повтор того же события не создаёт предметы.
const persistedDeath = persistedDeathState(victim);
assert.deepStrictEqual(persistedDeath, {
  diedAt: 1700000000000,
  deathLootTransactionId: 'char-a:1700000000000:pvpFullDrop'
});
const reconnected = { id: 'socket-b', characterId: 'char-a', ...restoreDeathState(persistedDeath, persistedDeath) };
const afterReconnect = resolveDeathLootTransaction(reconnected, 'pvpFullDrop', reconnected.diedAt, () => {
  mutations++;
  return [{ id: 'duplicate-after-reconnect' }];
});
assert.strictEqual(afterReconnect.reused, true, 'a restored transaction id must block a second drop');
assert.strictEqual(mutations, 1);
assert.deepStrictEqual(restoreDeathState({}, {}), { diedAt: 0, lastDeathLootTransaction: null });

victim.diedAt++;
const nextLife = resolveDeathLootTransaction(victim, 'pvpFullDrop', victim.diedAt, () => {
  mutations++;
  return [];
});
assert.strictEqual(nextLife.reused, false);
assert.strictEqual(mutations, 2, 'a later death must create a new transaction');

const persistedDowned = persistedDownedState({ downed: true, downedUntil: 1700000020000 });
assert.deepStrictEqual(persistedDowned, { downed: true, downedUntil: 1700000020000 });
assert.deepStrictEqual(restoreDownedState(persistedDowned), {
  dead: true, downed: true, downedUntil: 1700000020000
}, 'reconnect must not turn a downed participant into a live 1-HP player');
assert.deepStrictEqual(restoreDownedState({ downed: false, downedUntil: 999 }), {
  dead: false, downed: false, downedUntil: 0
});

// Server integration is exercised by check-death-loot-runtime.js,
// check-zone-ladder-runtime.js and the network loot-bag scenarios.

console.log('Kromka death/loot contract: OK (6 zone modes, black-zone destruction without material creation, partial-loss drop by instance, atomic and reconnect-safe death loot, persisted ground drops, zone rules before entry).');
