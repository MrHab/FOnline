'use strict';
const assert = require('node:assert/strict');
const grounds = require('../src/server/zone-grounds');
const config = grounds.normalizeGrounds(require('../data/kromka/grounds.json'));
let comparisons = 0;
for (const ground of [null, ...Object.values(config.grounds)]) {
  for (const total of [0, 1, 2, 7, 11, 20, 64, '11', NaN]) {
    for (const hotspot of ['', ...grounds.NODE_FAMILIES]) {
      const expected = grounds.nodeTargets(config, ground, total, hotspot);
      const cached = grounds.nodeTargets(config, ground, total, hotspot, true);
      assert.deepEqual(cached, expected);
      assert(Object.isFrozen(cached));
      assert.strictEqual(grounds.nodeTargets(config, ground, total, hotspot, true), cached);
      expected.ore = -123;
      assert(cached.ore >= 0, 'A mutable caller changed shared quotas');
      assert.notStrictEqual(grounds.nodeTargets(config, ground, total, hotspot), cached);
      comparisons++;
    }
  }
}
// Mutable inputs must remain live, including a frozen outer object with a
// mutable family array. A new immutable catalog must not reuse old quotas.
const mutable = { hotspotFactor: 2 }, ground = { families: ['ore', 'wood', 'oil'] };
const checkLive = (cfg, g) => assert.deepEqual(grounds.nodeTargets(cfg, g, 11, 'ore', true),
  grounds.nodeTargets(cfg, g, 11, 'ore'));
checkLive(mutable, ground);
mutable.hotspotFactor = 3; checkLive(mutable, ground);
ground.families.reverse(); checkLive(config, ground);
const shallow = Object.freeze({ families: ['ore', 'fiber', 'oil'] });
checkLive(config, shallow); shallow.families.reverse(); checkLive(config, shallow);
const other = Object.freeze({ ...config, hotspotFactor: config.hotspotFactor + 1 });
const frozenGround = Object.values(config.grounds).find(g => g.families[0] === 'ore');
assert.notDeepEqual(grounds.nodeTargets(config, frozenGround, 11, 'ore', true),
  grounds.nodeTargets(other, frozenGround, 11, 'ore', true));
// Bounded count eviction changes identity only; numeric results stay exact.
const oldest = grounds.nodeTargets(config, null, 3, '', true);
for (let i = 100; i < 125; i++) grounds.nodeTargets(config, null, i, '', true);
assert.deepEqual(grounds.nodeTargets(config, null, 3, '', true), oldest);
assert.notStrictEqual(grounds.nodeTargets(config, null, 3, '', true), oldest);
assert.deepEqual(grounds.nodeTargets(undefined, null, 11, '', true), { ore: 3, wood: 3, fiber: 3, oil: 2 });
console.log(`Node target cache PASS: ${comparisons} exact quota comparisons, immutable sharing, mutable catalog/family changes, catalog isolation, bounded eviction and fresh mutable defaults.`);
