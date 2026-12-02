'use strict';
const assert = require('assert');
const fs = require('fs');
const path = require('path');
const vm = require('vm');
const { createWeaponModifications } = require('../src/server/weapon-modifications');
const root = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const catalog = read('data/generated/kromka/weapon-modifications.json');
const items = require('../src/server/kromka-tiers').readTieredCatalogs(path.join(root, 'data')).itemCatalog.items;
const api = createWeaponModifications(catalog, items);
const audit = read('tools/data/polygon-weapon-parts.json');
assert.deepStrictEqual(read('unity-client/Assets/Resources/RealmOfAshes/weapon-modifications.json'), catalog);
assert.equal(api.modifications.size, catalog.modifications.length, 'duplicate modification IDs');
assert.equal(api.profiles.size, catalog.weapons.length, 'duplicate weapon profiles');
const materialIds = new Set(items.map(row => row.id));
let pairs = 0;
for (const profile of catalog.weapons) {
  const gun = audit.guns.find(row => row.path === profile.prefab);
  assert(gun, profile.id + ': native gun missing');
  for (const [slot, options] of Object.entries(profile.slots)) {
    assert(options.length, profile.id + ': empty slot');
    for (const id of options) {
      const mod = api.modifications.get(id);
      assert(mod && mod.slot === slot && api.compatible(id, profile.id), profile.id + '/' + id);
      assert(fs.existsSync(path.join(root, 'unity-client', mod.visual.prefab)), mod.visual.prefab);
      assert(mod.visual.size.every(value => Number.isFinite(value) && value > 0), id + ': empty part');
      const place = profile.placements[id];
      assert(place.position.length === 3 && place.rotation.length === 3);
      assert([...place.position, ...place.rotation].every(Number.isFinite));
      assert(place.position.every(value => Math.abs(value) < 2), profile.id + '/' + id + ': remote mount');
      for (const hidden of place.hide) {
        const node = gun.nodes.find(row => row.path === hidden);
        assert(node, profile.id + ': missing removable part');
        assert.notEqual(node.mesh, mod.visual.mesh, profile.id + '/' + id + ': visually identical upgrade');
      }
      if (place.parentPath) assert(gun.nodes.some(row => row.path === place.parentPath));
      for (const [material, qty] of Object.entries(mod.cost)) {
        assert(materialIds.has(material));
        assert(Number.isInteger(qty) && qty > 0);
      }
      pairs++;
    }
  }
}
assert(api.compatible('mag_extended', 'assaultRifle'));
assert(!api.compatible('mag_extended', 'rifle'), 'fixed rifle feed must not offer a detachable magazine');
assert(!api.compatible('mag_drum_pistol', 'polygonFlareGun01'), 'shared combat rig must not imply shared mounts');
const tierVariant = items.find(row => row.variantOf === 'assaultRifle');
assert(tierVariant && api.compatible('barrel_suppressor', tierVariant.id), 'tier variants must retain model mounts');
assert.deepStrictEqual(api.sanitize({ barrel: 'scope_reflex', scope: 'scope_reflex', stock: 'stock_tactical' }, 'assaultRifle'), { scope: 'scope_reflex' });
assert.deepStrictEqual(api.migrate({ forend: 'forend_bipod' }, 'assaultRifle'), { mods: { forend: 'forend_grip' }, refund: {} });
assert.deepStrictEqual(api.migrate({ barrel: 'barrel_nozzle' }, 'flamethrower'), { mods: {}, refund: { ore: 3, weaponParts: 2 } });
const original = { barrel: 'barrel_nozzle' };
api.migrate(original, 'flamethrower');
assert.deepStrictEqual(original, { barrel: 'barrel_nozzle' }, 'migration mutated another copy');
assert.deepStrictEqual(api.migrate({ scope: 'scope_reflex' }, 'assaultRifle').refund, {}, 'migration must be idempotent');
const source = fs.readFileSync(path.join(root, 'server.js'), 'utf8');
const start = source.indexOf('function serverApplyWeaponModificationEffects(');
const end = source.indexOf('\n}', start) + 2;
const context = vm.createContext({
  SERVER_WEAPONS: { fists: {} },
  SERVER_WEAPON_MODIFICATION_CATALOG: Object.fromEntries(api.modifications),
  sanitizeServerWeaponModifications: (mods, weapon) => api.sanitize(mods, weapon.id)
});
vm.runInContext(source.slice(start, end), context);
const base = { id: 'assaultRifle', ammoType: 'ammo556', dmg: [13, 19], range: 18, magSize: 30, fireRate: 0.42, reloadApCost: 4 };
const raw = { barrel: 'barrel_suppressor', scope: 'scope_marksman', magazine: 'mag_extended', forend: 'forend_grip' };
const result = context.serverApplyWeaponModificationEffects(base, raw);
assert.equal(result.magSize, 41);
assert.equal(result.reloadApCost, 5);
assert.equal(result.modAccuracyBonus, 0.15);
assert.equal(result.modNoiseMul, 0.42);
assert.equal(base.magSize, 30, 'modification mutated the shared weapon definition');
assert.equal(context.serverApplyWeaponModificationEffects(base, {}).magSize, 30, 'another copy inherited a modification');
console.log(`Physical weapon modification contract OK: ${catalog.modifications.length} parts, ${catalog.weapons.length} models, ${pairs} compatible pairs, exact compatibility and legacy migration.`);
