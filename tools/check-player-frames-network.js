'use strict';
const assert = require('node:assert/strict');
const h = require('./check-combat-runtime');
const { playerFrameRows } = require('./lib/player-frame-decoder');
const binary = process.env.PLAYER_FRAME_TEST_BINARY === '1' || process.argv.includes('--binary');
if (binary) process.env.PLAYER_FRAME_BINARY = '1';
const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
async function main() {
  await h.bootstrapCharacters(accounts); await h.startServer();
  const a = accounts.target, modern = accounts.cadence, legacy = accounts.strictAp, outside = accounts.trade;
  for (const [account, version] of [[a,1],[modern,1],[legacy,0],[outside,1]])
    await h.connectAndJoin(account,{ enemyFrameVersion:1,playerFrameVersion:version,
      playerFrameCompressionVersion:account===modern?1:0, playerFrameBinaryVersion:account===modern&&binary?1:0 });
  assert.equal(a.join.roomId,modern.join.roomId);assert.equal(a.join.roomId,legacy.join.roomId);
  assert.notEqual(a.join.roomId,outside.join.roomId);
  const received = new Map([modern,legacy,outside].map(p=>[p,{frames:[],states:[]} ]));
  const identities = new Map([...(modern.join.players||[]),modern.join.self].map(p=>[p.movementWireId,p.id]));
  for (const [p,events] of received) {
    p.socket.on('playerFrame',frame=>events.frames.push({...frame,players:playerFrameRows(frame,identities)}));
    p.socket.on('playerState',state=>events.states.push(state));
  }
  const state = (seq,extra) => h.socketAck(a.socket,'state', { seq,x:a.join.self.x,z:a.join.self.z,
    angle:seq*.1,vx:0,vz:0,moving:true,crouching:false,turning:false,...extra });
  await state(1,{}); await delay(100);
  for (const events of received.values()) { events.frames.length=0;events.states.length=0; }
  const result = await state(2,{ x:a.join.self.x+.06, vx:.6 });assert(result.ok);
  await delay(150);
  const frames = received.get(modern).frames;
  const row = frames.flatMap(f=>f.players).find(row=>row[0]===a.socket.id && row[1]===2);
  assert(row,'Modern client never received the absolute frame');
  const old = received.get(legacy).states.find(s=>s.player.id===a.socket.id && s.player.seq===2)?.player;
  assert(old,'Legacy stream lost movement compatibility');
  assert.deepEqual(row,[old.id,old.seq,old.x,old.z,old.vx,old.vz,old.angle,1]);
  assert.equal(received.get(modern).states.length,0,'Modern clients still receive per-actor ordinary motion');
  assert.equal(received.get(legacy).frames.length,0,'Frames sent to an incompatible client');
  assert.equal(received.get(outside).frames.length+received.get(outside).states.length,0,'Room privacy broken');
  await delay(60); await state(3,{ moving:false,crouching:true }); await delay(80);
  assert(received.get(legacy).states.some(s=>s.player.seq===3 && !s.player.moving && s.player.crouching),'Legacy reliable stop missing');
  assert(received.get(modern).frames.some(f=>f.reliable && f.players.some(r=>r[0]===a.socket.id && r[1]===3 && (r[7]&3)===2)), 'Modern reliable stop frame missing');
  await state(2,{ x:9999,moving:true });await delay(100);
  assert(!received.get(modern).frames.some(f=>f.players.some(r=>r[0]===a.socket.id && r[1]===2 && r[2]===9999)),'Stale unvalidated transform entered frame');
  const beforeBurst = (await h.socketAck(a.socket, 'state', { profileOnly: true })).self;
  for (let seq = 10; seq <= 40; seq++) a.socket.emit('state', {
    seq, x: beforeBurst.x + 1000, z: beforeBurst.z, vx: 0, vz: 0, angle: 0,
    moving: true, crouching: false, turning: false
  });
  // This reliable command fences preceding no-ACK mailbox movement. Coalescing
  // must still run the ordinary authoritative speed/collision validator.
  const afterBurst = (await h.socketAck(a.socket, 'state', { profileOnly: true })).self;
  assert(Math.hypot(afterBurst.x - beforeBurst.x, afterBurst.z - beforeBurst.z) < 20,
    'Mailbox coalescing bypassed authoritative movement validation');
  const health = JSON.parse((await h.request('/health')).body);assert(health.ok && health.realtimeNetwork.playerFrames.emits>0);
  assert(binary ? health.realtimeNetwork.playerFrames.binary.frames>0 : health.realtimeNetwork.playerFrames.compression.examined>0,
    'The real join did not negotiate the requested movement format');
  console.log('Player frames network OK: actual Socket.IO, /health, modern/legacy parity, reliable stops, stale input and cross-room isolation.');
}
main().catch(error=>{console.error(error);console.error(h.serverLogs().slice(-3000));process.exitCode=1;})
  .finally(async()=>{for(const p of Object.values(accounts))h.closeSocket(p);await h.stopServer();h.cleanupSync();});
