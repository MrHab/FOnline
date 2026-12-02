'use strict';

const assert = require('node:assert/strict');
const { randomUUID } = require('node:crypto');
const catalog = require('../../data/kromka/quests.json');
const questId = 'personal_aktov_air_rights';
const tag = questId + ':witness';

function view(self) {
  const row = self.kromkaQuestJournal.personal.find(row => row.id === questId);
  return { characterId: self.characterId, locationId: self.locationId, marks: self.account.marks,
    level: self.level, xp: self.xp, xpNeeded: self.xpNeeded,
    status: row?.status || 'hidden', outcome: row?.outcomeId || '',
    tags: self.kromkaQuestJournal.outcomeTags.filter(value => value === tag).length };
}

async function pay({ socket, ack, self, price, reconnect }) {
  const before = view(self), firstSocket = socket.id;
  assert.equal(self.account.premium, false);
  assert.equal(before.tags, 0);
  assert.notEqual(before.status, 'completed');
  const action = () => ack(socket, 'personalBaseAction', {
    action: 'resolveRights', outcomeId: 'witness', requestId: randomUUID().replaceAll('-', '')
  });
  const purchase = await action();
  assert.equal(purchase.ok, true, purchase.error);
  const after = view(purchase.self), rights = purchase.state.rights;
  assert.equal(purchase.state.isOwner, true);
  assert.deepEqual(rights, {granted:true, outcomeId:'witness', questId, grantedAt:rights.grantedAt});
  assert(rights.grantedAt > 0);
  const baseXp = catalog.personalQuests.find(q => q.id === questId).reward.xp;
  let {level, xp, xpNeeded} = before;
  xp += baseXp;
  while (level < 200 && xp >= xpNeeded) { xp -= xpNeeded; level++; xpNeeded = Math.floor(xpNeeded * 1.45); }
  assert.deepEqual(after, {...before, marks:before.marks-price, level, xp, xpNeeded, status:'completed', outcome:'witness', tags:1});
  const repeat = await action();
  assert.equal(repeat.ok, false);
  assert.match(repeat.error, /уже оформлено/);
  assert.deepEqual(repeat.state.rights, rights);
  const repeated = view((await ack(socket, 'state', {profileOnly:true})).self);
  assert.deepEqual(repeated, after);

  socket.close();
  const fresh = await reconnect();
  try {
    assert.notEqual(fresh.socket.id, firstSocket);
    assert.equal(fresh.join.ok, true, fresh.join.error);
    const rejoined = view(fresh.join.self);
    assert.deepEqual(rejoined, after);
    const opened = await ack(fresh.socket, 'requestPersonalBaseState', {});
    assert.equal(opened.ok, true); assert.equal(opened.state.isOwner, true);
    assert.deepEqual(opened.state.rights, rights);
    return {before, after, repeated, rejoined, rights, duplicateError:repeat.error, newSocket:true, baseXp};
  } finally {fresh.socket.close();}
}

function checkClosed(saves, owner, state, payment) {
  const settled = state.kromkaQuestState, completed = settled.completed[questId];
  assert.deepEqual(saves.personalBases[owner].rights, payment.rights);
  assert.equal(saves.accounts[owner].marks, payment.after.marks);
  assert.equal(completed.outcomeId, 'witness'); assert.equal(completed.completedAt, payment.rights.grantedAt);
  const claimCount = settled.rewardClaims.filter(value => value === 'quest:'+questId).length;
  const tagCount = settled.outcomeTags.filter(value => value === tag).length;
  assert.equal(claimCount,1); assert.equal(tagCount,1);
  return {marks:saves.accounts[owner].marks, completed, rights:saves.personalBases[owner].rights, claimCount, tagCount};
}

module.exports = {pay, checkClosed};
