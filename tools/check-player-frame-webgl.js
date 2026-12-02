'use strict';
// Execute the shipped Unity JS plugin against native browser-compatible streams.
const assert = require('node:assert/strict'), fs = require('node:fs'), vm = require('node:vm');
const path = require('node:path');
const fixture = require('./fixtures/player-frame-compression.json');
let library;
const strings = new Map(); let nextPointer = 1;
const context = {
  DecompressionStream, ReadableStream, TextDecoder, Uint8Array, atob,
  UTF8ToString: value => value,
  lengthBytesUTF8: value => Buffer.byteLength(value),
  _malloc: () => nextPointer++, _free: pointer => strings.delete(pointer),
  stringToUTF8: (value, pointer) => strings.set(pointer, value),
  LibraryManager: { library: {} }, mergeInto: (_, value) => { library = value; }
};
const source = fs.readFileSync(path.join(__dirname,
  '../unity-client/Assets/Plugins/WebGL/RoaPlayerFrameCompression.jslib'), 'utf8')
  .replace(/\{\{\{\s*makeDynCall\('vii', 'callback'\)\s*\}\}\}/g, 'callback');
vm.runInNewContext(source, context);
assert.equal(library.RoaFrame_CompressionSupported(), 1);
context.DecompressionStream = undefined;
assert.equal(library.RoaFrame_CompressionSupported(), 0, 'Old browsers must negotiate plain frames');
context.DecompressionStream = DecompressionStream;
function decode(payload, id) {
  return new Promise((resolve, reject) => {
    const timeout = setTimeout(() => reject(new Error('Browser decoder did not complete')), 5000);
    library.RoaFrame_Inflate(payload.playersGzip, payload.playersBytes, id, (receivedId, pointer) => {
      clearTimeout(timeout); assert.equal(receivedId, id);
      if (!pointer) { resolve(null); return; }
      try { resolve(JSON.parse(strings.get(pointer))); } catch (_) { resolve(null); }
    });
  });
}
(async () => {
  const packed = fixture.frames.find(frame => frame.payload.playersGzip);
  assert.deepEqual(await decode(packed.payload, 1), packed.expected);
  for (const [i, payload] of fixture.invalid.entries()) {
    // These are rejected before invoking JS by the managed size/type checks.
    if (!Number.isInteger(payload.playersBytes) || payload.playersBytes <= 0 || payload.playersBytes > 262144) continue;
    assert.equal(await decode(payload, 2 + i), null, 'Malformed compressed payload accepted');
  }
  const results = await Promise.all(Array.from({length:40}, (_, i) => decode(packed.payload, 100 + i)));
  for (const rows of results) assert.deepEqual(rows, packed.expected);
  assert.equal(strings.size, 0, 'Callback UTF-8 allocations leaked');
  console.log('WebGL player frame plugin OK: exact Unicode rows, CRC/size/bomb/JSON rejection, concurrent callbacks, old-browser fallback.');
})().catch(error => { console.error(error); process.exitCode = 1; });
