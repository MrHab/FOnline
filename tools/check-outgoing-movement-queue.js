'use strict';
const assert = require('node:assert/strict');
const { gzipSync, gunzipSync } = require('node:zlib');
const { OutgoingMovementQueue } = require('../src/server/outgoing-movement-queue');
const binary = require('../src/server/player-frame-binary');
function frame(rows, compressed = false, rooms = ['a','b'], reliable = false) {
  const json = JSON.stringify(rows);
  return { op: 'emit', event: 'playerFrame', rooms, except: [], volatile: !reliable,
    args: [{ roomId: 'world', t: 1, reliable, ...(compressed
      ? { playersGzip: gzipSync(json).toString('base64'), playersBytes: Buffer.byteLength(json) } : { players: rows }) }] };
}
const decode = message => message.args[0].players || JSON.parse(gunzipSync(Buffer.from(message.args[0].playersGzip, 'base64')));
for (const compressed of [false, true]) {
  const q = new OutgoingMovementQueue();
  q.push(frame([['a',1,10], ['b',1,20]], compressed));
  q.push(frame([['a',2,11], ['c',1,30]], compressed));
  q.push(frame([['a',1,999]], compressed));
  assert.equal(q.length, 1); assert.equal(q.coalesced, 2);
  assert.deepEqual(decode(q.shift()), [['a',2,11], ['b',1,20], ['c',1,30]]);
  const first = frame([['a',3]], compressed), stop = frame([['a',4]], compressed, ['a','b'], true);
  const next = frame([['a',5]], compressed);
  q.push(first); q.push(stop); q.push(next); assert.equal(q.length, 3);
  assert.equal(q.shift(), first); assert.equal(q.shift(), stop); assert.equal(q.shift(), next);
  q.push(frame([['a',6]], compressed));
  q.push({ op: 'leave', id: 'a', room: 'world' });
  q.push(frame([['a',7]], compressed)); assert.equal(q.length, 3);
  while (q.length) q.shift();
  q.push(frame([['a',8]], compressed, ['a'])); q.push(frame([['a',9]], compressed, ['b']));
  assert.equal(q.length, 2); assert.deepEqual(decode(q.shift()), [['a',8]]); assert.deepEqual(decode(q.shift()), [['a',9]]);
  // Shifted entries are not retained or merged into a packet already sent.
  for (let i = 10; i < 10010; i++) { q.push(frame([['a',i]], compressed)); assert.equal(decode(q.shift())[0][1], i); }
  assert.equal(q.length, 0); assert.equal(q.pending.size, 0);
}
console.log('Outgoing movement queue OK: newest absolute row for every actor, stale-row protection, plain/gzip parity, reliable/membership barriers, recipient privacy and bounded consumed storage.');
const packed = (rows, reliable=false) => ({ op:'emit',event:'playerFrame',rooms:['a'],except:[],volatile:!reliable,
  args:[{roomId:'world',t:1,reliable,playersBinary:binary.encodeRows(rows,id=>id)}] });
const r=(id,seq)=>[id,seq,seq/1000,0,1,0,0,1], q=new OutgoingMovementQueue();
q.push(packed([r(1,1),r(2,1)]));q.push(packed([r(1,2),r(3,1)]));q.push(packed([r(1,1)]));
assert.equal(q.length,1);assert.deepEqual(binary.decodeRows(q.shift().args[0].playersBinary),[r(1,2),r(2,1),r(3,1)]);
q.push(packed([r(1,3)]));q.push(packed([r(1,4)],true));q.push(packed([r(1,5)]));assert.equal(q.length,3);
console.log('Binary movement queue PASS: all actors retained, stale row rejected, reliable barrier preserved.');
