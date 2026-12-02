#!/usr/bin/env node
'use strict';

// Сетевая проверка зон мира на реальном сервере (изолированный DATA_DIR):
// членство во фракции на путях входа, скрытые свойства артефактов до платной
// стабилизации, разбор с идемпотентным requestId, личные комнаты PvE-области
// и «Искать следы», аванпосты и публичные события в /api/wasteland и /health,
// мировой босс в снимке комнаты установки, зал боковой лаборатории и правила
// его узлов, незабранная награда босса после перезапуска.

const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');
const { zoneById, zoneLocationId, zoneOfPlace } = require('../src/server/zone-graph');
const { zoneRules } = require('../src/server/zone-rules');
const { createZoneRuntime } = require('../src/server/zone-runtime');
const { readTieredCatalogs, enemyTierScale } = require('../src/server/kromka-tiers');
const { trophyLoot } = require('../src/server/culinary');
const { clearLaboratory, claimInnerLabSafes, returnToLabFiringPositions, waitForLabReset, checkRestartDuringLabCooldown } = require('./lib/laboratory-network');
const checkLabReset = process.argv.includes('--lab-reset');
const restartDuringLabReset = process.argv.includes('--lab-reset-restart');
const accounts = {};
// Портал зоны мира ведёт пешком в одну общую PvP-сцену Сердцевины.
const zoneGraph = JSON.parse(fs.readFileSync(path.join(__dirname, '..', 'data', 'kromka', 'zone-graph.json'), 'utf8'));
const coreHome = zoneOfPlace(zoneGraph, 'coreZone');
// Match the server: frozen authored sectors override procedural chunk positions.
const coreHomeDef = createZoneRuntime({ graph: zoneGraph,
  zonesDir: path.join(__dirname, '..', 'data', 'zones'), normalize: row => row
}).ensure({}, coreHome.id);
const corePortal = zoneWalk.world(coreHomeDef.transitions.find(row => row.to === 'coreZone'));

const qty = require('./lib/authoritative-quantity');
const getJson = route => new Promise((resolve, reject) => {
  http.get(h.baseUrl() + route, res => {
    let body = '';
    res.on('data', chunk => { body += chunk; });
    res.on('end', () => { try { resolve({ status: res.statusCode, json: JSON.parse(body) }); } catch (error) { reject(error); } });
  }).on('error', reject);
});

(async () => {
  await h.bootstrapCharacters(accounts);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  const stateFor = role => saves.characters[users.users[accounts[role].login].id][accounts[role].characterId].state;
  const membership = factionId => ({ version: 1, factionId, joinedAt: Date.now() - 1000, changeAllowedAt: Date.now() + 72 * 3600000, history: [] });

  // Член «Управы» с сырым артефактом Т2 и компонентами для стабилизации Т2.
  const collector = stateFor('trade');
  collector.currentLocationId = 'personalBase';
  collector.serverLocationContext = { locationId: 'personalBase' };
  collector.inventory.silver = 1000;
  collector.inventory.chemicals = 4;
  collector.inventory.electronics = 2;
  collector.inventory.artifactWarmer = 1;
  collector.inventory.artifactVein = 1;
  collector.inventory.artifactBelt2 = 1;
  collector.equipment.artifactBelt = 'artifactBelt2';
  collector.artifactRecords = [
    { id: 'zone_raw_warmer', typeId: 'warmer', itemId: 'artifactWarmer', tier: 2, seed: 'zone:raw:warmer', hot: true, stabilized: false, recordVersion: 2, ownerCharacterId: accounts.trade.characterId },
    { id: 'zone_raw_vein', typeId: 'vein', itemId: 'artifactVein', tier: 1, seed: 'zone:raw:vein', hot: true, stabilized: false, recordVersion: 2, ownerCharacterId: accounts.trade.characterId }
  ];
  collector.artifactSlots = [];
  collector.territoryFaction = membership('uprava');
  const baseModule = require(path.join(__dirname, '..', 'src/server/personal-bases'));
  saves.personalBases ||= {};
  const baseUserId = users.users[accounts.trade.login].id;
  const base = baseModule.createPersonalBase(baseUserId);
  base.rights = { granted: true, outcomeId: 'official', questId: 'personal_aktov_air_rights', grantedAt: Date.now() - 100000 };
  saves.personalBases[baseUserId] = base;

  // Член фракции возвращается к наружному порталу с сохранённым членством.
  const intruder = stateFor('target');
  intruder.currentLocationId = coreHome.id;
  intruder.player = { ...(intruder.player || {}), x: corePortal.x, z: corePortal.z + 2 };
  delete intruder.serverLocationContext;
  intruder.territoryFaction = membership('free_artels');

  // Двое без группы в одной PvE-области — у каждого своя комната.
  for (const role of ['cadence', 'persistence']) {
    const state = stateFor(role);
    state.currentLocationId = 'antHive';
    state.serverLocationContext = { locationId: 'antHive' };
    state.inventory.artifactDetectorMk1 = 1;
    state.equipment.detector = 'artifactDetectorMk1';
  }

  // Нейтральный игрок у портала: здесь не оформляют членство.
  const mercenary = stateFor('untargeted');
  mercenary.territoryFaction = { version: 1, factionId: '', joinedAt: 0, changeAllowedAt: 0, history: [] };
  mercenary.currentLocationId = coreHome.id;
  mercenary.player = { ...(mercenary.player || {}), x: corePortal.x, z: corePortal.z + 2 };
  delete mercenary.serverLocationContext;

  // Пятая фракция вступает у регистратора своего города.
  const recruit = stateFor('legacyMix');
  recruit.currentLocationId = 'secondHaven';
  const registrar = zoneWalk.cityDefinition(recruit.currentLocationId).objects.find(row =>
    row.entity?.service === 'registrar' && row.entity.territoryFactionId === 'seconds');
  assert(registrar?.position, 'Second Haven must have a registrar for the Seconds.');
  recruit.player = { ...recruit.player, x: registrar.position.x, z: registrar.position.z };
  recruit.territoryFaction = { version: 1, factionId: '', joinedAt: 0, changeAllowedAt: 0, history: [] };
  delete recruit.serverLocationContext;

  // Два экипированных персонажа из разных фракций занимают позиции в живом зале.
  for (const [role, faction, x, z] of [['modification', 'uprava', -16, -2], ['strictAp', 'contour', -7, 15]]) {
    const state = stateFor(role);
    state.inventory = {};
    state.itemRuntime = {};
    state.equipment = { armor: 'combatArmor', backpack: 'backpack' };
    h.seedCharacterState(accounts[role], { locationId: 'coreLabCircuit', spawnX: x, spawnZ: z, level: 60,
      special: { str: 8, per: 10, end: 9, cha: 1, int: 6, agi: 10, luck: 8 },
      skillRanks: { lockpick: 100, science: 100, lightWeapons: 100 }, weapon: 'rifle',
      ammoType: 'ammo556', loaded: 5, reserveAmmo: checkLabReset ? 120 : 80,
      carriedItems: [{ id: 'backpack', qty: 1 }, { id: 'combatArmor', qty: 1 },
        { id: 'medkit', qty: checkLabReset || restartDuringLabReset ? 18 : 1 }] }, users, saves);
    state.territoryFaction = membership(faction);
    delete state.progressionLedger;
  }

  // Член «Управы» внутри установки «Объекта Ноль».
  const raider = stateFor('progression');
  raider.currentLocationId = 'coreLabCenterReactor';
  raider.serverLocationContext = { locationId: 'coreLabCenterReactor' };
  raider.territoryFaction = membership('uprava');

  // Двое в прежней комнате публичного события: событие теперь стоит в своей
  // зоне, и оба возвращаются туда — в один её канал.
  for (const role of ['dualPistols', 'equipmentAp']) {
    const visitor = stateFor(role);
    visitor.currentLocationId = 'randomDryBasin';
    visitor.serverLocationContext = {
      locationId: 'randomDryBasin',
      roomId: 'randomDryBasin#pubev_gari_den_1',
      worldZoneId: 'pubev_gari_den_1'
    };
  }

  // Активное публичное событие, чтобы /api/wasteland и /health его показали.
  saves.publicEvents = { version: 1, lastSpawnAt: Date.now(), startedAt: Date.now(), counter: 1, events: {
    pubev_gari_den_1: {
      id: 'pubev_gari_den_1', templateId: 'gari_den', kind: 'monsterLair', displayName: 'Логово Гари', text: '', locationId: 'randomDryBasin',
      encounterId: 'gari_pack', roomId: 'randomDryBasin#pubev_gari_den_1', pvpMode: 'pvpEvent', x: 125, y: 95,
      createdAt: Date.now(), warningAt: Date.now() + 1500000, expiresAt: Date.now() + 1800000, status: 'active', cleared: false,
      chest: { opensAt: 0, claimedAt: 0, claimedBy: '' }, deaths: {}, visits: 0
    }
  } };
  fs.writeFileSync(savesPath, JSON.stringify(saves, null, 2));
  await h.startServer();
  if (restartDuringLabReset) {
    const laboratory = require('../data/locations/coreLabCircuit.json');
    const readActivity = roomId => JSON.parse(fs.readFileSync(savesPath)).pveContainerActivities.activities[roomId + ':' + laboratory.pveActivity.id];
    return await checkRestartDuringLabCooldown(h, [accounts.modification, accounts.strictAp], laboratory, readActivity);
  }

  const request = async (account, event, data) => {
    const response = await h.socketAck(account.socket, event, data);
    assert.equal(response.ok, true, event + ': ' + JSON.stringify(response).slice(0, 8000));
    return response;
  };

  // --- членство и доступ ------------------------------------------------------------
  await h.connectAndJoin(accounts.target);
  assert.equal(accounts.target.join.locationId, coreHome.id, 'A faction member reconnects at the Core exterior zone.');
  const membershipState = await request(accounts.target, 'territoryFactionAction', { action: 'state' });
  assert.equal(membershipState.membership.factionId, 'free_artels');
  assert.equal(membershipState.membership.changeLocked, true, 'The 72-hour change cooldown is reported.');
  // Правила зоны за переходом приходят вместе с самим переходом: клиент
  // предупреждает до входа, а не после прибытия.
  const definitions = await getJson('/api/locations');
  assert.equal(definitions.status, 200);
  for (const id of ['coreBaseUprava', 'coreBaseArtels', 'coreBaseContour', 'coreBaseLeague', 'coreMarket'])
    assert(!Object.hasOwn(definitions.json.locations || {}, id), `${id} is absent from the location catalog`);
  const exterior = (await getJson('/api/locations/' + coreHome.id)).json.location;
  const exteriorPortal = (exterior.transitions || []).find(row => row.to === 'coreZone');
  assert(exteriorPortal && exteriorPortal.targetZoneRules, 'The on-foot portal carries Core PvP rules.');
  assert.equal(exteriorPortal.targetPvpMode, 'pvpBlack');
  assert.equal(exteriorPortal.targetZoneRules.loss, 'all');
  assert.equal(exteriorPortal.targetZoneRules.confirmBeforeEntry, true);
  const returnPortal = (definitions.json.locations.coreZone.transitions || []).find(row => row.to === coreHome.id);
  assert(returnPortal && returnPortal.entryKey === 'entryFromPlace_coreZone', 'Core exits to its exterior entrance.');
  const labDoor = (definitions.json.locations.coreZone.transitions || []).find(row => row.id === 'enter_coreLabSprout');
  assert.equal(labDoor.targetZoneRules.mode, 'pvpBlack', 'A laboratory inherits the rules of the territory.');
  // Ключи — город-сектор: его определение сервер отдаёт по одному, как зону.
  // Из города выходят порталами в проёмах ворот, и каждый несёт правила сектора за ним.
  const keys = (await getJson('/api/locations/settlement')).json.location;
  const keysZone = zoneGraph.zones.find(zone => zone.city === 'settlement');
  const keysGates = (keys.transitions || []).filter(row => row.type === 'zoneGate' && row.crossing === 'portal');
  assert(keysGates.length > 0, 'The city is left through gate portals.');
  for (const gate of keysGates) {
    const sector = zoneById(zoneGraph, keysZone.edges[gate.direction].to);
    assert.equal(gate.to, zoneLocationId(sector));
    assert.equal(gate.targetZoneRules?.mode, sector.mode,
      `The ${gate.direction} gate of a city carries the rules of the sector behind it: ` + JSON.stringify(gate).slice(0, 300));
    assert.equal(gate.targetZoneRules.confirmBeforeEntry, zoneRules(sector.mode).confirmBeforeEntry,
      `The ${gate.direction} gate of a city asks before a harsher sector exactly as its rules say.`);
  }
  // Обратный путь — из сектора в город — ведёт в мирную зону и не спрашивает.
  const besideKeys = (await getJson('/api/locations/' + keysGates[0].to)).json.location;
  const intoKeys = (besideKeys.transitions || []).find(row => row.to === 'settlement');
  assert.equal(intoKeys?.targetZoneRules?.mode, 'peaceful', 'The gate into a city carries its peaceful rules: ' + JSON.stringify(intoKeys || {}).slice(0, 300));
  assert.equal(intoKeys.targetZoneRules.confirmBeforeEntry, false, 'A peaceful transition does not ask.');
  console.log('PASS territory membership on reconnect and transitions');

  // --- городской регистратор и прямой вход ------------------------------------------
  const worldMap = await getJson('/api/world-map');
  const places = (worldMap.json.map?.zones || []).flatMap(zone => zone.places.map(place => place.id));
  assert(places.includes('coreZone'), 'The only visible Core location on the world map is its entrance.');
  for (const baseId of ['coreBaseUprava', 'coreBaseArtels', 'coreBaseContour', 'coreBaseLeague', 'coreMarket']) {
    assert(!places.includes(baseId), `Removed bases stay absent: ${baseId}`);
  }
  await h.connectAndJoin(accounts.untargeted);
  assert.equal(accounts.untargeted.join.locationId, coreHome.id);
  const gateOffer = await h.socketAck(accounts.untargeted.socket, 'territoryFactionAction', { action: 'offer' });
  assert.equal(gateOffer.ok, false, 'The portal does not offer faction contracts.');
  const refused = await h.socketAck(accounts.untargeted.socket, 'changeLocation', { locationId: 'coreZone' });
  assert.equal(refused.ok, false);
  assert.equal(refused.contractRequired, false, 'The portal requires prior city membership, not signing at the gate.');
  const joinAtGate = await h.socketAck(accounts.untargeted.socket, 'territoryFactionAction',
    { action: 'join', factionId: 'seconds', requestId: 'rejected-gate-join' });
  assert.equal(joinAtGate.ok, false);

  await h.connectAndJoin(accounts.legacyMix);
  assert.equal(accounts.legacyMix.join.locationId, 'secondHaven');
  const cityOffer = await request(accounts.legacyMix, 'territoryFactionAction', { action: 'offer' });
  assert.equal(cityOffer.atGate, false);
  assert.equal(cityOffer.contract.factions.length, 5);
  assert.equal(cityOffer.contract.registrarFactionId, 'seconds');
  assert.deepEqual(cityOffer.contract.factions.filter(row => row.canSign).map(row => row.factionId), ['seconds'],
    'Only the local city faction can be signed with this registrar.');
  const joinedSeconds = await request(accounts.legacyMix, 'territoryFactionAction',
    { action: 'join', factionId: 'seconds', requestId: 'city-contract-seconds' });
  assert.equal(joinedSeconds.membership.factionId, 'seconds');
  const wrongCity = await h.socketAck(accounts.legacyMix.socket, 'territoryFactionAction',
    { action: 'join', factionId: 'uprava', requestId: 'wrong-city-join' });
  assert.equal(wrongCity.ok, false);

  const targetPosition = { x: accounts.target.join.self.x, z: accounts.target.join.self.z };
  assert(await zoneWalk.driveTo(h, accounts.target, targetPosition, corePortal.x, corePortal.z, 160), 'Member reaches the exterior Core entrance.');
  const entered = await request(accounts.target, 'changeLocation', { locationId: 'coreZone' });
  assert.equal(entered.locationId, 'coreZone', 'The portal enters the shared PvP scene directly.');
  assert.equal(entered.worldState.pvpMode, 'pvpBlack');
  const inside = { x: entered.self.x, z: entered.self.z };
  assert(await zoneWalk.driveTo(h, accounts.target, inside, 0, 146, 180), 'Member reaches the Core exit.');
  const exited = await request(accounts.target, 'changeLocation', { locationId: coreHome.id });
  assert.equal(exited.locationId, coreHome.id, 'Core exits into the same exterior world zone.');
  const returnPosition = { x: exited.self.x, z: exited.self.z };
  assert(await zoneWalk.driveTo(h, accounts.target, returnPosition, corePortal.x, corePortal.z, 180),
    'The Core exit leaves the player on a traversable approach to the same entrance.');
  console.log('PASS city registrar, five factions, exterior reconnect, direct shared Core portal and return');

  // --- артефакты: скрытые свойства, платная стабилизация, разбор ---------------------------
  await h.connectAndJoin(accounts.trade);
  const self = accounts.trade.join.self;
  const rawWarmer = self.artifactRecords.find(row => row.id === 'zone_raw_warmer');
  assert(rawWarmer && rawWarmer.tier === 2 && rawWarmer.tierColor === '#d8d2c0' && !rawWarmer.revealed, 'A raw artifact shows its tier and colour.');
  assert(!('properties' in rawWarmer) && !('seed' in rawWarmer), 'Hidden properties and the seed never reach the client before stabilization.');
  assert(!JSON.stringify(self).includes('zone:raw:warmer'), 'The seed does not leak anywhere in the player state.');
  const quote = await request(accounts.trade, 'stabilizeArtifact', { recordId: 'zone_raw_warmer', action: 'quote' });
  assert.deepEqual(quote.cost, { silver: 90, items: [{ id: 'chemicals', qty: 2 }, { id: 'electronics', qty: 1 }] }, 'Tier two stabilization price.');
  const stable = await request(accounts.trade, 'stabilizeArtifact', { recordId: 'zone_raw_warmer', requestId: 'zone_stabilize_1' });
  assert(stable.record.revealed && stable.record.properties && stable.record.properties.effects.resistances.fire > 0, 'Stabilization reveals fixed properties.');
  assert.equal(qty(stable.self, 'silver'), 910);
  assert.equal(qty(stable.self, 'chemicals'), 2);
  const replay = await request(accounts.trade, 'stabilizeArtifact', { recordId: 'zone_raw_warmer', requestId: 'zone_stabilize_1' });
  assert(replay.reused && qty(replay.self, 'silver') === 910, 'Replaying the stabilization request does not charge twice.');
  const equip = await request(accounts.trade, 'artifactLoadoutAction', { action: 'preview', recordId: 'zone_raw_warmer' });
  assert(equip.preview && equip.delta && equip.delta.resistances && equip.delta.resistances.fire > 0, 'Preview reports the container delta without equipping.');
  const salvageQuote = await request(accounts.trade, 'salvageArtifact', { recordId: 'zone_raw_vein', action: 'quote' });
  assert.deepEqual(salvageQuote.yields, [{ id: 'chemicals', qty: 1 }]);
  const salvaged = await request(accounts.trade, 'salvageArtifact', { recordId: 'zone_raw_vein', requestId: 'zone_salvage_1' });
  assert.equal(qty(salvaged.self, 'artifactVein'), 0);
  assert.equal(qty(salvaged.self, 'chemicals'), 3);
  const salvageReplay = await request(accounts.trade, 'salvageArtifact', { recordId: 'zone_raw_vein', requestId: 'zone_salvage_1' });
  assert(salvageReplay.reused && qty(salvageReplay.self, 'chemicals') === 3, 'Salvage is idempotent by requestId.');
  console.log('PASS hidden artifact properties, paid stabilization, preview and salvage');

  // --- PvE-область: личные комнаты и следы ------------------------------------------------
  await h.connectAndJoin(accounts.cadence);
  await h.connectAndJoin(accounts.persistence);
  const roomA = accounts.cadence.join.roomId;
  const roomB = accounts.persistence.join.roomId;
  // Логово угодий в единственном экземпляре: двое вошедших порознь
  // оказываются в одной комнате и видят одного и того же главаря.
  assert.equal(roomA, 'antHive#lair', 'A hunting-ground lair is one shared room: ' + roomA);
  assert.equal(roomA, roomB, 'Two visitors of the same lair meet each other, not their own copies.');
  assert.equal(accounts.cadence.join.worldState.pvpMode, 'pve');
  assert.equal(accounts.cadence.join.worldState.pveArea.personal, false);
  // В логове следы не ищут: главарь и так здесь, а встречи живут снаружи.
  const tracks = await h.socketAck(accounts.cadence.socket, 'pveAreaAction', { action: 'searchTracks' });
  assert(!tracks.ok && /логове/.test(tracks.error), 'A lair refuses the tracks hunt: ' + JSON.stringify(tracks));
  // Подделанный roomId больше не уводит в чужую комнату: у логова она одна.
  const forgedRoom = await h.socketAck(accounts.cadence.socket, 'changeLocation', { locationId: 'antHive', roomId: 'antHive#pve_someone_else' });
  assert(!forgedRoom.ok || forgedRoom.roomId === 'antHive#lair', 'A forged room id never opens a room of its own.');
  // Область видна на карте до входа: границы, опасность, обитатели и добыча.
  const wastelandAreas = await getJson('/api/wasteland');
  const areaRows = wastelandAreas.json.pveAreas || [];
  assert.equal(areaRows.length, 5, 'Every persistent PvE area reaches the client: ' + JSON.stringify(areaRows).slice(0, 200));
  const hive = areaRows.find(row => row.locationId === 'antHive');
  assert(hive && hive.radiusPoints > 0 && hive.x > 0 && hive.y > 0, 'The area carries its centre and borders.');
  assert(hive.danger >= 1 && hive.inhabitants.length > 0 && hive.lootCategories.length > 0,
    'The area names its danger, inhabitants and loot categories: ' + JSON.stringify(hive));
  // В логове стоит главарь со свитой — и оба вошедших видят одних и тех же.
  const lairEnemies = accounts.cadence.join.worldState.enemies || [];
  assert(lairEnemies.some(row => String(row.name || '').includes('Пыльник-матка')),
    'The lair must greet its visitors with the mini boss: ' + JSON.stringify(lairEnemies.map(r => r.name)).slice(0, 200));
  assert(lairEnemies.length >= 2 && lairEnemies.length <= 6,
    'A lair holds the boss and its escort, nothing else: ' + JSON.stringify(lairEnemies.map(r => [r.name, r.faction])));
  const lairFactions = new Set(lairEnemies.map(row => String(row.faction || '')));
  assert(lairFactions.size === 1,
    'The lair must not fight itself in front of the player: ' + JSON.stringify([...lairFactions]));
  // Карточка обещает ровно то, что обитатели логова несут на самом деле, и
  // сырьё узлов логова. Раньше она читала таблицы добычи, которые в мире не
  // разыгрываются, и сулила химикаты и электронику там, где с пыльника падает трофей.
  const promised = (hive.rewardPreview || []).map(row => row.id);
  const carried = new Set(lairEnemies.flatMap(row => (row.inventory || []).map(item => item.id)));
  assert(carried.size > 0, 'The inhabitants of the lair carry their drop: ' + JSON.stringify(lairEnemies.map(r => r.inventory)).slice(0, 200));
  const hiveNodes = new Set((accounts.cadence.join.worldState.resources || []).map(row => row.type));
  const { config: tierConfig, itemCatalog, culinaryConfig } = readTieredCatalogs(path.join(__dirname, '..', 'data'));
  const hiveArea = require('../data/kromka/pve-areas.json').areas.find(area => area.locationId === hive.locationId);
  const hiveTier = zoneOfPlace(zoneGraph, hive.locationId).difficulty;
  const packDrops = new Set(hiveArea.packs.flatMap(pack =>
    trophyLoot(culinaryConfig, pack.creatureTypeId, hiveTier).map(item => item.id)));
  const hiveRaw = new Set(tierConfig.families.filter(family => hiveNodes.has(family.resourceType))
    .flatMap(family => family.raw.ids));
  assert([...carried].every(id => promised.includes(id)),
    'The hive card promises every drop of its inhabitants: ' + JSON.stringify({ promised, carried: [...carried] }));
  assert([...packDrops].every(id => promised.includes(id)) && promised.every(id => packDrops.has(id) || hiveRaw.has(id)),
    'The hive card must describe the drops of its encounter packs and the raw of its nodes: ' + JSON.stringify({ promised, nodes: [...hiveNodes] }));
  // Депо держат люди: с них падают марки и останки снаряжения (само снаряжение
  // с трупа не падает), а узлы в депо дают сырьё тира его зоны.
  const depot = areaRows.find(row => row.locationId === 'oldDepot');
  const depotTier = zoneOfPlace(zoneGraph, 'oldDepot').difficulty;
  const depotRaw = new Set(tierConfig.families.map(family => family.raw.ids[depotTier - 1]));
  const depotIds = depot.rewardPreview.map(row => row.id);
  assert.deepEqual(depotIds.slice(0, 3), ['silver', 'weaponParts', 'ore'],
    'The depot card names marks and gear remains first: ' + JSON.stringify(depot.rewardPreview));
  assert(depotIds.some(id => depotRaw.has(id)) && depotIds.slice(3).every(id => depotRaw.has(id)),
    `The depot card names the T${depotTier} raw of its nodes: ` + JSON.stringify(depot.rewardPreview));
  const itemsById = new Map(itemCatalog.items.map(item => [item.id, item]));
  for (const area of areaRows) {
    assert(area.rewardPreview.length > 0, `${area.id}: the card previews a reward`);
    for (const reward of area.rewardPreview) {
      const item = itemsById.get(reward.id);
      assert(item, `${area.id}: reward ${reward.id} must exist in the inventory catalog`);
      assert.equal(reward.name, item.name, `${area.id}: reward ${reward.id} must use its inventory name`);
      assert(!['weapons', 'armor', 'tools', 'artifacts'].includes(item.category),
        `${area.id}: the card promises ${reward.id}, but gear comes from player crafting only`);
    }
  }
  console.log('PASS one shared lair with its boss and escort, tracks and areas on the world map, cards promise the real drop');
  console.log('PASS oldDepot PvE rewards match the inventory catalog and zone tier:', depotIds.join(', '));

  // --- аванпосты, публичные события, здоровье -------------------------------------------------
  const territory = await request(accounts.trade, 'requestTerritoryState', {});
  assert.equal(territory.territory.outposts.length, 0, 'The shared Core scene has no internal outposts.');
  assert(Array.isArray(territory.catalog.factions) && territory.catalog.factions.length === 5, 'Core membership covers all five city factions.');
  const wasteland = await getJson('/api/wasteland');
  assert.equal(wasteland.status, 200);
  assert.equal(wasteland.json.publicEvents.length, 1);
  assert.equal(wasteland.json.publicEvents[0].id, 'pubev_gari_den_1');
  assert(!('deaths' in wasteland.json.publicEvents[0]), 'Public event projections stay public.');
  assert(wasteland.json.publicEvents[0].worldZoneId === 'pubev_gari_den_1' && wasteland.json.publicEvents[0].radius > 0
    && wasteland.json.publicEvents[0].x === 125 && wasteland.json.publicEvents[0].y === 95, 'The event carries its world-map zone id and point for travel.');
  const health = await getJson('/health');
  assert.equal(health.status, 200);
  assert.equal(health.json.kromka?.publicEvents ?? health.json.operations?.publicEvents ?? health.json.publicEvents, 1, '/health counts public events: ' + JSON.stringify(health.json).slice(0, 300));
  // Сценарий события: опасность и мини-босс доходят до клиента.
  const eventRow = (wasteland.json.publicEvents || [])[0];
  assert(eventRow && eventRow.danger >= 1, 'The event carries its danger: ' + JSON.stringify(eventRow).slice(0, 200));
  assert(eventRow.boss && eventRow.boss.displayName, 'The event names its mini boss: ' + JSON.stringify(eventRow.boss));
  // Событие стоит в своей зоне — общая реальность: игроки, сохранённые в его
  // прежней комнате, возвращаются в эту зону, в один её канал, к одним врагам.
  assert(eventRow.roomId && !eventRow.roomId.includes('#'), 'The event stands in a zone of the world: ' + eventRow.roomId);
  await h.connectAndJoin(accounts.dualPistols);
  await h.connectAndJoin(accounts.equipmentAp);
  assert.equal(accounts.dualPistols.join.roomId, eventRow.roomId,
    'A visitor saved in the old event room lands in the zone of the event: ' + accounts.dualPistols.join.roomId);
  assert.equal(accounts.equipmentAp.join.roomId, accounts.dualPistols.join.roomId,
    'Both visitors share one channel of the zone.');
  const firstEnemies = (accounts.dualPistols.join.worldState.enemies || []).map(row => row.id).sort();
  const secondEnemies = (accounts.equipmentAp.join.worldState.enemies || []).map(row => row.id).sort();
  assert.deepEqual(secondEnemies, firstEnemies, 'Both visitors see the same enemies, not personal copies.');
  const firstEvent = accounts.dualPistols.join.worldState.publicEvent;
  const secondEvent = accounts.equipmentAp.join.worldState.publicEvent;
  assert(firstEvent && firstEvent.id === 'pubev_gari_den_1', 'The room carries the event: ' + JSON.stringify(firstEvent || {}).slice(0, 200));
  assert.equal(secondEvent?.id, firstEvent.id, 'The event state is shared by the room.');
  assert.equal(secondEvent?.cleared, firstEvent.cleared, 'Clearing the lair is a shared goal.');
  console.log('PASS two players saved in an old event room return into the zone of the event, one channel for both');

  console.log('PASS outposts, public events and health');

  // --- мировой босс -----------------------------------------------------------------------------
  await h.connectAndJoin(accounts.progression);
  assert.equal(accounts.progression.join.locationId, 'coreLabCenterReactor', 'A faction member enters the installation.');
  const boss = accounts.progression.join.worldState.worldBoss;
  assert(boss && boss.phase === 'shielded' && boss.nodesTotal === 4 && boss.nodesAlive === 4, 'The Custodian starts shielded by four nodes: ' + JSON.stringify(boss));
  console.log('PASS world boss snapshot');

  // --- зал боковой лаборатории -------------------------------------------------------------------
  await h.connectAndJoin(accounts.modification);
  assert.equal(accounts.modification.join.locationId, 'coreLabCircuit', 'A faction member enters the side laboratory.');
  const hall = accounts.modification.join.worldState.labHall;
  assert(hall && hall.meterLabel === 'Перегрузка' && hall.hazardName && hall.nodes.length === 2,
    'The hall snapshot carries its meter, hazard and nodes: ' + JSON.stringify(hall).slice(0, 300));
  assert(hall.sectors.length >= 1 && hall.sectors.every(row => Number.isFinite(row.x) && Number.isFinite(row.z)),
    'The snapshot names the sectors that will burn.');
  assert(!('seed' in hall), 'The hall snapshot stays public.');
  const unknownNode = await h.socketAck(accounts.modification.socket, 'labNodeAction', { nodeId: 'node_zzz' });
  assert(!unknownNode.ok && /узл/i.test(unknownNode.error), 'An unknown node is refused: ' + JSON.stringify(unknownNode));
  // Узел работает только вблизи: от точки прибытия щиты недосягаемы.
  const farNode = await h.socketAck(accounts.modification.socket, 'labNodeAction', { nodeId: 'node_a' });
  assert(!farNode.ok && /Подойдите/i.test(farNode.error), 'A distant node is refused: ' + JSON.stringify(farNode));
  const otherHall = await h.socketAck(accounts.progression.socket, 'labNodeAction', { nodeId: 'node_a' });
  assert(!otherHall.ok, 'The installation has no hall nodes: ' + JSON.stringify(otherHall));
  // Внутренняя часть опаснее внешней: за герметичной секцией стоят те же
  // виды, но откормленные, и сервер выдаёт им авторские характеристики.
  const labEnemies = accounts.modification.join.worldState.enemies || [];
  const byName = name => labEnemies.filter(row => String(row.name || '') === name);
  // Обычный слухач лаборатории — слухач её тира (Сердцевина — тир 5, data/kromka/tiers.json).
  const listenerHp = Math.round(54 * enemyTierScale(tierConfig, 'listener', tierConfig.locationTiers.coreLabCircuit).hp);
  assert(byName('Слухач').length && byName('Слухач').every(row => row.maxHp === listenerHp),
    `The outer guards keep the ordinary stats of their kind at the lab tier (${listenerHp}): `
    + JSON.stringify(byName('Слухач').map(row => row.maxHp)));
  assert(byName('Складень').some(row => row.maxHp === 252), 'The inner guard is fed up on health: '
    + JSON.stringify(byName('Складень').map(row => row.maxHp)));
  assert(byName('Выжженный').some(row => row.maxHp === 87), 'The second inner guard is reinforced too: '
    + JSON.stringify(byName('Выжженный').map(row => row.maxHp)));
  // Лаборатория — общая реальность: второй игрок, пусть даже из другой
  // фракции, попадает в ту же комнату и видит те же контейнеры.
  await h.connectAndJoin(accounts.strictAp);
  assert.equal(accounts.strictAp.join.locationId, 'coreLabCircuit');
  assert.equal(accounts.strictAp.join.roomId, accounts.modification.join.roomId,
    'Two players share one laboratory room: ' + accounts.strictAp.join.roomId + ' vs ' + accounts.modification.join.roomId);
  const laboratory = require('../data/locations/coreLabCircuit.json');
  const labVaultIds = laboratory.containers.filter(row => row.rewardGate === 'locationClear').map(row => row.id).sort();
  assert(labVaultIds.length >= 3, 'The laboratory has three clearance rewards.');
  const labVaults = account => account.join.worldState.containers.filter(row => labVaultIds.includes(row.defId));
  const labPlayers = [accounts.modification, accounts.strictAp];
  for (const player of labPlayers) assert.deepEqual(labVaults(player), [], 'The guards still protect the laboratory safes.');
  assert.equal(accounts.strictAp.join.worldState.labHall?.roomId, accounts.modification.join.worldState.labHall?.roomId,
    'The hall threat is shared by the room, not owned by a player.');
  console.log('PASS laboratory hall snapshot, node range, the dangerous inner section and the shared room');
  const firingPositions = labPlayers.map(player => ({ x: player.join.self.x, z: player.join.self.z }));
  const first = await clearLaboratory(h, labPlayers, laboratory);
  if (checkLabReset) {
    const sourceId = accounts.modification.join.roomId + ':' + laboratory.pveActivity.id;
    const readActivity = () => JSON.parse(fs.readFileSync(savesPath)).pveContainerActivities.activities[sourceId];
    const activity = readActivity();
    await claimInnerLabSafes(h, labPlayers, laboratory);
    await returnToLabFiringPositions(h, labPlayers, laboratory, activity.resetAt, firingPositions);
    await waitForLabReset(h, labPlayers, laboratory, first, activity);
    const next = readActivity();
    assert.equal(next.cycle, activity.cycle + 1);
    assert.notEqual(next.eventId, activity.eventId);
    assert.equal(next.completedAt, null);
    await clearLaboratory(h, labPlayers, laboratory);
    await claimInnerLabSafes(h, labPlayers, laboratory);
    const completed = readActivity();
    assert.equal(completed.eventId, next.eventId);
    assert.deepEqual(completed.defeatedIds, completed.requiredIds);
    assert.deepEqual(completed.participantIds, labPlayers.map(player => player.characterId).sort());
    console.log('PASS lab cycles', activity.cycle, 'and', completed.cycle, 'cleared; all three shared rewards claimed once in each cycle');
    return;
  }

  // --- награда побеждённого босса переживает перезапуск -------------------------------------------
  for (const account of Object.values(accounts)) h.closeSocket(account);
  await h.stopServer();
  const restartSaves = JSON.parse(fs.readFileSync(savesPath));
  const activity = restartSaves.pveContainerActivities.activities[accounts.modification.join.roomId + ':' + laboratory.pveActivity.id];
  assert(activity?.completedAt, 'Player combat must complete the saved laboratory activity.');
  assert.deepEqual(activity.defeatedIds, activity.requiredIds, 'Every required guard death must be committed.');
  assert.deepEqual(activity.participantIds, labPlayers.map(player => player.characterId).sort());
  const defeatedAt = Date.now() - 60000;
  restartSaves.worldBosses = {
    zeroCustodian: {
      bossId: 'zeroCustodian', defeatedAt, respawnAt: defeatedAt + 5400000, kills: 1,
      // Один сейф уже обобрали, второй так и остался нетронутым.
      reward: { unlockedAt: defeatedAt, claimed: ['boss_vault_a'] }
    }
  };
  fs.writeFileSync(savesPath, JSON.stringify(restartSaves, null, 2));
  await h.startServer();
  await h.connectAndJoin(accounts.progression);
  const afterRestart = accounts.progression.join.worldState;
  assert.equal(afterRestart.worldBoss.phase, 'defeated', 'The defeated boss stays defeated after a restart.');
  const vaults = Object.fromEntries((afterRestart.containers || [])
    .filter(row => String(row.defId || '').startsWith('boss_vault'))
    .map(row => [row.defId, row]));
  assert(vaults.boss_vault_a && vaults.boss_vault_b, 'The installation keeps both reward containers: ' + JSON.stringify(Object.keys(vaults)));
  assert.equal(vaults.boss_vault_a.locked, true, 'The looted reward does not open a second time.');
  assert.equal(vaults.boss_vault_b.locked, false, 'The untouched reward waits for its owner after the restart.');
  assert.equal(vaults.boss_vault_b.terminalLocked, false, 'The untouched reward is not held by the terminal either.');
  assert(vaults.boss_vault_b.empty === false, 'The restored reward is not empty: ' + JSON.stringify(vaults.boss_vault_b).slice(0, 200));
  console.log('PASS the untouched boss reward survives a restart');
  for (const player of labPlayers) {
    await h.connectAndJoin(player);
    const safes = labVaults(player);
    assert.deepEqual(safes.map(row => row.defId).sort(), labVaultIds.filter(id => id !== first.claimedVault),
      'The claimed safe stays gone when the server restarts.');
    assert(safes.every(row => row.personal === false), 'Clearance rewards are shared.');
  }
  assert.deepEqual(labVaults(accounts.modification).map(row => row.id).sort(), labVaults(accounts.strictAp).map(row => row.id).sort());
  console.log('PASS both players see the same two remaining laboratory safes after restart');
  await claimInnerLabSafes(h, labPlayers, laboratory);
})().catch(error => {
  console.error(error.stack);
  const logs = h.serverLogs().trim();
  if (logs) console.error(logs.slice(-5000));
  process.exitCode = 1;
}).finally(async () => {
  for (const account of Object.values(accounts)) h.closeSocket(account);
  await h.stopServer();
  h.cleanupSync();
});
