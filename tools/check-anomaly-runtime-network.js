'use strict';

const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const accounts = {};
const solarSector = require('../data/zones/authored/z_17_07.json');
const authoredChime = solarSector.anomalyFields.find(field => field.id === 'solar-chime-01');
assert(authoredChime, 'The live sector retains the Solar chime');

(async () => {
  await h.bootstrapCharacters(accounts);
  const users = JSON.parse(fs.readFileSync(path.join(h.DATA_DIR, 'users.json')));
  const savesPath = path.join(h.DATA_DIR, 'saves.json');
  const saves = JSON.parse(fs.readFileSync(savesPath));
  for (const role of ['trade', 'target', 'progression']) {
    const account = accounts[role];
    const state = saves.characters[users.users[account.login].id][account.characterId].state;
    state.currentLocationId = 'z_17_07';
    state.serverLocationContext = { locationId: 'z_17_07' };
    // Approach the current authored field from its clear northern side. The
    // original site-frame approach crosses a panel after terrain relocation.
    Object.assign(state.player, { x: authoredChime.x,
      z: authoredChime.z + authoredChime.radius + (role === 'trade' ? 1 : 4) });
    if (role === 'target') {
      state.kromkaQuestState.completed.side_iron_argument = { outcomeId: '', completedAt: Date.now() };
    }
    if (role === 'progression') {
      Object.assign(state.player, { x: authoredChime.x - 3, z: authoredChime.z });
      state.kromkaQuestState.active.side_iron_argument = { objectiveIndex: 2 };
    }
  }
  fs.writeFileSync(savesPath, JSON.stringify(saves)); // Isolated disposable DATA_DIR only.
  await h.startServer(); // Includes /health.
  await h.connectAndJoin(accounts.trade);
  await h.connectAndJoin(accounts.target);
  await h.connectAndJoin(accounts.progression);
  const actor = accounts.trade, observer = accounts.target;
  const seeker = accounts.progression;
  const initial = actor.join.worldState.anomalies;
  assert.equal(initial.locationId, 'z_17_07');
  assert.equal(initial.roomId, observer.join.worldState.anomalies.roomId);
  assert.equal(initial.roomId, seeker.join.worldState.anomalies.roomId);
  const cluster = actor.join.worldState.alife?.sites?.find(site => site.id === 'cluster_solar');
  assert(cluster && cluster.kind === 'anomalyCluster' && cluster.outline.length === 5,
    'The local map receives the anomaly cluster marker and five-sided boundary');
  for (const fieldId of ['cluster_solar_sink', 'cluster_solar_chime', 'cluster_solar_seam'])
    assert(initial.fields.some(field => field.id === fieldId && field.active),
      `The server activates cluster hazard ${fieldId}`);
  const worldMap = await new Promise((resolve, reject) => {
    http.get(h.baseUrl() + '/api/world-map', response => {
      let body = '';
      response.on('data', chunk => { body += chunk; });
      response.on('end', () => { try { resolve(JSON.parse(body)); } catch (error) { reject(error); } });
    }).on('error', reject);
  });
  assert(worldMap.map.zones.find(zone => zone.id === 'z_17_07')?.alifeSites
    ?.some(site => site.id === cluster.id && site.kind === 'anomalyCluster'),
    'The global map receives the same anomaly cluster');
  const chime = initial.fields.find(field => field.id === 'solar-chime-01' && field.type === 'chime');
  assert(chime.active);
  assert.equal(chime.coreOwnerId, undefined);
  assert(Math.hypot(seeker.join.self.x - chime.x, seeker.join.self.z - chime.z) <= 4.6);
  const coreQuest = journal => journal.mechanic.find(quest => quest.id === 'side_iron_argument');
  assert.equal(coreQuest(seeker.join.self.kromkaQuestJournal).currentObjective, 'recover_magnetic_core');
  assert.equal(actor.join.self.boltRangeMeters, 10, 'Ordinary client aiming range is authoritative');
  assert.equal(observer.join.self.boltRangeMeters, 13, 'Completed quest grants the client the magnetic aiming range');
  const packets = [], bolts = [];
  observer.socket.on('anomalyState', state => packets.push(state));
  observer.socket.on('boltThrown', state => bolts.push(state));
  const result = await h.socketAck(actor.socket, 'throwBolt', { x: chime.x, z: chime.z,
    hit: false, magnetic: true, from: { x: 999, z: 999 } });
  assert(result.ok && result.hit, JSON.stringify({ result, player: actor.join.self }));
  assert.equal(result.magnetic, false, 'The client cannot grant the magnetic upgrade');
  assert.equal(result.self.boltRangeMeters, 10);
  assert.equal(result.from.x, actor.join.self.x, 'Throw origin comes from the server player');
  assert.equal(result.anomaly.id, chime.id);
  assert(Math.abs(Math.hypot(result.anomaly.contact.x-chime.x, result.anomaly.contact.z-chime.z)-chime.radius)<0.001,
    'Visual contact must lie on the authoritative near edge');
  assert.equal(result.anomalies.fields.find(field => field.id === chime.id).active, false);
  assert.equal(result.anomalies.fields.find(field => field.id === chime.id).coreOwnerId, actor.socket.id);
  const cooldown = await h.socketAck(actor.socket, 'throwBolt', { x: chime.x, z: chime.z });
  assert.equal(cooldown.ok, false, 'Server enforces cooldown');
  await new Promise(resolve => setTimeout(resolve, 150));
  assert(packets.some(state => state.fields.some(field =>
    field.id === chime.id && !field.active && field.coreOwnerId === actor.socket.id)),
    'Other players see the same discharge and the player entitled to extract the core');
  assert(bolts.some(bolt => bolt.anomaly?.id === chime.id && bolt.anomaly.contact), 'Observers receive contact for VFX');
  // Another player has no throw cooldown, but the same field is already discharged.
  // Stay on the clear side of the field for the shared-discharge probe too.
  const throughTarget = { x: chime.x, z: chime.z + chime.radius * 0.75 };
  assert(Math.hypot(throughTarget.x - chime.x, throughTarget.z - chime.z) < chime.radius,
    'The second throw still targets the discharged hazard, without crossing the panel collider');
  const through = await h.socketAck(observer.socket, 'throwBolt', throughTarget);
  assert(through.ok && !through.hit, JSON.stringify(through));
  assert.equal(through.anomalies.fields.find(field => field.id === chime.id).coreOwnerId, actor.socket.id,
    'A second player throwing through the discharged field cannot claim the core');
  assert.equal(through.magnetic, true, 'Quest upgrade survives persistence and is used by the server');
  const interact = () => h.socketAck(seeker.socket, 'kromkaQuestObjectInteract', {
    roomId: initial.roomId, objectId: 'chime-core:' + chime.id
  });
  assert.equal((await interact()).ok, false, 'A nearby player on the correct quest step cannot take another player’s core');
  const field = through.anomalies.fields.find(row => row.id === chime.id);
  await new Promise(resolve => setTimeout(resolve, Math.max(0, field.dischargedUntil - through.anomalies.serverNow) + 30));
  const own = await h.socketAck(seeker.socket, 'throwBolt', { x: chime.x, z: chime.z });
  assert.equal(own.anomaly?.id, chime.id);
  assert.equal(own.anomalies.fields.find(row => row.id === chime.id).coreOwnerId, seeker.socket.id);
  const collected = await interact();
  assert.equal(collected.ok, true, collected.error);
  assert.equal(coreQuest(collected.journal).status, 'turnin');
  assert.equal((await interact()).ok, false, 'A successful extraction is credited once');
  console.log('Anomaly network OK: /health, three Socket.IO players, server origin/upgrade/cooldown, shared discharge, exact VFX contact, competing core extraction and ownership after recharge.');
})().catch(error => { console.error(error); process.exitCode = 1; }).finally(async () => {
  Object.values(accounts).forEach(h.closeSocket);
  await h.stopServer();
  h.cleanupSync();
});
