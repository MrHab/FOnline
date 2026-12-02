'use strict';

// Authored roles only: no stock simulation, new services or daily schedules.
const TAG = 'stvor-population';
const guards = [
  ['north', 'Северный постовой', 8, 69, 0],
  ['south', 'Южный постовой', 5, -69, Math.PI],
  ['west', 'Западный постовой', -69, 7, -Math.PI / 2],
  ['east', 'Восточный постовой', 69, -4, Math.PI / 2],
  ['office', 'Охранник управления', 32, 22, Math.PI],
  ['technical', 'Охранник технического двора', -59, 13, Math.PI / 2]
];
const residents = [
  ['workshop', 'Рабочий мастерской', -31, -40, -Math.PI / 2, 'work', 'male'],
  ['technical', 'Слесарь технического двора', -61, -6, Math.PI, 'work', 'male'],
  ['courtyard_a', 'Житель Створа', 39, -31, Math.PI / 2, 'social', 'male'],
  ['courtyard_b', 'Жительница Створа', 41.5, -31, -Math.PI / 2, 'social', 'female']
];
const decorations = [
  ['registry_desk', 'Стол регистратора Управы', 'SM_Prop_Desk_02', 20, 55, 0],
  ['auction_desk', 'Стол аукциониста', 'SM_Prop_Study_Desk_01', 28, 53, 0],
  ['office_desk', 'Рабочий стол комиссара', 'SM_Prop_Desk_02', 37, 25, Math.PI / 2],
  ['medical_cabinet', 'Ящик медицинских принадлежностей', 'SM_Prop_Crate_01', -22, 29, 0],
  ['workshop_parts', 'Детали для ремонта', 'SM_Prop_Crate_01', -32, -40, 0],
  ['technical_tools', 'Ящик слесарного инструмента', 'SM_Prop_Crate_01', -61, -7, 0]
];
const services = ['marina_velskaya', 'faction_registrar', 'auctioneer', 'medic', 'repairman'];

function build(source, options = {}) {
  if (source.id !== 'sluiceCity') throw new Error('Stvor population only');
  const city = structuredClone(source);
  const civic = city.civicArchitecture ? require('../../data/kromka/stvor-civic-layout.json') : null;
  const infrastructure = options.infrastructure ?? (city.infrastructureArchitecture
    ? require('../../data/kromka/stvor-infrastructure-layout.json') : null);
  const guardIds = new Set(guards.map(row => 'stvor_guard_' + row[0]));
  const infrastructureGuards = new Map();
  if (infrastructure?.locationId && infrastructure.locationId !== source.id)
    throw new Error('Wrong infrastructure city for Stvor population');
  for (const placement of infrastructure?.guards || []) {
    if (!guardIds.has(placement.id) || infrastructureGuards.has(placement.id)
      || ![placement.x, placement.z, placement.yaw].every(Number.isFinite))
      throw new Error('Invalid infrastructure guard placement: ' + placement.id);
    infrastructureGuards.set(placement.id, placement);
  }
  const civicNpc = new Map((civic?.npcs || []).map(row => [row.id, row]));
  const civicProps = new Map((civic?.props || []).map(row => [row.id, row]));
  const previous = new Map(city.objects.filter(o => o.tags?.includes(TAG)).map(o => [o.id, o]));
  const retainBaked = row => {
    const old = previous.get(row.id);
    if (old && old.position.x === row.position.x && old.position.z === row.position.z && old.nativePrefab === row.nativePrefab) {
      row.position.y = old.position.y;
      for (const key of ['collision', 'collisionParts', 'footprint', 'surfaceSourcePosition']) if (old[key]) row[key] = structuredClone(old[key]);
      if (civic) for (const key of ['civicBuilding', 'tags', 'rotation', 'role', 'vision']) if (old[key]) row[key] = structuredClone(old[key]);
      if (civic && old.entity) row.entity = structuredClone(old.entity);
      // Keep native export key order as well as values. Otherwise identical
      // colliders/footprints move within every JSON row on each producer run.
      const ordered = {};
      for (const key of Object.keys(old)) if (Object.hasOwn(row, key)) ordered[key] = row[key];
      for (const key of Object.keys(row)) if (!Object.hasOwn(ordered, key)) ordered[key] = row[key];
      return ordered;
    }
    return row;
  };
  city.objects = city.objects.filter(o => o.id !== 'city_artifact_outfitter' && !o.tags?.includes(TAG));
  for (const id of services) {
    const row = city.objects.find(o => o.id === id);
    if (!row || row.entity?.kind !== 'npc') throw new Error('Missing protected NPC: ' + id);
    row.entity.stationary = true;
    row.entity.scenePlaced = true;
  }
  const marina = city.objects.find(o => o.id === 'marina_velskaya');
  marina.entity.appearance.sex = 'female';
  const actor = (id, name, x, z, yaw, role, activity, sex = 'male') => ({
    id, model: 'wastelandSettler', name,
    position: { x, y: 0, z }, rotation: { x: 0, y: yaw, z: 0 }, scale: { x: 1, y: 1, z: 1 },
    collision: 'solid', tags: ['npc', 'living', 'friendly', TAG, role],
    entity: {
      kind: 'npc', npcId: id, role, faction: 'uprava', hostileToPlayer: false,
      stationary: true, canDialogue: false, tradeEnabled: false, caps: 0, loot: [],
      routineId: activity === 'guard' ? '' : 'stvor_' + activity,
      appearance: { schema: 'realm.character-appearance.v1', sex, hairId: 'short_crop', hairColorId: 'hair_05', skinToneId: 'skin_03' },
      equipment: { weapon: role === 'guard' ? 'rifle' : 'fists', armor: 'leather', helmet: '', boots: 'boots', backpack: '' },
      ...(role === 'guard' ? { guardPost: { id: id + '_post', x, z } } : {})
    },
    unityAuthored: true, worldRevision: city.worldRevision
  });
  for (const [key, name, x, z, yaw] of guards) {
    const id = 'stvor_guard_' + key;
    const infrastructurePlacement = infrastructureGuards.get(id);
    const placement = infrastructurePlacement || civicNpc.get(id);
    const row = retainBaked(actor(id, name, placement?.x ?? x, placement?.z ?? z,
      placement ? placement.yaw * Math.PI / 180 : yaw, 'guard', 'guard'));
    if (infrastructurePlacement) {
      // The scene baker supplies the actual new floor height. Subsequent
      // population rebuilds retain that measured Y and collider data.
      if (Number.isFinite(infrastructurePlacement.y)) row.position.y = infrastructurePlacement.y;
      const desiredYaw = infrastructurePlacement.yaw * Math.PI / 180;
      const delta = Math.atan2(Math.sin(row.rotation.y - desiredYaw), Math.cos(row.rotation.y - desiredYaw));
      // Native scene export rounds radians to .001. Retain that measured TRS
      // when it expresses the same heading; a real changed heading still wins.
      if (!Number.isFinite(delta) || Math.abs(delta) > .000501) row.rotation.y = desiredYaw;
      // Fresh placements carry guardPost from actor(). A baked entity can omit
      // it because its stationary world position is authoritative; preserve
      // that native entity exactly instead of adding a field on every rebuild.
      if (row.entity.guardPost) row.entity.guardPost = {
        ...row.entity.guardPost, id: id + '_post', x: row.position.x, z: row.position.z
      };
    }
    city.objects.push(row);
  }
  for (const [key, name, x, z, yaw, activity, sex] of residents)
    city.objects.push(retainBaked(actor('stvor_resident_' + key, name, x, z, yaw, 'worker', activity, sex)));
  for (const [key, name, originalPrefab, originalX, originalZ, originalYaw] of decorations) {
    const placement = civicProps.get('stvor_' + key);
    const prefab = placement?.prefab ?? originalPrefab, x = placement?.x ?? originalX, z = placement?.z ?? originalZ,
      yaw = placement ? placement.yaw * Math.PI / 180 : originalYaw;
    city.objects.push(retainBaked({
    id: 'stvor_' + key, name, model: 'cargoStack', nativePrefab: prefab,
    position: { x, y: 0, z }, rotation: { x: 0, y: yaw, z: 0 }, scale: { x: 1, y: 1, z: 1 },
    role: 'scenery', collision: 'solid', vision: { blocks: false },
    tags: ['city-kit', 'municipal-detail', TAG], unityAuthored: true, worldRevision: city.worldRevision
    }));
  }
  city.npcPopulation = { mode: 'authored', plan: 'stvor-existing-mechanics-v1', protectedIds: services, authoredCount: 15, retainFastTravel: true };
  city.objects.sort((a, b) => a.id === b.id ? 0 : a.id < b.id ? -1 : 1);
  return city;
}

function routines(source) {
  const result = structuredClone(source);
  for (const type of ['work', 'social']) result.routines['stvor_' + type] = {
    id: 'stvor_' + type, label: type === 'work' ? 'Рабочее место Створа' : 'Разговор жителей Створа',
    packages: [{ id: 'stvor_' + type, type, priority: 100, serviceAvailable: false, interruptPolicy: 'interruptible', resumePolicy: 'reevaluate' }]
  };
  return result;
}
module.exports = { build, routines, services, TAG };
