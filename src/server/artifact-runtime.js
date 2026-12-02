'use strict';

// Server-owned support mechanics. Time is injected so expiry and reconnects can
// be tested without sleeping; no client-provided status fields are accepted.
const RULES = Object.freeze({
  cloudRevealMs: 1000,
  foodHeal: 10,
  stimDurationMs: 10000, stimApRegenPct: 0.2,
  wetDurationMs: 30000, stunDurationMs: 1200, stunCooldownMs: 5000,
  traceDurationMs: 5000, footstepDistance: 1.8, footstepRadius: 14
});
const number = (value, fallback = 0) => Number.isFinite(Number(value)) ? Number(value) : fallback;
const clamp = (value, low, high) => Math.max(low, Math.min(high, value));

function sanitizeArtifactRuntime(input = {}, now = Date.now()) {
  const src = input && typeof input === 'object' ? input : {};
  const until = (key, limit) => clamp(number(src[key]), 0, now + limit);
  return {
    stimUntil: until('stimUntil', RULES.stimDurationMs * 2),
    wetUntil: until('wetUntil', RULES.wetDurationMs),
    stunnedUntil: until('stunnedUntil', RULES.stunDurationMs),
    stunCooldownUntil: until('stunCooldownUntil', RULES.stunCooldownMs),
    mournerScreamImmuneUntil: until('mournerScreamImmuneUntil', 8000),
    radioprotectorUntil: until('radioprotectorUntil', 300000),
    sorbentUntil: until('sorbentUntil', 20000),
    antiradCooldownUntil: until('antiradCooldownUntil', 180000),
    radiationFilterUntil: until('radiationFilterUntil', 30000),
    radiationRate: clamp(number(src.radiationRate), 0, 500),
    activeGlobalUntil: until('activeGlobalUntil', 2000),
    activeCooldowns: src.activeCooldowns && typeof src.activeCooldowns === 'object' ? Object.fromEntries(Object.entries(src.activeCooldowns).map(([id, value]) => [String(id).slice(0, 96), clamp(number(value), 0, now + 120000)])) : {}
  };
}

function runtime(player) {
  if (!player.artifactRuntime) player.artifactRuntime = sanitizeArtifactRuntime();
  return player.artifactRuntime;
}

function isArtifactStunned(player, now = Date.now()) {
  return number(player.artifactRuntime?.stunnedUntil) > now;
}

function artifactApMultiplier(player, now = Date.now()) {
  const state = runtime(player);
  return state.stimUntil > now ? 1 + RULES.stimApRegenPct : 1;
}

function startArtifactStim(player, effects = {}, now = Date.now()) {
  // Refresh, never stack. The recipient's belt determines the duration.
  runtime(player).stimUntil = now + RULES.stimDurationMs * (1 + clamp(number(effects.stimDurationPct), 0, 1));
}

function consumableProblem(player, itemId, effects = {}) {
  if (itemId === 'food') {
    if (effects.flags?.foodHealingDisabled) return 'Роса не позволяет восстанавливать здоровье едой.';
    return number(player.hp) >= number(player.maxHp, 100) ? 'Персонаж уже здоров.' : '';
  }
  return 'Этот предмет нельзя употребить.';
}

function consumeArtifactProvision(player, itemId, effects = {}) {
  const error = consumableProblem(player, itemId, effects);
  if (error) return { ok: false, error };
  const before = number(player.hp);
  player.hp = Math.min(number(player.maxHp, 100), before + RULES.foodHeal);
  return { ok: true, healed: number(player.hp) - before };
}

function tickArtifactRuntime(player, effects = {}, wet = false, now = Date.now()) {
  const state = runtime(player);
  if (player.dead || player.downed || player.onGlobalMap) return;
  if (wet) state.wetUntil = now + RULES.wetDurationMs;
}

function applyArtifactElectricHit(player, damageType, effects = {}, now = Date.now()) {
  const state = runtime(player);
  if (damageType !== 'electric' || !effects.flags?.wetElectricStun || state.wetUntil <= now
    || state.stunCooldownUntil > now || player.dead || number(player.hp) <= 0) return false;
  state.stunnedUntil = now + RULES.stunDurationMs;
  state.stunCooldownUntil = now + RULES.stunCooldownMs;
  player.input = { forward: 0, right: 0 };
  player.vx = player.vz = 0;
  player.moving = false;
  return true;
}

function isWetEnvironment(player, fields = [], zones = []) {
  return [...fields.filter(row => row.type === 'dew'), ...zones].some(row =>
    Math.hypot(number(player.x) - number(row.x), number(player.z) - number(row.z)) <= Math.max(0, number(row.radius)));
}

function displaceArtifactPlayer(player, source, meters, effects = {}, moveAllowed = () => false) {
  // Positive pushes away, negative pulls in. Substeps prevent tunnelling through
  // thin collision and stop at a wall instead of teleporting through it.
  const dx = number(player.x) - number(source.x), dz = number(player.z) - number(source.z);
  const distance = Math.hypot(dx, dz);
  if (distance < 0.001) return 0;
  let amount = number(meters) * (1 - clamp(number(effects.knockbackResistance), 0, 0.8));
  if (amount < 0) amount = -Math.min(-amount, distance);
  amount = clamp(amount, -4, 4);
  const steps = Math.ceil(Math.abs(amount) / 0.15);
  let moved = 0;
  for (let i = 0; i < steps; i++) {
    const x = player.x + dx / distance * amount / steps;
    const z = player.z + dz / distance * amount / steps;
    if (!moveAllowed(player.x, player.z, x, z)) break;
    moved += Math.hypot(x - player.x, z - player.z);
    player.x = x; player.z = z;
  }
  return moved;
}

function artifactFootstep(player, effects = {}, now = Date.now()) {
  const previous = player.artifactFootstepPosition;
  player.artifactFootstepPosition = { x: player.x, z: player.z, roomId: player.roomId };
  if (!previous || previous.roomId !== player.roomId || player.onGlobalMap || player.dead || player.downed) {
    player.artifactStepDistance = 0;
    return 0;
  }
  const distance = Math.hypot(player.x - previous.x, player.z - previous.z);
  if (distance > 3) { player.artifactStepDistance = 0; return 0; }
  player.artifactStepDistance = number(player.artifactStepDistance) + distance;
  if (player.artifactStepDistance < RULES.footstepDistance || now - number(player.lastArtifactStepAt) < 250) return 0;
  player.artifactStepDistance %= RULES.footstepDistance;
  player.lastArtifactStepAt = now;
  return RULES.footstepRadius * (player.crouching ? 0.4 : 1)
    * (1 + clamp(number(effects.movementNoisePct), -0.8, 1));
}

// Breaking concealment leaves the damaging cloud and other active buffs intact.
function breakArtifactInvisibility(player, now = Date.now()) {
  const state = player?.artifactRuntime;
  if (!state) return false;
  const wasInvisible = Number(state.invisibleUntil || 0) > now;
  if (state.activeCloud?.until > now) state.cloudRevealUntil = now + RULES.cloudRevealMs;
  state.invisibleUntil = 0;
  state.invisibleKind = '';
  return wasInvisible;
}

function updateArtifactCloudInvisibility(player, now = Date.now()) {
  const state = player?.artifactRuntime;
  if (!state) return false;
  // A separate concealment ability keeps its own lifetime.
  if (state.invisibleKind && state.invisibleKind !== 'dew' && state.invisibleUntil > now) return false;
  const wasInvisible = Number(state.invisibleUntil || 0) > now
    || (state.invisibleKind === 'dew' && Number(state.invisibleUntil || 0) > 0);
  const cloud = state.activeCloud;
  const inside = cloud?.until > now && !player.dead && !player.downed && !player.onGlobalMap
    && player.roomId === cloud.roomId
    && Math.hypot(player.x - cloud.x, player.z - cloud.z) <= cloud.radius;
  if (inside && !(state.cloudRevealUntil > now)) {
    state.invisibleKind = 'dew';
    state.invisibleUntil = cloud.until;
  } else if (state.invisibleKind === 'dew') {
    state.invisibleUntil = 0;
    state.invisibleKind = '';
  }
  return wasInvisible !== (Number(state.invisibleUntil || 0) > now);
}

function publicArtifactRuntime(player, now = Date.now()) {
  const state = runtime(player);
  return {
    serverTime: now,
    activeGlobalUntil: number(state.activeGlobalUntil),
    stimSeconds: Math.max(0, (state.stimUntil - now) / 1000),
    wetSeconds: Math.max(0, (state.wetUntil - now) / 1000),
    stunSeconds: Math.max(0, (state.stunnedUntil - now) / 1000),
    mournerProtectionSeconds: Math.max(0, (number(state.mournerScreamImmuneUntil) - now) / 1000),
    radioprotectorSeconds: Math.max(0, (state.radioprotectorUntil - now) / 1000),
    sorbentSeconds: Math.max(0, (state.sorbentUntil - now) / 1000),
    antiradCooldownSeconds: Math.max(0, (state.antiradCooldownUntil - now) / 1000),
    radiationRate: Number(state.radiationRate || 0),
    activeCooldowns: { ...(state.activeCooldowns || {}) }
  };
}

module.exports = { RULES, sanitizeArtifactRuntime, isArtifactStunned, artifactApMultiplier,
  startArtifactStim, consumableProblem, consumeArtifactProvision, tickArtifactRuntime,
  applyArtifactElectricHit, isWetEnvironment, displaceArtifactPlayer, artifactFootstep, publicArtifactRuntime, breakArtifactInvisibility, updateArtifactCloudInvisibility };
