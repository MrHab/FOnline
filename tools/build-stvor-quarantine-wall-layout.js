#!/usr/bin/env node
'use strict';
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const file = path.join(__dirname, '../data/kromka/stvor-infrastructure-layout.json');
const point = (x, z) => ({ x, z });
const sides = [
  { id: 'north', a: point(-77.5,77.5), d: point(1,0), outward: point(0,1), opening: [-2.5,17.5], axis: 'x' },
  { id: 'east', a: point(77.5,77.5), d: point(0,-1), outward: point(1,0), opening: [-7.5,12.5], axis: 'z' },
  { id: 'south', a: point(77.5,-77.5), d: point(-1,0), outward: point(0,-1), opening: [-7.5,12.5], axis: 'x' },
  { id: 'west', a: point(-77.5,-77.5), d: point(0,1), outward: point(-1,0), opening: [-12.5,7.5], axis: 'z' }
];
function build(source) {
  const layout = structuredClone(source);
  const old = layout.walls.filter(wall => /^wall_\d+$/.test(wall.id));
  assert.equal(old.length,68,'Preserve the original 68 wall identities');
  for (const wall of old) {
    if (!wall.sourceSpansBeforeQuarantine) wall.sourceSpansBeforeQuarantine = wall.spans;
    wall.spans = []; wall.nativeModules = [];
    wall.retiredBy = 'native-quarantine-perimeter';
  }
  const panels = [], joints = new Map();
  for (const side of sides) {
    const gate = layout.gates.find(gate => gate.direction === side.id);
    const min = side.axis === 'x' ? gate.corridor.minX : gate.corridor.minZ;
    const max = side.axis === 'x' ? gate.corridor.maxX : gate.corridor.maxZ;
    assert(side.opening[0] < min && side.opening[1] > max);
    for (let i = 0; i < 31; i++) {
      const from = point(side.a.x + side.d.x * i * 5, side.a.z + side.d.z * i * 5);
      const to = point(from.x + side.d.x * 5, from.z + side.d.z * 5);
      const middle = (from[side.axis] + to[side.axis])/2;
      if (middle > side.opening[0] && middle < side.opening[1]) continue;
      const id = `wall_quarantine_panel_${side.id}_${String(i).padStart(2,'0')}`;
      const module = { id, role:'panel', prefab:`SM_Prop_Wall_Quarantine_Bottom_0${(i%2)+1}`, from, to, outward:side.outward,
        wirePrefab:'SM_Prop_Wall_Quarantine_BarbedWire_01' };
      panels.push({ id, from, to, spans:[{from,to}], height:5.030216, thickness:1.134097, nativeModules:[module] });
      for (const position of [from,to]) {
        const key = position.x + ',' + position.z;
        if (!joints.has(key)) joints.set(key,{ position, adjacentPanelIds:[], outward:side.outward });
        joints.get(key).adjacentPanelIds.push(id);
      }
    }
  }
  const columns = [...joints.values()].sort((a,b)=>a.position.x-b.position.x||a.position.z-b.position.z).map((joint,i)=>{
    const id = `wall_quarantine_column_${String(i).padStart(3,'0')}`;
    const position = {...joint.position};
    // Keep native end caps well outside the protected gate corridors.
    // A 10 cm overlap still closes the panel end with the intact column.
    if (position.x === -2.5 && position.z === 77.5) position.x -= .1;
    if (position.x === -77.5 && position.z === 7.5) position.z += .1;
    const module = { id,role:'column',prefab:`SM_Prop_Wall_Quarantine_Column_Short_0${i%3+1}`,
      position,jointPosition:joint.position,adjacentPanelIds:joint.adjacentPanelIds,outward:joint.outward };
    return { id,from:position,to:position,spans:[{from:position,to:position}],height:5.079691,thickness:.95521,nativeModules:[module] };
  });
  assert.equal(panels.length,108);assert.equal(columns.length,112);
  layout.walls = [...old,...panels,...columns].sort((a,b)=>a.id.localeCompare(b.id,'en'));
  layout.quarantinePerimeter = { schema:'roa.stvorQuarantinePerimeter.v1',halfExtent:77.5,panelPitch:5,
    nativeScalePolicy:'authored',panels:108,columns:112,retainedWallAnchors:68,
    openings:sides.map(side=>({direction:side.id,axis:side.axis,from:side.opening[0],to:side.opening[1]})),
    terrainPolicy:'saved mesh only; native panels remain rigid; fitted foundations extend down to actual ground' };
  layout.identity = 'Служебный город гидроузла Управы: модульный карантинный бетонный периметр PolygonApocalypse, синие металлические узлы, открытые КПП, самостоятельные караульные вышки, электрическая сеть и тёплое уличное освещение.';
  return layout;
}
if (require.main === module) {
  const source = JSON.parse(fs.readFileSync(file,'utf8')), result = build(source);
  assert.deepEqual(build(result),result,'Native wall layout must be idempotent');
  if (process.argv.includes('--write')) fs.writeFileSync(file,JSON.stringify(result,null,2)+'\n');
  console.log(JSON.stringify({mode:process.argv.includes('--write')?'WRITTEN':'PLAN',...result.quarantinePerimeter},null,2));
}
module.exports = { build };
