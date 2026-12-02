'use strict';

const clamp01 = value => Math.max(0, Math.min(1, value));

/** The same authored road gates are used for an offscreen map marker and NPC spawn. */
function caravanScenePoint(group, from, to, now = Date.now(), fallbackStepMs = 300000) {
  if (!Number.isFinite(Number(to?.tx)) || !Number.isFinite(Number(to?.tz))) return null;
  if (!Number.isFinite(Number(from?.tx)) || !Number.isFinite(Number(from?.tz)))
    return { tx: Number(to.tx), tz: Number(to.tz) };
  const started = Number(group?.stepStartedAt);
  const ends = Number(group?.nextStepAt);
  const duration = started > 0 && ends > started ? ends - started : Math.max(1, Number(fallbackStepMs) || 1);
  const progress = started > 0 && ends > started
    ? (now - started) / duration : 1 - (ends - now) / duration;
  const t = Math.max(0.1, Math.min(0.9, clamp01(progress)));
  return {
    tx: Math.round(Number(from.tx) + (Number(to.tx) - Number(from.tx)) * t),
    tz: Math.round(Number(from.tz) + (Number(to.tz) - Number(from.tz)) * t)
  };
}

module.exports = { caravanScenePoint };
