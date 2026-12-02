'use strict';

// A workshop conversion, never a demolition or refund. Preserve the original
// owner, identity, paid materials, upgrade ledger and accepted production.
const LEGACY_STATION = 'repair_bench';
const REPLACEMENT_STATION = 'tool_bench';
const LEGACY_COST = Object.freeze({ metalBar: 5, electronics: 3 });
const canonicalStation = value => value === LEGACY_STATION ? REPLACEMENT_STATION : value;

function personalObject(input = {}) {
  if (input.typeId !== LEGACY_STATION) return input;
  return { ...input, typeId: REPLACEMENT_STATION,
    paidMaterials: Object.hasOwn(input, 'paidMaterials') ? input.paidMaterials : { ...LEGACY_COST } };
}

function cityPlot(input = {}) {
  if (input.station !== LEGACY_STATION) return input;
  return { ...input, station: REPLACEMENT_STATION,
    ...(input.stationOwner && !input.stationCost ? { stationCost: { ...LEGACY_COST } } : {}) };
}

function stageMigration({ saves = {} } = {}) {
  const pending = Object.values(saves.personalBases || {}).some(base =>
    Array.isArray(base?.objects) && base.objects.some(object => object?.typeId === LEGACY_STATION))
    || Object.values(saves.craftingPlots?.plots || {}).some(plot => plot?.station === LEGACY_STATION);
  if (!pending) return { changed: false, saves, converted: { personal: 0, plots: 0 } };
  const staged = structuredClone(saves);
  let personal = 0, plots = 0;
  for (const base of Object.values(staged.personalBases || {})) {
    if (!Array.isArray(base?.objects)) continue;
    base.objects = base.objects.map(object => {
      if (object?.typeId !== LEGACY_STATION) return object;
      personal++;
      return personalObject(object);
    });
  }
  for (const [id, plot] of Object.entries(staged.craftingPlots?.plots || {})) {
    if (plot?.station !== LEGACY_STATION) continue;
    plots++;
    staged.craftingPlots.plots[id] = cityPlot(plot);
  }
  return { changed: personal + plots > 0, saves: staged, converted: { personal, plots } };
}

module.exports = { LEGACY_STATION, REPLACEMENT_STATION, LEGACY_COST, canonicalStation, personalObject, cityPlot, stageMigration };
