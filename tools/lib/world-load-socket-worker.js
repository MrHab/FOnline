'use strict';
const fs = require('node:fs');
const { performance } = require('node:perf_hooks');
const { io } = require('socket.io-client');
const { playerFrameRows } = require('./player-frame-decoder');
const { MovementRoundTripSamples } = require('./movement-round-trip-samples');
let compressionVersion = 0, binaryVersion = 0;
const clients = [], rooms = new Map();
let stopping = false, measuring = false, timer, pingTimer, reportTimer, seq = 0, started = 0;
let cpuStarted;
const send = row => {
  if (!process.connected) return;
  if (cpuStarted) {
    const cpu = process.cpuUsage(cpuStarted), ms = performance.now() - started;
    row.generatorLoad = { cpuCorePercent: Number(((cpu.user + cpu.system) / (ms * 10)).toFixed(1)),
      rssMB: Math.round(process.memoryUsage().rss / 1048576) };
  }
  process.send(row);
};
function roomFor(id) {
  if (!rooms.has(id)) rooms.set(id, { locationId: id, connected: 0, admitted: 0, disconnects: 0, errors: [],
    observer: null, observed: new Set(), identities: new Map(), foreignRoomPackets: 0, frames: 0, actorRows: 0, bytes: 0,
    sent: 0, transportBlocked: 0, commandLatency: new MovementRoundTripSamples(), actorUpdates: new Map(), ages: [], rtt: [], uplink: [], downlink: [], joinMs: [], pingTimeouts: 0, pingPending: false, npcActors: 0 });
  return rooms.get(id);
}
function snapshots(samples = false) {
  return [...rooms.values()].map(r => ({ locationId: r.locationId, connected: r.connected, admitted: r.admitted,
    disconnects: r.disconnects, errors: r.errors.slice(0, 5), observedActors: r.observed.size,
    foreignRoomPackets: r.foreignRoomPackets, frames: r.frames, actorRows: r.actorRows, bytes: r.bytes,
    sent: r.sent, transportBlocked: r.transportBlocked, ages: samples ? r.ages : undefined, rtt: samples ? r.rtt : undefined,
    movementRoundTripMs: samples ? r.commandLatency.summary() : undefined,
    actorMovement: samples && started ? (() => {
      const now = performance.now(), seconds = (now - started) / 1000;
      const counts = [...r.actorUpdates.values()];
      const rates = counts.map(row => row.count / seconds).sort((a, b) => a - b);
      return { actors: counts.length, minimumHz: rates[0] ?? 0, medianHz: rates[Math.floor(rates.length / 2)] ?? 0,
        maxGapMs: counts.length ? Math.max(...counts.map(row => Math.max(row.maxGap, now - row.last))) : null };
    })() : undefined,
    joinMs: samples ? r.joinMs : undefined, uplink: samples ? r.uplink : undefined, downlink: samples ? r.downlink : undefined,
    pingTimeouts: r.pingTimeouts, npcActors: r.npcActors }));
}
async function connect(account, url, localAddress, origin) {
  if (stopping) return;
  const r = roomFor(account.locationId);
  const joinStarted = performance.now();
  const socket = io(url, { parser: require('../../src/server/player-frame-parser'), transports: ['websocket'], forceNew: true, reconnection: false, timeout: 20000,
    extraHeaders: origin ? { Origin: origin } : undefined,
    transportOptions: { websocket: { localAddress } } });
  const entry = { socket, room: r, self: null, joined: false }; clients.push(entry);
  // Admission diagnostics contain protocol types only, never credentials.
  // Stop observing before join/movement so measurement overhead is unchanged.
  const engine = socket.io.engine, admissionTrace = [];
  const trace = direction => packet => {
    if (admissionTrace.length < 12) admissionTrace.push({ ms: Math.round(performance.now() - joinStarted),
      direction, type: packet.type, wireType: typeof packet.data === 'string' ? packet.data.slice(0, 1) : typeof packet.data });
  };
  const incomingAdmission = trace('in'), outgoingAdmission = trace('out');
  engine?.on('packet', incomingAdmission); engine?.on('packetCreate', outgoingAdmission);
  const stopAdmissionTrace = () => {
    engine?.off('packet', incomingAdmission); engine?.off('packetCreate', outgoingAdmission);
  };
  socket.on('authoritativePlayerState', p => {
    if (entry.self && ['movementCorrection', 'respawn', 'zoneArrival'].includes(p?.reason)
      && Number.isFinite(p.x) && Number.isFinite(p.z)) entry.self = { ...entry.self, x: p.x, z: p.z };
  });
  socket.on('serverRespawn', p => {
    if (entry.self && Number.isFinite(p.x) && Number.isFinite(p.z)) entry.self = { ...entry.self, x: p.x, z: p.z };
    r.errors.push('Unexpected death/room transfer: ' + p?.roomId);
  });
  // A representative client in every location decodes all actor messages.
  // Every other real transport still receives/consumes the bytes, as in the
  // existing crowd test. This bounds generator CPU on the same test machine.
  const observer = !r.observer; if (observer) r.observer = entry;
  if (!observer) {
    const decode = socket.io.decoder.add.bind(socket.io.decoder);
    socket.io.decoder.add = packet => {
      if (typeof packet !== 'string') {
        const buffer = Buffer.from(packet);
        if (buffer.length >= 4 && buffer.readUInt32LE(0) === 0x31414f52) return;
      }
      if (typeof packet === 'string' && packet.startsWith('2["')) {
        const event = packet.slice(3, packet.indexOf('"', 3));
        if (['playerFrame', 'playerState', 'snapshot', 'enemyFrame', 'enemySnapshot', 'playerVitals', 'playerJoined'].includes(event)) return;
      }
      decode(packet);
    };
  }
  if (observer) {
    socket.on('playerJoined', p => { if (p?.id) { r.observed.add(p.id); if (p.movementWireId) r.identities.set(p.movementWireId, p.id); } });
    socket.on('playerFrame', p => {
      if (p.roomId !== r.locationId) { r.foreignRoomPackets++; return; }
      if (!measuring) return;
      const rows = playerFrameRows(p, r.identities);
      const observedAt = performance.now();
      r.frames++; r.actorRows += rows.length;
      for (const row of rows) {
        if (row[0] !== socket.id) r.observed.add(row[0]);
        r.commandLatency.received(row[0], row[1], observedAt);
        const previous = r.actorUpdates.get(row[0]);
        if (!previous || row[1] > previous.seq) r.actorUpdates.set(row[0], {
          seq: row[1], count: (previous?.count || 0) + 1, last: observedAt,
          maxGap: Math.max(previous?.maxGap || 0, observedAt - (previous?.last ?? started))
        });
      }
      if (r.ages.length < 5000) r.ages.push(Date.now() - p.t);
    });
    const npcs = p => { if (Array.isArray(p?.enemies)) r.npcActors = Math.max(r.npcActors, p.enemies.length); };
    socket.on('enemySnapshot', npcs); socket.on('enemyFrame', npcs);
    socket.io.engine?.on('data', data => { if (measuring) r.bytes += typeof data === 'string' ? Buffer.byteLength(data) : data.byteLength; });
  }
  socket.on('disconnect', reason => {
    if (entry.joined) { entry.joined = false; r.connected--; r.disconnects++; }
    if (!stopping && r.errors.length < 5) r.errors.push('disconnect: ' + reason);
  });
  try {
    await new Promise((resolve, reject) => {
      const timeout = setTimeout(() => reject(new Error('connect timeout: ' + JSON.stringify({
        engine: engine?.readyState, transport: engine?.transport?.name,
        writable: engine?.transport?.writable, bufferedPackets: engine?.writeBuffer?.length,
        trace: admissionTrace }))), 22000);
      socket.once('connect', () => { clearTimeout(timeout); resolve(); });
      socket.once('connect_error', error => { clearTimeout(timeout); reject(error); });
    });
    stopAdmissionTrace();
    const join = await new Promise((resolve, reject) => {
      socket.timeout(30000).emit('join', { ...account, enemyFrameVersion: 1, playerFrameVersion: 1,
        playerFrameCompressionVersion: compressionVersion, playerFrameBinaryVersion: binaryVersion, playerSnapshotVersion: 1 },
        (error, result) => error ? reject(error) : resolve(result));
    });
    if (!join?.ok) throw new Error(join?.error || 'join rejected');
    if (join.roomId !== account.locationId || join.locationId !== account.locationId)
      throw new Error(`Wrong room: expected ${account.locationId}, got ${join.roomId}/${join.locationId}`);
    entry.self = join.self; entry.joined = true; r.admitted++; r.connected++; r.joinMs.push(performance.now() - joinStarted);
    if (observer) {
      for (const other of join.players || []) { r.observed.add(other.id); if (other.movementWireId) r.identities.set(other.movementWireId, other.id); }
      r.identities.set(join.self.movementWireId, socket.id);
      if (Array.isArray(join.worldState?.enemies)) r.npcActors = join.worldState.enemies.length;
    }
  } catch (error) {
    stopAdmissionTrace();
    if (r.errors.length < 5) r.errors.push(error.message);
    socket.close(); send({ type: 'admission-error', locationId: account.locationId, error: error.message });
  }
}
process.on('message', async m => {
  if (m.type === 'init') {
    try {
      compressionVersion = m.compressionVersion || 0;
      binaryVersion = m.binaryVersion || 0;
      const accounts = JSON.parse(fs.readFileSync(m.accountsFile, 'utf8'));
      let next = 0;
      reportTimer = setInterval(() => send({ type: 'progress', rooms: snapshots() }), 2000);
      await Promise.all(Array.from({ length: m.concurrency || 8 }, async () => {
        while (!stopping && next < accounts.length) await connect(accounts[next++], m.url, m.localAddress, m.url);
      }));
      send({ type: 'admission-finished', rooms: snapshots(true) });
    } catch (e) { send({ type: 'fatal', error: e.stack }); }
  }
  if (m.type === 'start') {
    started = performance.now(); cpuStarted = process.cpuUsage(); measuring = true;
    for (const r of rooms.values()) { r.observed.clear(); r.actorUpdates.clear(); r.frames = r.actorRows = r.bytes = r.sent = r.transportBlocked = r.pingTimeouts = 0; r.ages.length = r.rtt.length = 0; r.commandLatency = new MovementRoundTripSamples(); }
    timer = setInterval(() => {
      // Independent clients do not share one 1000-packet clock edge. Preserve
      // each client's 20 Hz input while spreading it across ten 5 ms buckets.
      const elapsed = performance.now() - started;
      for (let i = 0; i < clients.length; i++) {
        const c = clients[i]; if (!c.joined || !c.socket.connected) continue;
        const cycle = Math.floor((elapsed - i / clients.length * 50) / 50);
        if (cycle < 0 || cycle <= (c.lastCycle ?? -1)) continue;
        c.lastCycle = cycle; const seq = cycle + 1;
        if (!c.socket.io.engine?.transport?.writable) c.room.transportBlocked++;
        c.room.commandLatency.sent(c.socket.id, seq, performance.now());
        c.socket.volatile.emit('state', { seq, x: c.self.x + Math.sin(seq * .07) * .2, z: c.self.z,
          vx: Math.cos(seq * .07) * .28, vz: 0, angle: seq * .02, moving: true, crouching: false, turning: false });
        c.room.sent++;
      }
    }, 5);
    pingTimer = setInterval(() => {
      for (const r of rooms.values()) {
        const c = r.observer; if (r.pingPending || !c?.joined) continue;
        r.pingPending = true; const now = performance.now(), sentAt = Date.now();
        c.socket.timeout(5000).emit('networkPing', { clientTime: sentAt }, (error, result) => {
          r.pingPending = false;
          if (error || !result?.ok) r.pingTimeouts++; else if (r.rtt.length < 5000) {
            r.rtt.push(performance.now() - now); r.uplink.push(result.serverTime - sentAt); r.downlink.push(Date.now() - result.serverTime);
          }
        });
      }
    }, 1000);
    send({ type: 'started' });
  }
  if (m.type === 'stop') {
    measuring = false; clearInterval(timer); clearInterval(pingTimer);
    send({ type: 'result', elapsed: (performance.now() - started) / 1000, rooms: snapshots(true) });
  }
  if (m.type === 'close') {
    stopping = true; clearInterval(timer); clearInterval(pingTimer); clearInterval(reportTimer);
    for (const c of clients) c.socket.close(); process.exit(0);
  }
});
process.on('disconnect', () => process.exit(0));
