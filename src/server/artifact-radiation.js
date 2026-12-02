'use strict';

const MAX_RADIATION = 500;
const clamp = (n, low, high) => Math.max(low, Math.min(high, Number.isFinite(Number(n)) ? Number(n) : low));

function doseResistance(player = {}, effects = {}, now = Date.now()) {
  const armor = String(player.equipment?.armor || '');
  const armorResistance = { hazmatSuit: 0.4, energySuit: 0.25, combatArmor: 0.05 }[armor] || 0;
  const artifactResistance = clamp(effects.radiationDoseResistance, 0, 0.8);
  const medicineResistance = Number(player.artifactRuntime?.radioprotectorUntil || 0) > now ? 0.3 : 0;
  return Math.min(0.8, 1 - (1 - armorResistance) * (1 - artifactResistance) * (1 - medicineResistance));
}

function fieldRadiationRate(fields = [], x = 0, z = 0) {
  return fields.reduce((highest, field) => {
    if (field?.active === false || field?.permanentlyDischarged || Math.hypot(Number(field.x) - x, Number(field.z) - z) > Number(field.radius || 0)) return highest;
    const tier = clamp(Math.floor(Number(field.tier || field.tierRange?.[1] || 1)), 1, 5);
    return Math.max(highest, clamp(field.radiationPerSecond ?? tier, 0, 500));
  }, 0);
}

function stormRadiationRate(shift = {}) {
  const here = shift.storm?.here;
  if (!here?.inside || shift.sheltered) return 0;
  return Math.min(5, Math.max(1,
    (1 + Number(shift.strength || 1)) * Math.max(0.5, Number(here.intensity || 0))));
}

function applyRadiation(player = {}, rate = 0, effects = {}, elapsedSeconds = 0, now = Date.now()) {
  player.radiation = clamp(player.radiation, 0, MAX_RADIATION);
  const state = player.artifactRuntime || (player.artifactRuntime = {});
  const protectedRate = state.radiationFilterUntil > now ? 0 : Math.max(0, Number(rate) || 0) * (1 - doseResistance(player, effects, now));
  const removed = state.sorbentUntil > now ? 5 : 0;
  player.radiation = clamp(player.radiation + (protectedRate - removed) * clamp(elapsedSeconds, 0, 1), 0, MAX_RADIATION);
  state.radiationRate = Number(protectedRate.toFixed(2));
  return state.radiationRate;
}

function effectiveMaxHp(baseMaxHp, radiation) {
  return Math.max(1, Math.floor(Math.max(1, Number(baseMaxHp) || 1) * (1 - clamp(radiation, 0, MAX_RADIATION) / 1000)));
}

function useRadiationMedicine(player = {}, itemId = '', now = Date.now()) {
  const state = player.artifactRuntime || (player.artifactRuntime = {});
  player.radiation = clamp(player.radiation, 0, MAX_RADIATION);
  if (itemId === 'radioprotector') {
    if (state.radioprotectorUntil > now) return { ok: false, error: 'Радиопротектор ещё действует.' };
    state.radioprotectorUntil = now + 300000;
  } else if (itemId === 'sorbent') {
    if (state.sorbentUntil > now) return { ok: false, error: 'Сорбент ещё действует.' };
    if (player.radiation <= 0) return { ok: false, error: 'Радиация не накоплена.' };
    state.sorbentUntil = now + 20000;
  } else if (itemId === 'strongAntirad') {
    if (state.antiradCooldownUntil > now) return { ok: false, error: 'Сильный антирад ещё восстанавливается.' };
    if (player.radiation <= 0) return { ok: false, error: 'Радиация не накоплена.' };
    player.radiation = Math.max(0, player.radiation - 150);
    state.antiradCooldownUntil = now + 180000;
  } else return { ok: false, error: 'Неизвестный препарат.' };
  return { ok: true, radiation: player.radiation };
}

module.exports = { MAX_RADIATION, doseResistance, fieldRadiationRate, stormRadiationRate,
  applyRadiation, effectiveMaxHp, useRadiationMedicine };
