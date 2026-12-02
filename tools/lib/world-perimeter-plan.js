'use strict';

const assert = require('node:assert/strict');
const crypto = require('node:crypto');
const digest = value => crypto.createHash('sha256').update(JSON.stringify(value)).digest('hex');
const round = n => Math.round(n * 1e9) / 1e9;
const key = p => p.map(round).join(',');
const add = (a, b) => a.map((v, i) => v + b[i]);
const scale = (v, n) => v.map(x => x * n);

// The inside face coincides with the existing closed-side client collider:
// halfWidth - 4m - .16m. Imported panels remain five metres long at scale one.
const PANEL = Object.freeze({ prefab: 'SM_Prop_Wall_Quarantine_Bottom_02', length: 5,
  height: 5.03021574, thickness: 1.13409662, inset: 4.16 - 1.13409662 / 2 });

function exteriorEdges(graph) {
  assert.equal(graph.zones.length, 197);
  assert.equal(graph.grid.zoneKm, 20);
  const cells = new Map(graph.zones.map(z => [z.col + ',' + z.row, z]));
  assert.equal(cells.size, graph.zones.length, 'Duplicate cells in the playable contour');
  const edges = [];
  for (const z of graph.zones) {
    const x = z.col * 20, y = z.row * 20;
    for (const [side, dx, dy, a, b] of [
      ['north', 0, -1, [x, y], [x + 20, y]],
      ['east', 1, 0, [x + 20, y], [x + 20, y + 20]],
      ['south', 0, 1, [x + 20, y + 20], [x, y + 20]],
      ['west', -1, 0, [x, y + 20], [x, y]]
    ]) {
      if (cells.has((z.col + dx) + ',' + (z.row + dy))) continue;
      assert(!z.edges[side], 'An outside edge must never have a transition');
      edges.push({ id: z.id + '_' + side, zoneId: z.id, side, a, b });
    }
  }
  return edges;
}

function verifyContour(plan, graph) {
  const sorted = rows => rows.sort((a, b) => a.id.localeCompare(b.id));
  const actual = plan.lines.map(({ id, zoneId, side, originalA, originalB }) => ({ id, zoneId, side, a: originalA, b: originalB }));
  assert.deepEqual(sorted(actual), sorted(exteriorEdges(graph)), 'Outer wall no longer matches the playable contour');
}

function build(graph, profiles) {
  const outline = exteriorEdges(graph);
  assert.equal(profiles.length, 197);
  const byZone = new Map(profiles.map(p => [p.zoneId, p]));
  for (const z of graph.zones) {
    const p = byZone.get(z.id);
    assert(p && p.mapSpan === 20 && p.mapMinX === z.col * 20 && p.mapMinY === z.row * 20);
  }
  const edges = outline.map(edge => {
    const p = byZone.get(edge.zoneId);
    assert(p.width === 320 && p.depth === 320 && p.gain === 160, 'Outer native module frame changed');
    const direction = [(edge.b[0] - edge.a[0]) / 20, (edge.b[1] - edge.a[1]) / 20];
    return { ...edge, locationId: p.locationId, direction };
  });
  const starts = new Map(edges.map(e => [key(e.a), e]));
  assert.equal(starts.size, edges.length, 'Non-manifold outer contour');
  const chain = [], first = [...edges].sort((a, b) => key(a.a).localeCompare(key(b.a)))[0];
  let e = first;
  do { chain.push(e); e = starts.get(key(e.b)); assert(e, 'Open outer contour'); }
  while (e !== first && chain.length <= edges.length);
  assert.equal(chain.length, edges.length, 'Multiple contours or an outside hole');
  const inset = PANEL.inset / 16;
  const corner = (previous, next) => {
    const u = previous.direction, v = next.direction;
    const a = add(next.a, scale([-u[1], u[0]], inset));
    const b = add(next.a, scale([-v[1], v[0]], inset));
    const cross = u[0] * v[1] - u[1] * v[0];
    if (Math.abs(cross) < .5) return b.map(round);
    const d = [b[0] - a[0], b[1] - a[1]];
    return add(a, scale(u, (d[0] * v[1] - d[1] * v[0]) / cross)).map(round);
  };
  const lines = chain.map((edge, i) => ({ id: edge.id, zoneId: edge.zoneId,
    locationId: edge.locationId, side: edge.side, originalA: edge.a, originalB: edge.b,
    a: corner(chain[(i + chain.length - 1) % chain.length], edge),
    b: corner(edge, chain[(i + 1) % chain.length]) }));
  const owners = [];
  const half = PANEL.thickness / 32;
  for (const p of profiles) {
    const sections = [];
    for (const line of lines) {
      // Square caps overlap at each orthogonal joint; clip against each actual
      // location frame, including diagonal owners at concave corners.
      const x0 = Math.max(p.mapMinX, Math.min(line.a[0], line.b[0]) - half);
      const x1 = Math.min(p.mapMinX + 20, Math.max(line.a[0], line.b[0]) + half);
      const y0 = Math.max(p.mapMinY, Math.min(line.a[1], line.b[1]) - half);
      const y1 = Math.min(p.mapMinY + 20, Math.max(line.a[1], line.b[1]) + half);
      if (x1 - x0 <= 1e-7 || y1 - y0 <= 1e-7) continue;
      const x = ((x0 + x1) / 2 - p.mapMinX - 10) * p.width / 20;
      const z = (p.mapMinY + 10 - (y0 + y1) / 2) * p.depth / 20;
      sections.push({ edgeId: line.id, nativeOwner: line.zoneId === p.zoneId,
        x: round(x), z: round(z), halfX: round((x1 - x0) * p.width / 40),
        halfZ: round((y1 - y0) * p.depth / 40) });
    }
    if (sections.length) owners.push({ zoneId: p.zoneId, locationId: p.locationId,
      mapMinX: p.mapMinX, mapMinY: p.mapMinY, width: p.width, depth: p.depth,
      gain: p.gain, datum: p.datum, sections });
  }
  const source = { schema: 'roa.worldPerimeterWall.v1', graphSHA256: digest(graph),
    framesSHA256: digest(profiles.map(p => Object.fromEntries(['zoneId','locationId','width','depth','mapMinX','mapMinY','mapSpan','gain','datum'].map(k => [k, p[k]])))),
    panel: PANEL, columns: 'SM_Prop_Wall_Quarantine_Column_Short_01',
    wire: 'SM_Prop_Wall_Quarantine_BarbedWire_01', closed: true, lines, owners };
  return { ...source, contentSHA256: digest(source) };
}

module.exports = { build, PANEL, digest, verifyContour };
