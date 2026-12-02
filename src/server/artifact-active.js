'use strict';

const { equippedArtifactInstances } = require('./artifact-effects');

function activeAbility(player, catalog, recordId, now = Date.now()) {
  const instance = equippedArtifactInstances(player, catalog).find(row => row.record.id === String(recordId || ''));
  if (!instance) return { ok: false, error: 'На поясе нет стабилизированного артефакта.' };
  const definition = catalog.activeAbilities?.[instance.type.id];
  if (!definition) return { ok: false, error: 'У артефакта нет активного умения.' };
  const state = player.artifactRuntime || (player.artifactRuntime = {});
  const readyAt = Number(state.activeCooldowns?.[recordId] || 0);
  if (Number(state.activeGlobalUntil || 0) > now || readyAt > now)
    return { ok: false, error: 'Умение ещё восстанавливается.', retryAfterMs: Math.max(Number(state.activeGlobalUntil || 0), readyAt) - now };
  const tierRows = Array.isArray(catalog.tiers) ? catalog.tiers : [];
  const effectBaseTier = Math.max(1, Math.min(5, Number(instance.type.effectBaseTier || instance.type.baseTier || 2)));
  const tier = Math.max(1, Math.min(5, Number(instance.record.tier || instance.type.baseTier || 2)));
  const tierScale = Number(tierRows[tier - 1]?.benefitScale || 1)
    / Number(tierRows[effectBaseTier - 1]?.benefitScale || 1);
  // Legacy records have no seed: keep their old passives, but scale their new active skill by tier.
  const scale = instance.record.seed ? Number(instance.properties.benefitMul || tierScale) : tierScale;
  const strength = (value, decimals = 0) => Number((Number(value || 0) * scale).toFixed(decimals));
  return { ok: true, typeId: instance.type.id, recordId: instance.record.id, definition, scale, strength };
}

function commitActiveAbility(player, ability, now = Date.now()) {
  const state = player.artifactRuntime || (player.artifactRuntime = {});
  state.activeCooldowns ||= {};
  state.activeCooldowns[ability.recordId] = now + Number(ability.definition.cooldownSeconds || 0) * 1000;
  state.activeGlobalUntil = now + 2000;
  return state.activeCooldowns[ability.recordId];
}

function directionAim(origin, point, range) {
  if (!Number.isFinite(point?.x) || !Number.isFinite(point?.z)) return null;
  const dx = point.x - origin.x, dz = point.z - origin.z, distance = Math.hypot(dx, dz);
  if (!Number.isFinite(distance) || distance < .0001 || !(range > 0)) return null;
  const ux = dx / distance, uz = dz / distance, travel = Math.min(distance, range);
  return { ux, uz, angle: Math.atan2(ux, uz), x: origin.x + ux * travel, z: origin.z + uz * travel };
}

function firstDirectionalTarget(origin, aim, range, targets, canSee, bodyRadius = () => .35) {
  let best = null, nearest = Infinity;
  for (const target of targets) {
    const dx = target.x - origin.x, dz = target.z - origin.z;
    const along = dx * aim.ux + dz * aim.uz;
    if (along < 0 || Math.hypot(dx, dz) > range || along >= nearest) continue;
    const side = Math.abs(dx * aim.uz - dz * aim.ux);
    if (side > Math.max(.15, Number(bodyRadius(target)) || .35) + .12 || !canSee(target.x, target.z)) continue;
    best = target; nearest = along;
  }
  return best;
}

function directionalEnd(origin, aim, range, canSee) {
  let end = { x: origin.x, z: origin.z };
  const steps = Math.max(1, Math.ceil(range / .25));
  for (let i = 1; i <= steps; i++) {
    const x = origin.x + aim.ux * range * i / steps, z = origin.z + aim.uz * range * i / steps;
    if (!canSee(x, z)) break;
    end = { x, z };
  }
  return end;
}

module.exports = { activeAbility, commitActiveAbility, directionAim, firstDirectionalTarget, directionalEnd };
