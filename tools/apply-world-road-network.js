'use strict';
// Narrow, guarded publication against the installed source. This producer does
// not regenerate terrain or treat a plan's recorded survey as native acceptance.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict');
const {apply,digest}=require('./lib/world-road-network-plan'),{sampler}=require('./lib/saved-road-ground');
const root=path.resolve(__dirname,'..'),work=process.env.ROA_ROAD_NETWORK_WORK||'D:/FOnline-work-runtime/road-network-oct25';
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json';
const ids=['z_04_12','z_08_08','z_09_11','z_15_02'];
const read=file=>JSON.parse(fs.readFileSync(path.join(root,file),'utf8'));
const without=(v,keys)=>Object.fromEntries(Object.entries(v).filter(([k])=>!keys.includes(k)));
function publish(write=false){
 const plan=read('data/kromka/world-road-network-plan.json'),bytes=fs.readFileSync(path.join(root,main)),c=JSON.parse(bytes),oldHash=c.sourceHash;
 if(c.worldRoadNetwork?.planSHA256===digest(plan)){
  assert.equal(fs.readFileSync(path.join(root,mirror),'utf8'),bytes.toString(),'Published client/server source differs');
  assert.equal(apply(c.profiles,plan).length,0,'Published road network source changed');
  const {sourceHash:hash,...body}=c;assert.equal(digest(body),hash,'Published source digest changed');
  console.log(JSON.stringify({unchanged:true,sourceHash:c.sourceHash}));return;
 }
 assert.equal(c.sourceHash,plan.sourceCatalogHash,'Installed source changed; audit/review the new source first');
 assert.equal(fs.readFileSync(path.join(root,mirror),'utf8'),bytes.toString(),'Client/server source differs');
 const L=require('../src/server/sector-ground-lattice'),G=require('../src/server/sector-soil-grading'),soil=require('./lib/sector-soil-grading-producer'),refine=require('./refine-stvor-dam-shores');
 L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refine.verifyMarker(c));
 const packets=fs.readFileSync(work+'/connection-ground.jsonl','utf8').trim().split('\n').map(JSON.parse),native=new Map(packets.map(p=>[p.zoneId,p]));
 for(const action of plan.connect)assert.equal(digest(native.get(action.zoneId)),action.nativeGroundSHA256,'Actual native ground packet changed');
 const oldProfiles=new Map(ids.map(id=>[id,structuredClone(c.profiles.find(p=>p.zoneId===id))]));
 const retained=new Map(c.profiles.map(p=>[p.zoneId,digest(without(p,['groundLattice','soilGrading']))]));
 const lattice=new Map(c.profiles.filter(p=>p.groundLattice).map(p=>[p.zoneId,digest(without(p.groundLattice,['geometryHash','profileGeometryHash']))]));
 const soils=new Map(c.profiles.filter(p=>p.soilGrading).map(p=>[p.zoneId,digest(without(p.soilGrading,['parentSHA256','geometrySHA256']))]));
 const stvor=new Map(refine.SCHEMA?c.stvorDamCleanupNativeRefinement.zones.map(r=>[r.zoneId,digest(without(c.profiles.find(p=>p.zoneId===r.zoneId),['groundLattice','soilGrading']))]):[]);
 const changes=apply(c.profiles,plan),surface=require('../src/server/sector-surface'),invariance=[];
 for(const id of ids){
  const before=oldProfiles.get(id),after=c.profiles.find(p=>p.zoneId===id),n=before.terrainSegments||128;
  assert.equal(digest(without(before,['roads'])),digest(without(after,['roads'])),'Road application changed foreign source '+id);
  let count=0;
  function same(x,z){const a=surface.outdoorGroundHeight(before,c.relief,x,z),b=surface.outdoorGroundHeight(after,c.relief,x,z);assert.equal(a,b,'Road edit changes native substrate '+id+' '+x+','+z);count++;}
  for(let j=0;j<=n;j++)for(let i=0;i<=n;i++)same(Math.fround((i/n-.5)*before.width),Math.fround((j/n-.5)*before.depth));
  // Check every actual collider vertex too, including irregular refinement cells.
  for(const v of native.get(id).vertices)same(v[0],v[2]);
  invariance.push({zoneId:id,unchangedOutdoorHeightSamples:count,nativeGroundSHA256:digest(native.get(id))});
 }
 const bindings=soil.currentSourceBindings(c);
 for(const p of c.profiles)if(p.soilGrading){assert.equal(bindings.profiles.get(p.zoneId).profileSHA256,p.soilGrading.profileSHA256,'Road edit changes accepted soil owner');p.soilGrading={...p.soilGrading,parentSHA256:bindings.parentSHA256};Object.assign(p.soilGrading,G.hashes(p.soilGrading));assert.equal(digest(without(p.soilGrading,['parentSHA256','geometrySHA256'])),soils.get(p.zoneId));}
 const geometryHash=L.geometryHash(c);
 for(const p of c.profiles)if(p.groundLattice){p.groundLattice={...p.groundLattice,geometryHash,profileGeometryHash:L.profileGeometryHash(p,geometryHash)};assert.equal(digest(without(p.groundLattice,['geometryHash','profileGeometryHash'])),lattice.get(p.zoneId),'Native vertices or code binding changed');}
 for(const row of c.stvorDamCleanupNativeRefinement.zones){const p=c.profiles.find(p=>p.zoneId===row.zoneId);assert.equal(digest(without(p,['groundLattice','soilGrading'])),stvor.get(p.zoneId));row.fingerprint=refine.fingerprint(p);}
 c.stvorDamCleanupNativeRefinement.geometryHash=geometryHash;L.assertCatalog(c,{expectedZones:c.groundLatticeZones});assert(refine.verifyMarker(c));
 const definitions=new Map();
 for(const id of ids){const p=c.profiles.find(p=>p.zoneId===id),def=read('data/zones/authored/'+id+'.json'),action=plan.connect.find(a=>a.zoneId===id);if(action)require('./lib/road-network-navigation').install(p,def,action,sampler(native.get(id)).height);definitions.set(id,def);}
 for(const p of c.profiles)if(!ids.includes(p.zoneId))assert.equal(digest(without(p,['groundLattice','soilGrading'])),retained.get(p.zoneId),'Foreign source changed '+p.zoneId);
 const topology=require('./lib/road-network-topology').audit(c,read('data/kromka/zone-graph.json'));assert.equal(topology.components.length,1,'Road source still disconnected');
 c.worldRoadNetwork={schema:'roa.installedWorldRoadNetwork.v1',planSHA256:digest(plan),sourceCatalogHash:oldHash,unchangedTerrain:invariance,retired:plan.retire.map(a=>a.zoneId+'/'+a.roadId),connections:plan.connect.map(a=>a.zoneId+'/'+a.route.id),nativeMovementAccepted:false};
 const {sourceHash:unused,...body}=c;c.sourceHash=digest(body);
 for(const def of definitions.values())def.sectorSurfaceVersion=c.sourceHash;
 fs.mkdirSync(work,{recursive:true});
 const output=JSON.stringify(c)+'\n';fs.writeFileSync(work+'/candidate-sector-surfaces.json',output);
 for(const[id,def]of definitions)fs.writeFileSync(work+'/candidate-'+id+'.json',JSON.stringify(def,null,2)+'\n');
 const extra=['z_10_10','z_10_09','z_09_10','z_10_11','z_11_10'];
 fs.writeFileSync(work+'/movement-profiles.json',JSON.stringify({sourceHash:c.sourceHash,profiles:c.profiles.filter(p=>ids.includes(p.zoneId)||extra.includes(p.zoneId))})+'\n');
 fs.writeFileSync(work+'/paint-profiles.json',JSON.stringify({sourceHash:c.sourceHash,profiles:c.profiles})+'\n');
 fs.writeFileSync(work+'/topology-after.json',JSON.stringify(topology,null,2));
 if(write){
  assert.equal(JSON.parse(fs.readFileSync(path.join(root,main))).sourceHash,oldHash,'Live source changed during proof');
  for(const file of [main,mirror,...ids.map(id=>'data/zones/authored/'+id+'.json')]){const backup=path.join(work,'before-network',file);fs.mkdirSync(path.dirname(backup),{recursive:true});assert(!fs.existsSync(backup),'Backup exists; inspect previous publication');fs.copyFileSync(path.join(root,file),backup);}
  for(const file of [main,mirror])fs.writeFileSync(path.join(root,file),output);
  for(const[id,def]of definitions)fs.writeFileSync(path.join(root,'data/zones/authored/'+id+'.json'),JSON.stringify(def,null,2)+'\n');
 }
 const report={sourceHash:c.sourceHash,write,changes,terrain:invariance,reboundNativeCaches:lattice.size,reboundSoilParents:soils.size,components:topology.components.map(g=>g.length),legacyAdaptersPending:topology.unpairedGates};
 fs.writeFileSync(work+'/publication-report.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report,null,2));
}
if(require.main===module)publish(process.argv.includes('--write'));
module.exports={publish};
