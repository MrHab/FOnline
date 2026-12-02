'use strict';

// The quest itinerary follows the installed world graph, the actual frozen
// gates and site boundaries. It never treats the straight line between map
// markers, a region name or a retired bridge as a traversable connection.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { route, zoneById, zoneLocationId, zoneOfPlace } = require('../src/server/zone-graph');
const { createZoneRuntime, frozenZoneProblems } = require('../src/server/zone-runtime');
const { isReleasedLocationId } = require('../src/server/location-release');
const { normalizeSites } = require('../src/server/zone-sites');
const { allQuests, initialQuestState, objectiveEventMatches, publicQuestJournal, sanitizeQuestState } = require('../src/server/kromka-quests');

const root = path.resolve(__dirname, '..');
const read = file => JSON.parse(fs.readFileSync(path.join(root, file), 'utf8'));
const graph = read('data/kromka/zone-graph.json');
const catalog = read('data/kromka/quests.json');
const npcs = read('data/kromka/npcs.json').npcs;
const npcById = new Map(npcs.map(npc => [npc.id, npc]));
const npcByAlias = new Map(npcs.flatMap(npc => [npc.id, ...(npc.questAliases || [])].map(id => [id, npc])));
const runtime = createZoneRuntime({ graph, zonesDir: path.join(root, 'data/zones'), normalize: value => value });
const checkedSectors = new Map();
const checkedPlaces = new Map();
const itineraries = [];
let legs = 0;

function sector(zone) {
  assert(zone, 'Every quest target must have a current parent sector.');
  if (checkedSectors.has(zone.id)) return checkedSectors.get(zone.id);
  let definition;
  if (zone.city) {
    definition = read(`data/locations/${zone.city}.json`);
    assert.equal(definition.cityZone, true, `${zone.city}: authored city must occupy a whole sector`);
    assert.deepEqual([definition.zone.col, definition.zone.row], [zone.col, zone.row], `${zone.city}: authored city must occupy its current graph sector`);
    assert.equal(definition.id, zone.city);
  } else {
    const relative = `data/zones/authored/${zone.id}.json`;
    assert(fs.existsSync(path.join(root, relative)), `${zone.id}: quest route needs its installed authored sector`);
    definition = read(relative);
    assert.deepEqual(frozenZoneProblems(graph, definition), [], `${zone.id}: quest route does not fit the saved gates and places`);
  }
  checkedSectors.set(zone.id, definition);
  return definition;
}

function place(locationId) {
  if (checkedPlaces.has(locationId)) return checkedPlaces.get(locationId);
  assert(isReleasedLocationId(locationId), `${locationId}: quest must not direct players to an unreleased or removed place`);
  const location = read(`data/locations/${locationId}.json`);
  const zone = zoneOfPlace(graph, locationId);
  const definition = sector(zone);
  const marker = zone.places.find(row => row.locationId === locationId);
  if (zone.city) assert.equal(zone.city, locationId);
  else if (marker.site) {
    const site = normalizeSites(definition.sites).find(row => row.id === locationId);
    assert(site, `${locationId}: integrated quest site must physically exist in ${zone.id}`);
    assert.equal(location.site.zone, zone.id, `${locationId}: logical arrival must refer to its actual site`);
  } else {
    const entry = (definition.transitions || []).find(row => row.to === locationId);
    assert(entry, `${locationId}: dungeon target needs an existing host-sector entrance`);
    assert(location.entryFromWorld || location.entryFromWasteland || location.entry || location.spawn,
      `${locationId}: dungeon target needs an arrival point`);
  }
  const target = { location, zone };
  checkedPlaces.set(locationId, target);
  return target;
}

function walk(fromId, toId, context) {
  const from = place(fromId).zone;
  const to = place(toId).zone;
  const itinerary = route(graph, from.id, to.id);
  assert(itinerary.length, `${context}: no open route from ${fromId} to ${toId}`);
  for (let index = 1; index < itinerary.length; index++) {
    const previous = zoneById(graph, itinerary[index - 1]);
    const next = zoneById(graph, itinerary[index]);
    for (const [source, target] of [[previous, next], [next, previous]]) {
      const edge = Object.values(source.edges).find(row => row.to === target.id);
      assert.equal(edge?.open, true, `${context}: route uses a closed or one-way edge ${source.id} → ${target.id}`);
      const gates = source.city ? runtime.cityGates(source.city) : sector(source).transitions || [];
      assert(gates.some(gate => gate.to === zoneLocationId(target)),
        `${context}: ${source.id} has no actual gate to ${zoneLocationId(target)}`);
    }
  }
  legs++;
  return itinerary;
}

for (const quest of allQuests(catalog)) {
  const giver = npcByAlias.get(quest.giverNpcId || quest.npcId);
  let previous = giver?.homeLocationId || 'settlement';
  place(previous);
  const steps = [];
  for (let index = 0; index < quest.objectives.length; index++) {
    const objectiveId = quest.objectives[index];
    const binding = catalog.objectiveBindings[objectiveId];
    let targets = [];
    if (['location', 'object', 'objects'].includes(binding.type)) {
      targets = [...new Set([binding.locationId, ...(binding.locationIds || [])].filter(Boolean))];
      for (const target of targets) {
        place(target);
        if (binding.type === 'location') {
          assert(objectiveEventMatches(binding, { source: 'location_arrival', locationId: target }),
            `${quest.id}/${objectiveId}: arriving at the promised place must satisfy the actual binding`);
          const wrongPlace = target === 'settlement' ? 'sluiceCity' : 'settlement';
          if (!targets.includes(wrongPlace)) assert(!objectiveEventMatches(binding,
            { source: 'location_arrival', locationId: wrongPlace }), `${objectiveId}: an unrelated city must not complete the step`);
        }
      }
    } else if (['dialogue', 'allies'].includes(binding.type)) {
      const witnesses = binding.npcIds.map(id => {
        const npc = npcById.get(id);
        assert(npc, `${objectiveId}: unknown witness ${id}`);
        place(npc.homeLocationId);
        if (binding.type === 'dialogue') assert(objectiveEventMatches(binding,
          { source: 'npc_dialogue', actorId: npc.id, locationId: npc.homeLocationId }), `${objectiveId}: actual witness must satisfy the dialogue`);
        return npc;
      });
      // Verify reachability of every offered ally, not just the minimum two.
      targets = [...new Set(witnesses.map(npc => npc.homeLocationId))];
    }
    for (const target of targets) {
      steps.push({ objectiveId, from: previous, to: target, route: walk(previous, target, `${quest.id}/${objectiveId}`) });
      previous = target;
    }
    // Exercise the real journal for a saved in-progress quest. Updated prose
    // must be exposed without resetting indices or the accumulated ledger.
    const saved = initialQuestState();
    for (const stage of catalog.campaign) saved.completed[stage.id] = { outcomeId: '', completedAt: 50 };
    delete saved.completed[quest.id];
    saved.active[quest.id] = { objectiveIndex: index, startedAt: 100, awaitingOutcome: false, awaitingTurnIn: false };
    if (Number(binding.required || 1) > 1) saved.objectiveProgress[`${quest.id}:${objectiveId}`] = ['first_verified_place'];
    const restored = sanitizeQuestState(saved, catalog);
    assert.deepEqual(restored.active, saved.active, `${quest.id}: editing geography must preserve a saved objective index`);
    assert.deepEqual(restored.objectiveProgress, saved.objectiveProgress, `${quest.id}: editing geography must preserve partial objective progress`);
    const journal = publicQuestJournal(restored, catalog);
    const row = [...journal.campaign, ...journal.mechanic, ...journal.personal, ...Object.values(journal.factions).flat()]
      .find(value => value.id === quest.id);
    assert(row, `${quest.id}: a saved active quest must remain visible`);
    assert.equal(row.status, 'active');
    assert.equal(row.currentObjective, objectiveId);
    assert.equal(row.currentObjectiveLabel, catalog.objectiveLabels[objectiveId]);
    assert.equal(row.summary, quest.summary);
  }
  if (giver) steps.push({ objectiveId: 'return_to_giver', from: previous, to: giver.homeLocationId,
    route: walk(previous, giver.homeLocationId, `${quest.id}/return`) });
  itineraries.push({ questId: quest.id, steps });
}

// Regression for the removed reservoir crossings: a shortest quest itinerary
// cannot silently restore the old south bridge in either direction.
const dam = zoneById(graph, 'z_10_13');
const southernBank = zoneById(graph, 'z_10_14');
assert.equal(Object.values(dam.edges).find(edge => edge.to === southernBank.id)?.open, false);
assert.equal(Object.values(southernBank.edges).find(edge => edge.to === dam.id)?.open, false);
const crestA = zoneById(graph, 'z_09_13');
assert.equal(Object.values(crestA.edges).find(edge => edge.to === dam.id)?.open, true);

if (process.env.QUEST_GEOGRAPHY_REPORT) {
  const destination = path.resolve(process.env.QUEST_GEOGRAPHY_REPORT);
  fs.mkdirSync(path.dirname(destination), { recursive: true });
  fs.writeFileSync(destination, JSON.stringify({ quests: itineraries.length, legs, sectors: checkedSectors.size,
    places: checkedPlaces.size, itineraries }, null, 2) + '\n');
}
console.log(`PASS quest geography: ${itineraries.length} quests, ${legs} open travel legs, ${checkedPlaces.size} real targets, ${checkedSectors.size} saved sectors; reservoir closure and saved progress preserved.`);
