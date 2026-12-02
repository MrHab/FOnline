'use strict';
const assert = require('node:assert/strict'), fs = require('node:fs'), path = require('node:path');
const codec = require('../src/server/player-frame-binary');
const parser = require('../src/server/player-frame-parser');
const { PlayerFrameCompression } = require('../src/server/player-frame-compression');
const rows = Array.from({ length: 200 }, (_, i) => ['socket_' + i, i === 199 ? Number.MAX_SAFE_INTEGER : 1200 + i,
  Math.round(Math.sin(i) * 124000) / 1000, Math.round(Math.cos(i) * 88000) / 1000,
  Math.round(Math.sin(i) * 5200) / 1000, 0, Math.round(i * .0071 * 10000) / 10000, i % 8]);
const keys = new Map(rows.map((row, i) => [row[0], i + 1]));
const payload = { roomId: 'Створ 🛠', t: 1793808000000, reliable: false, playersBinary: codec.encodeRows(rows, id => keys.get(id)) };
const packet = codec.encodePacket(payload), expected = rows.map(row => [keys.get(row[0]), ...row.slice(1)]);
assert.deepEqual(codec.decodePacket(packet), { roomId: payload.roomId, t: payload.t, reliable: false, players: expected });
const encoded = new parser.Encoder().encode({ type: 2, nsp: '/', data: ['playerFrame', payload] });
assert.equal(encoded.length, 1, 'Movement must use exactly one WebSocket message'); assert(Buffer.isBuffer(encoded[0]));
let decoded; const decoder = new parser.Decoder(); decoder.on('decoded', value => decoded = value); decoder.add(encoded[0]);
assert.deepEqual(decoded.data[1].players, expected);
for (const value of [{ type: 2, nsp: '/', data: ['notice', { text: 'Русский', bytes: Buffer.from('ROA1ordinary-binary-attachment') }] },
  { type: 3, nsp: '/', id: 47, data: [{ ok: true }] }]) {
  decoded = null; for (const part of new parser.Encoder().encode(value)) decoder.add(part);
  assert.equal(decoded.type, value.type); assert.equal(decoded.id, value.id); assert.deepEqual(decoded.data, value.data);
}
const invalid = [];
for (const size of [0, 4, 16, packet.length - 1]) invalid.push(packet.subarray(0, size));
invalid.push(Buffer.concat([packet, Buffer.from([0])]));
for (const [offset, value] of [[0,0],[6,2],[7,1],[16,255]]) { const bad = Buffer.from(packet); bad[offset] = value; invalid.push(bad); }
const tooMany = Buffer.from(packet); tooMany.writeUInt16LE(2048,4); invalid.push(tooMany);
const badTime = Buffer.from(packet); badTime.writeDoubleLE(Infinity,8); invalid.push(badTime);
const flags = Buffer.from(packet); flags[flags.length-1] = 255; invalid.push(flags);
for (const bad of invalid) assert.throws(() => codec.decodePacket(bad));
assert.throws(() => codec.encodeRows([['a',1,Infinity,0,0,0,0,0]], () => 1));
assert.throws(() => codec.encodeRows([['a',1,0,0,0,0,0,8]], () => 1));
assert.throws(() => codec.encodeRows(rows, () => 0));
const extreme = [[1, Number.MAX_SAFE_INTEGER, -2147483.648, 2147483.647, -2147483.648, 2147483.647, -214748.3648, 7]];
assert.deepEqual(codec.decodeRows(codec.encodeRows(extreme, id => id)), extreme);
const old = new PlayerFrameCompression().encode(rows, 200);
const oldBytes = Buffer.byteLength(JSON.stringify({ roomId: payload.roomId, t: payload.t, reliable: false, ...old }));
if (process.argv.includes('--write-fixture')) fs.writeFileSync(path.join(__dirname,'fixtures/player-frame-binary.json'), JSON.stringify({
  packet: packet.toString('base64'), payload: { roomId: payload.roomId, t: payload.t, reliable: false, players: expected },
  invalid: invalid.map(buffer => buffer.toString('base64')),
  extreme: { packet: codec.encodePacket({ ...payload, reliable:true, playersBinary:codec.encodeRows(extreme,id=>id) }).toString('base64'), expected:extreme }
}, null, 2) + '\n');
console.log(`Binary movement PASS: exact rounded values/large sequences, one frame, standard events/ACK/binary attachments compatible, malformed packets rejected; sample ${oldBytes} -> ${packet.length} bytes.`);
