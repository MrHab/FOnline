'use strict';

// The room may send enemy movement every 360 ms. Keep that interval plus
// a small network allowance, with a fixed amount of history per NPC.
const MAX_POSE_AGE_MS = 500;
const MAX_SAMPLES = 8;
const enemyAimPoses = new WeakMap();

function rememberEnemyAimPose(enemy, now) {
  if (enemy.dead) {
    enemyAimPoses.delete(enemy);
    return;
  }
  let poses = enemyAimPoses.get(enemy);
  if (!poses) {
    poses = [];
    enemyAimPoses.set(enemy, poses);
  }
  const last = poses.at(-1);
  if (last?.x === enemy.x && last.z === enemy.z) {
    last.at = now;
    return;
  }
  if (poses.length === MAX_SAMPLES) poses.shift();
  poses.push({ x: enemy.x, z: enemy.z, at: now });
}

function recentEnemyAimPose(enemy, aimX, aimZ, radius, now) {
  const poses = enemyAimPoses.get(enemy);
  if (!poses) return null;
  let closest = null;
  let distance = radius;
  for (let i = poses.length - 1; i >= 0; i--) {
    const pose = poses[i];
    if (now - pose.at > MAX_POSE_AGE_MS) break;
    const offset = Math.hypot(aimX - pose.x, aimZ - pose.z);
    if (offset > distance || (closest && offset === distance)) continue;
    closest = pose;
    distance = offset;
  }
  return closest;
}

module.exports = { rememberEnemyAimPose, recentEnemyAimPose };
