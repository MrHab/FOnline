'use strict';
const assert = require('node:assert/strict');
const core = require('./reward-world-model');
const tiers = require('../src/server/kromka-tiers');
const analysis = require('../src/server/reward-economy-analysis');
const raw = require('../data/kromka/economy.json');
const enemy = core.runtime.enemy('gari');
const hitRate = raw.rewardMarket.balanceProfile.hitRate;
for (const targetTier of [1, 5]) for (const weaponTier of [1, 5]) {
  const id = weaponTier === 1 ? 'pistol' : `pistolT${weaponTier}`;
  const weapon = core.runtime.weapon(id), route = core.runtime.route('gari', targetTier, 'pve', id);
  const resistance = Math.max(-.9, Math.min(.95, Number(enemy.resistances?.[weapon.damageType] || 0)));
  const damage = Math.max(1, (weapon.dmg[0] + weapon.dmg[1]) / 2 * (1 - resistance));
  const hp = enemy.hp * tiers.enemyTierScale(core.catalogs.config, 'gari', targetTier).hp;
  const expected = Math.ceil(Math.ceil(hp / damage) / hitRate);
  assert.equal(route.shotsPerKill, expected, `Owned T${weaponTier} stats changed to target T${targetTier}`);
  assert.equal(route.weaponTier, weaponTier);
  const historical = analysis.huntingRoute(core.economy.blackMarket, core.catalogs.config, core.items,
    enemy, weapon, { ...raw.rewardMarket.balanceProfile, tier: targetTier, mode: 'pve', kills: 1 });
  assert.equal(historical.weaponTier, targetTier, 'Optional owned-weapon API changed historical stress default');
  if (weaponTier === targetTier) assert.equal(historical.shotsPerKill, route.shotsPerKill);
}
assert(core.runtime.route('gari', 1, 'pve', 'pistolT5').shotsPerKill <= core.runtime.route('gari', 1, 'pve', 'pistol').shotsPerKill);
assert(core.runtime.route('gari', 5, 'pve', 'pistol').shotsPerKill >= core.runtime.route('gari', 5, 'pve', 'pistolT5').shotsPerKill);
console.log('Hunt route OK: actual owned weapon stats across both target tiers; historical stress defaults preserved. Accuracy and incoming combat remain explicit scenario assumptions.');
