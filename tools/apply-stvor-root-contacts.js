'use strict';
// Bind the exact native root-contact result to derived authored placements.
// Does not change source ground, native meshes, asset scales or batch gates.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),work='D:/FOnline-work-runtime/dam-cleanup-oct24';
const sha=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex');
function run(){
 const main=path.join(root,'data/kromka/sector-surfaces.json'),mirror=path.join(root,'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json');
 const bytes=fs.readFileSync(main);assert(bytes.equals(fs.readFileSync(mirror)));
 const c=JSON.parse(bytes),L=require('../src/server/sector-ground-lattice'),R=require('./refine-stvor-dam-shores');
 assert(R.verifyMarker(c));const geometry=L.geometryHash(c);
 const rows=JSON.parse(fs.readFileSync(work+'/root-contact.json'));
 const before=new Map(c.profiles.map(p=>[p.zoneId,sha(p)]));let changes=0;
 const definitions=new Map();
 for(const row of rows){
  assert(['z_10_13','z_10_14'].includes(row.zoneId)&&row.actualNativeRootPassed===true);
  assert(Math.hypot(row.x-row.xBefore,row.z-row.zBefore)<=2.0001&&Math.abs(row.verticalCorrection)<=2);
  const p=c.profiles.find(p=>p.zoneId===row.zoneId),placement=p.placements.find(q=>q.id===row.id);assert(!placement?.remove);
  if(!definitions.has(row.zoneId))definitions.set(row.zoneId,JSON.parse(fs.readFileSync(path.join(root,'data/zones/authored/'+row.zoneId+'.json'))));
  const actual=definitions.get(row.zoneId).objects.find(q=>q.id===row.id);assert(actual&&actual.model==='deadwood');
  const source=actual.surfaceSourcePosition||actual.position;
  const same=(x,y)=>Math.abs(x-y)<.001;
  const original=placement||source;
  assert(same(original.x,row.xBefore)&&same(original.z,row.zBefore)||same(original.x,row.x)&&same(original.z,row.z),'Placement changed during native contact');
  if(placement){if(placement.x!==row.x||placement.z!==row.z)changes++;placement.x=row.x;placement.z=row.z;}
  else assert(same(source.x,row.x)&&same(source.z,row.z),'Source-only root must not move');
  const approach=p.interactionApproaches.find(q=>q.id===row.id)||actual.surfaceInteractionApproach;
  assert(approach&&Math.hypot(approach.x-row.x,approach.z-row.z)<=2.5002,'Old valid approach lost its interaction reach');
  if(approach.target){approach.target.x=row.x;approach.target.z=row.z;}
  assert(same(actual.position.x,row.x)&&same(actual.position.z,row.z),'Saved native scene export differs from contact');
  assert(same(actual.surfaceSourcePosition.y,row.sourceYAfter),'Authored vertical source differs from contact');
 }
 assert.equal(L.geometryHash(c),geometry);assert(R.verifyMarker(c));
 for(const p of c.profiles)if(!['z_10_13','z_10_14'].includes(p.zoneId))assert.equal(sha(p),before.get(p.zoneId),'Foreign profile changed');
 const {sourceHash:old,...body}=c;c.sourceHash=sha(body);
 const backup=work+'/pre-contact-binding';fs.mkdirSync(backup,{recursive:true});if(!fs.existsSync(backup+'/sector-surfaces.json'))fs.writeFileSync(backup+'/sector-surfaces.json',bytes);
 const text=JSON.stringify(c)+'\n';for(const file of [main,mirror])fs.writeFileSync(file,text);
 for(const id of ['z_09_13','z_10_13','z_10_14']){
  const file=path.join(root,'data/zones/authored/'+id+'.json'),d=definitions.get(id)||JSON.parse(fs.readFileSync(file));d.sectorSurfaceVersion=c.sourceHash;fs.writeFileSync(file,JSON.stringify(d,null,2)+'\n');
 }
 const report={schema:'roa.stvorRootContactBinding.v1',roots:rows.length,changes,geometryHash:geometry,sourceHash:c.sourceHash,protectedBatchPromoted:false};
 fs.writeFileSync(work+'/root-binding-report.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report));
}
if(require.main===module)run();module.exports={run};
