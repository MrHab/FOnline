'use strict';
// Remove rooted vegetation only where the authored concrete cap occupies soil.
const fs=require('node:fs'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const c=require('../data/kromka/sector-surfaces.json'),L=require('../src/server/sector-ground-lattice'),R=require('./refine-stvor-dam-shores');
const h=require('../unity-client/Assets/Resources/RealmOfAshes/StvorHydrology.json').dam;
const hash=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
function inside(x,y,poly){let result=false;for(let i=0,j=poly.length-1;i<poly.length;j=i++){const p=poly[i],q=poly[j];if((p.y>y)!=(q.y>y)&&x<(q.x-p.x)*(y-p.y)/(q.y-p.y)+p.x)result=!result;}return result;}
const polys=[...h.abutmentPolygons];for(let i=1;i<h.upstreamFace.length;i++)polys.push([h.upstreamFace[i-1],h.upstreamFace[i],h.downstreamFace[i],h.downstreamFace[i-1]]);
const geometry=L.geometryHash(c),removed=[];
for(const id of ['z_09_13','z_10_13']){
 const p=c.profiles.find(p=>p.zoneId===id),d=require('../data/zones/authored/'+id+'.json');
 for(const o of d.objects.filter(o=>o.model==='deadwood')){
  const placement=p.placements.find(q=>q.id===o.id),q=placement||o.surfaceSourcePosition||o.position;if(q.remove)continue;
  const x=(q.x/p.width+.5)*p.mapSpan+p.mapMinX,y=(.5-q.z/p.depth)*p.mapSpan+p.mapMinY;
  if(!polys.some(poly=>inside(x,y,poly)))continue;
  assert(placement,'Concrete vegetation needs explicit placement');placement.remove=true;removed.push({zoneId:id,id:o.id});
 }
}
assert.equal(L.geometryHash(c),geometry);assert(R.verifyMarker(c));
const {sourceHash:old,...body}=c;c.sourceHash=hash(body);
const text=JSON.stringify(c)+'\n';for(const file of ['data/kromka/sector-surfaces.json','unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'])fs.writeFileSync(file,text);
for(const id of ['z_09_13','z_10_13','z_10_14']){const file='data/zones/authored/'+id+'.json',d=JSON.parse(fs.readFileSync(file));d.sectorSurfaceVersion=c.sourceHash;fs.writeFileSync(file,JSON.stringify(d,null,2)+'\n');}
console.log(JSON.stringify({removed,groundUnchanged:true}));
