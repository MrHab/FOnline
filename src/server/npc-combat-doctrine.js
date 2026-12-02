'use strict';

const config = require('../../data/kromka/npc-combat.json');

function hasPoint(actor, xKey, zKey) {
  return actor[xKey] != null && actor[zKey] != null
    && Number.isFinite(Number(actor[xKey])) && Number.isFinite(Number(actor[zKey]));
}

// Stable membership slots: a casualty frees one role, never renumbers survivors.
function reconcileRoles(previous, members) {
  const ids = new Set(members.map(a => a.id));
  const roles = new Map([...previous || []].filter(([id]) => ids.has(id)));
  const used = new Set(roles.values());
  for (const actor of members) {
    if (roles.has(actor.id)) continue;
    let slot = 0;
    while (used.has(slot)) slot++;
    roles.set(actor.id, slot); used.add(slot);
  }
  return roles;
}

function packFlankGoal(actor, target, slot, anchor, now) {
  if (actor.creatureTypeId !== 'gari' || slot === 0) return null;
  if (actor.packTargetId !== target.id) {
    actor.packTargetId = target.id;
    actor.packFlankUntil = now + config.gari.flankTimeoutMs;
    actor.packFlankDone = false;
  }
  if (actor.packFlankDone || now >= actor.packFlankUntil) return null;
  if (Math.hypot(actor.x - target.x, actor.z - target.z) < config.gari.approachDistance) {
    actor.packFlankDone = true; return null;
  }
  const side = slot % 2 ? 1 : -1;
  const angle = anchor + side * config.gari.flankAngle;
  const radius = config.gari.flankRadius + Math.floor((slot - 1) / 2) * 0.9;
  const point = { x: target.x + Math.cos(angle) * radius,
    z: target.z + Math.sin(angle) * radius, kind: 'packFlank' };
  if (Math.hypot(actor.x - point.x, actor.z - point.z) < 0.7) {
    actor.packFlankDone = true; return null;
  }
  return point;
}

function beginHeavyAttack(actor, target, attack, range, now) {
  if (actor.creatureTypeId !== 'rykhlyak' || actor.creatureWindup
    || now < Number(actor.creatureRecoverUntil || 0)) return false;
  actor.creatureWindup = { targetId: target.id, x: target.x, z: target.z,
    fromX: actor.x, fromZ: actor.z, range,
    attackId: attack.id, startedAt: now, until: now + attack.telegraphMs };
  return true;
}

function heavyAttackPhase(actor, target, now, lineClear = true, interrupted = false) {
  if (now < Number(actor.creatureRecoverUntil || 0)) return 'recover';
  const attack = actor.creatureWindup;
  if (!attack) return 'none';
  if (!target || target.dead || target.hp <= 0 || interrupted) return 'miss';
  if (now < attack.until) return 'windup';
  const dx = target.x - actor.x, dz = target.z - actor.z;
  const ax = attack.x - attack.fromX, az = attack.z - attack.fromZ;
  const length = Math.hypot(dx, dz), aim = Math.hypot(ax, az);
  const facing = length < 0.01 || aim < 0.01 ? 1 : (dx * ax + dz * az) / (length * aim);
  return lineClear && length <= attack.range + 0.12
    && facing >= Math.cos(config.rykhlyak.strikeHalfAngle) ? 'strike' : 'miss';
}

function finishHeavyAttack(actor, now, hit) {
  if (!actor.creatureWindup) return;
  actor.creatureRecoverUntil = now + (hit ? config.rykhlyak.recoveryMs : config.rykhlyak.missRecoveryMs);
  actor.creatureWindup = null;
  actor.creatureStrikeReady = false;
  actor.aiState = 'recover';
  actor.vx = actor.vz = 0;
}

function recoveryDamageMultiplier(actor, now) {
  return actor.creatureTypeId === 'rykhlyak' && now < Number(actor.creatureRecoverUntil || 0)
    ? config.rykhlyak.recoveryDamageMultiplier : 1;
}

function listenerCanDetect(actor, target, distance, contactRadius = 0) {
  if (actor.creatureTypeId !== 'listener') return true;
  const moving = target.moving === true || Math.hypot(Number(target.input?.forward || 0), Number(target.input?.right || 0)) > 0.1
    || Math.hypot(Number(target.vx || 0), Number(target.vz || 0)) > 0.1;
  const hearingRange = moving && !target.crouching
    ? config.listener.movingDetectionRange : config.listener.stillDetectionRange;
  // A blind creature can sense somebody touching its body. Centre distance
  // alone made a large listener lose a still target behind its own collider.
  return distance <= Math.max(hearingRange, Number(contactRadius || 0) + 0.35);
}

function squadRoles(slots) {
  const ordered = [...slots].sort((a, b) => a[1] - b[1]);
  const flankers = Math.min(config.squad.maxFlankers, Math.floor(ordered.length / 2));
  return new Map(ordered.map(([id], index) => [id,
    index > 0 && index <= flankers ? { role: 'flank', side: index === 1 ? 1 : -1 }
      : { role: 'cover', side: 0 }]));
}

function squadPositionScore(tactic, point, target, hasCover) {
  if (!tactic) return 0;
  if (tactic.role === 'cover') return hasCover ? config.squad.coverBonus : 0;
  const angle = tactic.anchor + tactic.side * config.squad.flankAngle;
  const dx = point.x - target.x, dz = point.z - target.z;
  const length = Math.hypot(dx, dz) || 1;
  return ((dx * Math.cos(angle) + dz * Math.sin(angle)) / length) * 1.6;
}

function squadCoverHidden(now, seed) {
  const period = config.squad.peekMs + config.squad.hideMs;
  return (now + Math.floor(seed * period)) % period >= config.squad.peekMs;
}

module.exports = { config, hasPoint, reconcileRoles, packFlankGoal, beginHeavyAttack,
  heavyAttackPhase, finishHeavyAttack, recoveryDamageMultiplier, listenerCanDetect,
  squadRoles, squadPositionScore, squadCoverHidden };
