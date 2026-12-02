'use strict';

function authoredGuardPost(entity = {}) {
  const post = entity?.guardPost;
  if (!post || typeof post !== 'object') return null;
  const id = String(post.id || '').trim();
  const x = post.x;
  const z = post.z;
  if (!id || !Number.isFinite(x) || !Number.isFinite(z)) return null;
  return { id, x, z };
}

function guardPostTarget(enemy = {}, activityType = '') {
  if (activityType !== 'guard') return null;
  const post = authoredGuardPost({ guardPost: enemy.guardPost });
  return post ? { x: post.x, z: post.z } : null;
}

module.exports = { authoredGuardPost, guardPostTarget };
