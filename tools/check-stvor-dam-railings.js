'use strict';
const assert=require('node:assert/strict'),fs=require('node:fs');
const {readMesh}=require('./lib/unity-authored-mesh');
const catalogue=require('../data/kromka/stvor-dam-railings.json');
const rails=require('../src/server/stvor-dam-railings');
function inside(point,b,margin=0){const dx=point[0]-b.x,dz=point[2]-b.z,c=Math.cos(b.rotationY),s=Math.sin(b.rotationY);return Math.abs(dx*c+dz*s)<=b.halfX+margin&&Math.abs(-dx*s+dz*c)<=b.halfZ+margin;}
let vertices=0,segments=0;
for(const [zone,rows] of Object.entries(catalogue.zones)){
 const file=`unity-client/Assets/Art/Kromka/DamSafety/${zone}-guards.asset`,guid=fs.readFileSync(file+'.meta','utf8').match(/^guid: (\w+)/m)[1];
 const mesh=readMesh(`fileID: 4300000, guid: ${guid}`),blockers=rails.blockers(zone);
 assert.equal(blockers.length,rows.length);assert(rows.length>0);
 const used=[...new Set(mesh.indices)].map(i=>mesh.vertices[i]);
 const top=Math.max(...used.map(v=>v[1]));
 const upper=used.filter(v=>v[1]>top-1.1);
 assert(upper.length>0);
 for(const v of upper){assert(blockers.some(b=>inside(v,b,.0001)),`${zone}: native steel vertex outside authoritative barrier ${v}`);vertices++;}
 for(let i=0;i<rows.length;i++){
  const r=rows[i],b=blockers[i];
  for(const t of [0,.25,.5,.75,1])assert(inside([r.ax+(r.bx-r.ax)*t,0,r.az+(r.bz-r.az)*t],b));
  const d=Math.hypot(r.bx-r.ax,r.bz-r.az);
  assert(!inside([b.x-(r.bz-r.az)/d*.2,0,b.z+(r.bx-r.ax)/d*.2],b));segments++;
 }
}
assert.deepEqual(rails.blockers('sluiceCity'),[]);assert.deepEqual(rails.blockers('z_10_14'),[]);
console.log(JSON.stringify({status:'PASS',zones:2,segments,nativeSteelVertices:vertices,serverMatchesSavedRailGeometry:true}));
