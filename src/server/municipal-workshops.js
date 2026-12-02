'use strict';

// Public workshops are an authored fallback, never a purchased building in a
// save. A tenant can build normally; only that plot's fallback is then hidden.
const { publicPlot } = require('./crafting-plots');

function defaultsFor(city = {}) {
  const plots = new Set((city.cityPlan?.plots || []).filter(p => p.open).map(p => p.id));
  const seen = new Set();
  return (city.cityPlan?.publicStations || []).map(row => {
    if (!plots.has(row.plotId) || seen.has(row.plotId) || !row.station || row.buildingTier !== 5)
      throw new Error(`Invalid municipal workshop in ${city.id}: ${row.plotId}`);
    seen.add(row.plotId);
    return { plotId: row.plotId, station: row.station, buildingTier: 5, municipal: true };
  });
}

function effectiveStations(city, built = []) {
  const occupied = new Set(built.filter(row => row.station).map(row => row.plotId));
  return [...defaultsFor(city).filter(row => !occupied.has(row.plotId)), ...built];
}

function craftingPlot(city, plot) {
  if (!plot || plot.station) return plot;
  const fallback = defaultsFor(city).find(row => row.plotId === plot.objectId);
  if (!fallback) return plot;
  // Rent belongs to the plot. It never grants income from a free city building.
  return { ...plot, station: fallback.station, buildingTier: 5, municipal: true,
    stationOwner: null, stationCost: null, lessee: null, leaseStartsAt: 0, leaseEndsAt: 0 };
}

function publicView(city, plot, config, viewer, now) {
  const lease = publicPlot(plot, config, viewer, now);
  const effective = craftingPlot(city, plot);
  if (!effective?.municipal) return lease;
  const craft = publicPlot(effective, config, viewer, now);
  return { ...lease, station: craft.station, buildingTier: 5, effects: craft.effects,
    municipal: true, stationMine: false, nextUpgrade: null, feePct: config.unleasedFeePct,
    returnRate: craft.returnRate, focusReturnRate: craft.focusReturnRate };
}

module.exports = { defaultsFor, effectiveStations, craftingPlot, publicView };
