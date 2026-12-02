'use strict';
process.env.NODE_ENV = 'test';
// Cold world-catalogue startup can exceed the combat harness's 30s default.
process.env.COMBAT_RUNTIME_WAIT_MS ||= '120000';
const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const h = require('./check-combat-runtime');
const startNginx = require('./lib/nginx-delivery-fixture');

function jpegSize(bytes) {
  assert.equal(bytes.readUInt16BE(0), 0xffd8, 'Not a JPEG image');
  for (let at = 2; at + 9 < bytes.length;) {
    assert.equal(bytes[at], 0xff, 'Malformed JPEG marker');
    const marker = bytes[at + 1], length = bytes.readUInt16BE(at + 2);
    assert(length >= 2 && at + 2 + length <= bytes.length, 'Truncated JPEG segment');
    if ([0xc0, 0xc1, 0xc2].includes(marker)) return [bytes.readUInt16BE(at + 7), bytes.readUInt16BE(at + 5)];
    assert.notEqual(marker, 0xda, 'JPEG frame header missing');
    at += length + 2;
  }
  throw new Error('JPEG dimensions missing');
}

async function checkMaps(origin, ids) {
  const root = origin + '/assets/zone-maps/';
  const manifestUrl = root + 'manifest.json?cache=2';
  const response = await fetch(manifestUrl);
  assert.equal(response.status, 200);
  assert.equal(response.headers.get('cache-control'), 'no-cache', 'Map hashes must be revalidated after recapture');
  const manifestBytes = Buffer.from(await response.arrayBuffer());
  const manifest = JSON.parse(manifestBytes.toString('utf8'));
  assert.equal(manifest.schema, 'kromka.zoneMaps.v1');
  assert.equal(manifest.pixels, 1024);
  assert.deepEqual(Object.keys(manifest.zones).sort(), ids, 'A public location is missing its map');
  const etag = response.headers.get('etag');
  assert(etag, 'Manifest has no revalidation token');
  const unchanged = await fetch(manifestUrl, {headers: {'If-None-Match': etag, 'Cache-Control': 'max-age=0'}});
  assert.equal(unchanged.status, 304);
  assert.equal(unchanged.headers.get('cache-control'), 'no-cache');
  assert.equal((await unchanged.arrayBuffer()).byteLength, 0);
  const legacy = await fetch(root + 'manifest.json');
  assert.equal(legacy.status, 200);
  assert.equal(legacy.headers.get('cache-control'), 'no-cache');
  assert.deepEqual(Buffer.from(await legacy.arrayBuffer()), manifestBytes);
  for (const suffix of ['', '?v=old']) {
    const fallback = await fetch(root + encodeURIComponent(ids[0]) + '.jpg' + suffix, { method: 'HEAD' });
    assert.equal(fallback.status, 200);
    assert.equal(fallback.headers.get('cache-control'), 'no-cache');
  }
  for (let offset = 0; offset < ids.length; offset += 8) {
    await Promise.all(ids.slice(offset, offset + 8).map(async id => {
      const hash = manifest.zones[id];
      assert.match(hash, /^[0-9a-f]{10}$/);
      const image = await fetch(root + encodeURIComponent(id) + '.jpg?v=' + hash);
      assert.equal(image.status, 200, 'Image request failed: ' + id);
      assert.equal(image.headers.get('content-type'), 'image/jpeg');
      assert.match(image.headers.get('cache-control'), /max-age=31536000, immutable/);
      const bytes = Buffer.from(await image.arrayBuffer());
      assert.deepEqual(jpegSize(bytes), [1024, 1024], 'Wrong map resolution: ' + id);
      assert.equal(crypto.createHash('sha1').update(bytes).digest('hex').slice(0, 10), hash, 'Stale image contents: ' + id);
    }));
  }
  return manifestBytes;
}

(async () => {
  let account, front;
  try {
    await h.startServer();
    assert.equal((await h.request('/health')).statusCode, 200);
    account = await h.registerAccount('mapshots', Date.now().toString(36));
    await h.connectAndJoin(account);
    const world = JSON.parse((await h.request('/api/world-map')).body).map;
    const locations = JSON.parse((await h.request('/api/locations')).body).locations;
    const ids = [...new Set([...world.zones.map(z => z.id), ...Object.keys(locations)])].sort();
    assert(ids.length >= 197, 'Public map catalogue is incomplete');
    const body = await checkMaps(h.baseUrl(), ids);
    front = await startNginx(h.baseUrl(), '/assets/zone-maps/manifest.json', body);
    if (front) await checkMaps(front.baseUrl, ids);
    console.log('PASS zone map assets: ' + ids.length + ' public locations, actual HTTP JPEGs 1024x1024 and matching hashes, manifest revalidation/304, versioned and fallback image caching, health and Socket.IO login. Origins: Node' + (front ? ' and Nginx.' : '.'));
  } finally {
    if (account?.socket) h.closeSocket(account.socket);
    try { if (front) await front.stop(); }
    finally { await h.stopServer(); h.cleanupSync(); }
  }
})().catch(error => { console.error(error); console.error(h.serverLogs().slice(-1500)); process.exitCode = 1; });
