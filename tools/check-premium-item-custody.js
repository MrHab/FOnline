'use strict';
const assert = require('node:assert/strict');
const opening = require('../src/server/item-custody-opening');
const clone = value => structuredClone(value);
const gun = { id: 'ui_pistol_premium_1', baseId: 'pistol', loaded: 3, condition: 37 };
const drawn = { loot: [{ id: 'water', qty: 2 }, { id: 'pistol', qty: 1 }],
  itemRuntimeRecords: { pistol: [gun] }, itemConditions: { pistol: [37] } };
const group = { eventId: 'completion', awards: { participant: { paidAt: 0, bonusLoot: drawn } } };
const options = { now: 10000, isItem: id => ['water', 'pistol', 'ammo9'].includes(id),
  ammoTypeOf: id => id === 'pistol' ? 'ammo9' : '', runtimeAmmo: record => ({ id: 'ammo9', qty: record.loaded }) };
const saves = { activityRewardGroups: { completion: group, duplicateAlias: clone(group) } };
const before = clone(saves), pending = opening.capture(undefined, { ...options, saves });
assert.deepEqual(saves, before);
assert.deepEqual(pending.byCustody.pendingGroupRewards, { ammo9: '3', pistol: '1', water: '2' });
assert.equal(pending.excluded.identicalOwnerMirror, 1);
assert.deepEqual(pending.unresolved, []);
const paid = clone(saves); paid.activityRewardGroups.completion.awards.participant.paidAt = 9999;
paid.activityRewardGroups.duplicateAlias.awards.participant.paidAt = 9999;
paid.markets = { books: { settlement: { shelves: { participant: { items: [
  { itemId: 'water', qty: 2 }, { itemId: 'pistol', qty: 1, records: [gun], condition: 37 } ] } } } } };
const delivered = opening.capture(undefined, { ...options, saves: paid });
assert.equal(delivered.byCustody.pendingGroupRewards, undefined);
assert.deepEqual(delivered.byItem, pending.byItem);
assert.equal(delivered.excluded.paidGroupBonusProof, 2);
const duplicate = clone(saves);
duplicate.activityRewardGroups.other = { eventId: 'other', awards: { stranger: { paidAt: 0, bonusLoot: clone(drawn) } } };
assert(opening.capture(undefined, { ...options, saves: duplicate }).unresolved.some(row => row.reason === 'instanceHasMultipleOwners'));
const malformed = clone(saves);
malformed.activityRewardGroups.completion.awards.participant.bonusLoot.loot = [];
assert(opening.capture(undefined, { ...options, saves: malformed }).unresolved.some(row => row.reason === 'unownedPendingGroupRuntimeRecords'));
assert.equal(opening.capture(pending, new Proxy({}, { get() { throw new Error('Retained cutover rescanned'); } })), pending);
console.log('Premium custody OK: unpaid physical quantities and loaded magazines once; paid receipt mirrors excluded; alias dedup, duplicate unique owners and malformed evidence diagnosed; retained cutover unchanged.');
