#!/usr/bin/env node
'use strict';

// Доставка Unity WebGL-сборки: кодек предсжатого файла определяется по первым
// байтам, объявляется только принимающему его клиенту, сопровождается Vary и не
// объявляется на частичный запрос. Логика проверяется и на чистых функциях, и
// на живом сервере — временными файлами в public/unity/Build/.

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const http = require('node:http');
const crypto = require('node:crypto');
const zlib = require('node:zlib');

const root = path.resolve(__dirname, '..');
const delivery = require('../src/server/webgl-delivery');

// --- определение кодека -------------------------------------------------------------
const gzipHead = Buffer.from([0x1f, 0x8b, 0x08, 0x00]);
const brotliHead = Buffer.from([0x1b, 0x2e, 0x00, 0xf8]);
assert.equal(delivery.sniffUnityWebEncoding(gzipHead), 'gzip');
assert.equal(delivery.sniffUnityWebEncoding(brotliHead), 'br', 'Brotli has no signature, so everything else in .unityweb is brotli.');
assert.equal(delivery.sniffUnityWebEncoding(Buffer.from([0x1f, 0x8b])), '', 'A truncated head declares nothing.');
assert.equal(delivery.sniffUnityWebEncoding(null), '');
// Зарезервированные биты флага у gzip нулевые: иначе это не gzip.
assert.equal(delivery.sniffUnityWebEncoding(Buffer.from([0x1f, 0x8b, 0x08, 0xe0])), 'br');
// Настоящий gzip и настоящий brotli, а не только выдуманные заголовки.
assert.equal(delivery.sniffUnityWebEncoding(zlib.gzipSync(Buffer.from('кромка')).subarray(0, 4)), 'gzip');
assert.equal(delivery.sniffUnityWebEncoding(zlib.brotliCompressSync(Buffer.from('кромка')).subarray(0, 4)), 'br');

assert.equal(delivery.encodingForRequest('/unity/Build/a.data.br'), 'br');
assert.equal(delivery.encodingForRequest('/unity/Build/a.data.gz'), 'gzip');
assert.equal(delivery.encodingForRequest('/unity/Build/a.data.unityweb', gzipHead), 'gzip');
assert.equal(delivery.encodingForRequest('/unity/Build/a.data.unityweb', brotliHead), 'br');
assert.equal(delivery.encodingForRequest('/unity/index.html'), '', 'Plain files carry no pre-compressed codec.');

// --- разбор Accept-Encoding ------------------------------------------------------------
assert.equal(delivery.clientAcceptsEncoding('gzip, deflate, br', 'br'), true);
assert.equal(delivery.clientAcceptsEncoding('gzip, deflate', 'br'), false);
assert.equal(delivery.clientAcceptsEncoding('gzip, br;q=0', 'br'), false, 'q=0 forbids the codec outright.');
assert.equal(delivery.clientAcceptsEncoding('br;q=0.2', 'br'), true);
assert.equal(delivery.clientAcceptsEncoding('*', 'br'), true);
assert.equal(delivery.clientAcceptsEncoding('identity;q=1, *;q=0', 'br'), false);
assert.equal(delivery.clientAcceptsEncoding('br;q=0, *', 'br'), false, 'An explicit entry beats the wildcard.');
assert.equal(delivery.clientAcceptsEncoding('', 'br'), false, 'No header means identity only.');
assert.equal(delivery.clientAcceptsEncoding('gzip, br', ''), false);

// --- итоговые заголовки ответа -----------------------------------------------------------
assert.deepEqual(delivery.unityDeliveryHeaders('/unity/Build/a.wasm.unityweb', brotliHead, { 'accept-encoding': 'gzip, br' }),
  { contentType: 'application/wasm', encoding: 'br', vary: true });
assert.deepEqual(delivery.unityDeliveryHeaders('/unity/Build/a.framework.js.unityweb', gzipHead, { 'accept-encoding': 'gzip' }),
  { contentType: 'application/javascript', encoding: 'gzip', vary: true });
assert.deepEqual(delivery.unityDeliveryHeaders('/unity/Build/a.data.unityweb', brotliHead, { 'accept-encoding': 'gzip' }),
  { contentType: 'application/octet-stream', encoding: '', vary: true },
  'A client without brotli gets the raw file and the Unity loader unpacks it.');
assert.deepEqual(delivery.unityDeliveryHeaders('/unity/Build/a.data.unityweb', brotliHead, { 'accept-encoding': 'br', range: 'bytes=0-99' }),
  { contentType: 'application/octet-stream', encoding: '', vary: true },
  'A byte range of a compressed body cannot be decoded, so no codec is announced.');
assert.deepEqual(delivery.unityDeliveryHeaders('/unity/index.html', null, { 'accept-encoding': 'br' }),
  { contentType: '', encoding: '', vary: false });

// Behavioral checks use the ordinary server with a private DATA_DIR.
// WEBGL_NGINX_BINARY optionally adds the real deployment snippet in front.
const h = require('./check-combat-runtime');
const startNginx = require('./lib/nginx-delivery-fixture');
const { io } = require('socket.io-client');
const { performance } = require('node:perf_hooks');
const buildDir = path.join(root, 'public', 'unity', 'Build');
const nonce = crypto.randomBytes(8).toString('hex');
const fixtures = [];
for (const [extension, type, payload] of [
  ['wasm', 'application/wasm', Buffer.from([0, 97, 115, 109, 1, 0, 0, 0])],
  ['framework.js', 'application/javascript', Buffer.from('globalThis.deliveryFixture = true;\n')],
  ['data', 'application/octet-stream', Buffer.from('Кромка: точные байты данных')]
]) {
  for (const encoding of ['', 'gzip', 'br']) {
    const body = encoding === 'gzip' ? zlib.gzipSync(payload)
      : encoding === 'br' ? zlib.brotliCompressSync(payload) : payload;
    fixtures.push({ name: '__delivery-' + nonce + '-' + (encoding || 'identity') + '.' + extension + (encoding ? '.unityweb' : ''),
      body, payload, encoding, type });
  }
}
const loaderBody = Buffer.from('// Own Unity delivery cache fixture ' + nonce);
const loaderName = crypto.createHash('md5').update(loaderBody).digest('hex') + '.loader.js';
const hashedPayload = fixtures.find(fixture => fixture.encoding === 'gzip' && fixture.type === 'application/octet-stream');
const hashedPayloadName = crypto.createHash('sha256').update(hashedPayload.body).digest('hex') + '.data.unityweb';
const created = [];
const observations = [];
const report = { schema: 'roa.webglDeliveryBehaviorCheck.v1', status: 'RUNNING',
  nodeVersion: process.version, privateDataDir: h.DATA_DIR, observations };
let front = null;

function request(base, route, headers = {}, method = 'GET') {
  return new Promise((resolve, reject) => {
    const start = performance.now();
    const req = http.request(base + route, { method, headers, timeout: 10000 }, res => {
      const chunks = []; let bytes = 0;
      res.on('data', chunk => {
        bytes += chunk.length;
        if (bytes > 16 * 1024 * 1024) req.destroy(new Error('Own fixture response cap'));
        else chunks.push(chunk);
      });
      res.on('error', reject);
      res.on('end', () => {
        if (!res.complete) return reject(new Error('Incomplete HTTP response'));
        const body = Buffer.concat(chunks);
        observations.push({ base, route, method, requestHeaders: headers, status: res.statusCode,
          headers: res.headers, bytes: body.length,
          bodySHA256: crypto.createHash('sha256').update(body).digest('hex'),
          elapsedMs: performance.now() - start });
        resolve({ status: res.statusCode, headers: res.headers, body });
      });
    });
    req.on('timeout', () => req.destroy(new Error('Delivery HTTP timeout')));
    req.on('error', reject); req.end();
  });
}

async function connection(base) {
  const socket = io(base, { transports: ['websocket'], forceNew: true, reconnection: false, timeout: 5000 });
  try {
    await new Promise((resolve, reject) => {
      socket.once('connect', resolve); socket.once('connect_error', reject);
    });
  } finally { socket.close(); }
}

function checkOriginHeaders(headers, servedByNode) {
  // Nginx serves identity files directly. Only an origin-specific response
  // must retain Origin in the cache key.
  const allowed = headers['access-control-allow-origin'];
  if (!servedByNode && (allowed === undefined || allowed === '*')) return;
  assert.equal(allowed, h.baseUrl());
  const varies = String(headers.vary || '').toLowerCase().split(',').map(token => token.trim());
  assert(varies.includes('origin'), 'An origin-specific response must keep Vary: Origin');
}

async function checkBase(base) {
  const loader = await request(base, '/unity/Build/' + loaderName);
  assert.equal(loader.status, 200);
  assert.equal(loader.headers['cache-control'], 'public, max-age=31536000, immutable');
  assert.equal(loader.headers['content-encoding'], undefined);
  assert.deepEqual(loader.body, loaderBody);
  const hashed = await request(base, '/unity/Build/' + hashedPayloadName, { 'Accept-Encoding': 'gzip, br' });
  assert.equal(hashed.headers['cache-control'], 'public, max-age=31536000, immutable');
  assert.equal(hashed.headers['content-encoding'], 'gzip');
  assert.deepEqual(hashed.body, hashedPayload.body);
  const hashedFresh = await request(base, '/unity/Build/' + hashedPayloadName,
    { 'Accept-Encoding': 'gzip, br', 'If-None-Match': hashed.headers.etag });
  assert.equal(hashedFresh.status, 304);
  assert.equal(hashedFresh.body.length, 0);
  assert.equal(hashedFresh.headers['cache-control'], 'public, max-age=31536000, immutable');
  for (const fixture of fixtures) {
    const route = '/unity/Build/' + fixture.name;
    const servedByNode = base === h.baseUrl() || !!fixture.encoding;
    const announced = await request(base, route, { 'Accept-Encoding': 'gzip, deflate, br', Origin: h.baseUrl() });
    assert.equal(announced.status, 200);
    assert.equal(announced.headers['content-encoding'], fixture.encoding || undefined);
    assert.equal(announced.headers['content-type'], fixture.type);
    assert.equal(String(announced.headers.vary || '').toLowerCase().split(/,\s*/).includes('accept-encoding'),
      !!fixture.encoding, 'Encoded negotiation varies by Accept-Encoding; unrelated CORS Vary is allowed');
    assert.equal(announced.headers['cache-control'], 'no-cache');
    checkOriginHeaders(announced.headers, servedByNode);
    assert.equal(Number(announced.headers['content-length']), fixture.body.length);
    assert.deepEqual(announced.body, fixture.body);
    if (fixture.encoding === 'br') assert.deepEqual(zlib.brotliDecompressSync(announced.body), fixture.payload);
    if (fixture.encoding === 'gzip') assert.deepEqual(zlib.gunzipSync(announced.body), fixture.payload);
    for (const encoding of ['identity', 'br;q=0, gzip;q=0', 'br;q=0, gzip;q=0, *;q=1']) {
      const fallback = await request(base, route, { 'Accept-Encoding': encoding });
      assert.equal(fallback.headers['content-encoding'], undefined, 'An explicit q=0 overrides wildcard');
      assert.deepEqual(fallback.body, fixture.body);
    }
    if (fixture.encoding) {
      const weighted = await request(base, route, { 'Accept-Encoding': fixture.encoding + ';q=0.5' });
      assert.equal(weighted.headers['content-encoding'], fixture.encoding);
    }
    const version = crypto.createHash('sha256').update(fixture.body).digest('hex');
    const stamped = await request(base, route + '?v=' + version);
    assert.equal(stamped.headers['cache-control'], 'public, max-age=31536000, immutable');
    assert.equal(stamped.headers['content-encoding'], undefined, 'No Accept-Encoding keeps the original fallback');
    assert.deepEqual(stamped.body, fixture.body);
    const codecOnly = await request(base, route + '?v=gzip-1');
    assert.equal(codecOnly.headers['cache-control'], 'no-cache');
    const ranged = await request(base, route, { 'Accept-Encoding': 'gzip, br', Origin: h.baseUrl(), Range: 'bytes=0-3' });
    assert.equal(ranged.status, 206);
    checkOriginHeaders(ranged.headers, servedByNode);
    assert.equal(ranged.headers['content-encoding'], undefined);
    assert.equal(ranged.headers['content-range'], 'bytes 0-3/' + fixture.body.length);
    assert.deepEqual(ranged.body, fixture.body.subarray(0, 4));
    const unsatisfiable = await request(base, route, { 'Accept-Encoding': 'gzip, br', Range: 'bytes=99999999-' });
    assert.equal(unsatisfiable.status, 416);
    assert.equal(unsatisfiable.headers['content-encoding'], undefined);
    assert.equal(unsatisfiable.headers['content-range'], 'bytes */' + fixture.body.length);
    const fresh = await request(base, route, { 'Accept-Encoding': 'gzip, br', Origin: h.baseUrl(), 'If-None-Match': announced.headers.etag });
    assert.equal(fresh.status, 304);
    checkOriginHeaders(fresh.headers, servedByNode);
    assert.equal(fresh.body.length, 0);
    assert.equal(fresh.headers['cache-control'], 'no-cache');
    assert.equal(String(fresh.headers.vary || '').toLowerCase().split(/,\s*/).includes('accept-encoding'),
      !!fixture.encoding);
    const head = await request(base, route, { 'Accept-Encoding': 'gzip, br', Origin: h.baseUrl() }, 'HEAD');
    assert.equal(head.status, 200); assert.equal(head.body.length, 0);
    checkOriginHeaders(head.headers, servedByNode);
    assert.equal(Number(head.headers['content-length']), fixture.body.length);
    assert.equal(head.headers['content-encoding'], fixture.encoding || undefined);
  }
  const health = await request(base, '/health');
  assert.equal(health.status, 200); assert.equal(JSON.parse(health.body).ok, true);
  await connection(base);
}

(async () => {
  fs.mkdirSync(buildDir, { recursive: true });
  const large = { name: '__delivery-' + nonce + '-throughput.data.unityweb',
    body: zlib.gzipSync(crypto.randomBytes(8 * 1024 * 1024)) };
  for (const fixture of [...fixtures, { name: loaderName, body: loaderBody },
    { name: hashedPayloadName, body: hashedPayload.body }, large]) {
    const file = path.join(buildDir, fixture.name);
    fs.writeFileSync(file, fixture.body, { flag: 'wx' }); created.push(file);
  }
  await h.startServer();
  front = await startNginx(h.baseUrl(), '/unity/Build/' + loaderName, loaderBody);
  const bases = [h.baseUrl(), ...(front ? [front.baseUrl] : [])];
  for (const base of bases) {
    await checkBase(base);
    const response = await request(base, '/unity/Build/' + large.name, { 'Accept-Encoding': 'gzip, br' });
    assert.equal(response.status, 200); assert.equal(response.headers['content-encoding'], 'gzip');
    assert.deepEqual(response.body, large.body);
  }
  report.nginxUsed = !!front; report.largeTransferBytes = large.body.length;
  report.largeTransferScope = 'One8MiB incompressible gzip body direct and via proxy; byte correctness and elapsed time only, not an internet capacity benchmark.';
  report.status = 'PASS';
  console.log('WebGL delivery OK: gzip/Brotli/identity, q=0, MIME, cache, exact Range/304/HEAD, health and Socket.IO'
    + (front ? ', real Nginx proxy, streamed8MiB body.' : '. Real Nginx not run (set WEBGL_NGINX_BINARY).'));
})().catch(error => {
  report.status = 'FAIL'; report.error = error.stack; console.error(error); process.exitCode = 1;
}).finally(async () => {
  try { if (front) await front.stop(); }
  catch (error) { report.status = 'FAIL'; report.cleanupError = error.stack; process.exitCode = 1; console.error(error); }
  await h.stopServer();
  for (const file of created) fs.rmSync(file, { force: true });
  h.cleanupSync();
  report.createdFixtureFilesRemoved = created.every(file => !fs.existsSync(file));
  report.nginx = front?.state || null;
  report.privateDataDirRemoved = !fs.existsSync(h.DATA_DIR);
  if (process.env.WEBGL_DELIVERY_REPORT_DIR) {
    fs.mkdirSync(process.env.WEBGL_DELIVERY_REPORT_DIR, { recursive: true });
    fs.writeFileSync(path.join(process.env.WEBGL_DELIVERY_REPORT_DIR, 'report.json'),
      JSON.stringify(report, null, 2) + '\n', { flag: 'wx' });
  }
});
