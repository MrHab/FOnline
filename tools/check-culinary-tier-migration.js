'use strict';
const assert = require('node:assert/strict');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { migrateSaves, migrateReferences } = require('../src/server/culinary-tier-migration');
const { config, culinaryConfig, itemCatalog } = readTieredCatalogs('data');
const now = Date.now();
const raw = {
  characters: { owner: { chef: { state: {
    inventory: { trophy_rat: 30, trophy_ratT2: 60, trophy_ratT5: 80, scrap: 5 },
    storage: { meal_listener: 3, meal_listenerT2: 4 },
    factionStorages: { uprava: { trophy_dustlingT5: 5 } },
    quickbarSlots: ['meal_ratT5', 'knife'],
    foodBuff: { itemId: 'meal_ratT5', consumedAt: now, expiresAt: now + 600000 }
  } } } },
  market: { orders: {
    oldSale: { id: 'oldSale', itemId: 'meal_ratT5', ownerCharacterId: 'chef', side: 'sell', qty: 7 },
    oldBid: { id: 'oldBid', itemId: 'trophy_ratT2', ownerCharacterId: 'buyer', side: 'buy', qty: 4, escrow: 80 },
    valid: { id: 'valid', itemId: 'meal_gariT5', ownerCharacterId: 'chef', side: 'sell', qty: 1 }
  }, shelves: {}, referenceTrades: { meal_ratT5: [{ price: 999 }], meal_gariT5: [{ price: 100 }] } },
  blackMarket: { stock: { meal_rat: [{ qty: 3, c: 100, t: now }], meal_ratT5: [{ qty: 9, c: 100, t: now }] },
    orders: { meal_ratT5: { requested: 30 }, meal_gariT5: { requested: 2 } },
    supplyReserve: { meal_rat: 10, meal_ratT5: 20 }, reference: { meal_ratT5: { value: 999 } },
    itemFlows: { byItem: { trophy_rat: { opening: 4, world: 6 }, trophy_ratT2: { opening: 5, world: 7 } },
      rates: { trophy_rat: { supply: 1, demand: 2, sampledAt: now }, trophy_ratT5: { supply: 3, demand: 4, sampledAt: now - 10 } } },
    receipts: { permanentIdentity: { awards: [{ supplies: [{ id: 'meal_ratT5', qty: 1 }] }] } }
  },
  lootBags: { existingBag: { inventory: [{ id: 'trophy_ratT5', qty: 8 }, { id: 'trophy_rat', qty: 2 }], expiresAt: now + 500000 } }
};
const original = JSON.stringify(raw);
const migrated = migrateSaves(culinaryConfig, raw, itemCatalog, now);
assert.equal(JSON.stringify(raw), original, 'Migration mutated the input before durable commit');
assert.equal(migrated.changed, true);
const state = migrated.value.characters.owner.chef.state;
assert.equal(state.inventory.trophy_rat, 100);
const shelf = migrated.value.market.shelves.chef.items;
assert.equal(shelf.filter(row => row.itemId === 'trophy_rat').reduce((n, row) => n + row.qty, 0), 70);
assert.equal(shelf.find(row => row.itemId === 'meal_rat').qty, 7, 'Cancelled sale lost its escrowed goods');
assert.equal(migrated.value.market.shelves.buyer.silver, 80, 'Cancelled bid lost escrow');
assert.equal(state.storage.meal_listenerT2, 7);
assert.equal(state.factionStorages.uprava.trophy_dustlingT3, 5);
assert.deepEqual(state.quickbarSlots, ['meal_rat', 'knife']);
assert.equal(state.foodBuff, null, 'Retired high-tier food retained its bonus');
assert.equal(state.inventory.scrap, 5);
assert.deepEqual(Object.keys(migrated.value.market.orders), ['valid']);
assert.deepEqual(Object.keys(migrated.value.market.referenceTrades), ['meal_gariT5']);
const book = migrated.value.blackMarket;
assert.equal(book.stock.meal_rat.reduce((n, lot) => n + lot.qty, 0), 12);
assert.equal(book.supplyReserve.meal_rat, 30, 'Real backing was lost or minted');
assert.deepEqual(Object.keys(book.orders), ['meal_gariT5']);
assert.deepEqual(book.reference, {});
assert.deepEqual(book.itemFlows.byItem.trophy_rat, { opening: 9, world: 13 });
assert.deepEqual(book.itemFlows.rates.trophy_rat, { supply: 4, demand: 6, sampledAt: now });
assert.deepEqual(Object.keys(book.receipts), ['permanentIdentity']);
assert.equal(migrated.value.lootBags.existingBag.inventory.reduce((n, row) => n + row.qty, 0), 10);
assert.equal(migrated.value.lootBags.existingBag.expiresAt, raw.lootBags.existingBag.expiresAt);
assert.deepEqual(migrateSaves(culinaryConfig, migrated.value, itemCatalog, now), { value: migrated.value, changed: false }, 'Restart repeated migration');
const ecology = migrateReferences(culinaryConfig, { groups: { saved: { inventory: [{ id: 'trophy_rykhlyak', qty: 2 }], tier: 3 } } });
assert.equal(ecology.value.groups.saved.inventory[0].id, 'trophy_rykhlyakT3');
assert.equal(ecology.value.groups.saved.tier, 3);
assert.throws(() => migrateReferences(culinaryConfig, { trophy_rat: Number.MAX_SAFE_INTEGER, trophy_ratT5: 1 }), /overflow/);
assert.deepEqual(config.enemies.species.rat.tiers, [1]);
const mirrored = migrateSaves(culinaryConfig, { characters: { owner: { chef: { state: {
  inventory: {}, storage: { meal_rat: 80, meal_ratT2: 40 },
  factionStorages: { uprava: { meal_rat: 80, meal_ratT2: 40 } }
} } } } }, itemCatalog, now);
assert.equal(mirrored.value.characters.owner.chef.state.storage.meal_rat, 100);
assert.equal(mirrored.value.characters.owner.chef.state.factionStorages.uprava.meal_rat, 100);
assert.equal(mirrored.value.market.shelves.chef.items.reduce((n, row) => n + row.qty, 0), 20,
  'The active storage mirror duplicated overflow custody');
console.log('Culinary tier migration OK: exact custody, stack overflow shelf, cancelled escrow, stock/backing/flow conservation, no reissue on restart.');
