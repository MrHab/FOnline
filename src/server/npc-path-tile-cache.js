'use strict';

// Only NPC grid-centre geometry at the fixed pathfinding radius is cached.
// The caller still reads the live tile before consulting this cache, and every
// actual movement step retains the authoritative uncached collision checks.
class NpcPathTileCache {
  constructor() { this.rooms = new WeakMap(); }
  tiles(room, loc, bounds, dims, profile, blockers) {
    const cells = dims.w * dims.h;
    if (!Number.isInteger(dims.w) || !Number.isInteger(dims.h) || dims.w < 1 || dims.h < 1
      || !Number.isSafeInteger(cells) || cells > 1048576) return null;
    let row = this.rooms.get(room);
    if (row && row.map === room.map && row.id === loc.id && row.version === loc.version
      && row.bounds === bounds && row.w === dims.w && row.h === dims.h
      && row.profile === profile && row.blockers === blockers
      && row.waterVertices === profile?.waterVertices && row.waterIndices === profile?.waterIndices
      && row.waterEdges === profile?.waterEdges && row.bridges === profile?.bridges
      && row.railInfrastructure === profile?.railInfrastructure) return row.values;
    row = { map: room.map, id: loc.id, version: loc.version, bounds, w: dims.w, h: dims.h,
      profile, blockers, waterVertices: profile?.waterVertices, waterIndices: profile?.waterIndices,
      waterEdges: profile?.waterEdges, bridges: profile?.bridges, railInfrastructure: profile?.railInfrastructure,
      values: new Uint8Array(cells) };
    this.rooms.set(room, row); return row.values;
  }
}
module.exports = { NpcPathTileCache };
