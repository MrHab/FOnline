'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const { canonicalKromkaFactionId } = require('../src/server/kromka-faction-contracts');
const { ZONE_MODE_SET, normalizeZoneMode, zoneModeAllowsPvp } = require('../src/server/zone-rules');
const { deathLootPolicy } = require('../src/server/kromka-death-loot');
const { publicMountedVehicle, normalizeDismountReason } = require('../src/server/vehicles');
const { normalizeSites, siteAt: zoneSiteAt, safeSiteAt: zoneSafeSiteAt } = require('../src/server/zone-sites');
const source = fs.readFileSync(path.join(__dirname, '../server.js'), 'utf8');
function functionSource(name) {
  const start = source.indexOf(`function ${name}(`);
  assert(start >= 0, name);
  return source.slice(start, source.indexOf('\n}', start) + 2);
}
function constSource(name) {
  const start = source.indexOf(`const ${name} = `);
  assert(start >= 0, name);
  return source.slice(start, source.indexOf(';', start) + 1);
}
function handlerSource(event) {
  if (event === 'enemyHit' || event === 'playerHit') {
    const name = event === 'enemyHit' ? 'handleEnemyHit' : 'handlePlayerHit';
    const start = source.indexOf(`  ${name} = (`);
    assert(start >= 0, event);
    const body = source.slice(start, source.indexOf('\n  };', start) + 5);
    return `${body}\n  socket.on('${event}', ${name});`;
  }
  const start = source.indexOf(`  socket.on('${event}',`);
  assert(start >= 0, event);
  return source.slice(start, source.indexOf('\n  });', start) + 6);
}

function fixture(mode = 'pvp') {
  const handlers = {};
  const events = [];
  const weapon = { id: 'pistol', ammoType: 'ammo9', range: 30, damageType: 'ballistic' };
  const p = { id: 'shooter', characterId: 'char-shooter', roomId: 'arena', locationId: 'arena', hp: 100, x: 0, z: 0, loaded: 10, ap: 20 };
  const target = { id: 'target', characterId: 'char-target', roomId: 'arena', hp: 100, x: 10, z: 0 };
  const enemy = { id: 'npc', name: 'Guard', hp: 100, faction: 'neutral', hostileToPlayer: false, x: 10, z: 0 };
  const room = { id: 'arena', locationId: 'arena', loc: { id: 'arena', pvpMode: mode, safe: mode === 'peaceful' }, enemies: new Map([[enemy.id, enemy]]) };
  const players = new Map([[p.id, p], [target.id, target]]);
  const emit = (event, payload) => events.push({ event, payload });
  const relay = { emit };
  relay.volatile = relay;
  let spends = 0;
  let noise = 0;
  const tokens = new Set();
  const damageEffects = [];
  const context = vm.createContext({
    Map, Set, Date, Math, canonicalKromkaFactionId,
    players, rooms: new Map([[room.id, room]]),
    socket: { id: p.id, on: (event, callback) => { handlers[event] = callback; }, to: () => relay },
    io: { to: () => relay },
    LOCATION_PVP_MODES: ZONE_MODE_SET, normalizeZoneMode, zoneModeAllowsPvp, deathLootPolicy,
    SERVER_FACTION_CAPITAL_LOCATION_IDS: new Set(['settlement', 'scrapTown', 'relayStation', 'caravanCamp']),
    SERVER_FACTION_ALLIES: new Set(['uprava|tract_league', 'tract_league|uprava']),
    SERVER_ALWAYS_HOSTILE_FACTION_GROUPS: new Set(['raiders', 'wild']),
    SERVER_WILD_FACTION_GROUPS: new Set(['wild']), SERVER_DEFAULT_FACTION_RELATIONS: {},
    WASTELAND_SIM: { state: () => ({}) },
    dangerEcologyState: { groups: new Map() },
    actorIsExplicitlyHostileToPlayer: actor => !!actor.explicitlyHostile,
    sanitizeServerSocialState: state => ({ friends: state.friends || [], clan: state.clan || {} }),
    serverWorldPartyAttachmentForPlayer: player => player.attachment || null,
    playerMatchesWorldPartyMember: (player, member) => player.characterId === member.characterId,
    roomLocation: current => current.loc,
    serverTerritoryPvpBlock: () => '', serverPlayerTerritoryFactionId: player => player?.territoryFaction?.factionId || '',
    serverWorldBossDamageAfterShield: (room, enemy, damage) => damage,
    serverLabDamageModifier: (room, enemy, damage) => damage,
    serverNpcIsKromkaOnboardingProtected: npc => !!npc?.storyProtected,
    serverNpcIsNaturalCreature: npc => npc?.creatureTypeId === 'lantern',
    serverPlayerHasProtectedClanRally: player => !!player.rallyProtected,
    ensureRoomWorld: () => {}, syncServerActionProgressionPlayer: () => {},
    serverActiveWeaponId: () => weapon.id, serverActiveWeaponSlot: () => 'weapon',
    serverBaseItemId: id => id, serverWeaponDef: () => weapon,
    serverEquippedWeaponEntryForSlot: () => ({ weapon }),
    serverDualWieldPistolPair: () => null,
    serverCombatAck: player => ({ loaded: player.loaded, ap: player.ap }),
    serverCombatAcksForEntries: () => [],
    publicAuthoritativePlayerState: player => ({ ...player }),
    publicPlayer: player => ({ ...player }), publicEnemy: npc => ({ ...npc }),
    serverEquipmentSnapshotMatchesAuthority: () => true,
    serverCombatToken: token => token,
    serverWeaponModeInfo: () => ({ id: 'single' }),
    serverResolvePlayerAttackPlan: () => ({ ok: true, modeInfo: { id: 'single' }, entries: [{ weapon }] }),
    serverValidateAndSpendAttack: (player, data) => {
      const reused = tokens.has(data.attackToken);
      if (!reused) { tokens.add(data.attackToken); player.loaded--; player.ap -= 3; spends++; }
      return { ok: true, reused, entries: [{ weapon }], mode: 'single', combat: { loaded: player.loaded, ap: player.ap } };
    },
    serverCombatOrigin: player => ({ x: player.x, z: player.z }),
    serverCombatTargetPoint: npc => ({ x: npc.x, z: npc.z }),
    serverLineOfFireClearFrom: () => true,
    serverValidateMultiTargetHit: () => ({ ok: true, dirX: 1, dirZ: 0 }),
    serverPlayerNoiseRadius: (_, radius) => radius, addRoomNoise: () => { noise++; },
    ENEMY_HEARING_SHOT_RANGE: 30, ENEMY_HEARING_HARVEST_RANGE: 10, MAP_SIZE: 200, roomWorldExtent: () => 200,
    serverIsShotgunWeapon: () => false, serverAmbushLevel: () => 0,
    serverDamageRoll: () => 10, serverStatValue: () => 5, serverHitChance: () => 1,
    serverExplosiveRadius: () => 3,
    resolveCriticalShot: rawDamage => ({ rawDamage, critical: false, chance: 0, multiplier: 1 }),
    serverMitigateEnemyDamage: raw => ({ damage: raw, absorbed: 0 }),
    serverMitigateDamage: raw => ({ damage: raw, absorbed: 0 }),
    serverApplyDerivedVitals: () => {}, serverTrySecondChance: () => false,
    serverApplyInjuriesFromHit: player => { damageEffects.push(player.id); return []; },
    serverApplyArtifactImpact: player => damageEffects.push(player.id),
    aggroEnemyFromHit: (_, npc) => damageEffects.push(npc.id),
    applyNpcHitStagger: npc => damageEffects.push(npc.id),
    serverFinishEnemyKilledByPlayer: () => false, refreshRoomWorldState: () => {},
    livePlayersInRoom: () => [...players.values()], sanitizeInjuries: value => value,
    normalizeDeviceType: () => 'desktop', normalizeControlType: () => 'keyboard_mouse',
    sanitizeEquipment: value => value,
    publicMountedVehicle, normalizeDismountReason, zoneSiteAt, zoneSafeSiteAt
  });
  // Седок: попадание выбивает из седла, верхом не стреляют.
  for (const name of ['VEHICLE_DISMOUNT_GRACE_MS', 'VEHICLE_ATTACK_REFUSAL']) vm.runInContext(constSource(name), context);
  for (const name of [
    'normalizeLocationPvpMode', 'capitalLocationId', 'locationIsFactionCapital',
    'locationPvpMode', 'locationAllowsPvp', 'locationAllowsNpcCombat', 'roomAllowsNpcCombat', 'zoneModeDropsInventory',
    'locationHasFullInventoryDrop', 'locationDropsEverything',
    'serverFactionKey', 'serverWorldFactionKey', 'serverCombatFactionGroup', 'serverFactionRelation',
    'serverFactionsHostile', 'serverActorHostileToPlayer', 'serverCombatFactionsAllied', 'serverPlayersAllied',
    'serverPlayerCanDamageNpc', 'serverPlayerCanDamagePlayer', 'serverProtectedAttackAck',
    // Щит прибытия и пауза ворот зон: обмен уроном между игроками отмечается в обоих.
    'serverZoneArrivalShielded', 'serverNotePvpExchange',
    // Названия правил: принятый выстрел без урона обязан объяснить себя.
    'serverPvpBlockLabel', 'serverNpcBlockLabel',
    // Учёт попаданий по токену, безопасное чтение здоровья и лимит косметических
    // событий: обработчики боя зовут их напрямую, заглушки здесь не годятся.
    'serverMarkAttackTargetHit', 'serverCurrentHp', 'serverAllowCosmeticRelay', 'serverNoteRewardDamage',
    'serverEmitPlayerVehicle', 'serverDismountVehicle', 'serverVehicleHitDismount',
    // Безопасный островок места в зоне (zone-sites.js): по месту стоящего, не по комнате.
    'serverRoomSites', 'serverPlayerSite', 'serverPlayerSafeSite', 'serverSafeSiteBlockLabel'
  ]) vm.runInContext(functionSource(name), context);
  vm.runInContext('let handleEnemyHit; let handlePlayerHit;', context);
  for (const event of ['shoot', 'melee', 'combatAttack', 'enemyHit', 'playerHit', 'explosionAttack'])
    vm.runInContext(handlerSource(event), context);
  let sequence = 0;
  const attack = (event, extra = {}) => {
    let response;
    handlers[event]({ attackToken: `shot-${++sequence}`, enemyId: enemy.id, targetId: target.id, ...extra }, ack => { response = ack; });
    return response;
  };
  return { p, target, enemy, room, weapon, context, events, damageEffects, attack, spends: () => spends, noise: () => noise };
}

for (const mode of ['peaceful', 'pvp', 'pvpFullDrop']) {
  const f = fixture(mode);
  const allies = [
    ['friend', () => { f.p.socialState = { friends: [{ id: f.target.characterId }] }; }],
    ['clan', () => { f.p.socialState = f.target.socialState = { clan: { id: 'team', name: 'Team' } }; }],
    ['faction', () => { f.p.worldFactionId = f.target.worldFactionId = 'uprava'; }],
    ['allied faction', () => { f.p.worldFactionId = 'uprava'; f.target.worldFactionId = 'tract_league'; }],
    ['party', () => { f.p.attachment = { party: { id: 'caravan', playerMembers: [{ characterId: f.target.characterId }] } }; }]
  ];
  for (const [kind, setup] of allies) {
    delete f.p.socialState; delete f.target.socialState;
    delete f.p.worldFactionId; delete f.target.worldFactionId; delete f.p.attachment;
    setup();
    const result = f.attack('playerHit');
    assert(result.ok && result.protected && result.damage === 0, `${mode} ${kind}: shot must be accepted without damage`);
    assert(typeof result.protectedReason === 'string' && result.protectedReason.length > 0,
      `${mode} ${kind}: a blocked shot must name the rule that stopped it`);
    assert.equal(f.target.hp, 100);
    assert.equal(f.target.lastServerDamageAt, undefined);
  }
  for (const weaponId of ['pistol', 'fists', 'shotgun', 'flamethrower']) {
    f.weapon.id = weaponId;
    const result = f.attack('enemyHit', { multiTarget: weaponId === 'shotgun' || weaponId === 'flamethrower' });
    assert(result.ok && result.protected && result.damage === 0, `${mode} ${weaponId}: friendly NPC must be protected`);
    assert(typeof result.protectedReason === 'string' && result.protectedReason.length > 0,
      `${mode} ${weaponId}: a protected NPC must be explained, not silently unhurt`);
    assert.equal(f.enemy.hp, 100);
    assert.equal(f.enemy.hostileToPlayer, false);
    assert.equal(f.enemy.rewardContributions, undefined, 'Protected hits must not earn reward contribution');
  }
  assert.equal(f.spends(), allies.length + 4, 'Protected shots must spend their ordinary attack resources');
  assert.equal(f.damageEffects.length, 0, 'Protected hits must never injure, stagger or aggro their targets');
}

for (const capital of ['settlement', 'scrapTown', 'relayStation', 'caravanCamp', 'peacefulOutpost']) {
  const f = fixture('peaceful');
  f.room.loc.id = f.p.locationId = capital;
  const fired = f.attack('combatAttack', { attackToken: 'air-shot' });
  assert(fired.ok, `${capital}: untargeted shot denied`);
  assert.equal(f.p.loaded, 9);
  assert.equal(f.p.ap, 17);
  assert(f.attack('combatAttack', { attackToken: 'air-shot' }).reused);
  assert.equal(f.spends(), 1);
  assert.equal(f.noise(), 1, 'Replay must not repeat authoritative noise');
  f.attack('shoot'); f.attack('melee');
  assert.deepEqual(f.events.map(row => row.event), ['shot', 'melee']);
  assert(f.attack('enemyHit').protected);
  assert(f.attack('playerHit').protected);
  f.weapon.id = 'rocketLauncher';
  f.weapon.damageType = 'explosive';
  const explosion = f.attack('explosionAttack', { impactX: 10, impactZ: 0 });
  assert(explosion.ok, `${capital}: explosion near protected NPCs denied`);
  assert.equal(explosion.enemyHits.length + explosion.playerHits.length, 0);
  assert.equal(f.enemy.hp, 100);
  assert.equal(f.target.hp, 100);
}

// Безопасный островок места в красной зоне: пока стрелок или цель внутри его черты,
// выстрел принимается без урона и называет место; за чертой — обычная красная зона.
{
  const f = fixture('pvpFullDrop');
  f.room.loc.sites = normalizeSites([{ id: 'roadOutpost', name: 'Застава 17', safe: true, x: 10, z: 0, halfX: 4, halfZ: 4 }]);
  const inside = f.attack('playerHit');
  assert(inside.ok && inside.protected && inside.damage === 0, 'a target on a safe island takes no damage');
  assert(inside.protectedReason.includes('Застава 17'), 'the refusal names the island');
  f.target.x = 30;
  f.p.x = 9;
  assert(f.attack('playerHit').protected, 'a shooter on a safe island cannot fire out of it');
  f.enemy.faction = 'raiders';
  f.enemy.hostileToPlayer = true;
  assert(!f.context.serverActorHostileToPlayer(f.enemy, f.p), 'nobody is hostile to a player standing on the island');
  assert(!f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room), 'a player on the island cannot fight from it');
  f.p.x = 0;
  f.target.x = 20;
  assert(f.context.serverPlayerCanDamagePlayer(f.p, f.target, f.room), 'outside the line the red zone rules apply again');
  assert(f.context.serverActorHostileToPlayer(f.enemy, f.p));
}

// A single explosion contains both a friendly guard/player and hostile targets.
{
  const f = fixture('pvpFullDrop');
  f.weapon.id = 'rocketLauncher';
  f.weapon.damageType = 'explosive';
  f.p.socialState = { friends: [{ id: f.target.characterId }] };
  const foe = { ...f.enemy, id: 'raider', faction: 'raiders', hostileToPlayer: true };
  const opponent = { ...f.target, id: 'opponent', characterId: 'opponent-char' };
  f.room.enemies.set(foe.id, foe);
  f.context.players.set(opponent.id, opponent);
  const explosion = f.attack('explosionAttack', { impactX: 10, impactZ: 0 });
  assert(explosion.ok);
  assert.equal(f.enemy.hp, 100);
  assert.equal(f.target.hp, 100);
  assert(foe.hp < 100 && opponent.hp < 100, 'Hostile targets must still take splash damage');
  assert.equal(f.enemy.rewardContributions, undefined, 'Protected splash must not earn reward contribution');
  assert.equal(foe.rewardContributions[f.p.characterId].damage, 100 - foe.hp,
    'Hostile splash must record exactly its actual damage for rewards');
  assert(f.damageEffects.every(id => id === foe.id || id === opponent.id));
  assert.equal(f.spends(), 1);
}

{
  const f = fixture();
  assert(!f.context.serverPlayersAllied(f.p, f.target), 'Unrelated independent players must not become allies');
  assert(f.context.serverPlayerCanDamagePlayer(f.p, f.target, f.room));
  f.enemy.creatureTypeId = 'lantern'; f.enemy.faction = 'fonarniki';
  assert(f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room),
    'Peaceful wildlife can be hunted before it turns hostile');
  f.room.loc.sites = normalizeSites([{ id: 'shelter', name: 'Shelter', safe: true, x: 0, z: 0, halfX: 2, halfZ: 2 }]);
  assert(!f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room),
    'A shooter inside a safe site cannot hunt wildlife');
  delete f.room.loc.sites;
  delete f.enemy.creatureTypeId;
  f.enemy.faction = 'raiders'; f.enemy.hostileToPlayer = true;
  assert(f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room));
  f.p.worldFactionId = f.enemy.faction = 'uprava';
  assert(!f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room), 'Same-faction protection survives stale hostility');
  delete f.p.worldFactionId;
  f.p.attachment = { party: { id: 'escort', playerMembers: [] } };
  f.enemy.onsitePartyId = 'escort';
  assert(!f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room), 'Escorted party NPCs must be protected');
}

{
  const f = fixture();
  f.enemy.faction = 'raiders'; f.enemy.hostileToPlayer = true;
  f.enemy.service = 'stationMaster';
  assert(!f.context.serverPlayerCanDamageNpc(f.p, f.enemy, f.room),
    'A plot workshop master is staff, not a combatant, even when his faction turns hostile');
}

// --- правила Сердцевины называются словами ------------------------------------
// Выстрел приняли, ОД и патрон списаны, урона нет: без имени правила это
// неотличимо от промаха, а правило сервер знает и так.
{
  const f = fixture('pvpFullDrop');
  const now = Date.now();
  for (const [block, needle] of [
    ['sameFaction', 'своих'],
    ['attackerOnPlatform', 'с платформы'],
    ['targetProtected', 'на платформе']
  ]) {
    f.context.serverTerritoryPvpBlock = () => block;
    const label = f.context.serverPvpBlockLabel(f.p, f.target, f.room, now);
    assert(label.toLowerCase().includes(needle), `${block} must be named for the player: ${label}`);
  }
  f.context.serverTerritoryPvpBlock = () => '';
  assert.equal(f.context.serverPvpBlockLabel(f.p, f.target, f.room, now), '',
    'Without a rule there is nothing to explain');
  const peaceful = fixture('peaceful');
  assert(peaceful.context.serverPvpBlockLabel(peaceful.p, peaceful.target, peaceful.room, now).includes('мирная зона'),
    'A peaceful zone names itself');
}

// --- седок --------------------------------------------------------------------
// Защищённого друга взрыв не спешивает, задетого противника — выбивает из седла,
// а верхом ракетница не стреляет вовсе.
{
  const f = fixture('pvp');
  const ride = () => ({ itemId: 'motorcycle', kind: 'motorcycle', speed: 11, since: 0 });
  f.weapon.id = 'rocketLauncher';
  f.weapon.damageType = 'explosive';
  f.p.socialState = { friends: [{ id: f.target.characterId }] };
  f.target.mountedVehicle = ride();
  const opponent = { ...f.target, id: 'opponent', characterId: 'opponent-char', mountedVehicle: ride() };
  f.context.players.set(opponent.id, opponent);
  const blast = f.attack('explosionAttack', { impactX: 10, impactZ: 0 });
  assert(blast.ok && opponent.hp < 100, 'The blast reaches the hostile rider');
  assert(f.target.mountedVehicle, 'A protected friend stays in the saddle');
  assert.equal(opponent.mountedVehicle, null, 'Splash damage knocks the rider off');
  const dismounts = f.events.filter(row => row.event === 'playerVehicle');
  assert.equal(dismounts.length, 1);
  assert.equal(dismounts[0].payload.id, opponent.id);
  assert.equal(dismounts[0].payload.vehicle, null);
  assert.equal(dismounts[0].payload.reason, 'hit');
  assert(opponent.vehicleGraceUntil > Date.now(), 'The fallen rider keeps a short speed grace');

  f.p.mountedVehicle = ride();
  const spent = f.spends();
  const refused = f.attack('explosionAttack', { impactX: 10, impactZ: 0 });
  assert(refused && refused.ok === false && /За рулём/.test(refused.error), 'A rider cannot fire a rocket');
  assert.equal(f.spends(), spent, 'A refused rocket spends nothing');
  assert(f.p.mountedVehicle, 'Refusal leaves the rider in the saddle');
}

console.log('Friendly fire OK: peaceful/capital shooting, normal spending, ally protection for direct/cone/blast attacks, hostile splash damage, no protected-target side effects, riders fall only from landed hits and never fire rockets.');
