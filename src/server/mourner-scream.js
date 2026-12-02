'use strict';

// Geometry and control are shared by the real room simulation and focused tests.
// The origin and direction are captured once, never steered during the tell.
function beginScream(actor, target, attack, now) {
  if (actor.creatureTypeId !== 'mourner' || actor.dead || actor.mournerScream
    || attack?.kind !== 'coneStun' || !target || target.dead || Number(target.hp) <= 0
    || now < Number(actor.creatureAttackReadyAt?.[attack.id] || 0)) return false;
  const dx = target.x - actor.x, dz = target.z - actor.z;
  const length = Math.hypot(dx, dz);
  if (length > attack.range || length < .001) return false;
  actor.mournerScream = { attackId: attack.id, targetId: target.id,
    x: actor.x, z: actor.z, dx: dx / length, dz: dz / length,
    startedAt: now, until: now + attack.telegraphMs };
  actor.creatureAttackReadyAt ||= {};
  actor.creatureAttackReadyAt[attack.id] = now + attack.cooldownMs;
  actor.vx = actor.vz = 0;
  return true;
}

function insideScream(windup, target, attack) {
  const dx = target.x - windup.x, dz = target.z - windup.z;
  const distance = Math.hypot(dx, dz);
  return distance <= attack.range && (distance < .001
    || (dx * windup.dx + dz * windup.dz) / distance >= Math.cos(attack.coneAngleDegrees * Math.PI / 360));
}

function resolveScream(actor, targets, attack, now, hostile, lineClear, interrupted = false) {
  const windup = actor.mournerScream;
  if (!windup) return { phase: 'none', hits: [] };
  if (interrupted || actor.dead || Number(actor.hp) <= 0) {
    actor.mournerScream = null;
    return { phase: 'interrupted', hits: [] };
  }
  actor.vx = actor.vz = 0;
  if (now < windup.until) return { phase: 'windup', hits: [] };
  actor.mournerScream = null;
  const hits = [];
  for (const target of targets) {
    if (!target || target === actor || target.dead || target.downed || Number(target.hp) <= 0
      || !hostile(target) || !insideScream(windup, target, attack)
      || !lineClear(windup, target)) continue;
    const state = target.artifactRuntime ||= {};
    if (now < Number(state.mournerScreamImmuneUntil || 0)) continue;
    state.mournerScreamImmuneUntil = now + attack.immunityMs;
    state.stunnedUntil = Math.max(Number(state.stunnedUntil || 0), now + attack.stunMs);
    target.input = { forward: 0, right: 0 };
    target.vx = target.vz = 0; target.moving = false;
    hits.push(target);
  }
  return { phase: 'released', hits, windup };
}

module.exports = { beginScream, insideScream, resolveScream };
