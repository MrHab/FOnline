#!/usr/bin/env node
'use strict';

// Local manual playtest: normal server/rules, persistent isolated saves.
// Deliberately does not import automated-test fixtures or seed characters.
const fs = require('node:fs');
const path = require('node:path');
const net = require('node:net');
const cp = require('node:child_process');
const assert = require('node:assert/strict');
const ROOT = path.resolve(__dirname, '..');
const SESSION = path.join(ROOT, '.tmp/economy-playtest/closed-economy-v1');
const PORT = 13001;
const dataDir = path.join(SESSION, 'data');
const recordFile = path.join(SESSION, 'session.json');
const real = file => path.resolve(file).toLowerCase();

async function main() {
  assert.equal(Number(process.versions.node.split('.')[0]), 22, 'Use Node.js 22');
  assert.equal(process.argv.length, 2, 'This launcher has no fixture or grant options');
  const baseline = cp.spawnSync(process.execPath, ['tools/economy-playtest-baseline.js', '--verify'],
    { cwd: ROOT, encoding: 'utf8', windowsHide: true });
  assert.equal(baseline.status, 0, baseline.stderr || 'Starting balance differs');
  const free = await new Promise((resolve, reject) => {
    const probe = net.createServer();
    probe.once('error', error => error.code === 'EADDRINUSE' ? resolve(false) : reject(error));
    probe.listen(PORT, '127.0.0.1', () => probe.close(() => resolve(true)));
  });
  assert(free, `Port ${PORT} is already in use. Existing processes were not stopped.`);
  fs.mkdirSync(dataDir, { recursive: true });
  assert.notEqual(real(dataDir), real(path.join(ROOT, 'data')));
  if (fs.existsSync(recordFile)) {
    const previous = JSON.parse(fs.readFileSync(recordFile, 'utf8'));
    assert.equal(previous.kind, 'roa.localEconomyPlaytest.v1');
    assert.equal(real(previous.dataDir), real(dataDir));
  }
  // Existing server review mode binds the HTTP/Socket.IO listener to loopback.
  // Its WebGL directory is irrelevant to the Editor client; gameplay is normal.
  const staticDir = path.join(SESSION, 'unused-webgl'); fs.mkdirSync(staticDir, { recursive: true });
  for (const key of Object.keys(process.env)) if (/^(?:KROMKA_|COMBAT_RUNTIME_|ROA_UNITY_)/u.test(key)) delete process.env[key];
  delete process.env.DEV_ADMIN_TOKEN;
  delete process.env.RESOURCE_RESPAWN_MS;
  delete process.env.SESSION_LOCK_MS;
  delete process.env.WASTELAND_SIM_SAVE_INTERVAL_MS;
  delete process.env.WASTELAND_SIM_TICK_MS;
  delete process.env.TICK_RATE;
  process.env.PORT = String(PORT);
  process.env.DATA_DIR = dataDir;
  process.env.DEV_API_MODE = 'disabled';
  process.env.ROA_UNITY_REVIEW_BUILD_DIR = staticDir;
  const record = { kind: 'roa.localEconomyPlaytest.v1', pid: process.pid, node: process.version,
    baseUrl: `http://127.0.0.1:${PORT}`, dataDir, startedAt: new Date().toISOString(),
    baseline: 'closed-economy-v1', opening: 'normal new account/character flow; no fixture endowment',
    loopbackOnly: true, keepSavesOnExit: true, status: 'starting' };
  fs.writeFileSync(recordFile, JSON.stringify(record, null, 2) + '\n');
  process.once('exit', () => {
    record.status = 'stopped'; record.endedAt = new Date().toISOString();
    fs.writeFileSync(recordFile, JSON.stringify(record, null, 2) + '\n');
  });
  console.log(`Local playtest ${record.baseUrl}; saves: ${dataDir}; normal rules, no grants.`);
  require('../server.js');
}
main().catch(error => { console.error(error.message); process.exitCode = 1; });
