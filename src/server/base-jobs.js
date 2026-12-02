'use strict';

const { randomUUID } = require('node:crypto');
const { personalObjectEffects, personalBuildingCapacity, personalJobSupportSpeed } = require('./personal-bases');
const buildingTiers = require('./building-tiers');
const { frozenJobOutput } = require('./retired-materials-migration');

function profile(catalog = {}, typeId = '') {
  return (catalog.jobs || []).find(row => row.id === String(typeId || '')) || null;
}

const DEFAULT_QUEUE_LIMIT = 4;

/**
 * Вход работы с поправками жителей: доля экономии применяется к каждому
 * сырью, округляется вниз по экономии и никогда не обнуляет вход.
 */
function adjustedJobInput(job = {}, inputSavingPct = {}) {
  const input = {};
  for (const [id, raw] of Object.entries(job.input || {})) {
    const qty = Math.max(0, Math.floor(Number(raw || 0)));
    const saving = Math.max(0, Math.min(0.9, Number(inputSavingPct?.[id] || 0)));
    const saved = saving > 0 ? Math.max(1, Math.floor(qty * saving)) : 0;
    input[id] = qty > 0 ? Math.max(1, qty - saved) : 0;
  }
  return input;
}

function startBaseJob(base = {}, typeId = '', catalog = {}, inventoryQty = () => 0, now = Date.now(), options = {}) {
  const job = profile(catalog, typeId);
  if (!job) return { ok: false, error: 'Неизвестное производство.' };
  const stations = (base.objects || []).filter(row => row.typeId === job.stationTypeId);
  if (!stations.length) return { ok: false, error: 'На базе нет подходящего станка.' };
  const policy = options.buildingPolicy || buildingTiers.DEFAULT_POLICY;
  const station = stations.slice().sort((a, b) => (personalObjectEffects(b, policy).jobSpeed || 1)
    - (personalObjectEffects(a, policy).jobSpeed || 1) || String(a.id || '').localeCompare(String(b.id || '')))[0];
  const speed = Math.min(1.54, (personalObjectEffects(station, policy).jobSpeed || 1) * personalJobSupportSpeed(base, policy));
  // Торговец базы добавляет места в очереди; без него их четыре.
  const queueLimit = Math.max(1, Math.floor(Number(options.queueLimit || DEFAULT_QUEUE_LIMIT)))
    + personalBuildingCapacity(base, catalog, policy).queueBonus;
  if ((base.jobs || []).filter(row => !row.claimed).length >= queueLimit) {
    return { ok: false, error: `Очередь производства заполнена: ${queueLimit}.` };
  }
  const input = adjustedJobInput(job, options.inputSavingPct);
  if (!Object.entries(input).every(([id, qty]) => inventoryQty(id) >= Number(qty || 0))) return { ok: false, error: 'Не хватает сырья.' };
  const duration = Math.max(1, Math.ceil(Number(job.durationMs || 0) / speed));
  const record = { id: `base_job_${randomUUID()}`, typeId: job.id, startedAt: Number(now), completesAt: Number(now) + duration, claimed: false,
    stationObjectId: String(station.id || ''), stationTier: buildingTiers.tierOf(station) };
  base.jobs = [...(base.jobs || []), record];
  base.updatedAt = Number(now);
  return { ok: true, record, input };
}

function claimBaseJob(base = {}, jobId = '', catalog = {}, now = Date.now()) {
  const record = (base.jobs || []).find(row => row.id === String(jobId || ''));
  if (!record || record.claimed) return { ok: false, error: 'Производство уже получено или не найдено.' };
  if (Number(record.completesAt || 0) > Number(now)) return { ok: false, error: 'Производство ещё не завершено.' };
  const job = profile(catalog, record.typeId);
  const legacy = record.retiredMaterialOutput === undefined ? null : frozenJobOutput(record.retiredMaterialOutput);
  if (!job && !legacy) return { ok: false, error: 'Профиль производства удалён.' };
  record.claimed = true;
  base.updatedAt = Number(now);
  return { ok: true, output: { ...(legacy?.output || job.output || {}) }, record };
}

module.exports = { DEFAULT_QUEUE_LIMIT, adjustedJobInput, claimBaseJob, startBaseJob };
