'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const colliders = require('../src/server/model-colliders');
const catalog = colliders.loadModelColliderCatalog(path.join(__dirname, '../public/assets/models/wasteland/model-colliders.json'));
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
const start = source.indexOf('function serverNpcAttackRange('), end = source.indexOf('\n}', start);
const radius = actor => colliders.modelColliderRadius(catalog, actor.file, actor.scale);
const c = vm.createContext({ Math, Number, PLAYER_COLLISION_RADIUS: .4,
  clamp: (n, min, max) => Math.max(min, Math.min(max, n)), enemyBodyRadius: radius,
  serverNpcWeaponDef: actor => actor.weapon || { id: 'fists', range: 1.35 } });
vm.runInContext(source.slice(start, end + 2), c);
const files = { lantern: 'npc_lantern_cow.glb', rat: 'npc_rat.glb' };
for (const row of require('../data/mutants.json').types) {
  if (row.id === 'burned') continue;
  for (const multiplier of [1, 1.6]) {
    const actor = { file: files[row.id] || `npc_kromka_${row.id}.glb`, scale: row.stats.scale * multiplier };
    assert(radius(actor) > 0, row.id + ' must use the real collider');
    const contact = radius(actor) + .42;
    const range = c.serverNpcAttackRange(actor, { scale: 1 });
    assert(range >= contact + .35, row.id + ' attack must reach past physical collision');
    assert(range <= Math.max(1.25, contact + .85), row.id + ' cannot acquire unlimited reach');
    const foe = { file: 'npc_kromka_fold.glb', scale: 1.8, modelKey: 'kromkaFold' };
    assert(c.serverNpcAttackRange(actor, foe) >= radius(actor) + radius(foe) + .35,
      'NPC combat uses both actual body sizes');
  }
}
assert.equal(c.serverNpcAttackRange({ weapon: { ammoType: 'ammo', range: 20 } }, {}), 17.2,
  'ranged weapon distances stay unchanged');
console.log('PASS melee reach: actual colliders for eight creature species, normal/large bodies, players and NPCs, bounded reach and unchanged ranged weapons');
