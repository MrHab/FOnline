#!/usr/bin/env node
'use strict';
// Uses the explicitly isolated editor fixture, never the user's :3000 server.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { io } = require('socket.io-client');
const city = require('../data/locations/sluiceCity.json');
const config = JSON.parse(fs.readFileSync(path.join(__dirname, '../unity-client/Library/StvorPopulationProbe/server.json')));
const deviceId = 'stvor-occupation-audit', clientInstanceId = 'stvor-occupation-audit';
const expected = new Map(city.objects.filter(row => row.entity?.kind === 'npc').map(row => [row.name,
  row.entity.role === 'guard' ? 'sentry' : row.id.includes('courtyard') ? 'converse'
    : ['medic', 'stvor_resident_workshop'].includes(row.id) ? 'inspect'
    : ['repairman', 'stvor_resident_technical'].includes(row.id) ? 'repair' : 'clerk']));
(async () => {
  let socket, token;
  try {
    assert.notEqual(new URL(config.baseUrl).port, '3000', 'An isolated server is required');
    assert.equal((await fetch(config.baseUrl + '/health')).status, 200);
    const loginResponse = await fetch(config.baseUrl + '/api/auth/login', {
      method: 'POST', headers: { 'Content-Type': 'application/json' },
      body: JSON.stringify({ login: config.login, password: config.password, deviceId, clientInstanceId })
    });
    const login = await loginResponse.json(); assert.equal(login.ok, true); token = login.token;
    socket = io(config.baseUrl, { transports: ['websocket'], forceNew: true, reconnection: false, auth: { token, deviceId, clientInstanceId } });
    let snapshot;
    socket.on('enemySnapshot', data => { snapshot = data; });
    await new Promise((resolve, reject) => { socket.once('connect', resolve); socket.once('connect_error', reject); });
    const joined = await new Promise((resolve, reject) => {
      const timeout = setTimeout(() => reject(new Error('join timeout')), 15000);
      socket.emit('join', { token, deviceId, clientInstanceId, deviceType: 'desktop', controlType: 'keyboard_mouse', characterId: login.characters[0].id }, data => { clearTimeout(timeout); resolve(data); });
    });
    assert.equal(joined.ok, true); assert.equal(joined.self.locationId, 'sluiceCity');
    await new Promise(resolve => setTimeout(resolve, 1500));
    const humans = (snapshot?.enemies || joined.enemies || []).filter(row => row.hostileToPlayer === false && row.role !== 'animal');
    const proof = [];
    for (const [name, visual] of expected) {
      const actor = humans.find(row => row.name === name); assert(actor, name + ' missing');
      assert.equal(actor.visualAction, visual, name + ' incorrect occupation');
      proof.push({ name, visual: actor.visualAction, service: actor.service, activity: actor.activityType });
    }
    const masters = humans.filter(row => row.service === 'stationMaster');
    assert.equal(masters.length, 6); assert(masters.every(row => row.visualAction === 'inspect'));
    const guide = humans.find(row => row.service === 'fastTravel'); assert(guide); assert.equal(guide.visualAction, 'converse');
    proof.push(...masters.map(row => ({ name: row.name, visual: row.visualAction, service: row.service })), { name: guide.name, visual: guide.visualAction, service: guide.service });
    const directory = 'D:/FOnline-work-runtime/stvor-npc-activities'; fs.mkdirSync(directory, { recursive: true });
    fs.writeFileSync(path.join(directory, 'server.json'), JSON.stringify({ status: 'PASS', health: 200, socketJoin: true, actors: proof, atUtc: new Date().toISOString() }, null, 2));
    console.log('NPC occupations runtime PASS: /health 200, Socket.IO join, 22 city humans, 6 workshop services and guide retained');
  } finally {
    socket?.close();
    if (token) await fetch(config.baseUrl + '/api/auth/logout', { method: 'POST', headers: { Authorization: 'Bearer ' + token, 'X-Device-Id': deviceId, 'X-Client-Instance-Id': clientInstanceId, 'Content-Type': 'application/json' }, body: '{}' });
  }
})().catch(error => { console.error(error.message); process.exitCode = 1; });
