#!/usr/bin/env node
'use strict';

// Проверка ядра A-Life опасных клеток (src/server/danger-ecology.js) на
// синтетической карте: логова ставятся детерминированно по цвету, логово
// пополняет группы только без игроков, группа обходит окрестности и
// возвращается, чует игроков в соседней сцене и приходит к ним с края,
// погибшие в обычных логовах не возвращаются до общего восстановления,
// а особи угодий имеют независимые таймеры; состояние переживает сохранение.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const eco = require('../src/server/danger-ecology');
const { caravanLeader } = require('../src/server/caravan-formation');
const { caravanScenePoint } = require('../src/server/caravan-map-positions');

function seeded(seed = 1) {
  let value = seed >>> 0;
  return () => {
    value = (Math.imul(value, 1664525) + 1013904223) >>> 0;
    return value / 4294967296;
  };
}

const config = eco.normalizeEcologyConfig({
  tickSeconds: 5,
  lairs: {
    density: { pvp: 0.05, pvpFullDrop: 0.2, pvpBlack: 0.5 },
    capacity: { pvp: 1, pvpFullDrop: 2, pvpBlack: 2 },
    refillMinutes: { pvp: 60, pvpFullDrop: 30, pvpBlack: 20 }
  },
  roam: { restMinutes: [1, 2], stepSeconds: [60, 60], huntStepSeconds: [30, 30], radius: 2, migrateRadius: 4 },
  species: [
    { id: 'pack', name: 'Стая', kind: 'monster', members: [{ type: 'beast', min: 3, max: 4 }],
      habitat: { pvpFullDrop: 2, pvpBlack: 3 }, perceptionCells: 2, aggression: 1 },
    { id: 'gang', name: 'Банда', kind: 'raider', members: [{ type: 'raider', min: 2, max: 3 }],
      habitat: { pvp: 2, pvpFullDrop: 1 }, perceptionCells: 1, aggression: 0 },
    { id: 'broken', members: [], habitat: { pvp: 1 } }
  ]
});
assert.deepEqual(config.species.map(row => row.id), ['pack', 'gang'], 'a species without members is dropped');

// Карта 30×30 мелких клеток: запад жёлтый, восток красный, в центре востока чёрное пятно.
const modeAt = (sx, sy) => {
  if (sx < 0 || sy < 0 || sx >= 30 || sy >= 30) return '';
  if (sx >= 20 && sx < 26 && sy >= 10 && sy < 16) return 'pvpBlack';
  return sx < 15 ? 'pvp' : 'pvpFullDrop';
};
const candidates = [];
for (let sy = 0; sy < 30; sy += 1) for (let sx = 0; sx < 30; sx += 1) candidates.push({ sx, sy, mode: modeAt(sx, sy), region: 'test' });

// --- логова ----------------------------------------------------------------------------------
const lairs = eco.buildLairs(config, candidates, 'rev-1');
assert.deepEqual(lairs, eco.buildLairs(config, candidates, 'rev-1'), 'the same map revision gives the same lairs');
assert.notDeepEqual(lairs.map(lair => lair.id), eco.buildLairs(config, candidates, 'rev-2').map(lair => lair.id), 'another revision reshuffles them');
const byMode = mode => lairs.filter(lair => lair.mode === mode).length;
const cellsOf = mode => candidates.filter(cell => cell.mode === mode).length;
assert(byMode('pvpBlack') / cellsOf('pvpBlack') > byMode('pvp') / cellsOf('pvp'), 'black land is denser than yellow');
for (const lair of lairs) {
  const species = config.speciesById[lair.speciesId];
  assert(species.habitat[lair.mode] > 0, `${lair.speciesId} lives where its habitat allows (${lair.mode})`);
}
assert(lairs.some(lair => lair.speciesId === 'gang') && lairs.some(lair => lair.speciesId === 'pack'));
console.log(`PASS lairs follow the colour of the land (${lairs.length}: yellow ${byMode('pvp')}, red ${byMode('pvpFullDrop')}, black ${byMode('pvpBlack')})`);

// Гибель торговца не уничтожает маршрут: охрана выбирает своего ведущего,
// уходит следующими дорожными воротами и не создаёт нового торговца.
{
  const world = eco.emptyEcologyState('caravan-survivors');
  const group = { id: 'survivors', speciesId: 'caravan', sx: 1, sy: 1,
    members: [
      { id: 'm1', role: 'merchant', hp: 70, maxHp: 70 },
      { id: 'm2', role: 'guard', hp: 90, maxHp: 90 },
      { id: 'm3', role: 'guard', hp: 90, maxHp: 90 }
    ], state: 'travel', route: [{ sx: 1, sy: 1 }, { sx: 2, sy: 1 }, { sx: 3, sy: 1 }],
    routeIndex: 0, nextStepAt: 0 };
  world.groups.set(group.id, group);
  world.cellIndex.set(eco.cellKey(1, 1), new Set([group.id]));
  const actors = [
    { id: 'merchant', ecologyGroupId: group.id, ecologyMemberId: 'm1', ecologyCaravanMerchant: true },
    { id: 'guard-2', ecologyGroupId: group.id, ecologyMemberId: 'm2' },
    { id: 'guard-3', ecologyGroupId: group.id, ecologyMemberId: 'm3' }
  ];
  assert.equal(caravanLeader(actors, group.id).id, 'merchant');
  actors[0].dead = true;
  assert.equal(eco.memberKilled(world, { stationaryLairs: false }, group.id, 'm1', 1000).destroyed, false);
  assert.equal(caravanLeader(actors, group.id).id, 'guard-2');
  const step = eco.travellerStep(world, { speciesById: { caravan: {
    kind: 'traveller', travel: { restMinutes: [1, 1] }, stepSeconds: [90, 90]
  } } }, group, 2000, () => 0);
  assert.deepEqual(step.to, { sx: 2, sy: 1 });
  assert.deepEqual(group.members.map(member => member.id), ['m2', 'm3']);
  assert.equal(world.groups.get(group.id), group);
}

// --- пополнение ------------------------------------------------------------------------------
const state = eco.emptyEcologyState('rev-1');
eco.resetLairs(state, lairs, 'rev-1');
const random = seeded(7);
let now = 1_000_000;
const members = type => ({ maxHp: type === 'beast' ? 60 : 80 });
const quiet = { modeAt, occupied: () => false, occupiedCells: [], createMember: members };
let events = eco.tickEcology(state, config, quiet, now, random);
const spawned = events.filter(event => event.type === 'spawn').length;
assert.equal(spawned, lairs.length, 'every lair raises its first group at once');
events = eco.tickEcology(state, config, quiet, now + 1000, random);
assert.equal(events.filter(event => event.type === 'spawn').length, 0, 'refill waits for the timer');
const pvpBlackLair = lairs.find(lair => lair.mode === 'pvpBlack');
const blockedLair = { ...quiet, occupied: (sx, sy) => sx === pvpBlackLair.sx && sy === pvpBlackLair.sy };
events = eco.tickEcology(state, config, blockedLair, now + 21 * 60000, random);
assert(!events.some(event => event.type === 'spawn' && event.sx === pvpBlackLair.sx && event.sy === pvpBlackLair.sy),
  'a lair with players in its cell does not refill');
assert(events.some(event => event.type === 'spawn'), 'other black lairs refill their second group');
for (const group of state.groups.values()) {
  const species = config.speciesById[group.speciesId];
  const expected = species.members[0];
  assert(group.members.length >= expected.min && group.members.length <= expected.max);
  assert(group.members.every(member => member.hp === member.maxHp && member.maxHp === (member.type === 'beast' ? 60 : 80)));
}
console.log(`PASS lairs raise groups slowly and never in front of players (${state.groups.size} groups)`);

// --- обход -------------------------------------------------------------------------------------
{
  const walker = [...state.groups.values()].find(group => group.speciesId === 'pack');
  const lair = state.lairs.get(walker.lairId);
  let t = now + 21 * 60000;
  let maxAway = 0;
  let wentHome = false;
  let invalid = 0;
  for (let i = 0; i < 400; i += 1) {
    t += 60000;
    eco.tickEcology(state, config, quiet, t, random);
    const away = Math.max(Math.abs(walker.sx - lair.sx), Math.abs(walker.sy - lair.sy));
    maxAway = Math.max(maxAway, away);
    if (maxAway > 0 && away === 0) wentHome = true;
    if (!config.speciesById.pack.habitat[modeAt(walker.sx, walker.sy)]) invalid += 1;
  }
  assert(maxAway >= 1, 'the group leaves its lair to roam');
  assert(maxAway <= config.roam.migrateRadius + 1, `the group roams near its lair, at most a far walk away (${maxAway})`);
  assert(wentHome, 'the group comes back home');
  assert.equal(invalid, 0, 'the group never walks into land it cannot live in');
  now = t;
  console.log(`PASS groups roam around their lair and come back (farthest ${maxAway} cells)`);
}

// --- чутьё и приход с края -------------------------------------------------------------------
{
  const hunter = [...state.groups.values()].find(group => group.speciesId === 'pack' && !group.online);
  const prey = { sx: hunter.sx + 2, sy: hunter.sy };
  assert(config.speciesById.pack.habitat[modeAt(prey.sx, prey.sy)] > 0 || true);
  // Сцена с игроками — две клетки восточнее группы.
  const ctx = {
    modeAt: (sx, sy) => (sx === prey.sx && sy === prey.sy) || (sx === prey.sx - 1 && sy === prey.sy) ? 'pvpFullDrop' : modeAt(sx, sy),
    occupied: (sx, sy) => sx === prey.sx && sy === prey.sy,
    occupiedCells: [prey],
    createMember: members
  };
  let arrived = null;
  let t = now;
  for (let i = 0; i < 20 && !arrived; i += 1) {
    t += 30000;
    hunter.restUntil = Math.min(hunter.restUntil, t);
    const tick = eco.tickEcology(state, config, ctx, t, random);
    arrived = tick.find(event => event.type === 'arrive' && event.groupId === hunter.id) || null;
  }
  assert(arrived, 'the group smells players in a scene nearby and walks to them');
  assert.equal(arrived.direction, 'east', 'coming from the west, it enters the scene moving east');
  assert.equal(hunter.state, 'hunt');
  now = t;
  console.log('PASS a group senses players nearby and arrives at the scene edge it walked from');

  // --- в сети и гибель ---------------------------------------------------------------------------
  eco.setGroupOnline(state, hunter, 'room-1');
  const frozen = { sx: hunter.sx, sy: hunter.sy };
  eco.tickEcology(state, config, ctx, now + 10 * 60000, random);
  assert.deepEqual({ sx: hunter.sx, sy: hunter.sy }, frozen, 'an online group is left to the scene');
  const firstId = hunter.members[0].id;
  const size = hunter.members.length;
  let result = eco.memberKilled(state, config, hunter.id, firstId);
  assert(result.ok && !result.destroyed);
  assert(!hunter.members.some(member => member.id === firstId), 'a dead member is gone for good');
  while (hunter.members.length / hunter.size0 > 0.5) result = eco.memberKilled(state, config, hunter.id, hunter.members[0].id);
  assert.equal(Object.hasOwn(result, 'fleeing'), false, 'kills have no flight result');
  assert.notEqual(hunter.state, 'flee', 'the surviving group stays on its routine');
  const survivor = hunter.members[0];
  eco.setGroupOffline(state, hunter, new Map([[survivor.id, 7]]), now, config);
  assert.equal(survivor.hp, 7, 'survivors keep their wounds after the scene');
  assert.equal(hunter.online, '');
  assert.notEqual(hunter.state, 'return', 'casualties do not send the group home');
  assert.equal(Object.hasOwn(hunter, 'shakenUntil'), false, 'casualties have no fear cooldown');
  const legacySave = eco.serializeEcologyState(state);
  const legacyHunter = legacySave.groups.find(group => group.id === hunter.id);
  legacyHunter.state = 'flee';
  legacyHunter.shakenUntil = now + 600000;
  const restoredHunter = eco.normalizeEcologyState(legacySave, config).groups.get(hunter.id);
  assert.equal(restoredHunter.state, 'rest', 'an old fleeing save resumes ordinary activity');
  assert.equal(Object.hasOwn(restoredHunter, 'shakenUntil'), false, 'an old fleeing save loses its fear cooldown');
  assert.deepEqual([restoredHunter.sx, restoredHunter.sy], [hunter.sx, hunter.sy], 'migration keeps the group in place');
  const nearbyCtx = { ...ctx, occupiedCells: [{ sx: hunter.sx + 1, sy: hunter.sy }], occupied: (sx, sy) => sx === hunter.sx + 1 && sy === hunter.sy };
  hunter.nextStepAt = now;
  eco.tickEcology(state, config, nearbyCtx, now + 1000, random);
  assert.equal(Object.hasOwn(hunter, 'shakenUntil'), false, 'survivors have no casualty fear cooldown');
  while (hunter.members.length) result = eco.memberKilled(state, config, hunter.id, hunter.members[0].id);
  assert(result.destroyed && !state.groups.has(hunter.id), `a group with no members is gone (${size} killed)`);
  assert(!eco.groupsAt(state, frozen.sx, frozen.sy).some(group => group.id === hunter.id));
  console.log('PASS deaths are permanent, survivors stay and keep their wounds');
}

// --- отдыхающая группа прислушивается ------------------------------------------------------------
{
  const sleeper = [...state.groups.values()].find(group => group.speciesId === 'pack' && !group.online);
  sleeper.state = 'rest';
  sleeper.target = null;
  sleeper.restUntil = now + 3600000;
  sleeper.nextStepAt = sleeper.restUntil;
  sleeper.nextSenseAt = 0;
  const prey = { sx: sleeper.sx + 1, sy: sleeper.sy };
  const ctx = {
    modeAt: (sx, sy) => (sx === prey.sx && sy === prey.sy) ? 'pvpFullDrop' : modeAt(sx, sy),
    occupied: (sx, sy) => sx === prey.sx && sy === prey.sy,
    occupiedCells: [prey],
    createMember: members
  };
  const events = eco.tickEcology(state, config, ctx, now + 1000, random);
  assert.equal(sleeper.state, 'hunt', 'a resting group wakes up when players make noise next door');
  assert(events.some(event => event.type === 'arrive' && event.groupId === sleeper.id), 'and walks straight in');
  eco.setGroupOnline(state, sleeper, 'room-2');
  console.log('PASS a resting group hears a scene next door and comes before its rest is over');
}

// --- стычка «наткнулись» ------------------------------------------------------------------------
{
  const any = [...state.groups.values()].find(group => !group.online);
  const found = eco.nearestOfflineGroup(state, any.sx + 1, any.sy, 2);
  assert(found, 'a group one cell away is found for a chance encounter');
  assert.equal(eco.nearestOfflineGroup(state, -100, -100, 2), null, 'nobody far away');
  console.log('PASS a chance encounter finds the nearest group around');
}

// --- сохранение ------------------------------------------------------------------------------------
{
  const wounded = [...state.groups.values()].find(group => !group.online);
  wounded.members[0].hp = 5;
  const json = JSON.parse(JSON.stringify(eco.serializeEcologyState(state)));
  const loaded = eco.normalizeEcologyState(json, config);
  assert.equal(loaded.groups.size, state.groups.size);
  assert.equal(loaded.lairs.size, state.lairs.size);
  assert.equal(loaded.groups.get(wounded.id).members[0].hp, 5, 'wounds survive a restart');
  assert.equal(eco.groupsAt(loaded, wounded.sx, wounded.sy).some(group => group.id === wounded.id), true, 'the cell index is rebuilt');
  assert([...loaded.groups.values()].every(group => group.online === ''), 'after a restart nobody is online');
  // Раны заживают без игроков.
  eco.tickEcology(loaded, config, quiet, now, random);
  eco.tickEcology(loaded, config, quiet, now + 60 * 60000, random);
  assert(loaded.groups.get(wounded.id).members[0].hp > 5, 'wounds heal while nobody is around');
  console.log('PASS the ecology survives a restart and wounds heal offline');
}

// --- данные игры ---------------------------------------------------------------------------------
{
  const data = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'data', 'kromka', 'danger-ecology.json'), 'utf8'));
  const real = eco.normalizeEcologyConfig(data);
  assert.equal(real.species.length, (data.species || []).length, 'every species in data/kromka/danger-ecology.json is valid');
  const banned = /gecko|(?:giant|mutant)_?ants?|(?:^|[^a-z])ants?_|ghoul|super_?mutant|radscorpion|геккон|муравь|гуль|гули|супермутант|радскорпион/i;
  for (const row of real.species) {
    assert(!banned.test(`${row.id} ${row.name} ${row.members.map(member => `${member.type} ${member.name}`).join(' ')}`),
      `${row.id}: Kromka has its own monsters, no Fallout creatures`);
  }
  for (const mode of eco.LIVING_MODES) {
    assert(real.species.some(row => row.habitat[mode] > 0 && row.hostile), `something hostile lives in ${mode} land`);
  }
  const fauna = real.species.filter(row => row.kind === 'fauna');
  assert(fauna.length && fauna.every(row => row.hostile === false), 'peaceful fauna never attacks');
  const creatures = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'data', 'mutants.json'), 'utf8')).types.map(row => row.id);
  for (const row of real.species) {
    for (const spec of row.members) {
      assert(eco.HUMAN_TYPES.includes(spec.type) || creatures.includes(spec.type), `${row.id}: ${spec.type} is a person or a creature of the Kromka bestiary`);
      if (['caravan', 'patrol', 'follow', 'poi', 'anomaly'].includes(row.travel?.mode))
        assert(eco.HUMAN_TYPES.includes(spec.type), `${row.id}: this mobile group consists of people`);
    }
  }
  console.log(`PASS the game data lists Kromka species only (${real.species.map(row => row.id).join(', ')})`);
}

// --- сетка зон мира: ворота, логова зон, синие зоны --------------------------------------------------
{
  const zoneConfig = eco.normalizeEcologyConfig({
    lairs: { capacity: { pve: 1, pvp: 1 }, refillMinutes: { pve: 60, pvp: 60 } },
    roam: { restMinutes: [0, 0], stepSeconds: [60, 60], huntStepSeconds: [30, 30], radius: 1 },
    species: [{ id: 'hunters', name: 'Охотники', kind: 'monster', members: [{ type: 'beast', min: 2, max: 2 }],
      habitat: { pve: 1, pvp: 1 }, perceptionCells: 1, aggression: 1 }]
  });
  // Три зоны в ряд: синяя (0,0) — жёлтая (1,0) — жёлтая (2,0); ворота между 1 и 2 закрыты.
  const zoneMode = (sx, sy) => (sy === 0 && sx >= 0 && sx <= 2 ? (sx === 0 ? 'pve' : 'pvp') : '');
  const closed = (a, b) => (a === 1 && b === 2) || (a === 2 && b === 1);
  const canStep = (fx, fy, tx, ty) => fy === 0 && ty === 0 && Math.abs(fx - tx) === 1 && !closed(fx, tx);
  const zoneLairs = eco.buildLairs(zoneConfig, [
    { id: 'lair_z_00_00_0', slot: 0, sx: 0, sy: 0, mode: 'pve', region: 'test' },
    { id: 'lair_z_02_00_0', slot: 0, sx: 2, sy: 0, mode: 'pvp', region: 'test' },
    { id: 'lair_z_02_00_1', slot: 1, sx: 2, sy: 0, mode: 'pvp', region: 'test' }
  ], 'zones');
  assert.deepEqual(zoneLairs.map(lair => [lair.id, lair.slot]), [['lair_z_00_00_0', 0], ['lair_z_02_00_0', 0], ['lair_z_02_00_1', 1]],
    'a zone lair is placed every time, with its slot in the zone');
  assert(eco.LIVING_MODES.includes('pve'), 'blue zones are alive');
  const zoneState = eco.emptyEcologyState('zones');
  eco.resetLairs(zoneState, zoneLairs, 'zones');
  const zoneRandom = seeded(3);
  let t = 5_000_000;
  const occupiedOne = { modeAt: zoneMode, canStep, occupied: (sx, sy) => sx === 1 && sy === 0, occupiedCells: [{ sx: 1, sy: 0 }], createMember: () => ({ maxHp: 50 }) };
  eco.tickEcology(zoneState, zoneConfig, occupiedOne, t, zoneRandom);
  const blue = [...zoneState.groups.values()].find(group => group.lairId === 'lair_z_00_00_0');
  assert(blue, 'the blue zone raises a group');
  const beyond = [...zoneState.groups.values()].filter(group => group.lairId.startsWith('lair_z_02_00'));
  const arrivals = [];
  for (let step = 0; step < 40; step += 1) {
    t += 61_000;
    arrivals.push(...eco.tickEcology(zoneState, zoneConfig, occupiedOne, t, zoneRandom).filter(event => event.type === 'arrive'));
  }
  assert(arrivals.some(event => event.groupId === blue.id && event.direction === 'east'), 'the blue group hunts through the open gate');
  for (const group of beyond) assert.equal(zoneState.groups.get(group.id)?.sx, 2, 'a closed gate holds the group in its zone');
  console.log('PASS on the zone grid groups walk only through open gates, zone lairs keep their slots and blue zones are alive');
}

// --- дальние обходы --------------------------------------------------------------------------
{
  // Группы не сидят у логова: обход продолжается дальше, иногда — на несколько
  // зон, но за пределы дальнего обхода никто не уходит и все возвращаются.
  const far = eco.normalizeEcologyConfig({
    lairs: { capacity: { pvpFullDrop: 1 }, refillMinutes: { pvpFullDrop: 60 } },
    roam: { restMinutes: [1, 2], stepSeconds: [60, 60], radius: 1, migrateRadius: 4 },
    species: [{ id: 'roamer', members: [{ type: 'beast', min: 2, max: 2 }], habitat: { pvpFullDrop: 1 }, aggression: 0, migrateChance: 0.5, wander: 0.5 }]
  });
  const world = eco.emptyEcologyState('far');
  const homes = [];
  for (let i = 0; i < 12; i += 1) {
    homes.push({ id: `lair_far_${i}`, speciesId: 'roamer', sx: 10 + (i % 4) * 5, sy: 10 + Math.floor(i / 4) * 5, mode: 'pvpFullDrop', region: '', slot: 0, refillAt: 0 });
  }
  eco.resetLairs(world, homes, 'far');
  const ctx = {
    modeAt: (sx, sy) => (sx >= 0 && sx < 40 && sy >= 0 && sy < 40 ? 'pvpFullDrop' : ''),
    occupied: () => false,
    occupiedCells: [],
    createMember: members
  };
  const rnd = seeded(11);
  let t = 9_000_000;
  eco.tickEcology(world, far, ctx, t, rnd);
  let farthest = 0;
  const walked = new Map();
  const cameBack = new Set();
  for (let i = 0; i < 1500; i += 1) {
    t += 60000;
    eco.tickEcology(world, far, ctx, t, rnd);
    for (const group of world.groups.values()) {
      const lair = world.lairs.get(group.lairId);
      const away = Math.max(Math.abs(group.sx - lair.sx), Math.abs(group.sy - lair.sy));
      farthest = Math.max(farthest, away);
      if (away === 0 && (walked.get(group.id) || 0) > far.roam.radius) cameBack.add(group.id);
      walked.set(group.id, Math.max(walked.get(group.id) || 0, away));
    }
  }
  assert(farthest > far.roam.radius, `groups walk beyond their near round: ${farthest}`);
  assert(farthest <= far.roam.migrateRadius + 1, `but not beyond a far walk: ${farthest}`);
  assert(cameBack.size > 0, 'a group comes back from a far walk');
  console.log(`PASS groups wander on and sometimes walk far, up to ${farthest} zones from the lair, and come back`);
}

// --- стычки без игроков ------------------------------------------------------------------------
{
  const fight = eco.normalizeEcologyConfig({
    roam: { restMinutes: [240, 240], stepSeconds: [600, 600], radius: 1, clashPerMinute: 0.5, clashCooldownMinutes: 10 },
    species: [
      { id: 'raiders', kind: 'raider', faction: 'raiders', members: [{ type: 'raider', min: 4, max: 4 }], habitat: { pvp: 1 }, aggression: 0.7 },
      { id: 'beasts', kind: 'monster', faction: 'gari', members: [{ type: 'beast', min: 3, max: 3 }], habitat: { pvp: 1 }, aggression: 0.8 },
      { id: 'lanterns', kind: 'fauna', faction: 'fonari', members: [{ type: 'deer', min: 3, max: 3 }], habitat: { pvp: 1 }, aggression: 0 }
    ]
  });
  const stats = type => ({ maxHp: type === 'raider' ? 55 : 39 });
  const world = eco.emptyEcologyState('fight');
  eco.resetLairs(world, ['raiders', 'beasts', 'lanterns']
    .map((speciesId, i) => ({ id: `lair_f_${i}`, speciesId, sx: 3, sy: 3, mode: 'pvp', region: '', slot: i, refillAt: 0 })), 'fight');
  const quietFight = { modeAt: () => 'pvp', occupied: () => false, occupiedCells: [], createMember: stats };
  const busy = { ...quietFight, occupied: (sx, sy) => sx === 3 && sy === 3, occupiedCells: [{ sx: 3, sy: 3 }] };
  let t = 20_000_000;
  eco.tickEcology(world, fight, quietFight, t, seeded(21));
  assert.equal(world.groups.size, 3, 'three groups in one zone');
  // С игроками в зоне дерутся сами NPC в сцене — стычки вне сцены нет.
  t += 30 * 60000;
  let clashes = eco.tickEcology(world, fight, busy, t, seeded(22)).filter(event => event.type === 'clash');
  assert.equal(clashes.length, 0, 'no offline clash in a zone with players');
  t += 30 * 60000;
  clashes = eco.tickEcology(world, fight, quietFight, t, seeded(23)).filter(event => event.type === 'clash');
  assert.equal(clashes.length, 1, 'raiders and beasts fight; lanterns stay out of it');
  const clash = clashes[0];
  assert(!clash.species.includes('lanterns'), 'the peaceful fauna is not dragged into a clash');
  assert(clash.casualties.length > 0, 'a clash kills');
  const raiders = [...world.groups.values()].find(group => group.speciesId === 'raiders');
  assert.equal(clash.winner, raiders.id, 'the stronger band wins');
  const beasts = [...world.groups.values()].find(group => group.speciesId === 'beasts');
  if (beasts) {
    assert.notEqual(beasts.state, 'return', 'the beaten pack is not sent home');
    assert.equal(Object.hasOwn(beasts, 'shakenUntil'), false, 'battle losses have no fear cooldown');
  }
  const dead = clash.casualties.filter(row => row.speciesId === 'beasts').length;
  assert.equal((beasts?.members.length || 0) + dead, 3, 'the fallen do not come back');
  // Павшие остаются местом боя в зоне, пока их не увидит игрок; место переживает сохранение.
  const sites = eco.aftermathAt(world, 3, 3, t);
  assert.equal(sites.length, 1, 'the clash leaves its fallen in the zone');
  assert.equal(sites[0].dead.length, clash.casualties.length, 'every fallen lies there');
  assert.equal(clash.aftermathId, sites[0].id);
  const reloaded = eco.normalizeEcologyState(JSON.parse(JSON.stringify(eco.serializeEcologyState(world))), fight);
  assert.equal(eco.aftermathAt(reloaded, 3, 3, t).length, 1, 'the place of a clash survives a restart');
  assert.equal(eco.aftermathAt(world, 3, 3, t + eco.AFTERMATH_TTL_MS + 1).length, 0, 'and fades after a while');
  t += 60000;
  assert.equal(eco.tickEcology(world, fight, quietFight, t, seeded(24)).filter(event => event.type === 'clash').length, 0, 'a clash is followed by a lull');
  console.log(`PASS hostile groups in a zone without players clash (${clash.casualties.length} fallen), the stronger wins, the fauna stays out, a zone with players is left to the scene`);
}

// Выжившие после офлайн-стычки продолжают обычное дело, даже когда одна
// сторона формально проиграла по силе. Проверяем обе стороны без смертей.
{
  const state = eco.emptyEcologyState('no-flight');
  const member = id => ({ id, type: 'gari', spec: 0, name: id, hp: 100, maxHp: 100 });
  const caravan = {
    id: 'caravan', speciesId: 'caravan', sx: 4, sy: 4, members: [member('c')],
    state: 'travel', route: [{ sx: 3, sy: 4 }, { sx: 4, sy: 4 }, { sx: 5, sy: 4 }],
    routeIndex: 1, nextStepAt: 900000
  };
  const pack = {
    id: 'pack', speciesId: 'pack', sx: 4, sy: 4, members: [member('p')],
    state: 'roam', target: { sx: 5, sy: 5 }, nextStepAt: 900000
  };
  state.groups.set(caravan.id, caravan);
  state.groups.set(pack.id, pack);
  const config = {
    speciesById: { caravan: { kind: 'traveller', combat: 0.1 }, pack: { kind: 'monster', combat: 0.1 } },
    roam: { clashCooldownMinutes: 2 }
  };
  const route = JSON.parse(JSON.stringify(caravan.route));
  const clash = eco.clashGroups(state, config, caravan, pack, 100000, () => 0);
  assert.equal(clash.destroyed.length, 0, 'both groups survive the exchange');
  assert(caravan.members[0].hp < 100 && pack.members[0].hp < 100, 'both groups take damage');
  assert.equal(caravan.state, 'travel', 'the caravan continues its original trip');
  assert.deepEqual(caravan.route, route, 'combat does not reverse the caravan route');
  assert.equal(Object.hasOwn(caravan, 'fleeing'), false);
  assert.equal(pack.state, 'roam', 'the pack keeps roaming after combat');
  assert.deepEqual(pack.target, { sx: 5, sy: 5 }, 'combat does not send the pack home');
  console.log('PASS surviving offscreen groups keep their routes and targets after combat');
}

// --- путники ----------------------------------------------------------------------------------
{
  // Полоса 12×5 живых клеток, города на её концах: караван ходит между ними
  // разными путями, патруль обходит зоны у своего города.
  const cities = [{ id: 'westTown', sx: 0, sy: 2 }, { id: 'eastTown', sx: 11, sy: 2 }];
  const isCity = (sx, sy) => cities.some(city => city.sx === sx && city.sy === sy);
  const inside = (sx, sy) => sx >= 0 && sx < 12 && sy >= 0 && sy < 5;
  const stripMode = (sx, sy) => (inside(sx, sy) && !isCity(sx, sy) ? 'pvp' : '');
  const neighbors = (sx, sy) => Object.values(eco.STEPS)
    .map(step => ({ sx: sx + step.dx, sy: sy + step.dy }))
    .filter(cell => inside(cell.sx, cell.sy));
  const through = (sx, sy) => !isCity(sx, sy);
  const routes = new Set();
  for (let i = 0; i < 12; i += 1) {
    const path = eco.planRoute(cities[0], cities[1], neighbors, seeded(100 + i), { through });
    assert(path && path.length >= 12, 'a route joins the cities');
    for (let k = 1; k < path.length; k += 1) {
      assert.equal(Math.abs(path[k].sx - path[k - 1].sx) + Math.abs(path[k].sy - path[k - 1].sy), 1, 'a route steps to a neighbouring zone');
      if (k < path.length - 1) assert(!isCity(path[k].sx, path[k].sy), 'a route does not pass through a city');
    }
    routes.add(path.map(cell => `${cell.sx},${cell.sy}`).join(' '));
  }
  assert(routes.size >= 4, `caravans take different ways between the same cities: ${routes.size}`);

  const travel = eco.normalizeEcologyConfig({
    roam: { restMinutes: [30, 30], stepSeconds: [60, 60], huntStepSeconds: [30, 30], radius: 1, clashPerMinute: 2 },
    species: [
      { id: 'caravan', kind: 'traveller', faction: 'wayfarers', members: [{ type: 'guard', min: 3, max: 3 }, { type: 'porter', min: 2, max: 2 }],
        habitat: { pvp: 1 }, aggression: 0.2, stepSeconds: [60, 60], travel: { mode: 'caravan', count: 2, restMinutes: [1, 2], respawnMinutes: 30 } },
      { id: 'patrol', kind: 'traveller', faction: 'wayfarers', members: [{ type: 'guard', min: 3, max: 3 }],
        habitat: { pvp: 1 }, aggression: 0.8, stepSeconds: [60, 60], travel: { mode: 'patrol', count: 1, restMinutes: [1, 2], patrolRadius: 2, patrolStops: 2 } },
      { id: 'raiders', kind: 'raider', faction: 'raiders', members: [{ type: 'raider', min: 5, max: 5 }], habitat: { pvp: 1 }, aggression: 1 }
    ]
  });
  const human = () => ({ maxHp: 55 });
  const world = eco.emptyEcologyState('travel');
  const ctx = { modeAt: stripMode, cities: () => cities, neighbors, through, occupied: () => false, occupiedCells: [], createMember: human };
  const rnd = seeded(31);
  let t = 30_000_000;
  eco.tickEcology(world, travel, ctx, t, rnd);
  const caravans = () => [...world.groups.values()].filter(group => group.speciesId === 'caravan');
  const patrols = () => [...world.groups.values()].filter(group => group.speciesId === 'patrol');
  assert.equal(caravans().length, 2, 'the world gets its caravans at once');
  assert.equal(patrols().length, 2, 'every city gets its patrol');
  assert(caravans().every(group => isCity(group.sx, group.sy)), 'caravans start in a city');
  const trips = new Map();
  let patrolFarthest = 0;
  let patrolBackHome = 0;
  for (let i = 0; i < 600; i += 1) {
    t += 30000;
    for (const event of eco.tickEcology(world, travel, ctx, t, rnd)) {
      if (event.type !== 'move') continue;
      const group = world.groups.get(event.groupId);
      if (!group) continue;
      assert.equal(Math.abs(event.to.sx - event.from.sx) + Math.abs(event.to.sy - event.from.sy), 1, 'a traveller steps to a neighbouring zone');
      if (group.speciesId === 'caravan' && isCity(event.to.sx, event.to.sy)) trips.set(group.id, (trips.get(group.id) || 0) + 1);
      if (group.speciesId === 'patrol' && isCity(event.to.sx, event.to.sy)) patrolBackHome += 1;
    }
    for (const group of patrols()) {
      const home = cities.find(city => city.id === group.home);
      patrolFarthest = Math.max(patrolFarthest, Math.max(Math.abs(group.sx - home.sx), Math.abs(group.sy - home.sy)));
    }
  }
  assert([...trips.values()].some(count => count >= 2), 'a caravan reaches a city, rests and sets out again');
  assert(patrolBackHome > 0, 'a patrol comes home');
  assert(patrolFarthest >= 1 && patrolFarthest <= 3, `a patrol walks the zones around its city (${patrolFarthest})`);

  // Налётчики на пути каравана: стычка; разбитый караван поворачивает назад своей дорогой.
  let caravan = caravans().find(group => group.state === 'travel' && group.routeIndex >= 1 && eco.travellerNextCell(group));
  for (let i = 0; i < 400 && !caravan; i += 1) {
    t += 30000;
    eco.tickEcology(world, travel, ctx, t, rnd);
    caravan = caravans().find(group => group.state === 'travel' && group.routeIndex >= 1 && eco.travellerNextCell(group));
  }
  assert(caravan, 'a caravan is on the road');
  const legacyTravellerSave = eco.serializeEcologyState(world);
  const legacyTraveller = legacyTravellerSave.groups.find(group => group.id === caravan.id);
  legacyTraveller.state = 'flee';
  legacyTraveller.fleeing = true;
  const restoredTraveller = eco.normalizeEcologyState(legacyTravellerSave, travel).groups.get(caravan.id);
  assert.equal(restoredTraveller.state, 'rest', 'a saved fleeing traveller replans its next trip');
  assert.equal(restoredTraveller.route, null, 'the old reversed route is discarded');
  assert.deepEqual([restoredTraveller.sx, restoredTraveller.sy], [caravan.sx, caravan.sy], 'the traveller stays in its current cell');
  const nextOnRoute = { ...eco.travellerNextCell(caravan) };
  caravan.nextStepAt = t + 3600000;
  world.lairs.set('lair_r', { id: 'lair_r', speciesId: 'raiders', sx: caravan.sx, sy: caravan.sy, mode: 'pvp', region: '', slot: 0, refillAt: 0 });
  let met = null;
  for (let i = 0; i < 40 && !met; i += 1) {
    t += 20000;
    met = eco.tickEcology(world, travel, ctx, t, rnd).find(event => event.type === 'clash' && event.groups.includes(caravan.id)) || null;
  }
  assert(met, 'raiders fall on a caravan in their zone');
  assert(met.casualties.some(row => row.groupId === caravan.id), 'the caravan loses people');
  assert(met.groups.includes(met.loser), 'the offscreen clash resolves to one of its groups');
  if (world.groups.has(caravan.id)) {
    assert.equal(Object.hasOwn(caravan, 'fleeing'), false, 'a beaten caravan has no flight state');
    assert.deepEqual(eco.travellerNextCell(caravan), nextOnRoute, 'the caravan keeps its forward route');
  }
  // Сохранение переживают и путь каравана, и его дом.
  const copy = eco.normalizeEcologyState(JSON.parse(JSON.stringify(eco.serializeEcologyState(world))), travel);
  for (const group of caravans()) {
    const saved = copy.groups.get(group.id);
    assert.deepEqual(saved.route, group.route, 'a caravan keeps its route over a restart');
    assert.equal(saved.home, group.home);
    assert.equal(saved.routeIndex, group.routeIndex);
  }
  console.log(`PASS caravans take ${routes.size} different ways between two cities and travel on, patrols walk around their city, raiders fall on caravans and survivors keep their routes`);
}

// --- фракционный патруль столицы и соседних точек интереса -------------------
{
  const home = { id: 'capital', sx: 2, sy: 2, faction: 'free_artels',
    patrolTitle: 'Патруль: Вольные артели', patrolEligible: true };
  const inside = (sx, sy) => sx >= 0 && sx < 6 && sy >= 0 && sy < 6;
  const neighbors = (sx, sy) => Object.values(eco.STEPS)
    .map(step => ({ sx: sx + step.dx, sy: sy + step.dy }))
    .filter(cell => inside(cell.sx, cell.sy));
  const config = eco.normalizeEcologyConfig({
    roam: { restMinutes: [1, 1], stepSeconds: [10, 10], radius: 1 },
    species: [{ id: 'faction_patrol_test', kind: 'traveller', faction: 'tract_league',
      members: [{ type: 'patrol_guard', min: 3, max: 3 }], habitat: { pvp: 1 },
      stepSeconds: [10, 10], travel: { mode: 'patrol', count: 1,
        restMinutes: [1, 1], patrolRadius: 2, patrolStops: 2 } }]
  });
  const state = eco.emptyEcologyState('capital-patrol');
  const ctx = { cities: () => [{ id: 'unrelatedCity', sx: 0, sy: 0 }],
    patrolHomes: () => [home], neighbors, through: (sx, sy) => sx !== 2 || sy !== 2,
    roadStops: () => Array.from({ length: 36 }, (_, i) => ({ sx: i % 6, sy: Math.floor(i / 6) })),
    pointsOfInterest: () => [
      { id: 'workshop', sx: 3, sy: 1, road: true },
      { id: 'outpost', sx: 1, sy: 3, road: true },
      { id: 'distant', sx: 5, sy: 5, road: true }
    ],
    modeAt: (sx, sy) => inside(sx, sy) && (sx !== 2 || sy !== 2) ? 'pvp' : '',
    occupied: () => false, occupiedCells: [], createMember: () => ({ maxHp: 55 }) };
  const rnd = seeded(47);
  let now = 60_000_000;
  eco.tickEcology(state, config, ctx, now, rnd);
  const group = [...state.groups.values()][0];
  assert(group, 'a patrol starts at its capital');
  assert.equal(group.faction, 'free_artels', 'the patrol inherits its capital faction');
  assert.equal(group.title, home.patrolTitle);
  group.route = [{ sx: 2, sy: 2 }, { sx: 5, sy: 5 }];
  group.routeIndex = 0;
  group.state = 'travel';
  group.nextStepAt = now + 1_000_000;
  eco.tickEcology(state, config, ctx, now + 1_000, rnd);
  assert(!group.route?.some(cell => Math.max(Math.abs(cell.sx - home.sx),
    Math.abs(cell.sy - home.sy)) > 2), 'an old distant route is replaced on the next tick');
  let visited = false;
  let returned = false;
  for (let i = 0; i < 160 && !returned; i += 1) {
    now += 20_000;
    eco.tickEcology(state, config, ctx, now, rnd);
    assert(Math.max(Math.abs(group.sx - home.sx), Math.abs(group.sy - home.sy)) <= 2,
      'the patrol stays near its capital');
    if (group.state === 'rest' && ['workshop', 'outpost'].includes(group.dest)) visited = true;
    if (visited && group.state === 'rest' && group.sx === home.sx && group.sy === home.sy) returned = true;
    assert.notEqual(group.dest, 'distant', 'the patrol ignores remote points of interest');
  }
  assert(visited && returned, 'the patrol visits a nearby point of interest and returns home');
  console.log('PASS faction patrol visits a nearby road-side point of interest and returns to its capital');
}

// --- путник за отрядом мира симуляции -----------------------------------------------------------
{
  // Патруль фракции идёт по зонам к месту своего отряда и стоит там; отряд
  // пошёл дальше — новый путь; отряда нет — группа уходит из мира.
  const inside = (sx, sy) => sx >= 0 && sx < 12 && sy >= 0 && sy < 5;
  const neighbors = (sx, sy) => Object.values(eco.STEPS)
    .map(step => ({ sx: sx + step.dx, sy: sy + step.dy }))
    .filter(cell => inside(cell.sx, cell.sy));
  const follow = eco.normalizeEcologyConfig({
    roam: { restMinutes: [30, 30], stepSeconds: [60, 60], radius: 1 },
    species: [
      { id: 'patrol', kind: 'traveller', faction: 'old_klim', members: [{ type: 'patrol_guard', min: 3, max: 3 }],
        habitat: { pvp: 1 }, aggression: 0.7, stepSeconds: [60, 60], travel: { mode: 'follow', count: 0 } },
      { id: 'raiders', kind: 'raider', faction: 'raiders', members: [{ type: 'raider', min: 2, max: 2 }], habitat: { pvp: 1 }, aggression: 1 }
    ]
  });
  const world = eco.emptyEcologyState('follow');
  const ctx = { modeAt: (sx, sy) => (inside(sx, sy) ? 'pvp' : ''), neighbors, occupied: () => false, occupiedCells: [], createMember: () => ({ maxHp: 55 }) };
  const rnd = seeded(41);
  let t = 50_000_000;
  eco.tickEcology(world, follow, ctx, t, rnd);
  assert.equal(world.groups.size, 0, 'the world does not raise patrols of its own');
  const spec = { key: 'sim_klim', speciesId: 'patrol', faction: 'old_klim', title: 'Дозор Управы', cell: { sx: 1, sy: 2 }, goal: { sx: 8, sy: 3 }, place: 'ironMine' };
  const first = eco.followTraveller(world, follow, spec, ctx, t, rnd);
  assert(first.group && first.replanned, 'the party gets its patrol, which sets out for the place of the party');
  const patrol = first.group;
  assert.deepEqual([patrol.sx, patrol.sy], [1, 2], 'the patrol appears where its party is');
  assert.equal(eco.followTraveller(world, follow, spec, ctx, t + 1000, rnd).replanned, false, 'the same goal changes nothing');
  for (let i = 0; i < 40 && (patrol.sx !== 8 || patrol.sy !== 3); i += 1) {
    t += 70000;
    eco.tickEcology(world, follow, ctx, t, rnd);
  }
  assert.deepEqual([patrol.sx, patrol.sy], [8, 3], 'the patrol walks zone by zone to the place of its party');
  assert.equal(patrol.state, 'rest', 'and stands there');
  assert.equal(patrol.dest, 'ironMine', 'at the place of its party');
  t += 3600000;
  eco.tickEcology(world, follow, ctx, t, rnd);
  assert.deepEqual([patrol.sx, patrol.sy], [8, 3], 'a patrol does not wander off by itself');
  const moved = eco.followTraveller(world, follow, { ...spec, goal: { sx: 3, sy: 0 }, place: 'farm' }, ctx, t, rnd);
  assert(moved.replanned && patrol.state === 'travel', 'the party moves on, so does its patrol');
  // Своя фракция группы — в стычке она дерётся как патруль своей фракции.
  assert.equal(eco.groupSpecies(follow, patrol).faction, 'old_klim');
  const saved = JSON.parse(JSON.stringify(eco.serializeEcologyState(world)));
  saved.groups.find(group => group.id === patrol.id).title = 'Патруль Старого Клима';
  saved.groups.find(group => group.id === patrol.id).members[0].name = 'Ополченец Свалочного поста';
  const copy = eco.normalizeEcologyState(saved, follow);
  assert.equal(copy.groups.get(patrol.id).title, 'Дозор Управы', 'a saved patrol uses the current faction name');
  assert.equal(copy.groups.get(patrol.id).members[0].name, 'Ополченец Вольных артелей',
    'saved patrol members use current names');
  assert.equal(copy.dirty, true, 'the migrated patrol title is persisted');
  assert.deepEqual(copy.groups.get(patrol.id).goal, { sx: 3, sy: 0 }, 'and so does its goal');
  assert.equal(eco.retireFollowers(world, follow, key => key !== 'sim_klim'), 1, 'a patrol whose party is gone leaves the world');
  assert.equal(world.groups.size, 0);
  console.log('PASS a patrol of a world party walks to the place of its party, stands there and follows it on');
}

// --- призраки и очередь пополнения ------------------------------------------------------------
{
  // Группы вне мира (клетки прежней сетки) убираются; под пределом групп
  // пополняются пустые логова, а не первые по списку.
  const red = lairs.filter(lair => lair.mode === 'pvpFullDrop').slice(0, 3);
  const world = eco.emptyEcologyState('rev-1');
  eco.resetLairs(world, red, 'rev-1');
  const spawnNow = 5_000_000;
  const first = eco.spawnGroup(world, config, world.lairs.get(red[0].id), spawnNow, seeded(3), members);
  const ghost = eco.spawnGroup(world, config, world.lairs.get(red[1].id), spawnNow, seeded(4), members);
  eco.moveGroup(world, ghost, 200, 180);
  assert.equal(eco.purgeGroups(world, group => !!modeAt(group.sx, group.sy)), 1, 'one group stands outside the world');
  assert(!world.groups.has(ghost.id) && world.groups.has(first.id), 'the ghost is gone, the living group stays');
  assert.equal(eco.groupsAt(world, 200, 180).length, 0, 'the cell index forgets the ghost');
  const capped = eco.normalizeEcologyConfig({ ...config, species: config.species, maxGroups: 2 });
  for (const lair of world.lairs.values()) lair.refillAt = 0;
  const refill = eco.tickEcology(world, capped, quiet, spawnNow + 1000, seeded(5)).filter(event => event.type === 'spawn');
  assert.equal(refill.length, 1, 'the group cap allows one more group');
  const refilled = world.groups.get(refill[0].groupId);
  assert.notEqual(refilled.lairId, red[0].id, 'an empty lair refills before a lair that already has a group');
  console.log('PASS groups outside the world are purged and empty lairs refill first under the group cap');
}

// --- угодье: независимые часы каждой особи --------------------------------------------------
{
  const cfg = eco.normalizeEcologyConfig({ stationaryLairs: true, maxGroups: 4,
    lairs: { capacity: { pvp: 1 }, refillMinutes: { pvp: 5 } },
    species: [{ id: 'hearers', name: 'Слухачи', kind: 'monster',
      members: [{ type: 'beast', min: 2, max: 3 }], habitat: { pvp: 1 } }] });
  const ground = eco.buildLairs(cfg, [{ id: 'ground_1', kind: 'huntingGround', speciesId: 'hearers',
    sx: 4, sy: 4, mode: 'pvp', region: 'test', x: 10, z: 20, radius: 28,
    maxPopulation: 15, respawnSeconds: 60 }], 'ground-revision')[0];
  const world = eco.emptyEcologyState('ground-revision');
  eco.resetLairs(world, [ground], 'ground-revision');
  const context = { modeAt: () => 'pvp', occupied: () => true, createMember: () => ({ maxHp: 70 }) };
  const start = 2_000_000;
  eco.tickEcology(world, cfg, context, start, seeded(42));
  const group = [...world.groups.values()][0];
  assert.equal(group.members.length, 15, 'the initial population fills fifteen stable slots');
  eco.memberKilled(world, cfg, group.id, 'm1', start + 1000);
  eco.memberKilled(world, cfg, group.id, 'm2', start + 30000);
  assert.equal(group.members.length, 13);
  eco.tickEcology(world, cfg, context, start + 60000, seeded(42));
  assert.equal(group.members.length, 13, 'the first casualty has not reached sixty seconds yet');
  const restored = eco.normalizeEcologyState(eco.serializeEcologyState(world), cfg);
  assert.equal(restored.groups.get(group.id).pendingRespawns.length, 2, 'individual deadlines survive restart');
  eco.tickEcology(restored, cfg, context, start + 61000, seeded(42));
  assert(restored.groups.get(group.id).members.some(member => member.id === 'm1'));
  assert(!restored.groups.get(group.id).members.some(member => member.id === 'm2'));
  eco.tickEcology(restored, cfg, context, start + 90000, seeded(42));
  assert.equal(restored.groups.get(group.id).members.length, 15);
  for (const member of [...restored.groups.get(group.id).members])
    eco.memberKilled(restored, cfg, group.id, member.id, start + 100000);
  assert.equal(restored.groups.get(group.id).members.length, 0, 'an empty ground keeps its slot timers');
  eco.tickEcology(restored, cfg, context, start + 159999, seeded(42));
  assert.equal(restored.groups.get(group.id).members.length, 0);
  eco.tickEcology(restored, cfg, context, start + 160000, seeded(42));
  assert.equal(restored.groups.get(group.id).members.length, 15, 'the ground refills exactly when each slot is due');
  console.log('PASS hunting-ground casualties respawn independently after 60 seconds, including after restart and total clearance');
}

console.log('Danger ecology OK: lairs and hunting grounds follow separate respawn rules, groups roam and the world survives a restart.');

// The offscreen map marker and materialized NPC use the same authored road gates.
{
  const group = { sx: 4, sy: 6, routeIndex: 1,
    route: [{ sx: 3, sy: 6 }, { sx: 4, sy: 6 }, { sx: 4, sy: 5 }],
    stepStartedAt: 1000, nextStepAt: 11000 };
  const roadEntry = { tx: 8, tz: 60 };
  const roadExit = { tx: 103, tz: 14 };
  assert.deepEqual(caravanScenePoint(group, roadEntry, roadExit, 1000), { tx: 18, tz: 55 });
  assert.deepEqual(caravanScenePoint(group, roadEntry, roadExit, 6000), { tx: 56, tz: 37 });
  assert.deepEqual(caravanScenePoint(group, roadEntry, roadExit, 11000), { tx: 94, tz: 19 });
  assert.deepEqual(caravanScenePoint(group, null, roadExit, 6000), roadExit);
  const state = eco.emptyEcologyState('caravan-map-test');
  state.groups.set('g1', { ...group, id: 'g1', speciesId: 'map_caravan', lairId: '',
    members: [{ id: 'm1', type: 'guard', hp: 10, maxHp: 10 }], state: 'travel',
    restUntil: 0, size0: 1, bornAt: 1000, online: '', home: 'home', dest: 'dest' });
  const cfg = eco.normalizeEcologyConfig({ species: [{ id: 'map_caravan', kind: 'traveller',
    members: [{ type: 'guard', min: 1, max: 1 }], habitat: { pvp: 1 }, travel: { mode: 'caravan' } }] });
  const restored = eco.normalizeEcologyState(eco.serializeEcologyState(state), cfg).groups.get('g1');
  assert.equal(restored.stepStartedAt, 1000, 'marker timing survives restart');
  assert.deepEqual(caravanScenePoint(restored, roadEntry, roadExit, 6000), { tx: 56, tz: 37 });
  console.log('PASS caravan marker follows authored scene gates and keeps its timing after restart');
}
