#!/usr/bin/env node
'use strict';
// Invokes the live editor runner against a separately owned disposable fixture.
// The fixture owner stops its process after restored.json; this driver never
// stops Unity or a pre-existing server and never writes authored/runtime data.
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const root = path.resolve(__dirname, '..'), library = path.join(root, 'unity-client', 'Library');
const arg = (name, fallback) => process.argv.find(value => value.startsWith(`--${name}=`))?.slice(name.length + 3) || fallback;
const stage = arg('stage'), runId = arg('run', `building_${Date.now().toString(36)}`);
const sessionFile = path.resolve(arg('session', path.join(root, '.tmp/building-upgrades-unity/session.json')));
const output = path.join(library, 'ConnectedEconomyJourney', runId, stage || 'unknown');
const gate = path.join(library, 'roa-agent-request.json'), response = path.join(library, 'roa-agent-response.json');
const request = path.join(library, 'roa-connected-economy-request.json');
const cancel = path.join(library, 'roa-connected-economy-cancel.json');
const read = file => JSON.parse(fs.readFileSync(file, 'utf8'));
const write = (file, value) => fs.writeFileSync(file, JSON.stringify(value), 'utf8');
const pause = ms => new Promise(resolve => setTimeout(resolve, ms));
function verifySaved(stage, dataDir, report) {
  const saves = read(path.join(dataDir, 'saves.json')), characterId = report.self.characterId;
  const ownerIds = Object.keys(saves.characters).filter(uid => saves.characters[uid][characterId]);
  assert.equal(ownerIds.length, 1); const uid = ownerIds[0];
  assert.equal(saves.accounts[uid].marks, report.marksAfter, 'ACK wallet differs from durable account');
  let tiers;
  if (stage === 'buildingPersonal') {
    tiers = saves.personalBases[uid].objects.map(row => ({ id: row.id, tier: row.buildingTier }));
    for (const row of report.buildingState.objects) assert.equal(tiers.find(value => value.id === row.id)?.tier, row.buildingTier);
  } else if (stage === 'buildingPlot') {
    const match = Object.values(saves.craftingPlots.plots).find(row => row.objectId === report.buildingState.objectId);
    assert(match); assert.equal(match.buildingTier, report.buildingState.buildingTier);
    tiers = [{ id: match.id || match.objectId, tier: match.buildingTier }];
  } else {
    tiers = [];
    for (const profile of report.buildingState.bases) for (const [slotId, row] of Object.entries(profile.runtime?.moduleTiers || {})) {
      const stored = saves.kromkaClans.bases[profile.id]?.moduleTiers?.[slotId];
      assert.equal(stored?.buildingTier, row.buildingTier); tiers.push({ id: `${profile.id}:${slotId}`, tier: row.buildingTier });
    }
    if (!report.reviewOnly) assert(tiers.some(row => row.id === report.upgradedModule && row.tier > 1));
  }
  return { accountMarks: saves.accounts[uid].marks, tiers, durableAccountAndDomainAgree: true };
}
async function command(command, fields = {}) {
  assert(!fs.existsSync(gate), 'A Unity gate request is already pending');
  const previous = fs.existsSync(response) ? fs.statSync(response).mtimeMs : 0;
  write(gate, { command, ...fields });
  const deadline = Date.now() + 90000;
  while (Date.now() < deadline) {
    if (!fs.existsSync(gate) && fs.existsSync(response) && fs.statSync(response).mtimeMs > previous) return read(response);
    await pause(500);
  }
  throw new Error('Editor command did not return; compilation/import may still be active');
}
async function run() {
  let owned = false;
  fs.mkdirSync(output, { recursive: true });
  try {
    assert.equal(Number(process.versions.node.split('.')[0]), 22);
    assert(['buildingPersonal', 'buildingPlot', 'buildingClan'].includes(stage), 'Unknown building stage');
    assert(!fs.existsSync(request), 'Another editor journey request exists');
    const ping = await command('ping'); assert(ping.ok && ping.message.includes('(edit)'), 'Foreign Play Mode is active');
    const session = read(sessionFile), url = new URL(session.baseUrl);
    assert(url.hostname === '127.0.0.1' && url.port !== '3000');
    assert.equal(session.scope, { buildingPersonal: 'personal', buildingPlot: 'city', buildingClan: 'clan' }[stage]);
    const health = await fetch(`${session.baseUrl}/health`); assert(health.ok && (await health.json()).ok);
    write(request, { ...session, runId, stage, output, targetTier: Number(arg('target-tier', '2')),
      reviewOnly: process.argv.includes('--review-only') }); owned = true;
    const invoked = await command('executeMenu', { path: 'Realm of Ashes/Checks/Connected economy journey' }); assert(invoked.ok, invoked.message);
    const deadline = Date.now() + 330000;
    let status = '', report;
    while (Date.now() < deadline) {
      if (fs.existsSync(path.join(output, 'report.json'))) { report = read(path.join(output, 'report.json')); break; }
      const stateFile = path.join(output, 'status.json');
      if (fs.existsSync(stateFile)) {
        const next = read(stateFile).step || read(stateFile).status;
        if (status !== next) { status = next; console.log(`${stage}: ${status}`); }
      }
      await pause(500);
    }
    assert(report, 'No result was produced; success was not inferred');
    const restoreFile = path.join(output, 'restored.json');
    for (let n = 0; n < 100 && !fs.existsSync(restoreFile) && report.status !== 'BLOCKED'; n++) await pause(300);
    const restoration = fs.existsSync(restoreFile) ? read(restoreFile) : null;
    const summary = { status: report.status, stage, output, report, restoration, fixtureScope: session.scope,
      isolatedPort: url.port, fixtureStopOwnedByCaller: true, userServerAndEditorUntouched: true };
    if (report.status === 'PASS') summary.persistedEvidence = verifySaved(stage, session.dataDir, report);
    write(path.join(output, 'driver-summary.json'), summary);
    if (report.status !== 'BLOCKED') assert(restoration?.environmentRestored && restoration.preferencesRestored
      && restoration.qualityRestored && !restoration.sceneDirty, 'Editor restoration did not pass');
    assert.equal(report.status, 'PASS', report.error || report.status);
    console.log(JSON.stringify({ status: 'PASS', stage, output, captures: report.captures?.length, restored: true }));
  } catch (error) {
    write(path.join(output, 'driver-failure.json'), { stage, error: error.stack });
    console.error(error.message); process.exitCode = 1;
  } finally {
    if (owned && fs.existsSync(request)) {
      const finished = fs.existsSync(path.join(output, 'restored.json')) || fs.existsSync(path.join(output, 'report.json'))
        && read(path.join(output, 'report.json')).status === 'BLOCKED';
      if (!finished) write(cancel, { runId });
      else fs.unlinkSync(request);
    }
  }
}
module.exports = { verifySaved };
if (require.main === module) run();
