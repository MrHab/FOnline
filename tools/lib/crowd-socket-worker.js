'use strict';
const { io } = require('socket.io-client');
const { performance } = require('node:perf_hooks');
const assert = require('node:assert/strict');
const { playerFrameRows } = require('./player-frame-decoder');
const entries = [];
const movementIdentities = new Map();
let timer, pingTimer, started, seq = 0, packets = 0, rows = 0, bytes = 0;
let pingPending = false, pingTimeouts = 0;
const roundTrips = [];
let startSeq = 0;
let toggleMs = 0;
let npcActors = 0;
const ages = [];
const observedIds = new Set();
let sampledRows = 0;
let receivedBytes = 0;
const eventBytes = {};
const slowRoundTrips = [];
const ack = (socket, event, payload) => new Promise((resolve, reject) => {
  const timeout = setTimeout(() => reject(new Error(`${event} timeout`)), 15000);
  socket.emit(event, payload, result => { clearTimeout(timeout); resolve(result); });
});
process.on('message', async message => {
  try {
    if (message.type === 'init') {
      toggleMs = message.toggleMs || 0;
      for (const account of message.accounts) {
        const socket = io(message.url, { parser: require('../../src/server/player-frame-parser'), transports: ['websocket'], forceNew: true, reconnection: false });
        await new Promise((resolve, reject) => { socket.once('connect', resolve); socket.once('connect_error', reject); });
        const join = await ack(socket, 'join', { ...account, enemyFrameVersion: 1, playerFrameVersion: message.version,
          playerSnapshotVersion: message.snapshotVersion, playerFrameCompressionVersion: message.compressionVersion || 0,
          playerFrameBinaryVersion: message.binaryVersion || 0 });
        assert(join.ok, join.error); assert.equal(join.roomId, message.roomId);
        const first = entries.length === 0;
        for (const player of [...(join.players || []), join.self]) if (player.movementWireId) movementIdentities.set(player.movementWireId, player.id);
        if (first) {
          socket.on('playerJoined', player => { if (player.movementWireId) movementIdentities.set(player.movementWireId, player.id); });
          const observeNpcs = payload => { if(Array.isArray(payload?.enemies)) npcActors=Math.max(npcActors,payload.enemies.length); };
          observeNpcs(join.worldState);
          socket.on('enemySnapshot', observeNpcs); socket.on('enemyFrame', observeNpcs);
        }
        // Only one observer per worker decodes the entire crowd. All 200 real
        // transports still receive/consume the bytes. Avoid benchmarking 200
        // JSON decoders on the same four-core machine as the server.
        {
          const decode = socket.io.decoder.add.bind(socket.io.decoder);
          socket.io.decoder.add = packet => {
            if (typeof packet !== 'string') {
              const binary = Buffer.from(packet);
              if (binary.length >= 4 && binary.readUInt32LE(0) === 0x31414f52) {
                if (first) { receivedBytes += binary.length; eventBytes.playerFrame = (eventBytes.playerFrame || 0) + binary.length; }
                if (!first && !message.decodeAll) { packets++; return; }
              }
            }
            if (typeof packet === 'string') {
              const event = packet.startsWith('2["') ? packet.slice(3,packet.indexOf('"',3)) : '';
              if(first){const size=Buffer.byteLength(packet);receivedBytes+=size;eventBytes[event||'ack']=(eventBytes[event||'ack']||0)+size;}
              if(!first && !message.decodeAll && ['playerFrame','playerState','snapshot','enemyFrame','enemySnapshot','playerVitals'].includes(event)){
                if(event==='playerFrame'||event==='playerState')packets++;
                return;
              }
            }
            decode(packet);
          };
        }
        socket.on('playerState', payload => { packets++; rows++; if(first)sampledRows++;
          if (first) { observedIds.add(payload.player.id); bytes += JSON.stringify(payload).length; if (ages.length < 20000) ages.push(Date.now() - payload.t); } });
        socket.on('playerFrame', payload => { const frameRows=playerFrameRows(payload, movementIdentities);
          packets++; rows += frameRows.length; if(first)sampledRows+=frameRows.length;
          if (first) { for(const row of frameRows)observedIds.add(row[0]); bytes += JSON.stringify(payload).length; if (ages.length < 20000) ages.push(Date.now() - payload.t); } });
        entries.push({ socket, self: join.self });
      }
      process.send({ type: 'joined', count: entries.length });
    }
    if (message.type === 'start') {
      packets = rows = bytes = sampledRows = 0; startSeq = seq; ages.length = 0; observedIds.clear(); started = performance.now();
      receivedBytes=0;for(const key of Object.keys(eventBytes))delete eventBytes[key];
      roundTrips.length = 0; pingTimeouts = 0;
      slowRoundTrips.length = 0;
      pingTimer = setInterval(() => {
        if (pingPending || !entries[0]?.socket.connected) return;
        pingPending = true;
        const sent = performance.now();
        entries[0].socket.timeout(5000).emit('networkPing', { clientTime: Date.now() }, (error, response) => {
          pingPending = false;
          if (error || !response?.ok) pingTimeouts++;
          else {
            const duration = performance.now() - sent;
            roundTrips.push(duration);
            if (duration > 40) slowRoundTrips.push({ at: Date.now(), ms: duration,
              beforeServerMs: response.serverTime-response.clientTime,
              afterServerMs: Date.now()-response.serverTime });
          }
        });
      }, 500);
      let nextSend = performance.now() + 50;
      timer = setInterval(() => {
        const now = performance.now(); if (now < nextSend) return;
        nextSend = Math.max(nextSend + 50, now + 1);
        seq++;
        const moving = !toggleMs || Math.floor((now - started) / toggleMs) % 2 === 0;
        for (const { socket, self } of entries) socket.volatile.emit('state', {
          seq, x: self.x + Math.sin(seq * .07) * .35, z: self.z,
          vx: Math.cos(seq * .07) * .49, vz: 0, angle: seq * .02,
          moving, crouching: false, turning: false
        });
      }, 10);
    }
    if (message.type === 'stop') {
      clearInterval(timer); clearInterval(pingTimer);
      process.send({ type: 'result', count: entries.length, connected: entries.filter(e => e.socket.connected).length,
        elapsed: (performance.now() - started) / 1000, seq: seq - startSeq, packets, rows, sampledRows, bytes, ages,
        roundTrips, slowRoundTrips, pingTimeouts, receivedBytes, eventBytes, observedActors: observedIds.size, npcActors });
    }
    if (message.type === 'close') {
      clearInterval(timer); clearInterval(pingTimer); for (const { socket } of entries) socket.close(); process.exit(0);
    }
  } catch (error) { process.send({ type: 'error', error: error.stack }); }
});
process.on('disconnect', () => process.exit(0));
