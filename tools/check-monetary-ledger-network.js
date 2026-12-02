#!/usr/bin/env node
'use strict';

// Real server transactions in an isolated DATA_DIR. Fixture edits move an
// empty-handed character and advance the test's setup phase; they never mint
// currency or change the persisted monetary opening/counters.
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const onboarding = require('../src/server/kromka-onboarding');
const catalog = require('../data/kromka/onboarding.json');
const ledger = require('../src/server/monetary-ledger');
const itemCustody = require('../src/server/item-custody-opening');
const h = require('./check-combat-runtime');
const zoneWalk = require('./lib/zone-walk');

const accounts = {};
const delay = ms => new Promise(resolve => setTimeout(resolve, ms));
const file = name => path.join(h.DATA_DIR, name);
const saved = () => JSON.parse(fs.readFileSync(file('saves.json'), 'utf8'));
const users = () => JSON.parse(fs.readFileSync(file('users.json'), 'utf8'));
const ownerId = account => users().users[account.login].id;
const row = (book, account) => book.characters[ownerId(account)][account.characterId];
const qty = require('./lib/authoritative-quantity');
const sourceTotals = (book, source) => book.monetaryLedger.sources[source]?.totals
  || { issued: 0, burned: 0, transferred: 0 };
const subtract = (left, right) => Object.fromEntries(['issued', 'burned', 'transferred']
  .map(field => [field, left[field] - right[field]]));
const ok = (result, action) => { assert(result.ok, `${action}: ${result.error || 'rejected'}`); return result; };
let opening, itemOpening;
const discrepancies = [];

function assertOpening(book, stage) {
  assert.deepEqual(itemCustody.retain(book.itemCustodyOpening), itemOpening,
    `${stage}: physical cutover opening was recalculated`);
  const state = ledger.normalize(book.monetaryLedger);
  assert.deepEqual({ initializedAt: state.initializedAt, opening: state.opening }, opening,
    `${stage}: opening was recalculated`);
  const report = state.lastAudit, proof = report.coverageAssessment;
  assert.equal(proof?.registryVersion, 1, `${stage}: production source registry was not assessed`);
  assert.equal(report.coverageComplete, proof.coverageComplete === true
    && proof.blockers.length === 0 && report.reconciled && state.opening.unresolved.length === 0,
  `${stage}: arithmetic equality bypassed the source registry`);
  return state;
}

function assertAudit(book, stage) {
  const state = assertOpening(book, stage), report = state.lastAudit;
  const discrepancy = {
    stage,
    gap: report.gap, expected: report.expectedTotal, actual: report.actualTotal,
    openingCustody: state.opening.byCustody, custody: report.byCustody,
    sourceTotals: Object.fromEntries(Object.entries(state.sources).filter(([, value]) =>
      Object.values(value.totals).some(amount => amount !== 0)).map(([name, value]) => [name, value.totals])),
    unresolved: report.unresolved
  };
  if (report.gap !== 0 || report.unresolved.length !== 0) {
    discrepancies.push(discrepancy);
    // Keep exercising known domains after an unrelated source failure. The
    // test still fails at the end; no opening/counter is adjusted to hide it.
    console.error(`Monetary interval discrepancy: ${JSON.stringify(discrepancy)}`);
  } else assert.equal(report.reconciled, true, `${stage}: covered interval did not reconcile`);
  return state;
}

async function stopCharacters() {
  for (const account of Object.values(accounts)) h.closeSocket(account);
  await delay(300);
  await h.stopServer();
}

async function main() {
  try {
    await h.startServer();
    const health = await h.request('/health');
    assert.equal(health.statusCode, 200);
    const initial = saved();
    itemOpening = structuredClone(itemCustody.retain(initial.itemCustodyOpening));
    opening = { initializedAt: initial.monetaryLedger.initializedAt,
      opening: structuredClone(initial.monetaryLedger.opening) };
    assertAudit(initial, 'empty startup');
    accounts.kit = await h.registerAccount('mlkit', 'ledger');
    await h.connectAndJoin(accounts.kit);
    assert.equal(qty(accounts.kit.join.self, 'silver'), 0, 'Character creation minted money before Gleb');
    await stopCharacters();

    const fixture = saved(), state = row(fixture, accounts.kit).state;
    assert.equal(Number(state.inventory?.silver || 0), 0);
    assert.equal(Number(fixture.accounts?.[ownerId(accounts.kit)]?.marks || 0), 0);
    state.currentLocationId = 'tutorialCaravanYard';
    state.serverLocationContext = { locationId: 'tutorialCaravanYard' };
    state.player = { ...state.player, x: -12, z: 0, hp: 100, maxHp: 100, ap: 10, maxAp: 10 };
    state.kromkaOnboarding = onboarding.initialKromkaOnboarding(catalog);
    state.kromkaOnboarding.completedTutorialSteps = ['contract', 'inspection'];
    state.kromkaOnboarding.stepId = 'equipment';
    fs.writeFileSync(file('saves.json'), JSON.stringify(fixture), 'utf8');
    await h.startServer();
    assertAudit(saved(), 'equipment startup');
    await h.connectAndJoin(accounts.kit);
    const account = accounts.kit;
    const gleb = account.join.worldState.enemies.find(actor => actor.kromkaOnboardingNpcId === 'yard_quartermaster');
    assert(gleb, 'Gleb was not materialized');
    const issue = ok(await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: gleb.id, active: true }), 'Gleb issue');
    assert.equal(qty(issue.self, 'silver'), 6);
    assert.equal(qty(issue.self, 'pistol'), 1);
    assert.equal(qty(issue.self, 'ammo9'), 24);
    const issued = saved();
    assertOpening(issued, 'starter issue');
    assert.deepEqual(sourceTotals(issued, 'starter'), { issued: 6, burned: 0, transferred: 0 });
    assert.equal(issued.monetaryLedger.sources.starter.kind, 'direct');
    assert.equal(issued.accounts[ownerId(account)].marks, 6);
    assert.equal(Number(row(issued, account).state.inventory.silver || 0), 0,
      'Saved character retained an account wallet mirror');
    const repeat = ok(await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: gleb.id, active: true }), 'Gleb repeat');
    assert.equal(qty(repeat.self, 'silver'), 6);
    assert.deepEqual(sourceTotals(saved(), 'starter'), sourceTotals(issued, 'starter'));

    // Disconnect persists while the live owner still exists. Waiting only for
    // the real production audit interval proves live/save deduplication.
    await delay(10500);
    const publicWorld = ok(await h.socketAck(account.socket, 'requestWorldState', {}), 'live wallet diagnostics').state;
    const canonical = JSON.parse(fs.readFileSync(file('wasteland-sim.json'), 'utf8'));
    const canonicalRetail = Object.entries(canonical.sites || {}).flatMap(([siteId, site]) =>
      Object.entries(site.retailMarkets || {}).map(([marketKey, market]) => ({ siteId, marketKey,
        profileId: market.profileId, role: market.role, caps: market.caps })));
    const canonicalStock = Object.values(canonical.sites || {}).reduce((sum, site) => sum + Number(site.stockpile?.silver || 0), 0);
    const canonicalCaps = canonicalRetail.reduce((sum, market) => sum + Number(market.caps || 0), 0);
    const liveTraders = (publicWorld.enemies || []).filter(actor => actor.traderMarket?.siteId)
      .map(actor => ({ actorId: actor.id, siteId: actor.traderMarket.siteId, role: actor.role,
        profileId: actor.traderProfile || actor.tradeProfile, caps: qty(actor, 'silver') }));
    h.closeSocket(account);
    await delay(400);
    const liveAudit = assertAudit(saved(), 'live account save');
    // Only a failing interval needs its disposable fixture actor identities;
    // no users, sessions or credentials are included in this diagnostic.
    if (liveAudit.lastAudit.gap !== 0) console.error(`Fixture retail diagnostics: ${JSON.stringify({
      canonicalStock, canonicalCaps, canonicalTotal: canonicalStock + canonicalCaps, canonicalRetail, liveTraders })}`);
    assert.equal(liveAudit.lastAudit.byCustody.accountMarks.total, 6);
    assert.equal(liveAudit.lastAudit.byCustody.characterWallets.total, 0);
    assert(liveAudit.lastAudit.at >= issued.monetaryLedger.updatedAt, 'Audit did not observe the starter wallet');
    await h.stopServer();
    await h.startServer();
    assertAudit(saved(), 'starter restart');
    await h.connectAndJoin(account);
    const afterGleb = account.join.worldState.enemies.find(actor => actor.kromkaOnboardingNpcId === 'yard_quartermaster');
    const reopened = ok(await h.socketAck(account.socket, 'npcDialogueFocus', { enemyId: afterGleb.id, active: true }), 'Gleb restart repeat');
    assert.equal(qty(reopened.self, 'silver'), 6);
    assert.deepEqual(sourceTotals(saved(), 'starter'), { issued: 6, burned: 0, transferred: 0 });
    await stopCharacters();

    // Relocate this same six-mark character without altering any wallet. No
    // combat bootstrap and no synthetic money refill can hide a ledger gap.
    const city = zoneWalk.cityDefinition('scrapTown');
    const auctionObject = city.objects.find(object => object.entity?.service === 'auction');
    assert(auctionObject, 'City has no authored auction actor');
    const moved = saved(), cityState = row(moved, account).state;
    cityState.currentLocationId = 'scrapTown';
    cityState.serverLocationContext = { locationId: 'scrapTown' };
    cityState.player = { ...cityState.player, x: auctionObject.position.x + 1.4, z: auctionObject.position.z + 1.4 };
    cityState.kromkaOnboarding = { ...cityState.kromkaOnboarding, phase: 'complete',
      stepId: '', tutorialCompleted: true, missionCompleted: true };
    fs.writeFileSync(file('saves.json'), JSON.stringify(moved), 'utf8');
    await h.startServer();
    assertAudit(saved(), 'auction startup');
    await h.connectAndJoin(account);
    const auctionActor = account.join.worldState.enemies.find(actor => actor.service === 'auction');
    assert(auctionActor);
    const market = async data => ok(await h.socketAck(account.socket, 'auctionAction', data), `auction ${data.action}`);
    let view = await h.socketAck(account.socket, 'auctionAction', { action: 'state' });
    if (!view.ok) {
      const position = { x: account.join.self.x, z: account.join.self.z };
      assert(await zoneWalk.driveTo(h, account, position, auctionActor.x + 1.4, auctionActor.z + 1.4, 160),
        'Did not reach the actual auction service');
      view = await market({ action: 'state' });
    }
    assert.equal(view.auction.marketId, 'scrapTown');
    assert(!view.auction.orders.some(order => order.itemId === 'scrap' && order.side === 'sell' && order.price <= 2),
      'Fixture would match a seed order instead of testing a resting escrow');
    const source = 'auction:scrapTown', baseline = sourceTotals(saved(), source);
    // A two-mark buy order rounds its fee down to zero. Charge one actual
    // setup fee by listing the legitimately issued food at forty marks.
    const sellRequest = { action: 'sell', itemId: 'food', qty: 1, price: 40, requestId: 'monetary-sell-fee' };
    const listed = await market(sellRequest);
    assert.equal(listed.setupFee, 1); assert.equal(listed.restingQty, 1);
    assert.equal(qty(listed.self, 'silver'), 5);
    const afterList = saved();
    assert.deepEqual(subtract(sourceTotals(afterList, source), baseline), { issued: 0, burned: 1, transferred: 0 });
    await market(sellRequest);
    assert.deepEqual(sourceTotals(saved(), source), sourceTotals(afterList, source), 'Repeated listing recharged the setup fee');
    const request = { action: 'buy', itemId: 'scrap', qty: 1, price: 2, requestId: 'monetary-buy' };
    const bought = await market(request);
    assert.equal(bought.escrow, 2); assert.equal(bought.setupFee, 0); assert.equal(bought.restingQty, 1);
    assert.equal(qty(bought.self, 'silver'), 3);
    const afterBuy = saved();
    assert.equal(afterBuy.markets.books.scrapTown.orders[bought.orderId].escrow, 2);
    assert.deepEqual(subtract(sourceTotals(afterBuy, source), baseline), { issued: 0, burned: 1, transferred: 2 });
    const buyReplay = await market(request);
    assert.equal(qty(buyReplay.self, 'silver'), 3);
    assert.deepEqual(sourceTotals(saved(), source), sourceTotals(afterBuy, source), 'Replayed escrow counted the same cumulative head twice');
    const cancelRequest = { action: 'cancel', orderId: bought.orderId, requestId: 'monetary-cancel' };
    const cancelled = await market(cancelRequest);
    assert.equal(cancelled.auction.shelf.silver, 2);
    assert.equal(qty(cancelled.self, 'silver'), 3);
    const afterCancel = saved();
    assert.deepEqual(subtract(sourceTotals(afterCancel, source), baseline), { issued: 0, burned: 1, transferred: 4 });
    await market(cancelRequest);
    assert.deepEqual(sourceTotals(saved(), source), sourceTotals(afterCancel, source));
    const claimRequest = { action: 'claim', requestId: 'monetary-claim' };
    const claimed = await market(claimRequest);
    assert.equal(claimed.claimedSilver, 2); assert.equal(qty(claimed.self, 'silver'), 5);
    assert.equal(claimed.auction.shelf.silver, 0);
    const afterClaim = saved();
    assert.deepEqual(subtract(sourceTotals(afterClaim, source), baseline), { issued: 0, burned: 1, transferred: 6 });
    await market(claimRequest);
    assert.deepEqual(sourceTotals(saved(), source), sourceTotals(afterClaim, source));
    const returnFood = await market({ action: 'cancel', orderId: listed.orderId, requestId: 'monetary-return-food' });
    assert.equal(returnFood.auction.shelf.items.find(item => item.itemId === 'food')?.qty, 1);
    assert.deepEqual(sourceTotals(saved(), source), sourceTotals(afterClaim, source), 'Returning a sell escrow minted or burned money');
    await stopCharacters();
    await h.startServer();
    const restarted = saved(), final = assertAudit(restarted, 'auction restart');
    assert.equal(final.lastAudit.byCustody.accountMarks.total, 5);
    assert.equal(final.lastAudit.byCustody.marketEscrow.total, 0);
    assert.equal(final.lastAudit.byCustody.marketShelves.total, 0);
    assert.deepEqual(sourceTotals(restarted, source), sourceTotals(afterClaim, source), 'Restart recounted cumulative market heads');
    assert.deepEqual(sourceTotals(restarted, 'starter'), { issued: 6, burned: 0, transferred: 0 });
    await h.connectAndJoin(account);
    assert.equal(qty(account.join.self, 'silver'), 5);
    await market(claimRequest);
    assert.deepEqual(sourceTotals(saved(), source), sourceTotals(afterClaim, source), 'Durable replay counted a second shelf transfer');
    assert.equal(discrepancies.length, 0, `Unreconciled intervals: ${discrepancies.map(row => `${row.stage}:${row.gap}`).join(', ')}`);
    console.log('Monetary network OK: real /health and Socket.IO, immutable monetary and physical cutover openings across five starts, live/account-save dedupe, exact one-time starter +6, restart without reissue, auction escrow/setup-fee/cancel/shelf claim and durable replay, cumulative heads counted once, covered intervals reconcile. Full source coverage and plot lifecycle are separate checks.');
  } finally {
    for (const account of Object.values(accounts)) h.closeSocket(account);
    await h.stopServer(); h.cleanupSync();
  }
}

main().catch(error => {
  console.error(error.stack || error);
  // Fixture credentials/accounts are never printed. Server tail is useful for
  // source-specific startup or persistence errors and contains no test tokens.
  const logs = h.serverLogs().trim();
  if (logs) console.error(logs.slice(-3000));
  process.exitCode = 1;
});
