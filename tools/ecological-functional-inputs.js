'use strict';
const fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto'),assert=require('node:assert/strict');
const {sectorSourceDefinition}=require('./lib/sector-source-definition');
const {objectPoseSourceFingerprint}=require('./lib/sector-ecological-context');
const hash=value=>crypto.createHash('sha256').update(value).digest('hex');
const MODELS=new Set(['traderNpc','wastelandSettler','caravanMerchant']);
const CODE_FILES=['server.js','unity-client/Assets/Scripts/Game/RoaEnemies.cs','unity-client/Assets/Scripts/Game/RoaEnemyModels.cs',
 'unity-client/Assets/Scripts/Kromka/Authoring/KromkaAnomalyAuthoring.cs','unity-client/Assets/Scripts/Kromka/Authoring/KromkaNpcAuthoring.cs',
 'unity-client/Assets/Editor/RoaEcologicalFunctionalInputProbe.cs','tools/ecological-functional-inputs.js'];
const root=path.resolve(__dirname,'..');
function buildRequest(classification,{repo=root,readBytes=file=>fs.readFileSync(path.join(repo,file))}={}){
 const bindings=new Map(),read=file=>{const bytes=readBytes(file);bindings.set(file,hash(bytes));return JSON.parse(bytes.toString('utf8').replace(/^\uFEFF/,''));};
 for(const file of CODE_FILES)bindings.set(file,hash(readBytes(file)));
 const locations=read('data/kromka/locations.json'),rows=[];
 const entries=classification.rows.filter(r=>r.entity||r.role==='anomaly');
 for(const entry of entries){
  const definition=sectorSourceDefinition(read(entry.source));
  const row=definition.objects.find(r=>r.id===entry.id);assert(row,'Missing canonical functional row '+entry.id);
  const base={zoneId:entry.zone,locationId:entry.locationId,id:entry.id,sourceFile:entry.source,sourceObjectsFingerprint:objectPoseSourceFingerprint(definition),sourceRow:row};
  if(row.entity){
   assert.equal(row.entity.kind,'npc','Unknown dynamic entity class');assert(MODELS.has(row.model),'Unreviewed runtime NPC model');
   assert(!row.nativeSupport&&!row.resource&&!row.resourceType,'Runtime body cannot replace static support/resource');
   rows.push({...base,classification:'runtime-actor-body'});
  }else{
   assert.equal(row.role,'anomaly');
   const location=(locations.locations||[]).find(r=>r.id===entry.locationId);
   const anomaly=location?.anomalyFields?.find(r=>r.id===row.id);
   assert(anomaly&&anomaly.type===row.model&&Number.isFinite(anomaly.radius)&&anomaly.radius>0,'Missing actual authored hazard field');
   const scenePath='Assets/Scenes/Kromka/Locations/'+entry.locationId+'.unity';
   bindings.set('unity-client/'+scenePath,hash(readBytes('unity-client/'+scenePath)));
   rows.push({...base,classification:'nonrendered-anomaly-anchor',scenePath,anomalyField:anomaly});
  }
 }
 assert(rows.length&&new Set(rows.map(r=>r.zoneId+'/'+r.id)).size===rows.length,'Empty/duplicate functional request');
 return {schema:'roa.ecologicalFunctionalInputRequest.v1',frame:'world-metres-unit-runtime-root',bindings:[...bindings].sort(([a],[b])=>a.localeCompare(b)).map(([file,sha256])=>({file,sha256})),rows};
}
function validateResult(result,request,requestBytes,{readBytes}={}){
 assert.equal(result.schema,'roa.ecologicalFunctionalInputs.v1');assert.equal(result.frame,request.frame);
 assert.equal(result.requestSHA256,hash(requestBytes),'Native functional request mismatch');
 assert.deepEqual(result.bindings,request.bindings,'Native functional binding manifest mismatch');
 assert.equal(result.wholeWorldAccepted,false);assert.equal(result.sceneSavePerformed,false);
 if(readBytes)for(const b of request.bindings)assert.equal(hash(readBytes(b.file)),b.sha256,'Stale native functional input '+b.file);
 const records=[...result.bodies,...result.hazards],ids=new Set();assert.equal(records.length,request.rows.length,'Incomplete native functional measurement');
 for(const row of records){
  const key=row.zoneId+'/'+row.id;assert(!ids.has(key),'Duplicate native functional row');ids.add(key);
  const source=request.rows.find(r=>r.zoneId===row.zoneId&&r.id===row.id);assert(source,'Unrequested native functional row');
  for(const k of ['classification','sourceFile','sourceObjectsFingerprint'])assert.equal(row[k],source[k],'Native functional identity changed '+k);
  assert.equal(row.model,source.sourceRow.model);assert.equal(row.visualBoundsMeasured,false);
  if(row.classification==='runtime-actor-body'){
   assert(MODELS.has(row.model)&&source.sourceRow.entity?.kind==='npc');
   assert.equal(row.frame,'world-metres-unit-runtime-root');assert.equal(row.runtimeScaleApplied,1);
   assert.equal(row.runtimeScaleProof,'unit-body-only-live-snapshot-scale-not-measured');
   for(const k of ['radius','height','centerY','centerX','centerZ','halfX','halfZ','minY','maxY'])assert(Number.isFinite(row[k]),'Malformed actual capsule');
   assert(row.radius>0&&row.height>=2*row.radius&&row.halfX>0&&row.halfZ>0);
   const near=(a,b)=>Math.abs(a-b)<1e-5;
   assert(near(row.halfX,row.radius)&&near(row.halfZ,row.radius)&&near(row.centerX,0)&&near(row.centerZ,0)
    &&near(row.minY,row.centerY-row.height/2)&&near(row.maxY,row.centerY+row.height/2),'Measured capsule frame/shape inconsistent');
  }else{
   assert.equal(row.classification,'nonrendered-anomaly-anchor');assert.equal(source.sourceRow.role,'anomaly');
   assert.equal(row.rendererCount,0);assert.equal(row.heightExtentMeasured,false);assert.equal(row.frame,'local-scene-world-XZ-metres');
   const f=source.anomalyField;for(const k of ['x','z','radius'])assert(Number.isFinite(row[k])&&Math.abs(row[k]-f[k])<1e-4,'Actual hazard differs from authored field');
   assert(row.radius>0);assert.equal(row.minY,undefined);assert.equal(row.maxY,undefined);
  }
 }
 return {runtimeBodyCount:result.bodies.length,hazardAnchorCount:result.hazards.length,visualBoundsMeasured:false,wholeWorldAccepted:false,
  runtimeActorScaleProofRemaining:true};
}
function run(args=process.argv.slice(2)){
 if(args[0]==='--prepare'){
  const classification=JSON.parse(fs.readFileSync(args[1],'utf8')),request=buildRequest(classification);
  assert(path.isAbsolute(args[2]),'Use an external absolute request path');fs.writeFileSync(args[2],JSON.stringify(request,null,2)+'\n');
  console.log('Prepared functional measurements: '+request.rows.length);return;
 }
 if(args[0]==='--validate'){
  const bytes=fs.readFileSync(args[1]),request=JSON.parse(bytes),result=JSON.parse(fs.readFileSync(args[2],'utf8'));
  console.log(JSON.stringify(validateResult(result,request,bytes,{readBytes:file=>fs.readFileSync(path.join(root,file))})));return;
 }
 throw Error('Use --prepare classification.json external-request.json or --validate request.json measured.json');
}
if(require.main===module)run();
module.exports={buildRequest,validateResult};
