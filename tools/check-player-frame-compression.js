'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path'), crypto = require('node:crypto');
const { gzipSync } = require('node:zlib');
const { PlayerFrameCompression, MAX_PLAYER_FRAME_BYTES } = require('../src/server/player-frame-compression');
const { playerFrameRows } = require('./lib/player-frame-decoder');
const codec = new PlayerFrameCompression();
const rows = Array.from({ length: 200 }, (_, i) => [
  'socket_' + i.toString().padStart(20, '0'), 500 + i, i * .123, -i * .321,
  (i % 5) * .18, (i % 7) * -.11, i * .0071, i % 8
]);
const packed = codec.encode(rows, 200);
assert.equal(packed.players, undefined);
assert.deepEqual(playerFrameRows(packed), JSON.parse(JSON.stringify(rows)));
const before = Buffer.byteLength(JSON.stringify({ players: rows })), after = Buffer.byteLength(JSON.stringify(packed));
assert(after < before * .5, 'Dense crowd frame did not materially shrink');
assert.equal(codec.metrics().compressed, 1);
assert.equal(codec.metrics().fanoutBytesAvoided, (before - after) * 200);
const small = rows.slice(0, 1);
assert.equal(codec.encode(small).players, small, 'Small packets should retain the plain format');
const incompressible = [[crypto.randomBytes(2048).toString('base64'), 1, 0, 0, 0, 0, 0, 0]];
assert.equal(codec.encode(incompressible).players, incompressible, 'Base64 overhead inflated a frame');
const tooLarge = [['x'.repeat(MAX_PLAYER_FRAME_BYTES), 1, 0, 0, 0, 0, 0, 0]];
assert.equal(codec.encode(tooLarge).players, tooLarge, 'Packed data exceeded the client bound');

const unicode = Array.from({ length: 24 }, (_, i) => ['Створ 🛠 \\" ' + i, 9007199254740991 - i,
  -0.001 * i, 0, -4.125, 3.375, -3.1416, i % 8]);
const payload = { roomId: 'room_Створ', t: 123456789, reliable: true, ...codec.encode(unicode) };
assert(payload.playersGzip);
assert.deepEqual(playerFrameRows(payload), JSON.parse(JSON.stringify(unicode)));
const corrupted = Buffer.from(payload.playersGzip, 'base64'); corrupted[corrupted.length - 8] ^= 0xff;
const fixture = {
  frames: [{ expected: unicode, payload }, { expected: small, payload: { roomId: 'small', players: small } },
    { expected: [], payload: { roomId: 'empty', players: [] } }],
  invalid: [
    { ...payload, playersGzip: 'not!base64' }, { ...payload, playersBytes: -1 },
    { ...payload, playersBytes: MAX_PLAYER_FRAME_BYTES + 1 }, { ...payload, playersBytes: payload.playersBytes - 1 },
    { ...payload, playersGzip: corrupted.toString('base64') },
    { playersGzip: gzipSync('not json').toString('base64'), playersBytes: 8 },
    { playersGzip: gzipSync('x'.repeat(10000)).toString('base64'), playersBytes: 10 },
    { playersGzip: payload.playersGzip, playersBytes: 'invalid' }
  ]
};
if (process.argv.includes('--write-fixture')) {
  const file = path.join(__dirname, 'fixtures/player-frame-compression.json');
  fs.mkdirSync(path.dirname(file), { recursive: true });
  fs.writeFileSync(file, JSON.stringify(fixture, null, 2) + '\n');
}
console.log(`Player frame compression OK: ${rows.length} exact rows, all flags, Unicode/large sequences, small/incompressible/oversized fallback; ${before} -> ${after} bytes (${Math.round(100 * (1 - after / before))}% saved).`);
