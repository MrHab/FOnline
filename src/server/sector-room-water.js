'use strict';

const { createHash } = require('node:crypto');

const SCHEMA = 'roa.sectorRoomWater.v1';
const TILE_SIZE = 2;
const maskLength = (width, depth) => Math.ceil(width * depth / 8);
const payloadHash = rows => createHash('sha256').update(JSON.stringify(rows)).digest('hex');
const geometryIdentity = inputs => ({
  catalogSHA256: inputs.catalogSHA256,
  groundLatticeCodeHash: inputs.groundLatticeCodeHash
});

function buildWaterMasks(terrain, profiles, inputs) {
  const rows = [];
  for (const profile of profiles) {
    const width = Math.floor(profile.width / TILE_SIZE);
    const depth = Math.floor(profile.depth / TILE_SIZE);
    const map = Array.from({ length: depth }, () => new Uint8Array(width));
    const water = terrain.paintWaterTiles(map, profile.locationId, TILE_SIZE);
    if (!water.size) continue;
    const mask = Buffer.alloc(maskLength(width, depth));
    for (const index of water) mask[index >>> 3] |= 1 << (index & 7);
    rows.push({ id: profile.locationId, width, depth, mask: mask.toString('base64') });
  }
  return { schema: SCHEMA, geometry: geometryIdentity(inputs), rows, payloadSHA256: payloadHash(rows) };
}

function createRoomWaterPainter(terrain, document, verifiedInputs) {
  const fallback = terrain.paintWaterTiles;
  if (!verifiedInputs || document?.schema !== SCHEMA || !Array.isArray(document.rows)) return fallback;
  const geometry = geometryIdentity(verifiedInputs);
  if (Object.entries(geometry).some(([key, hash]) => document.geometry?.[key] !== hash)
    || payloadHash(document.rows) !== document.payloadSHA256) return fallback;

  const masks = new Map();
  for (const row of document.rows) {
    if (typeof row?.id !== 'string') return fallback;
    const profile = terrain.find(row.id);
    if (!profile || masks.has(row.id) || typeof row.mask !== 'string'
      || row.width !== Math.floor(profile.width / TILE_SIZE)
      || row.depth !== Math.floor(profile.depth / TILE_SIZE)) return fallback;
    const bytes = Buffer.from(row.mask, 'base64');
    if (bytes.length !== maskLength(row.width, row.depth) || bytes.toString('base64') !== row.mask) return fallback;
    masks.set(row.id, { bytes, width: row.width, depth: row.depth });
  }

  return (map, id, tileSize, waterType) => {
    const mask = masks.get(id);
    if (!mask || tileSize !== TILE_SIZE || map.length !== mask.depth || map[0]?.length !== mask.width) {
      return fallback(map, id, tileSize, waterType);
    }
    // The mask projects the same source terrain onto the legacy room grid.
    // Precise movement and collider queries still sample the authored geometry.
    if (!mask.tiles) {
      mask.tiles = new Set();
      for (let index = 0; index < mask.width * mask.depth; index++) {
        if (mask.bytes[index >>> 3] & (1 << (index & 7))) mask.tiles.add(index);
      }
    }
    for (const index of mask.tiles) map[Math.floor(index / mask.width)][index % mask.width] = waterType;
    return mask.tiles;
  };
}

function loadRoomWaterPainter(terrain, verifiedInputs) {
  if (!verifiedInputs) return terrain.paintWaterTiles;
  let document;
  try { document = require('../../data/kromka/sector-room-water.json'); }
  catch { return terrain.paintWaterTiles; }
  return createRoomWaterPainter(terrain, document, verifiedInputs);
}

module.exports = { buildWaterMasks, createRoomWaterPainter, loadRoomWaterPainter };
