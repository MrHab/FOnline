'use strict';
// Keep the previously accepted road shapes and movement graph byte exact.
// Only whole-catalog provenance headers change outside the finite railway owners.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const sha=b=>crypto.createHash('sha256').update(b).digest('hex'),digest=v=>sha(JSON.stringify(v));
function rebind(work){
 const before=JSON.parse(fs.readFileSync(path.join(work,'before-catalog.json'))),after=JSON.parse(fs.readFileSync('data/kromka/sector-surfaces.json'));
 const selected=new Set(JSON.parse(fs.readFileSync(path.join(work,'selection.json'))).zoneIds);
 const allowanceFile=path.join(work,'retaining-provenance-allowance.json');let allowance=null;
 if(fs.existsSync(allowanceFile)){
  allowance=JSON.parse(fs.readFileSync(allowanceFile));assert.equal(allowance.schema,'roa.exactRetainingProvenanceAllowance.v1');
  assert.equal(sha(fs.readFileSync(path.join(work,'../retaining-carry.json'))),allowance.proofSHA256);assert.deepEqual(allowance.owners,['z_10_07','z_15_10']);assert.deepEqual(allowance.allowedKeys,['sourceGroundHash','sourceProfileHash','compactHeaderHash']);
 }
 const files=['data/kromka/road-presentation-layouts.json','data/kromka/road-presentation-navigation.json','unity-client/Assets/Resources/RealmOfAshes/RoadPresentationLayouts.json'];
 const bytes=files.map(f=>fs.readFileSync(f)),layout=JSON.parse(bytes[0]),nav=JSON.parse(bytes[1]);
 require('../src/server/road-presentation-navigation').createRegistry(layout,nav);
 assert.equal(layout.sourceCatalogHash,before.sourceHash);assert.equal(bytes[0].toString(),bytes[2].toString());
 const rows=[];
 function comparable(p){const q=structuredClone(p);if(q.soilGrading){delete q.soilGrading.parentSHA256;delete q.soilGrading.profileSHA256;}
  if(q.groundLattice){delete q.groundLattice.geometryHash;delete q.groundLattice.profileGeometryHash;}
  if(allowance?.owners.includes(q.zoneId))for(const row of q.solvedDryRoadRetainingMeshes||[])for(const key of allowance.allowedKeys)delete row[key];
  return q;}
 for(const row of [...layout.profiles,...(layout.groundedBridges||[])]){
  assert(!selected.has(row.zoneId),'Rail replacement intersects an accepted road presentation owner');
  const a=before.profiles.find(p=>p.locationId===row.locationId),b=after.profiles.find(p=>p.locationId===row.locationId);assert(a&&b);
  assert.deepEqual(comparable(a),comparable(b),'Road native/soil/placement/route data changed '+row.zoneId);
  const source=Buffer.from(JSON.stringify(a)),actual=fs.readFileSync('unity-client/Assets/Resources/RealmOfAshes/RuntimeSectors/'+row.locationId+'.json');
  assert.equal(sha(source),row.baseRuntimeProfileSHA256,'Prior road binding does not match the prior native profile');assert.equal(actual.toString(),source.toString(),'Unexpected parallel runtime sector change');
  const next=sha(JSON.stringify(b));rows.push({zoneId:row.zoneId,oldSHA256:sha(source),newSHA256:next,nativePhysicsAndAllRoadValuesUnchanged:true});row.baseRuntimeProfileSHA256=next;
 }
 for(const row of nav.profiles){const owner=layout.profiles.find(p=>p.zoneId===row.zoneId);assert(owner);row.baseRuntimeProfileSHA256=owner.baseRuntimeProfileSHA256;}
 layout.sourceCatalogHash=after.sourceHash;
 layout.roadPresentationSHA=digest({schema:layout.schema,sourceCatalogHash:layout.sourceCatalogHash,profiles:layout.profiles,groundedBridges:layout.groundedBridges||[]});
 nav.sourceCatalogHash=after.sourceHash;nav.roadPresentationSHA=layout.roadPresentationSHA;
 nav.navigationPresentationSHA=digest({schema:nav.schema,sourceCatalogHash:nav.sourceCatalogHash,roadPresentationSHA:nav.roadPresentationSHA,profiles:nav.profiles});
 require('../src/server/road-presentation-navigation').createRegistry(layout,nav);
 const backup=path.join(work,'road-binding-backup');fs.mkdirSync(backup,{recursive:true});
 files.forEach((f,i)=>fs.writeFileSync(path.join(backup,i+'-'+path.basename(f)),bytes[i],{flag:'wx'}));
 files.forEach((f,i)=>{assert.equal(sha(fs.readFileSync(f)),sha(bytes[i]),'Road pair changed during validation');});
 fs.writeFileSync(files[0],JSON.stringify(layout,null,2)+'\n');fs.writeFileSync(files[1],JSON.stringify(nav,null,2)+'\n');fs.copyFileSync(files[0],files[2]);
 fs.writeFileSync(path.join(work,'road-binding-carry.json'),JSON.stringify({status:'PASS_SEMANTIC_PROVENANCE_CARRY',beforeSource:before.sourceHash,afterSource:after.sourceHash,unchangedApprovedRoadGeometryAndGraphs:true,changedOnlyExplicitProvenanceHeaders:true,rows},null,2)+'\n');
 console.log('Accepted road shapes and navigation retained; native provenance headers rebound.');
}
if(require.main===module)rebind(path.resolve(process.argv[2]||'D:/tmp/kromka-rail-direct/prepared-v2'));
module.exports={rebind};
