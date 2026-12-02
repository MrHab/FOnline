#!/usr/bin/env node
'use strict';

// Opt-in actual Unity + authoritative server journey. Run with Node.js 22 and
// an already open, saved unity-client/Wasteland editor. Never uses port 3000.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { readTieredCatalogs } = require('../src/server/kromka-tiers');
const { initialKromkaOnboarding } = require('../src/server/kromka-onboarding');
const { cityDefinition, cityWorld, world } = require('./lib/zone-walk');
const { fastTravelReadiness, normalizeFastTravelRules } = require('../src/server/fast-travel');
const { zoneRoadRoute, pointAlongZoneRoad } = require('../src/server/zone-road-route');
const { createLocationCollision, circleBlockerPenalty } = require('../src/server/location-collision');
const h = require('./check-combat-runtime');
const root = path.resolve(__dirname, '..');
const client = path.join(root, 'unity-client');
const library = path.join(client, 'Library');
const runId = `run_${Date.now().toString(36)}`;
const output = path.join(library, 'ConnectedEconomyJourney', runId);
const requestFile = path.join(library, 'roa-connected-economy-request.json');
const gateFile = path.join(library, 'roa-agent-request.json');
const gateResponse = path.join(library, 'roa-agent-response.json');
const cancelFile = path.join(library, 'roa-connected-economy-cancel.json');
const allStages = ['broker', 'caravan', 'kitchenBid', 'kitchen', 'cache', 'cacheReplay', 'pve', 'worldMap'];
// Guide is opt-in: its empty-pack fixture must not alter existing economy stage defaults.
const allowedStages = [...allStages, 'guide', 'onboardingFirstStep'];
const stages = (process.argv.find(arg => arg.startsWith('--stages='))?.split('=')[1] || allStages.join(',')).split(',');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const write = (file, value) => { fs.mkdirSync(path.dirname(file), { recursive: true }); fs.writeFileSync(file, JSON.stringify(value), 'utf8'); };
const file = name => path.join(h.DATA_DIR, name);
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
const catalogs = readTieredCatalogs(path.join(root, 'data'));
const onboarding = read(path.join(root, 'data/kromka/onboarding.json'));
const city = cityDefinition('settlement');
const brokers = city.objects.filter(row => row.entity?.service === 'blackMarket');
assert.equal(brokers.length, 1, 'The journey requires one authored black-market broker');
const broker = brokers[0];
const brokerApproach = serviceApproach(city, broker);
const plot = city.cityPlan.plots.find(row => row.open && row.district === 'workshop');
const board = city.objects.find(row => row.interactive?.kind === 'plotBoard' && row.interactive.plotId === plot.id);
const recipe = catalogs.recipeCatalog.recipes.find(row => row.output?.id === 'meal_rat' && row.station === 'cooking_station');
const weaponId = 'ui_assaultRifle_journey_sale';
let account, ownedRequest = false, pendingStage = '';
const results = [];

function setLocation(store, users, locationId, point) {
  const uid = users.users[account.login].id;
  const row = store.characters[uid][account.characterId], state = row.state;
  state.currentLocationId = locationId;
  state.serverLocationContext = { locationId };
  state.globalMap = { ...(state.globalMap || {}), onWorldMap: false };
  state.player = { ...state.player, x: point.x, z: point.z, dead: false, hp: state.player.maxHp };
  row.summary = { ...row.summary, locationId };
  // All placements happen while this isolated server is stopped. They are
  // fixture setup, never evidence that the client walked between locations.
  return state;
}

function beside(definition, row) {
  const point = row.sceneVisual ? row : { x: (row.tx - definition.map.width / 4 + .5) * 2,
    z: (row.tz - definition.map.depth / 4 + .5) * 2 };
  const collision = createLocationCollision({ tile: 2 });
  const blockers = definition.objects.flatMap(object => collision.locationObjectBlockers(object));
  for (const [dx, dz] of [[1.5, 0], [-1.5, 0], [0, 1.5], [0, -1.5], [2, 0], [-2, 0]]) {
    const at = { x: point.x + dx, z: point.z + dz };
    if (!blockers.some(blocker => circleBlockerPenalty(at.x, at.z, .6, blocker) > 0)) return at;
  }
  throw new Error('No safe authored cache interaction fixture point');
}

function serviceApproach(definition, row) {
  const point = row.position;
  assert(point && Number.isFinite(point.x) && Number.isFinite(point.z), 'Authored broker position is missing');
  const collision = createLocationCollision({ tile: 2 });
  const blockers = definition.objects.flatMap(object => collision.locationObjectBlockers(object));
  // This is an offline opening fixture, not evidence of crossing the town.
  // Start six metres from the CURRENT authored broker, outside interaction
  // range but within ordinary perception. OpenActor still requires a visible
  // public snapshot, actual movement, a real interaction and server trade ACK.
  // The old (-31,27.5) fixture was 27m from the relocated broker and could never
  // pass its visibility prerequisite while standing still on the shoreline.
  for (const [dx, dz] of [[-6, 0], [6, 0], [0, -6], [0, 6]]) {
    let clear = true;
    // Check the player's corridor to the unchanged MoveNear radius. Actual
    // Unity collision, fog and server LOS remain acceptance requirements.
    for (let distance = 6; distance >= 2.5; distance -= .25) {
      const x = point.x + dx * distance / 6, z = point.z + dz * distance / 6;
      if (Math.abs(x) + .6 >= definition.map.width / 2 || Math.abs(z) + .6 >= definition.map.depth / 2
        || blockers.some(blocker => circleBlockerPenalty(x, z, .6, blocker) > 0)) { clear = false; break; }
    }
    if (clear) return { x: point.x + dx, z: point.z + dz };
  }
  throw new Error('No unobstructed opening fixture six metres from the authored broker');
}

function guideOpeningFixture() {
  // This is the CURRENT existing server dispatcher, not an added authored NPC.
  // serverSpawnFastTravelDispatcher uses cityPlan.dispatcher + (3,2) tiles.
  const dispatcher = city.cityPlan?.dispatcher;
  assert(dispatcher && Number.isFinite(dispatcher.tx) && Number.isFinite(dispatcher.tz),
    'Current settlement dispatcher anchor is missing');
  const anchor = cityWorld('settlement', { tx: dispatcher.tx + 3, tz: dispatcher.tz + 2 });
  const collision = createLocationCollision({ tile: 2 });
  const blockers = city.objects.flatMap(row => collision.locationObjectBlockers(row));
  for (const [dx, dz] of [[-6, 0], [6, 0], [0, -6], [0, 6]]) {
    let clear = true;
    for (let distance = 6; distance >= 2.5; distance -= .25) {
      const x = anchor.x + dx * distance / 6, z = anchor.z + dz * distance / 6;
      if (Math.abs(x) + .6 >= city.map.width / 2 || Math.abs(z) + .6 >= city.map.depth / 2
        || blockers.some(blocker => circleBlockerPenalty(x, z, .6, blocker) > 0)) { clear = false; break; }
    }
    if (clear) return { anchor, approach: { x: anchor.x + dx, z: anchor.z + dz } };
  }
  throw new Error('No collision-free six-metre opening approach to the current settlement dispatcher');
}

async function setup() {
  assert.equal(Number(process.versions.node.split('.')[0]), 22, 'Use Node.js 22');
  assert(stages.length && stages.every(stage => allowedStages.includes(stage)), 'Unknown journey stage');
  assert(!stages.includes('onboardingFirstStep') || stages.length === 1,
    'Fresh onboarding must run alone: never reseed an economy character or reuse prior progression.');
  assert(!stages.includes('guide') || stages[stages.length - 1] === 'guide',
    'The empty-pack guide stage must be last; do not erase a later economy fixture.');
  assert(!fs.existsSync(requestFile) && !fs.existsSync(gateFile), 'Another Unity gate/journey request is pending');
  assert(!process.env.COMBAT_RUNTIME_PORT || process.env.COMBAT_RUNTIME_PORT === '0', 'This runner must use a random port');
  process.env.COMBAT_RUNTIME_PORT = '0';
  process.env.DEV_API_MODE = 'disabled'; delete process.env.DEV_ADMIN_TOKEN;
  process.env.KROMKA_WEATHER = 'clear';
  process.env.KROMKA_TEST_SHIFT_EPOCH_MS = String(Date.now());
  const ecology = read(path.join(root, 'data/kromka/danger-ecology.json'));
  const species = structuredClone(ecology.species.find(row => row.id === 'city_caravan'));
  species.travel.count = 0; species.aggression = 0;
  const quietEcology = { tickSeconds: 1, maxGroups: 2, woundHealPerMinute: 0,
    lairs: { capacity: { pve: 0, pvp: 0, pvpFullDrop: 0, pvpBlack: 0 } },
    roam: { restMinutes: [60, 60], stepSeconds: [3600, 3600], huntStepSeconds: [3600, 3600], senseSeconds: 3600, radius: 1, clashPerMinute: 0 },
    species: [species] };
  write(file('fixtures/danger-ecology-catalog.json'), quietEcology);
  process.env.KROMKA_DANGER_ECOLOGY_FILE = file('fixtures/danger-ecology-catalog.json');
  const alife = read(path.join(root, 'data/kromka/open-world-alife.json'));
  alife.lairAnchors = []; alife.huntingGrounds = []; alife.outposts = []; alife.anomalyRoutes = [];
  write(file('fixtures/open-world-alife.json'), alife);
  process.env.KROMKA_OPEN_WORLD_ALIFE_FILE = file('fixtures/open-world-alife.json');
  await h.startServer();
  account = await h.registerAccount('unityjourney', Date.now().toString(36)); account.name = 'Проверка';
  await h.connectAndJoin(account); h.closeSocket(account); await pause(300); await h.stopServer();
  const users = read(file('users.json')), saves = read(file('saves.json'));
  if (stages[0] === 'onboardingFirstStep') {
    // Account/character creation above used ordinary register and Socket.IO
    // join. Preserve that server-created spawn, equipment, wallet and progress.
    const uid = users.users[account.login].id;
    const state = saves.characters[uid][account.characterId].state;
    assertFreshOnboarding(account.join.self.kromkaOnboarding, false);
    assertFreshOnboarding(state.kromkaOnboarding, false);
    assert.equal(account.join.locationId, onboarding.tutorialLocationId);
    assert.equal(state.currentLocationId, onboarding.tutorialLocationId);
    write(path.join(output, 'fresh-opening.json'), { status: 'SERVER_CREATED_FRESH_OPENING',
      locationId: state.currentLocationId, onboarding: state.kromkaOnboarding,
      declaredFixture: 'Disposable actual register/join; no seedCharacterState, location placement, item endowment or completed onboarding assignment.' });
    return;
  }
  h.seedCharacterState(account, { locationId: 'settlement', spawnX: brokerApproach.x, spawnZ: brokerApproach.z,
    level: 6, special: { str: 10, per: 8, end: 10, cha: 7, int: 8, agi: 10, luck: 5 },
    skillRanks: { repair: 100, lightWeapons: 100, science: 100 },
    weapon: 'rifle', weaponRuntimeId: 'ui_rifle_journey_combat', ammoType: 'ammo556', loaded: 5, reserveAmmo: 60,
    additionalWeapons: [{ baseId: 'assaultRifle', runtimeId: weaponId, loaded: 7 }],
    carriedItems: [{ id: 'repairKit', qty: 2 }, { id: 'trophy', qty: 10 }] }, users, saves);
  const uid = users.users[account.login].id, state = saves.characters[uid][account.characterId].state;
  state.kromkaOnboarding = { ...initialKromkaOnboarding(onboarding), phase: 'complete', missionCompleted: true, tutorialCompleted: true };
  state.itemRuntime[weaponId].condition = 95;
  state.itemRuntime[weaponId].weaponMods = { scope: 'scope_reflex' };
  delete state.inventory.silver;
  saves.accounts[uid].marks = 2000;
  for (const [id, amount] of Object.entries(recipe.inputs)) state.inventory[id] = (state.inventory[id] || 0) + amount;
  const economy = read(path.join(root, 'data/kromka/economy.json'));
  for (const [id, amount] of Object.entries(economy.plots.stationCosts.cooking_station)) state.inventory[id] = (state.inventory[id] || 0) + amount;
  state.player.hp = state.player.maxHp - 40;
  saves.blackMarket.treasury = 20_000;
  saves.blackMarket.orders.assaultRifle = { requested: 10, multiplier: 1, rate: 0, lastAt: Date.now(), sampledAt: Date.now() };
  saves.blackMarket.orders.trophy = { requested: 100, multiplier: 1, rate: 0, purpose: 'sink', demandAt: Date.now(), lastAt: Date.now(), sampledAt: Date.now() };
  saves.blackMarket.stock.medkit = [{ qty: 10, c: 100, t: Date.now(), source: 'journey-opening-fixture' }];
  for (const id of ['scrap', 'electronics', 'ammoParts'])
    saves.blackMarket.stock[id] = [{ qty: 20, c: 100, t: Date.now(), source: 'journey-opening-fixture' }];
  delete saves.blackMarket.stock.assaultRifle;
  // Opening funds/items are declared fixture endowments before the measured
  // ledger activation. Later stages keep that ledger and actual transaction data.
  delete saves.monetaryLedger; delete saves.ephemeralMonetaryCustody; delete saves.economyObservation;
  for (const [token, session] of Object.entries(users.sessions || {})) if (session.login === account.login) delete users.sessions[token];
  write(file('users.json'), users); write(file('saves.json'), saves);
}

function prepareStage(stage) {
  const users = read(file('users.json')), saves = read(file('saves.json'));
  const uid = users.users[account.login].id;
  const spec = { stage, characterId: account.characterId, weaponRuntimeId: weaponId,
    weaponBaseId: 'assaultRifle', recipeId: recipe.id };
  if (stage === 'onboardingFirstStep') {
    const state = saves.characters[uid][account.characterId].state;
    assertFreshOnboarding(state.kromkaOnboarding, false);
    assert.equal(state.currentLocationId, onboarding.tutorialLocationId);
    const first = onboarding.tutorial.steps[0];
    assert.equal(first.id, 'contract'); assert.equal(first.action, 'sign_contract');
    assert.equal(first.npcId, 'yard_contract_clerk');
    assert.equal(onboarding.tutorial.steps[1].id, 'inspection');
    assert(typeof account.deviceId === 'string' && account.deviceId.trim()
      && account.deviceId.startsWith('combat_device_unityjourney_'), 'Owned fixture device ID is missing');
    spec.fixtureDeviceId = account.deviceId;
    spec.onboardingStep = { id: first.id, action: first.action, npcId: first.npcId,
      title: first.title, button: first.button };
    spec.openingFixture = { kind: 'fresh-server-created-character', locationId: state.currentLocationId,
      progressSeeded: false, positionSeeded: false, inventorySeeded: false,
      serverCreatedOpening: { x: account.join.x, z: account.join.z },
      environmentalFixture: 'Existing isolated runner quiet ecology and test storm clock only.',
      scope: 'Only token/lease cleanup below; actual initial spawn, walking, dialogue, UI callback and progression stay authoritative.' };
    spec.onboardingCoverage = { status: 'NOT_RUN', fullTutorial: 'NOT_RUN', fullPrologue: 'NOT_RUN',
      tutorial: Object.fromEntries(onboarding.tutorial.steps.map(step => [step.id, 'NOT_RUN'])),
      firstMission: Object.fromEntries(onboarding.firstMission.steps.map(step => [step.id, 'NOT_RUN'])),
      limits: ['One mandatory UI step only; contract -> inspection is partial progress, not completed tutorial/prologue.',
        'Render captures cover desktop/mobile landscape. Native pointer dispatch uses the requested runtime input role; run once normally and once with --force-mobile for both roles.',
        'This does not certify all 52 quest playthroughs, tutorial practice mechanics or visual/touch accessibility acceptance.'] };
  }
  if (stage === 'broker') {
    setLocation(saves, users, 'settlement', brokerApproach);
    spec.openingFixture = { kind: 'offline-authored-service-approach', npcId: broker.id,
      authoredPosition: { x: broker.position.x, z: broker.position.z }, playerPosition: brokerApproach,
      distance: Math.hypot(brokerApproach.x - broker.position.x, brokerApproach.z - broker.position.z),
      scope: 'Nearby opening only; earlier town travel is not covered. Visibility, movement and interaction are unchanged actual-client gates.' };
  }
  if (stage === 'guide') {
    const opening = guideOpeningFixture();
    const state = setLocation(saves, users, 'settlement', opening.approach);
    const before = { inventory: structuredClone(state.inventory || {}), equipment: structuredClone(state.equipment || {}) };
    // Disposable stopped-server fixture only. The live server independently
    // re-evaluates readiness after the actual actor interaction.
    state.inventory = {};
    state.equipment = Object.fromEntries(Object.keys(state.equipment || {}).map(slot => [slot, '']));
    Object.assign(state.equipment, { weapon: 'fists', offhand: '', armor: '', helmet: '', boots: '',
      backpack: '', detector: '', artifactBelt: '', vehicle: '' });
    state.itemRuntime = {};
    state.lastCombatActionAt = 0; state.lastServerDamageAt = 0;
    const rules = normalizeFastTravelRules(read(path.join(root, 'data/kromka/economy.json')).fastTravel);
    assert.equal(fastTravelReadiness({ rules, now: Date.now(), lastCombatAt: 0,
      equipment: Object.entries(state.equipment).filter(([, id]) => id && id !== 'fists')
        .map(([slot, id]) => ({ slot, id })),
      cargo: Object.entries(state.inventory).filter(([id, qty]) => id !== 'silver' && qty > 0)
        .map(([id, qty]) => ({ id, qty })) }), '', 'Guide opening fixture is not light-travel ready');
    spec.openingFixture = { kind: 'offline-existing-dispatcher-approach', service: 'fastTravel',
      source: 'Current cityPlan.dispatcher + (3,2), same as serverSpawnFastTravelDispatcher',
      dispatcherAnchor: opening.anchor, playerPosition: opening.approach,
      declaredEmptyPack: true, declaredNoGearExceptFists: true,
      removedInventoryKinds: Object.keys(before.inventory).length,
      removedEquipmentSlots: Object.values(before.equipment).filter(id => id && id !== 'fists').length,
      scope: 'Stopped disposable DATA_DIR only; real visibility, walking, movement ACK, interaction/list, UI click and server transfer remain required.' };
  }
  if (stage === 'caravan') {
    const definition = read(path.join(root, 'data/zones/authored/z_09_11.json'));
    const road = zoneRoadRoute(definition.zone.nav, definition.entryFromSouth, 'gate_north');
    const at = pointAlongZoneRoad(road, .5), now = Date.now();
    // Materialization intentionally keeps mobile groups 12 metres from a
    // present player. Approach along the real road rather than block its spawn.
    const approach = world(pointAlongZoneRoad(road, .55));
    assert(Math.hypot(approach.x - world(at).x, approach.z - world(at).z) > 12);
    setLocation(saves, users, definition.id, approach);
    write(file('danger-ecology.json'), { version: 1, nextId: 9001, groups: [{
      id: 'g9000', speciesId: 'city_caravan', lairId: '', sx: 9, sy: 11,
      members: [{ id: 'm1', type: 'caravaneer', spec: 0, hp: 60, maxHp: 60 },
        { id: 'm2', type: 'caravan_guard', spec: 1, hp: 60, maxHp: 60 }],
      state: 'travel', restUntil: 0, nextStepAt: now + 3600000, stepStartedAt: now - 3600000,
      size0: 2, bornAt: now - 60000, home: 'caravanCamp', dest: 'secondHaven',
      route: [{ sx: 9, sy: 12 }, { sx: 9, sy: 11 }, { sx: 9, sy: 10 }], routeIndex: 1 }] });
  }
  if (stage === 'kitchenBid' || stage === 'kitchen') {
    setLocation(saves, users, 'settlement', { x: board.position.x + 1.6, z: board.position.z });
    spec.plotId = `settlement__${plot.id}`;
    if (stage === 'kitchen') {
      const savedPlot = saves.craftingPlots?.plots?.[spec.plotId];
      assert(savedPlot?.bid?.characterId === account.characterId || savedPlot?.bid?.bidderCharacterId === account.characterId,
        'Run the actual kitchenBid stage before kitchen construction');
      savedPlot.auctionEndsAt = Date.now() - 1000;
      spec.fixtureClock = 'Offline isolated auction deadline advanced after the actual UI bid.';
    }
  }
  if (stage === 'cache' || stage === 'cacheReplay') {
    const core = read(path.join(root, 'data/locations/coreZone.json'));
    const cache = core.containers.find(row => row.id === 'outskirts_cache_2');
    const state = setLocation(saves, users, core.id, beside(core, cache)); spec.cacheId = cache.id;
    state.territoryFaction = { version: 1, factionId: 'uprava', joinedAt: Date.now() - 1000,
      changeAllowedAt: Date.now() + 72 * 3600000, history: [] };
    spec.membershipFixture = 'Offline declared membership required by the authored Core entry; registrar travel is not covered.';
  }
  if (stage === 'pve') {
    const arena = read(path.join(root, 'data/locations/oldDepot.json'));
    arena.id = 'unityEconomyArena'; arena.name = 'Проверка экономики';
    arena.privateInstance = false; arena.pveArea = false; arena.pvpMode = 'pve'; arena.safe = false;
    delete arena.worldSiteId; delete arena.siteId;
    arena.containers = [];
    arena.objects = arena.objects.filter(row => !['npc', 'enemy', 'monster'].includes(row.entity?.kind));
    arena.objects.push({ id: 'journey_raider', name: 'Рейдер', model: 'enemyRaider',
      position: { x: 0, y: 0, z: -17 }, rotation: { x: 0, y: 0, z: 0 }, scale: { x: 1, y: 1, z: 1 },
      tags: ['npc', 'enemy', 'hostile'], entity: { kind: 'npc', role: 'raider', faction: 'raiders',
        enemyType: 'raider', hostileToPlayer: true, stationary: true, hp: 20, maxHp: 20,
        equipment: { weapon: 'knife' } } });
    write(file(`locations/${arena.id}.json`), arena);
    setLocation(saves, users, arena.id, { x: 0, z: -22 });
  }
  for (const [token, session] of Object.entries(users.sessions || {})) if (session.login === account.login) delete users.sessions[token];
  // Release only this disposable fixture's offline leases. No live account is
  // reseeded while Unity/server are running.
  const character = saves.characters[uid][account.characterId];
  spec.expectedLocationId = character.state.currentLocationId;
  if (character.state.characterLease) delete character.state.characterLease;
  write(file('users.json'), users); write(file('saves.json'), saves);
  return spec;
}

async function invoke(stage, spec) {
  const directory = path.join(output, stage); fs.mkdirSync(directory, { recursive: true });
  const baseUrl = h.baseUrl(); assert.notEqual(new URL(baseUrl).port, '3000');
  const health = await h.request('/health'); assert.equal(health.statusCode, 200); assert.equal(JSON.parse(health.body).ok, true);
  assert(!fs.existsSync(gateFile), 'A concurrent Unity gate request exists');
  write(requestFile, { ...spec, runId, baseUrl, login: account.login, password: account.password, output: directory,
    profileLoading: process.argv.includes('--profile-loading'), forceMobile: process.argv.includes('--force-mobile') }); ownedRequest = true;
  write(gateFile, { command: 'executeMenu', path: 'Realm of Ashes/Checks/Connected economy journey' });
  const deadline = Date.now() + 330000;
  let last = '', result;
  while (Date.now() < deadline) {
    const report = path.join(directory, 'report.json');
    if (fs.existsSync(report)) { result = read(report); break; }
    const status = path.join(directory, 'status.json');
    if (fs.existsSync(status)) {
      const text = read(status).step || read(status).status;
      if (text !== last) { console.log(`${stage}: ${text}`); last = text; }
    } else if (!fs.existsSync(gateFile) && fs.existsSync(gateResponse)) {
      const response = read(gateResponse);
      if (!response.ok || String(response.message).includes('не найден')) throw new Error(response.message);
    }
    await pause(500);
  }
  assert(result, `Editor journey ${stage} timed out; no success was inferred`);
  console.log(`${stage}: ${result.status}`);
  // Wait for the driver's own Play Mode exit/restoration before stopping its
  // backend. This cannot interrupt a pre-existing user's Play session.
  for (let attempt = 0; attempt < 40; attempt++) {
    if (!fs.existsSync(gateFile)) {
      write(gateFile, { command: 'ping' }); await pause(600);
      if (!fs.existsSync(gateFile) && read(gateResponse).message?.includes('(edit)')) break;
    }
    await pause(250);
  }
  const restorationFile = path.join(directory, 'restored.json');
  if (result.status !== 'BLOCKED') {
    assert(fs.existsSync(restorationFile), 'Editor did not confirm final restoration');
    const restoration = read(restorationFile);
    assert(restoration.environmentRestored && restoration.preferencesRestored && restoration.qualityRestored, 'Editor did not restore its owned environment/preferences/quality');
    result.restoration = restoration;
  }
  if (ownedRequest) { fs.unlinkSync(requestFile); ownedRequest = false; }
  if (result.status !== 'PASS') throw Object.assign(new Error(`${stage}: ${result.error || result.status}`), { journeyStatus: result.status });
  return result;
}

function progressProjection(value) {
  return { phase: value?.phase, stepId: value?.stepId,
    completedTutorialSteps: value?.completedTutorialSteps,
    completedMissionSteps: value?.completedMissionSteps,
    tutorialCompleted: value?.tutorialCompleted, missionCompleted: value?.missionCompleted };
}

function assertFreshOnboarding(value, after) {
  assert.deepEqual(progressProjection(value), { phase: 'tutorial', stepId: after ? 'inspection' : 'contract',
    completedTutorialSteps: after ? ['contract'] : [], completedMissionSteps: [],
    tutorialCompleted: false, missionCompleted: false },
  'Expected exact six-field tutorial progression projection; a completed fixture cannot count as gameplay');
}

async function verifyOnboardingColdResume(result) {
  assert.equal(result.onboardingOwnedFixtureDeviceApplied, true, 'Unity did not authenticate with the owned fixture device');
  const deviceRestored = result.restoration?.preferencesRestored === true
    && result.restoration.preferenceDiagnostics?.some(row => row.key === 'roa.deviceId' && row.typedEqual === true);
  assert.equal(deviceRestored, true, 'Original device preference was not restored before cold resume');
  const users = read(file('users.json')), uid = users.users[account.login].id;
  const before = read(file('saves.json')).characters[uid][account.characterId].state;
  assertFreshOnboarding(before.kromkaOnboarding, true);
  assertFreshOnboarding(result.self.kromkaOnboarding, true);
  assert.deepEqual(progressProjection(before.kromkaOnboarding), progressProjection(result.self.kromkaOnboarding));
  const evidence = { status: 'NOT_RUN', source: 'Cold isolated server restart -> actual HTTP login -> Socket.IO join; no save edits after UI',
    ownedFixtureDeviceVerifiedInUnity: result.onboardingOwnedFixtureDeviceApplied === true,
    originalDevicePreferenceRestored: deviceRestored,
    comparison: { fields: ['phase', 'stepId', 'completedTutorialSteps', 'completedMissionSteps', 'tutorialCompleted', 'missionCompleted'],
      locationId: onboarding.tutorialLocationId,
      scope: 'Exact selected six-field progression projection plus tutorial location; not whole onboarding/practice/inventory/save equality.' },
    savedBeforeRestart: { locationId: before.currentLocationId, onboarding: before.kromkaOnboarding },
    unityReconnect: 'NOT_RUN; this is a real network rejoin after server restart, not a second Unity admission' };
  const artifact = path.join(output, 'onboardingFirstStep', 'cold-resume.json');
  write(artifact, evidence);
  await h.startServer();
  try {
    assert.notEqual(new URL(h.baseUrl()).port, '3000');
    const health = await h.request('/health');
    assert.equal(health.statusCode, 200); assert.equal(JSON.parse(health.body).ok, true);
    const response = await h.request('/api/auth/login', { method: 'POST', json: {
      login: account.login, password: account.password, deviceId: account.deviceId,
      deviceType: 'desktop', controlType: 'keyboard_mouse' } });
    assert.equal(response.statusCode, 200, 'Cold onboarding resume login failed');
    const body = JSON.parse(response.body); assert(body.ok && body.token);
    account.token = body.token;
    await h.connectAndJoin(account);
    assertFreshOnboarding(account.join.self.kromkaOnboarding, true);
    assert.equal(account.join.locationId, onboarding.tutorialLocationId);
    assert.deepEqual(progressProjection(account.join.self.kromkaOnboarding), progressProjection(before.kromkaOnboarding));
    evidence.healthStatus = health.statusCode;
    evidence.rejoined = { ok: account.join.ok, locationId: account.join.locationId,
      hasCharacterLease: !!account.join.characterLeaseId, onboarding: account.join.self.kromkaOnboarding };
    evidence.status = 'NETWORK_REJOIN_CONFIRMED_AWAITING_FINAL_SAVED_STATE';
  } catch (error) {
    evidence.status = 'FAIL'; evidence.error = error.message;
    throw error;
  } finally {
    h.closeSocket(account); await pause(300); await h.stopServer();
    write(artifact, evidence);
  }
  const after = read(file('saves.json')).characters[uid][account.characterId].state;
  assertFreshOnboarding(after.kromkaOnboarding, true);
  assert.equal(after.currentLocationId, onboarding.tutorialLocationId);
  evidence.savedAfterRejoin = { locationId: after.currentLocationId, onboarding: after.kromkaOnboarding };
  evidence.status = 'PASS_SCOPED_PARTIAL_PROGRESS_COLD_NETWORK_RESUME';
  write(artifact, evidence);
  result.onboardingColdResume = evidence;
}

function verify(stage, result) {
  const saves = read(file('saves.json'));
  if (stage === 'onboardingFirstStep') {
    const users = read(file('users.json')), uid = users.users[account.login].id;
    const state = saves.characters[uid][account.characterId].state;
    assertFreshOnboarding(result.onboardingBefore, false);
    assert(result.onboardingIndependentStateAck?.self
      && typeof result.onboardingIndependentStateAck.self === 'object'
      && !Array.isArray(result.onboardingIndependentStateAck.self), 'Independent state ACK omitted its actual self snapshot');
    for (const value of [result.onboardingAfter, result.onboardingActionAuthoritativeSelf?.kromkaOnboarding,
      result.onboardingIndependentStateAck.self.kromkaOnboarding,
      result.self?.kromkaOnboarding, state.kromkaOnboarding]) assertFreshOnboarding(value, true);
    assert.equal(state.currentLocationId, onboarding.tutorialLocationId);
    assert(result.onboardingActualMovement?.displacementMetres > 1);
    assert(result.approachMovementAck?.self);
    assert(result.onboardingPointerClicks?.some(row => row.action === 'contract' && row.pointerDispatch));
    assert(result.onboardingPointerClicks?.some(row => row.action === 'close-dialogue' && row.pointerDispatch));
    assert.equal(result.onboardingRuntimeMobileInput, process.argv.includes('--force-mobile'));
    assert.equal(result.onboardingOwnedFixtureDeviceApplied, true);
    assert.equal(result.onboardingColdResume?.originalDevicePreferenceRestored, true);
    assert.equal(result.onboardingUiMeasurements?.length, 2);
    for (const row of result.onboardingUiMeasurements) assert(row.insideFrame && row.unclippedByScrollViewport && row.captionFits);
    for (const label of ['onboarding-contract-ready', 'onboarding-next-objective'])
      for (const suffix of ['desktop', 'mobile']) {
        const capture = result.captures.find(row => row.file.endsWith(label + '-' + suffix + '.png'));
        assert(capture && !capture.mapCameraSelected && capture.cameraAndUiLayersRestored,
          'Missing actual onboarding world/UI capture and restoration: ' + label + '/' + suffix);
      }
    assert.equal(result.onboardingColdResume?.status, 'PASS_SCOPED_PARTIAL_PROGRESS_COLD_NETWORK_RESUME');
    assert.equal(result.onboardingCoverage.tutorial.contract, 'PASS_SCOPED_FIRST_UI_STEP');
    assert.equal(result.onboardingCoverage.fullTutorial, 'NOT_RUN');
    assert.equal(result.onboardingCoverage.fullPrologue, 'NOT_RUN');
    assert(Object.entries(result.onboardingCoverage.tutorial).every(([id, value]) => id === 'contract' || value === 'NOT_RUN'));
    assert(Object.values(result.onboardingCoverage.firstMission).every(value => value === 'NOT_RUN'));
    result.onboardingCoverage.status = 'PASS_SCOPED_FIRST_UI_STEP_ONLY';
    result.persistedEvidence = { coverage: result.onboardingCoverage,
      runtimeMobileInput: result.onboardingRuntimeMobileInput, uiMeasurements: result.onboardingUiMeasurements,
      coldResume: result.onboardingColdResume, savedOnboarding: state.kromkaOnboarding };
  }
  if (stage === 'broker') {
    const records = saves.blackMarket.stock.assaultRifle.filter(row => row.record?.id === weaponId);
    assert.equal(records.length, 1, 'Physical sold runtime ID must have exactly one saved custodian');
    const record = records[0];
    assert(record, 'Actual repaired/sold runtime ID absent from finite reward stock');
    assert.deepEqual(record.record.weaponMods, result.soldRecord.weaponMods);
    assert.equal(record.record.loaded, 0, 'Warehouse duplicated the refunded ammunition');
    assert.equal(record.record.condition, 100);
    const users = read(file('users.json')), uid = users.users[account.login].id;
    const state = saves.characters[uid][account.characterId].state;
    assert.equal(saves.accounts[uid].marks, result.marksAfter, 'Actual ACK balance was not durably saved');
    assert(!state.itemRuntime?.[weaponId], 'Sold physical record still has a saved player custodian');
    const ammo = result.self.inventory.find(row => row.id === 'ammo556')?.qty || 0;
    assert.equal(state.inventory.ammo556 || 0, ammo, 'Returned loaded ammunition was not durably saved');
    result.persistedEvidence = { physicalRecord: record, accountMarks: saves.accounts[uid].marks,
      playerAmmo: ammo, marketTreasury: saves.blackMarket.treasury, monetaryLedgerTotals: saves.monetaryLedger?.totals };
  }
  if (stage === 'caravan') {
    assert(result.buyCoefficient < 1 && result.sellCoefficient > 1, 'Caravan does not apply its less favourable location coefficients');
    assert.equal(result.npcService || '', '', 'Caravan was substituted with the static broker');
  }
  if (stage === 'guide') {
    const target = result.guideTargetLocationId;
    assert(target && target !== 'settlement', 'Guide did not choose another live server destination');
    assert.equal(result.guideTravelList?.from, 'settlement');
    assert.equal(result.guideTravelList?.blocked, '', 'Live server rejected the empty-pack fixture');
    assert(result.guideTravelList.destinations.some(row => row.locationId === target));
    assert.equal(result.guideTravelTransfer?.reason, 'fastTravel', 'No actual fastTravel transfer event');
    assert.equal(result.guideTravelTransfer.locationId, target);
    assert.equal(result.guideTerminalLocationId, target);
    assert.equal(result.guideTerminalLoaderLocationId, target);
    assert.equal(result.guideMapClosed, true);
    assert.equal(result.marksBefore, result.marksAfter, 'Free guide trip changed account marks');
    assert.equal(result.guideChromeFit?.length, 2, 'Guide chrome fit did not cover both capture viewports');
    for (const row of result.guideChromeFit) {
      assert.equal(row.status, 'PASS');
      assert.equal(row.presentationAndCameraRestored, true);
      assert.equal(row.scenarios.length, 3);
      assert(row.scenarios.every(scenario => scenario.status === 'PASS'));
      assert(row.scenarios.slice(1).every(scenario => scenario.cameraRefittedAtSamePixelFrame));
    }
    for (const suffix of ['desktop', 'mobile']) {
      const capture = result.captures.find(row => row.file.endsWith('world-map-guide-ready-' + suffix + '.png'));
      assert(capture && capture.mapCameraSelected && capture.cameraAndUiLayersRestored,
        'Guide map actual capture/restoration missing: ' + suffix);
    }
    const users = read(file('users.json')), uid = users.users[account.login].id;
    const state = saves.characters[uid][account.characterId].state;
    assert.equal(state.currentLocationId, target, 'Guide destination was not durably saved');
    assert.equal(saves.accounts[uid].marks, result.marksAfter, 'Guide marks differ from durable account balance');
    assert(Object.entries(state.inventory || {}).every(([id, qty]) => id === 'silver' || Number(qty) <= 0),
      'Guide fixture acquired unexpected cargo');
    assert(Object.values(state.equipment || {}).every(id => !id || id === 'fists'),
      'Guide fixture acquired unexpected equipment');
    result.persistedEvidence = { locationId: state.currentLocationId, accountMarks: saves.accounts[uid].marks,
      travelTransfer: result.guideTravelTransfer, openingFixture: result.openingFixture,
      liveGuideList: result.guideTravelList, chromeFit: result.guideChromeFit };
  }
  if (stage === 'cacheReplay') assert(result.steps.some(row => row.name === 'cache absent'));
  results.push({ stage, status: result.status, locationId: result.locationId, npcService: result.npcService || '',
    steps: result.steps, captures: result.captures, restoration: result.restoration, persistedEvidence: result.persistedEvidence });
}

(async () => {
  try {
    await setup();
    for (const stage of stages) {
      pendingStage = stage; const spec = prepareStage(stage);
      await h.startServer();
      const result = await invoke(stage, spec);
      await pause(300); await h.stopServer();
      if (stage === 'onboardingFirstStep') await verifyOnboardingColdResume(result);
      verify(stage, result);
    }
    write(path.join(output, 'summary.json'), { status: 'PASS', stages: results,
      fullJourney: allStages.every(stage => stages.includes(stage)),
      limits: ['Broker tested at its actual authored location, Keys; capital broker presence is not assumed.',
        'Offline fixture placements are setup, not client travel coverage.', 'Negative worn sale uses real transport fallback; trade accept/build widgets use actual buttons.'] });
    console.log(`Connected Unity economy journey ${stages.length}/${allStages.length} stages PASS; report ${output}`);
  } catch (error) {
    write(path.join(output, 'summary.json'), { status: error.journeyStatus || 'FAIL', stage: pendingStage, error: error.stack, stages: results,
      fullJourney: false, serverLogTail: h.serverLogs().slice(-3000) });
    console.error(error.message); process.exitCode = 1;
  } finally {
    if (ownedRequest && fs.existsSync(requestFile)) write(cancelFile, { runId });
    if (account) h.closeSocket(account);
    await h.stopServer();
    if (ownedRequest && fs.existsSync(requestFile)) { fs.unlinkSync(requestFile); ownedRequest = false; }
    h.cleanupSync();
  }
})();
