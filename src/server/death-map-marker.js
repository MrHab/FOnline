'use strict';

const MARKER_LIFETIME_MS = 5 * 60 * 1000;

function deathMapMarker(locationId, x, z, width, depth, now = Date.now()) {
  if (typeof locationId !== 'string' || !/^[a-zA-Z0-9_-]{1,80}$/.test(locationId)
    || ![x, z, width, depth, now].every(Number.isFinite) || width <= 0 || depth <= 0) return null;
  return { locationId, x, z, width, depth, expiresAt: now + MARKER_LIFETIME_MS };
}

function activeDeathMapMarker(value, now = Date.now()) {
  if (!value || typeof value !== 'object' || !Number.isFinite(value.expiresAt)
    || value.expiresAt <= now || value.expiresAt > now + MARKER_LIFETIME_MS
    || ![value.x, value.z, value.width, value.depth].every(Number.isFinite)
    || value.width <= 0 || value.depth <= 0
    || typeof value.locationId !== 'string' || !/^[a-zA-Z0-9_-]{1,80}$/.test(value.locationId)) return null;
  return { locationId: value.locationId, x: value.x, z: value.z,
    width: value.width, depth: value.depth, expiresAt: value.expiresAt };
}

module.exports = { MARKER_LIFETIME_MS, deathMapMarker, activeDeathMapMarker };
