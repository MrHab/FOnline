'use strict';
const assert=require('node:assert/strict');
const path=require('node:path');
const city=require('../data/locations/sluiceCity.json');
const layout=require('../data/kromka/stvor-infrastructure-layout.json');
const plan=require('../data/kromka/stvor-gate-defences.json');
const {createLocationCollision,circleBlockerPenalty}=require('../src/server/location-collision');
const {readMarkerColliders}=require('./kromka-scene-markers');
const {walkCollisionParts}=require('./kromka-walk-collision');
const prefix='stvor_gate_defence_';
const rows=city.objects.filter(r=>r.id.startsWith(prefix));assert.equal(rows.length,12);
const built=require('./lib/zone-walk').cityDefinition('sluiceCity');
for(const row of rows){const actual=built.objects.find(o=>o.id===row.id);assert(actual,row.id);assert.deepEqual(actual.position,row.position);assert.deepEqual(actual.collisionParts,row.collisionParts);}
const colliders=readMarkerColliders(path.join(__dirname,'../unity-client/Assets/Scenes/Kromka/Locations/sluiceCity.unity'));
const close=(a,b)=>Math.abs((a||0)-(b||0))<=.0015;
const same=(a,b)=>close(a.center.x,b.center.x)&&close(a.center.z,b.center.z)&&close(a.rotationY,b.rotationY)
  &&(a.radius!==undefined?close(a.radius,b.radius):b.size&&close(a.size.x,b.size.x)&&close(a.size.z,b.size.z));
for(const row of rows){
  assert.deepEqual(row.scale,{x:1,y:1,z:1},`${row.id}: native scale`);
  const expected=walkCollisionParts(colliders.get(row.id)||[],row),actual=row.collisionParts||[];
  assert(expected.length>0,`${row.id}: no native collision`);assert.equal(expected.length,actual.length,`${row.id}: collider count`);
  assert(expected.every(p=>actual.some(a=>same(p,a))),`${row.id}: authoritative collider differs`);
}
const collision=createLocationCollision(),all=city.objects.flatMap(collision.locationObjectBlockers),added=rows.flatMap(collision.locationObjectBlockers);
// The open leaves must not clip other structures or the retained sandbag posts.
let separationSamples=0;
for(const row of rows.filter(r=>r.id.endsWith('_gate'))){
  const others=all.filter(b=>b.objectId!==row.id);
  const direction=row.id.slice(prefix.length,-'_gate'.length), opening=layout.quarantinePerimeter.openings.find(o=>o.direction===direction),edge=layout.quarantinePerimeter.halfExtent;
  const hingeColumns=[opening.from,opening.to].map(at=>direction==='north'?{x:at,z:edge}:direction==='south'?{x:at,z:-edge}:direction==='east'?{x:edge,z:at}:{x:-edge,z:at});
  for(const b of collision.locationObjectBlockers(row)){
    assert(b.halfX!==undefined&&b.halfZ!==undefined,`${row.id}: expected rigid rectangular gate parts`);
    const cos=Math.cos(b.rotationY||0),sin=Math.sin(b.rotationY||0);
    for(let offset=-b.halfX;offset<=b.halfX+.0001;offset+=.08)for(const side of [-1,0,1]){
      const x=b.x+offset*cos-side*b.halfZ*sin,z=b.z+offset*sin+side*b.halfZ*cos;
      // The hinge is deliberately attached to the wall column. Its footing's
      // conservative ground footprint is shared only in this local seat.
      const hit=others.find(other=>!(other.objectId.startsWith('wall_quarantine_')&&hingeColumns.some(p=>Math.hypot(x-p.x,z-p.z)<1))&&circleBlockerPenalty(x,z,.025,other)>.001);
      assert(!hit,`${row.id}: leaf or catch clips ${hit?.objectId} at ${x},${z}`);separationSamples++;
    }
  }
}
for(const row of rows.filter(r=>r.nativePrefab)){
  const x=row.position.x-Math.sin(row.rotation.y)*1.2,z=row.position.z-Math.cos(row.rotation.y)*1.2;
  const hit=all.find(b=>circleBlockerPenalty(x,z,.48,b)>.001);assert(!hit,`${row.id}: no standing space behind sandbags (${hit?.objectId})`);
}
const inward={north:{x:0,z:-1},east:{x:-1,z:0},south:{x:0,z:1},west:{x:1,z:0}};
let samples=0;
for(const gate of layout.gates){
  assert(plan.directions.includes(gate.direction));const dir=inward[gate.direction],t={x:dir.z,z:-dir.x};
  const own=rows.filter(r=>r.id.startsWith(prefix+gate.direction+'_'));assert.equal(own.length,3);
  assert.equal(own.filter(r=>r.nativePrefab===plan.sandbags.nativePrefab).length,2);
  // A deliberately partly closed gate narrows its approach. Keep the authored
  // central carriageway free, including walking capsule clearance at both edges.
  const usableWidth=plan.gate.preserveExistingClearWidth?gate.clearWidth:plan.gate.minimumCentralClearWidth;
  assert(usableWidth>=6&&usableWidth<=gate.clearWidth,`${gate.direction}: insufficient carriageway`);
  for(let side=-usableWidth/2+.5;side<=usableWidth/2-.5;side+=.25)
    for(let along=-3;along<=12;along+=.25){
      const x=gate.center.x+dir.x*along+t.x*side,z=gate.center.z+dir.z*along+t.z*side;
      const hit=added.find(b=>circleBlockerPenalty(x,z,.48,b)>.001);assert(!hit,`${gate.direction}: new obstacle inside original road aperture ${x},${z} ${hit?.objectId}`);samples++;
    }
  for(let along=-3;along<=12;along+=.1){
    const x=gate.center.x+dir.x*along,z=gate.center.z+dir.z*along;
    const hit=all.find(b=>circleBlockerPenalty(x,z,.48,b)>.001);assert(!hit,`${gate.direction}: authoritative gate route blocked ${hit?.objectId}`);
  }
  const guard=city.objects.find(r=>r.id==='stvor_guard_'+gate.direction);assert(guard);
  assert(!added.some(b=>circleBlockerPenalty(guard.position.x,guard.position.z,.8,b)>.001),`${gate.direction}: guard approach obstructed`);
}
for(const row of rows){
  const b=collision.locationObjectBlockers(row)[0];assert(b);
  assert(added.some(s=>s.objectId===row.id&&circleBlockerPenalty(s.x,s.z,.1,s)>0),'Gate and sandbag solids must not be pass-through');
}
console.log(`PASS four Stvor gates: 12 authored objects, 8 native sandbag positions, exact scene/server collision parity, ${samples} aperture capsule samples, ${separationSamples} structural separation samples, four center routes and guard clearance.`);
