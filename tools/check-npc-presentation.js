#!/usr/bin/env node
'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { syncAppearance } = require('./sync-named-npc-appearance');
const catalog = require('../data/kromka/npcs.json');
const root = path.resolve(__dirname, '..');
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const start = source.indexOf("const CHARACTER_APPEARANCE_SCHEMA =");
const end = source.indexOf('\nfunction sanitizeTaggedSkills', start);
const lookStart = source.indexOf('function kromkaPlacementLook(');
const lookEnd = source.indexOf('\n}', lookStart) + 2;
const context = vm.createContext({ locationDefinitionObjectEntity: r => r.entity || {} });
vm.runInContext(source.slice(start, end) + '\n' + source.slice(lookStart, lookEnd), context);
const look = context.kromkaPlacementLook;
assert.equal(look(null, { sex: 'female' }).appearance.sex, 'female', 'canonical identity must survive a missing scene placement');
assert.equal(look(null).appearance, null, 'unknown identity must not invent an authored appearance');
const empty = { weapon: 'fists', armor: '', helmet: '', boots: '', backpack: '' };
const authored = { entity: { appearance: { sex: 'female', hairId: 'braids', hairColorId: 'hair_06' }, equipment: empty }, rotation: { y: 1.25 } };
const result = look(authored, { sex: 'male' });
assert.equal(result.appearance.sex, 'female');
assert.equal(result.appearance.hairId, 'braids');
assert.equal(result.facing, 1.25);
assert.equal(result.authoredEquipment, empty, 'an intentionally empty slot must remain empty');

const example = { id: 'test', objects: [{ id: 'irena_versta_belova', position: { x: 1, y: 2, z: 3 }, entity: { kind: 'npc', appearance: { sex: 'male', hairId: 'braids' }, equipment: empty, quests: ['retain'] } }] };
const normalized = syncAppearance(example);
assert.deepEqual(normalized.changed, ['irena_versta_belova']);
assert.equal(normalized.definition.objects[0].entity.appearance.sex, 'female');
const restored = structuredClone(normalized.definition);restored.objects[0].entity.appearance.sex = 'male';
assert.deepEqual(restored, example, 'canonical sex synchronization must preserve every other authored field');
assert.deepEqual(syncAppearance(normalized.definition).changed, [], 'appearance sync must be idempotent');
let checked = 0;
for (const file of fs.readdirSync(path.join(root, 'data/locations')).filter(f => f.endsWith('.json'))) {
  const city = JSON.parse(fs.readFileSync(path.join(root, 'data/locations', file), 'utf8'));
  for (const row of city.objects || []) {
    const identity = catalog.npcs.find(n => n.id === row.id);
    if (!identity || row.entity?.kind !== 'npc') continue;
    assert.equal(row.entity.appearance?.sex, identity.appearance.sex, `${city.id}/${row.id}: authored identity sex differs`);
    checked++;
  }
}
assert(checked >= catalog.npcs.length - 1, 'named authored identities missing from presentation audit');
console.log(`NPC presentation PASS: ${checked} authored identities; canonical fallback, explicit appearance, empty equipment and idempotent metadata migration`);
