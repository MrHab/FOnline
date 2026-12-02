'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const root=path.resolve(__dirname,'..'),work=process.env.ROA_RESOURCE_GROUND_WORK||'D:/FOnline-work-runtime/resource-ground-oct25',sha=v=>crypto.createHash('sha256').update(JSON.stringify(v)).digest('hex'),fileSHA=f=>crypto.createHash('sha256').update(fs.readFileSync(f)).digest('hex');
function run(write=false){
 const catalogFile=path.join(root,'data/kromka/sector-surfaces.json'),mirror=path.join(root,'unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json'),c=JSON.parse(fs.readFileSync(catalogFile));
 assert.equal(fileSHA(catalogFile),fileSHA(mirror));const native=JSON.parse(fs.readFileSync(work+'/native-plan.json'));assert(native.accepted&&native.rows.length===4&&native.sourceHash===c.sourceHash);
 const ids=['z_04_12','z_08_08','z_09_11','z_15_02','z_10_10','z_09_13','z_10_13','z_10_14'],files=[catalogFile,mirror,...ids.map(id=>path.join(root,'data/zones/authored/'+id+'.json')),work+'/native-plan.json'];
 const admitted=new Map(files.map(f=>[f,fileSHA(f)])),L=require('../src/server/sector-ground-lattice'),R=require('./refine-stvor-dam-shores'),geometry=L.geometryHash(c);L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(R.verifyMarker(c));
 const definitions=new Map(ids.map(id=>[id,JSON.parse(fs.readFileSync(path.join(root,'data/zones/authored/'+id+'.json')))])),original=structuredClone(c),{createResourceGroundPolicy}=require('../src/server/resource-ground-placement'),S=require('../src/server/sector-surface');
 for(const row of native.rows){
  assert.equal(row.zoneId,'z_10_13');assert(row.scalePreserved&&row.rotationPreserved&&row.approach?.actualNativeSupport&&row.approach.clearOriginalPlayerBody);assert(row.nativeRootFit===true||row.maximumFootGap<=.02);
  const p=c.profiles.find(p=>p.zoneId===row.zoneId),before=original.profiles.find(p=>p.zoneId===row.zoneId),d=definitions.get(row.zoneId),o=d.objects.find(o=>o.id===row.id);assert(o?.resourceType);assert.equal(sha(before),row.profileSHA256);assert.equal(sha(JSON.parse(fs.readFileSync(path.join(root,'data/zones/authored/'+row.zoneId+'.json')))),row.definitionSHA256);
  const policy=createResourceGroundPolicy({profile:p,definition:d,isWaterAt:(x,z,r)=>S.isWaterAt(p,x,z,r,c.relief)});assert.equal(policy.reason(row.x,row.z,row.radius,{objectId:row.id}),null);
  const move=p.placements.find(q=>q.id===row.id);assert(move&&!move.remove);Object.assign(move,{x:row.x,z:row.z});
  const source=o.surfaceSourcePosition||structuredClone(o.position);o.surfaceSourcePosition={...source,y:row.sourceY};o.surfacePlacement={x:row.x,z:row.z};o.position={x:row.x,y:row.y,z:row.z};o.surfaceInteractionApproach={x:row.approach.x,z:row.approach.z};
  const approach=p.interactionApproaches.find(q=>q.id===row.id);assert(approach);Object.assign(approach,{x:row.approach.x,z:row.approach.z,target:{...approach.target,x:row.x,z:row.z}});
 }
 assert.equal(L.geometryHash(c),geometry,'Resource placement changed earth');L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(R.verifyMarker(c));
 const inverse=structuredClone(c),owner=inverse.profiles.find(p=>p.zoneId==='z_10_13'),old=original.profiles.find(p=>p.zoneId==='z_10_13');owner.placements=old.placements;owner.interactionApproaches=old.interactionApproaches;assert.deepEqual(inverse,original,'Foreign catalogue data changed');
 for(const[id,d]of definitions){const baseline=JSON.parse(fs.readFileSync(path.join(root,'data/zones/authored/'+id+'.json'))),copy=structuredClone(d);if(id==='z_10_13')for(const row of native.rows)copy.objects[copy.objects.findIndex(o=>o.id===row.id)]=baseline.objects.find(o=>o.id===row.id);assert.deepEqual(copy,baseline,'Resource edit changed foreign authored state');}
 const{sourceHash:oldHash,...body}=c;c.sourceHash=sha(body);for(const d of definitions.values())d.sectorSurfaceVersion=c.sourceHash;
 const output=JSON.stringify(c)+'\n',writes=new Map([[catalogFile,output],[mirror,output],...[...definitions].map(([id,d])=>[path.join(root,'data/zones/authored/'+id+'.json'),JSON.stringify(d,null,2)+'\n'])]);
 if(write){for(const[f,h]of admitted)assert.equal(fileSHA(f),h,'Concurrent source edit '+f);for(const[f]of writes)assert(!fs.existsSync(path.join(work,'before',path.relative(root,f))),'Backup exists');for(const[f,text]of writes){const backup=path.join(work,'before',path.relative(root,f));fs.mkdirSync(path.dirname(backup),{recursive:true});fs.copyFileSync(f,backup);fs.writeFileSync(f,text);}}
 const p=c.profiles.find(p=>p.zoneId==='z_10_13'),frames=['zoneId','locationId','region','width','depth','mapMinX','mapMinY','mapSpan','gain','datum'];
 fs.writeFileSync(work+'/profiles.json',JSON.stringify({sourceHash:c.sourceHash,profiles:c.profiles.filter(q=>Math.abs(q.mapMinX-p.mapMinX)<=p.mapSpan&&Math.abs(q.mapMinY-p.mapMinY)<=p.mapSpan)})+'\n');
 fs.writeFileSync(work+'/overview-input.json',JSON.stringify({sourceHash:c.sourceHash,profiles:c.profiles.map(q=>Math.abs(q.mapMinX-p.mapMinX)<=p.mapSpan&&Math.abs(q.mapMinY-p.mapMinY)<=p.mapSpan?q:Object.fromEntries(frames.map(k=>[k,q[k]])))})+'\n');
 const report={write,sourceHash:c.sourceHash,geometryHash:geometry,unchangedAll197Earth:true,unchangedNativeCaches:true,resourcesPreserved:native.rows.map(r=>r.id),protectedBatchPromoted:false};fs.writeFileSync(work+'/publication.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report));
}
if(require.main===module)run(process.argv.includes('--write'));module.exports={run};
