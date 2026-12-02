'use strict';

const assert = require('node:assert/strict');
const { delay, driveTo } = require('./zone-walk');
const quantity = require('./authoritative-quantity');

async function clearLaboratory(h, players, laboratory) {
  const ack = (player, event, payload) => h.socketAck(player.socket, event, payload);
  const world = async player => {
    const result = await ack(player, 'requestWorldState', {});
    assert(result.ok, result.error);
    return result.state;
  };
  const expected = laboratory.containers.filter(row => row.rewardGate === 'locationClear').map(row => row.id).sort();
  assert.equal(expected.length, 3);
  const expectedDefenders = laboratory.objects.filter(row => row.entity?.hostileToPlayer).length + 1;
  let starting;
  for (let i = 0; i < 20; i++) {
    starting = (await world(players[0])).enemies.filter(row => !row.dead && row.hp > 0);
    if (starting.length === expectedDefenders) break;
    await delay(200);
  }
  const defenders = new Set(starting.map(row => row.id));
  assert.equal(defenders.size, expectedDefenders,
    'The authored guards and the security machine must be alive at the start.');
  const fighters = players.map(player => {
    const fighter = { player, position: { x: player.join.self.x, z: player.join.self.z }, damage: 0, visible: [] };
    player.socket.on('worldContainersSnapshot', packet => {
      if (packet.roomId === player.join.roomId) fighter.visible = packet.containers.filter(row => expected.includes(row.defId));
    });
    return fighter;
  });
  const deadline = Date.now() + 150000;
  const kills = new Set();
  const gate = laboratory.objects.find(row => row.id === 'inner_gate').position;
  const innerGuards = new Set(laboratory.objects.filter(row => row.entity?.labSection === 'inner').map(row => row.name));
  let crossedGate = false;
  let shots = 0, diagnostic = '';
  let cleared = false;
  while (Date.now() < deadline) {
    const state = await world(players[0]);
    const living = state.enemies.filter(row => defenders.has(row.id) && !row.dead && row.hp > 0);
    if (!living.length) {
      cleared = true;
      break;
    }
    assert(fighters.every(fighter => !fighter.visible.length), 'Reward revealed while a guard was alive.');
    if (!crossedGate && !living.some(row => innerGuards.has(row.name))) {
      const { player, position } = fighters[1];
      for (const z of [gate.z + 5, gate.z - 5]) {
        assert(await driveTo(h, player, position, gate.x, z, 100, 0.8), 'Failed to cross the inner gate: ' + JSON.stringify(position));
      }
      crossedGate = true;
    }
    for (const fighter of fighters) {
      const { player, position } = fighter;
      const distance = row => Math.hypot(row.x - position.x, row.z - position.z);
      const candidates = living.filter(row => !kills.has(row.id)).sort((a, b) => distance(a) - distance(b));
      for (const target of candidates) {
        const shot = await ack(player, 'enemyHit', { enemyId: target.id, weapon: 'rifle', mode: 'single',
          targetX: target.x, targetZ: target.z, shotDirX: target.x - position.x, shotDirZ: target.z - position.z,
          attackToken: 'lab-' + (++shots) });
        diagnostic = JSON.stringify({ player: player.role, position, hp: shot.self?.hp, target: target.name,
          x: target.x, z: target.z, targetHp: target.hp, error: shot.error, damage: shot.damage, ap: shot.self?.ap });
        if (!shot.ok && /далеко|перекрыта/.test(shot.error)) continue;
        if (!shot.ok && /патрон|разряж|магазин/.test(shot.error)) {
          const reload = await ack(player, 'reloadWeapon', { weapon: 'rifle' });
          assert(reload.ok || /ОД|оглушён/.test(reload.error), reload.error);
        }
        fighter.damage += shot.damage || 0;
        if (shot.killed) {
          kills.add(target.id);
          console.log('LAB guard defeated:', target.name, target.id, player.role);
        }
        break;
      }
    }
    if (shots % 24 < 2 && kills.size < defenders.size) console.log('LAB combat:', diagnostic);
    await delay(550);
  }
  assert(cleared && kills.size > 0, 'The guards are still alive: ' + diagnostic);
  assert(fighters.every(row => row.damage > 0), 'Both players must deal damage.');
  for (const fighter of fighters) {
    assert.deepEqual(fighter.visible.map(row => row.defId).sort(), expected);
    assert(fighter.visible.every(row => !row.personal));
  }
  const ids = fighter => fighter.visible.map(row => row.id).sort();
  assert.deepEqual(ids(fighters[0]), ids(fighters[1]));
  const safeIds = ids(fighters[0]);
  console.log('PASS live laboratory clearance:', defenders.size, 'guards defeated,', kills.size,
    'confirmed player finishing blows, damage by each player:',
    fighters.map(row => row.damage).join(', '), 'shared safes:', ids(fighters[0]).join(', '));
  const safe = fighters[0].visible.find(row => row.defId === 'outer_vault');
  for (const { player, position } of fighters) {
    const arrived = await driveTo(h, player, position, safe.x, safe.z, 130, 2.5);
    assert(arrived, 'Failed to approach shared safe from ' + JSON.stringify(position));
  }
  await claimSharedSafe(h, players, safe, expected.filter(id => id !== safe.defId));
  return { claimedVault: safe.defId, safeIds, guardIds: [...defenders], guardNames: starting.map(row => row.name).sort() };
}

async function claimSharedSafe(h, players, safe, remainingIds) {
  const ack = (player, event, payload) => h.socketAck(player.socket, event, payload);
  const open = player => ack(player, 'openWorldContainer', { id: safe.id });
  const take = player => ack(player, 'lootWorldContainer', { id: safe.id, mode: 'all' });
  assert(safe.locked, safe.defId + ' must start locked.');
  for (const player of players) {
    assert.equal((await open(player)).ok, false, 'Locked container opened.');
    assert.equal((await take(player)).ok, false, 'Locked container allowed withdrawal.');
  }
  const action = safe.terminalLocked ? 'hackTerminal' : 'pickLock';
  if (safe.terminalLocked) {
    const pick = await ack(players[0], 'pickLock', { id: safe.id });
    assert(!pick.ok && /терминал/i.test(pick.error), 'The terminal must be used first: ' + JSON.stringify(pick));
  }
  let unlocked = false;
  for (let i = 0; i < 15 && !unlocked; i++) {
    const pick = await ack(players[0], action, { id: safe.id });
    unlocked = pick.ok && pick.success;
    assert(pick.ok || pick.cooldown || /ОД|очков действия/i.test(pick.error), JSON.stringify(pick));
    if (!unlocked) await delay(Math.max(1000, (pick.cooldownUntil || 0) - Date.now() + 100));
  }
  assert(unlocked, 'Failed to unlock ' + safe.defId);
  const views = await Promise.all(players.map(open));
  for (const view of views) {
    assert(view.ok && view.container?.loot.length, 'Expected a nonempty shared safe: ' + JSON.stringify(view));
    assert.equal(view.container.id, safe.id);
    assert.equal(view.container.locked, false);
    assert.equal(view.container.terminalLocked, false);
  }
  const loot = views[0].container.loot;
  assert.deepEqual(views[1].container.loot, loot);
  // Refresh both authoritative inventories at the safe before racing withdrawals.
  for (const player of players) { h.closeSocket(player); await h.connectAndJoin(player); }
  const before = players.map(player => player.join.self);
  const attempts = await Promise.all(players.map(take));
  const winner = attempts.findIndex(result => result.ok);
  assert.equal(attempts.filter(result => result.ok && result.removed).length, 1,
    JSON.stringify(attempts.map(({ ok, removed, items, error, carry }) => ({ ok, removed, items, error, carry }))));
  assert.equal(attempts[1 - winner].ok, false);
  assert.deepEqual(attempts[winner].items, loot);
  for (const [i, player] of players.entries()) {
    assert.equal((await take(player)).ok, false, 'Claimed safe accepted a repeat withdrawal.');
    assert.equal((await open(player)).ok, false, 'Claimed safe reopened.');
    h.closeSocket(player);
    await h.connectAndJoin(player);
    assert.equal(quantity(player.join.self, 'silver'), quantity(before[i], 'silver'), 'Repeat claims changed the completion payout.');
    for (const item of loot) assert.equal(quantity(player.join.self, item.id) - quantity(before[i], item.id),
      i === winner ? item.qty : 0, 'Wrong inventory delta for ' + item.id);
    assert.deepEqual(player.join.worldState.containers.filter(row => row.kind === 'pveReward').map(row => row.defId).sort(),
      remainingIds);
  }
  console.log('PASS', safe.defId, action, 'both players opened; concurrent withdrawals:', players[winner].role, 'received', JSON.stringify(loot),
    'once; repeats rejected for both players, inventory deltas verified');
}

async function claimInnerLabSafes(h, players, laboratory) {
  const gate = laboratory.objects.find(row => row.id === 'inner_gate').position;
  const order = ['inner_cabinet', 'inner_vault'];
  for (const [index, id] of order.entries()) {
    const safes = players.map(player => player.join.worldState.containers.find(row => row.defId === id));
    assert(safes.every(safe => safe && !safe.personal));
    assert.equal(safes[0].id, safes[1].id);
    const safe = safes[0];
    assert.equal(safe.terminalLocked, id === 'inner_vault');
    await Promise.all(players.map(async player => {
      const position = { x: player.join.self.x, z: player.join.self.z };
      // Enter through the gap in the bulkhead before heading to the inner cabinet.
      if (index === 0) {
        for (const z of [gate.z - 5, gate.z + 5]) {
          assert(await driveTo(h, player, position, gate.x, z, 160, 0.8),
            'Failed to reach the gate from ' + JSON.stringify(position));
        }
      }
      assert(await driveTo(h, player, position, safe.x, safe.z, 160, 2),
        'Failed to reach ' + id + ' from ' + JSON.stringify(position));
    }));
    await claimSharedSafe(h, players, safe, order.slice(index + 1));
  }
}

async function returnToLabFiringPositions(h, players, laboratory, resetAt, firingPositions) {
  const gate = laboratory.objects.find(row => row.id === 'inner_gate').position;
  // Walk around the antenna and back through the bulkhead to the original firing positions.
  await Promise.all(players.map(async (player, i) => {
    const position = { x: player.join.self.x, z: player.join.self.z };
    const points = [{ x: gate.x + 5, z: position.z }, { x: gate.x + 5, z: gate.z + 5 },
      { x: gate.x, z: gate.z + 5 }];
    if (firingPositions[i].z < gate.z) points.push({ x: gate.x, z: gate.z - 5 });
    for (const point of [...points, firingPositions[i]])
      assert(await driveTo(h, player, position, point.x, point.z, 160, 0.7), 'Failed to return to firing position: ' + JSON.stringify(position));
    h.closeSocket(player);
    await h.connectAndJoin(player);
    let health = player.join.self;
    while (health.hp < health.maxHp - 40 && Date.now() < resetAt - 15000) {
      const heal = await h.socketAck(player.socket, 'healPlayer', { targetId: player.socket.id, itemId: 'medkit' });
      if (heal.ok) health = heal.self;
      else assert(/ОД|очков действия/i.test(heal.error), heal.error);
      await delay(800);
    }
  }));
}

async function assertLabLootSpent(h, players, safeIds) {
  for (const player of players) {
    for (const id of safeIds) {
      const result = await h.socketAck(player.socket, 'lootWorldContainer', { id, mode: 'all' });
      assert(!result.ok && /недоступен|не найден/i.test(result.error), 'Spent safe still available: ' + JSON.stringify(result));
    }
  }
}

async function waitForLabReset(h, players, laboratory, first, activity) {
  const { completedAt, resetAt } = activity;
  assert(completedAt && resetAt - completedAt === laboratory.pveActivity.resetMs, 'Unexpected clearance deadline.');
  const world = async player => {
    const response = await h.socketAck(player.socket, 'requestWorldState', {});
    assert(response.ok, response.error);
    assert.equal(response.state.containers.filter(row => row.kind === 'pveReward').length, 0,
      'An unearned or already claimed safe became visible.');
    return response.state.enemies.filter(row => !row.dead && row.hp > 0);
  };
  const finalCheckAt = resetAt - 10000;
  assert(Date.now() < finalCheckAt, 'Missed the pre-reset window.');
  console.log('LAB waiting for live reset:', (resetAt - completedAt) / 1000, 'seconds after clearance');
  // Check availability throughout the cooldown, then retry every previous safe just before expiry.
  while (Date.now() < finalCheckAt) {
    for (const player of players) assert.deepEqual(await world(player), [], 'Guards respawned before the deadline.');
    await delay(Math.max(0, Math.min(15000, finalCheckAt - Date.now())));
  }
  await assertLabLootSpent(h, players, first.safeIds);
  assert(Date.now() < resetAt, 'Repeat withdrawals must be tested before the reset.');
  console.log('PASS both players denied repeat withdrawals from all three safes before reset');
  await delay(resetAt - Date.now());
  let live;
  do {
    live = await world(players[0]);
    if (live.length === first.guardIds.length) break;
    await delay(150);
  } while (Date.now() < resetAt + 5000);
  assert.deepEqual(live.map(row => row.name).sort(), first.guardNames, 'The full guard roster must return.');
  assert(live.every(row => !first.guardIds.includes(row.id)), 'A previous guard instance survived the reset.');
  const other = await world(players[1]);
  assert.deepEqual(live.map(row => row.id).sort(), other.map(row => row.id).sort());
  console.log('PASS guards returned to both players after', Date.now() - completedAt, 'ms:', first.guardNames.join(', '));
}

async function checkRestartDuringLabCooldown(h, players, laboratory, readActivity) {
  for (const player of players) await h.connectAndJoin(player);
  const roomId = players[0].join.roomId;
  assert(players.every(player => player.join.roomId === roomId && player.join.locationId === laboratory.id));
  const firingPositions = players.map(player => ({ x: player.join.self.x, z: player.join.self.z }));
  const first = await clearLaboratory(h, players, laboratory);
  const activity = readActivity(roomId);
  await claimInnerLabSafes(h, players, laboratory);
  await returnToLabFiringPositions(h, players, laboratory, activity.resetAt, firingPositions);
  await delay(Math.max(0, activity.completedAt + 100000 - Date.now()));
  for (const player of players) {
    const snapshot = await h.socketAck(player.socket, 'requestWorldState', {});
    assert.equal(snapshot.state?.locationId, laboratory.id, 'Player must still be in the cleared hall before stopping.');
  }
  await assertLabLootSpent(h, players, first.safeIds);
  for (const player of players) h.closeSocket(player);
  await h.stopServer();
  const stoppedAt = Date.now();
  assert(stoppedAt < activity.resetAt, 'Restart must begin inside the cooldown.');
  console.log('LAB server stopped with', activity.resetAt - stoppedAt, 'ms remaining; deadline', new Date(activity.resetAt).toISOString());
  await delay(30000);
  await h.startServer();
  for (const player of players) {
    await h.connectAndJoin(player);
    assert.equal(player.join.roomId, roomId);
    assert.equal(player.join.locationId, laboratory.id);
    assert(!player.join.worldState.containers.some(row => row.kind === 'pveReward'));
    assert(!player.join.worldState.enemies.some(row => !row.dead && row.hp > 0), 'Guard returned early on reconnect.');
  }
  const rejoinedAt = Date.now();
  assert(rejoinedAt < activity.resetAt);
  assert.deepEqual(readActivity(roomId), activity, 'Boot or reconnect changed the completed activity or reset deadline.');
  await assertLabLootSpent(h, players, first.safeIds);
  console.log('PASS both players rejoined with', activity.resetAt - rejoinedAt, 'ms remaining after', rejoinedAt - stoppedAt,
    'ms from stop to rejoin; original deadline intact and all six withdrawal attempts rejected');
  await waitForLabReset(h, players, laboratory, first, activity);
  const next = readActivity(roomId);
  assert.equal(next.cycle, activity.cycle + 1);
  assert.notEqual(next.eventId, activity.eventId);
  const drift = next.createdAt - activity.resetAt;
  assert(drift >= 0 && drift <= 5000, 'Cycle started outside the original reset window: ' + drift);
  console.log('PASS cycle', next.cycle, 'started', drift, 'ms after the original deadline across the server restart');
}

module.exports = { clearLaboratory, claimInnerLabSafes, returnToLabFiringPositions, waitForLabReset, checkRestartDuringLabCooldown };
