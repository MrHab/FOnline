'use strict';

const fs = require('fs');
const path = require('path');
const root = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const rules = read('data/kromka/weapon-modification-rules.json');
const audit = read('tools/data/polygon-weapon-parts.json');
const roster = read('data/kromka/apocalypse-weapons.json').weapons;
const round = v => Number(v.toFixed(6));
const vector = a => a.map(round);
const min = n => n.center.map((v, i) => v - n.size[i] / 2);
const max = n => n.center.map((v, i) => v + n.size[i] / 2);
const sub = (a, b) => vector(a.map((v, i) => v - b[i]));
const mods = rules.modifications.map(def => {
  const part = audit.parts.find(p => p.name === `SM_Wep_Mod_${def.asset}`);
  if (!part) throw new Error(`Missing pack part: ${def.asset}`);
  const node = def.nodeSuffix ? part.nodes.find(n => n.path.toLowerCase().endsWith(def.nodeSuffix.toLowerCase())) : part.nodes.find(n => n.path === '');
  if (!node) throw new Error(`Missing part node: ${def.asset}/${def.nodeSuffix}`);
  const { asset, nodeSuffix, ...data } = def;
  return { ...data, visual: { prefab: part.path, nodePath: node.path,
    mesh: node.mesh, center: sub(node.center, node.position), size: vector(node.size) } };
});
const byMod = Object.fromEntries(mods.map(m => [m.id, m]));
const profiles = [];
for (const weapon of [...roster, { itemId: 'sawedOffShotgun', prefab: 'sawedOffShotgun', combatId: 'sawedOffShotgun' }]) {
  const gun = audit.guns.find(g => g.name === path.basename(weapon.prefab));
  if (!gun) continue;
  if (!weapon.prefab.includes('/Guns/') && !/CrossBow|FlameThrower|FlareGun|sawedOffShotgun/.test(weapon.prefab)) continue;
  const body = gun.nodes.find(n => n.path === '');
  const surface = (z, top, fallback) => {
    const sample = (gun.centerline || []).reduce((nearest, row) =>
      !nearest || Math.abs(row[0] - z) < Math.abs(nearest[0] - z) ? row : nearest, null);
    return sample && Math.abs(sample[0] - z) < 0.04 ? sample[top ? 2 : 1] : fallback;
  };
  const removable = suffix => gun.nodes.find(n => n.path && suffix.test(n.path.split('/').pop()));
  const scope = removable(/_(Scope|Sights?|IronSight)_\d+$/i);
  const magazine = removable(/_Magazine(_\d+)?$/i);
  const cylinder = removable(/_Cylinder_Spin_\d+$/i);
  const silencer = removable(/_Silencer_\d+$/i);
  const stock = removable(/_Stock_\d+$/i);
  const profile = { id: weapon.itemId, prefab: gun.path, slots: {}, placements: {} };
  const add = (slot, ids, mount, hide = [], parent = '') => {
    for (const id of ids) {
      const mod = byMod[id];
      if (!mod || mod.slot !== slot) throw new Error(`Bad option ${slot}/${id}`);
      if (hide.some(p => gun.nodes.find(n => n.path === p)?.mesh === mod.visual.mesh)) continue;
      const center = mod.visual.center;
      const size = mod.visual.size;
      let anchor = [...center];
      if (slot === 'scope') anchor[1] -= size[1] / 2;
      if (slot === 'forend') anchor[1] += size[1] / 2;
      if (slot === 'barrel' && id !== 'barrel_accelerator') anchor[2] -= size[2] / 2;
      if (slot === 'stock') anchor = [0, 0, 0];
      if (slot === 'magazine' && id !== 'mag_overcharged') {
        if (Math.abs(mount[0]) > 0.06) anchor[0] += (mount[0] < 0 ? 1 : -1) * size[0] / 2;
        else if (id !== 'mag_cylinder') anchor[1] += size[1] / 2;
      }
      (profile.slots[slot] ||= []).push(id);
      profile.placements[id] = { position: sub(mount, anchor), rotation: [0, 0, 0],
        hide, parentPath: parent };
    }
  };
  const energy = /Hybrid/.test(gun.name);
  const heavy = /Minigun|RocketLauncher|FlameThrower/.test(gun.name);
  const short = /Pistol|Revolver_01|FlareGun/.test(gun.name);
  const opticMount = scope ? [scope.center[0], min(scope)[1] + 0.002, scope.center[2]]
    : [body.center[0], surface(Math.min(0.22, body.center[2]), true, max(body)[1]) - 0.001,
      Math.min(0.22, body.center[2])];
  if (!/FlareGun/.test(gun.name)) add('scope', heavy ? ['scope_thermal', 'scope_field_screen']
    : short ? ['scope_reflex', 'scope_compact']
    : ['scope_reflex', 'scope_compact', 'scope_marksman', 'scope_longrange'],
  opticMount, scope ? [scope.path] : [], scope?.path || '');

  if (rules.muzzleHeights[gun.name] !== undefined && !/Revolver|Pneumatic/.test(gun.name)) {
    const muzzle = rules.muzzlePositions?.[gun.name] || [0, rules.muzzleHeights[gun.name], silencer ? min(silencer)[2] + 0.006 : max(body)[2] - 0.012];
    if (energy) add('barrel', ['barrel_accelerator'],
      [max(body)[0] + 0.027, muzzle[1], muzzle[2] - 0.1]);
    else add('barrel', /Shotgun/.test(gun.name) ? ['barrel_choke']
      : ['barrel_suppressor', 'barrel_precision', 'barrel_tactical'], muzzle,
    silencer ? [silencer.path] : []);
  }

  if (cylinder) add('magazine', ['mag_cylinder'], cylinder.center, [cylinder.path], cylinder.path);
  else if (magazine) {
    const side = Math.abs(magazine.center[0]) > 0.06;
    const mount = [...magazine.center];
    if (side) mount[0] += (mount[0] < 0 ? 1 : -1) * magazine.size[0] / 2;
    else mount[1] = max(magazine)[1] - 0.005;
    add('magazine', /Pistol_01/.test(gun.name) ? ['mag_quick', 'mag_drum_pistol']
      : /MachineGun|Minigun/.test(gun.name) ? ['mag_belt_box']
      : ['mag_extended', 'mag_quick'], mount, [magazine.path], magazine.path);
    if (energy) add('magazine', ['mag_overcharged'],
      [min(body)[0] - 0.04, body.center[1], 0.22]);
  }

  if (!short && !/Minigun|SpearGun|Nailgun|SubMGun(_Clean)?_03/.test(gun.name)) {
    const front = Math.min(max(body)[2] - 0.08, Math.max(0.25, body.center[2] + body.size[2] * 0.1));
    add('forend', ['forend_grip', 'forend_wire_wrap', 'forend_heatshield'],
      [0, surface(front, false, min(body)[1]) + 0.003, front]);
  }
  if (stock) add('stock', ['stock_wire', 'stock_tactical', 'stock_fold'],
    [stock.center[0], stock.position[1], max(stock)[2] - 0.02], [stock.path], stock.path);
  profiles.push(profile);
}
const catalog = { schema: 'kromka.weaponModifications.v2', slots: rules.slots,
  modifications: mods, weapons: profiles, legacyCosts: rules.legacyCosts || {}, legacy: rules.legacy };
const output = JSON.stringify(catalog, null, 2) + '\n';
// Keep the public item metadata consistent with the exact native model.
// Preserve the authored one-item-per-line layout and all unrelated fields.
const itemFile = path.join(root, 'data/kromka/items.json');
const originalItems = fs.readFileSync(itemFile, 'utf8');
const profileIndex = new Map(profiles.map(p => [p.id, p]));
const itemOutput = originalItems.replace(/^    \{ "id": "([^"]+)"[^\r\n]*$/gm, (line, id) => {
  const profile = profileIndex.get(id);
  if (!profile) return line;
  const slots = rules.slots.map(s => s.id).filter(s => profile.slots[s]?.length);
  return line.replace(/"modificationSlots": \[[^\]]*\]/, '"modificationSlots": ' +
    (slots.length ? '["' + slots.join('", "') + '"]' : '[]'));
});
if (process.argv.includes('--check')) {
  if (originalItems !== itemOutput) throw new Error('Rebuild required: item modificationSlots');
} else fs.writeFileSync(itemFile, itemOutput);
for (const file of ['data/generated/kromka/weapon-modifications.json',
  'unity-client/Assets/Resources/RealmOfAshes/weapon-modifications.json']) {
  if (process.argv.includes('--check')) {
    if (fs.readFileSync(path.join(root, file), 'utf8') !== output) throw new Error(`Rebuild required: ${file}`);
  } else {
    fs.mkdirSync(path.dirname(path.join(root, file)), { recursive: true });
    fs.writeFileSync(path.join(root, file), output);
  }
}
console.log(`Polygon physical modifications: ${mods.length} parts, ${profiles.length} weapon profiles, `
  + `${profiles.reduce((n, p) => n + Object.keys(p.placements).length, 0)} compatible pairs.`);
