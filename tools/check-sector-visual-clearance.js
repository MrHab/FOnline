'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const { spawnSync } = require('node:child_process');
const { readSectorCatalog } = require('../src/server/sector-catalog');
const { visualClearance, clearanceSubject } = require('./lib/sector-visual-clearance');
const { nativeGroundSupport, optionalScatter } = require('./lib/sector-placement');
const { inspectRoadOwner, digest, roadObservation } = require('./lib/sector-saved-road-clearance');
const { presentationRoads } = require('./lib/road-cleanup-layout');
const { verifyGeneratedSectorProfile } = require('./lib/generated-sector-profile');

const root = path.resolve(__dirname, '..');
const unity = path.join(root,'unity-client');
const read = file => JSON.parse(fs.readFileSync(file,'utf8'));
const bundleFile = path.join(__dirname,'data/saved-visual-clearance-footprints.json');
const probeSources = ['unity-client/Assets/Editor/RoaSavedClearanceFootprintProbe.cs',
  'unity-client/Assets/Editor/RoaDryRoadNativePhysicalCapture.cs'];
const sourceDigest=file=>digest(fs.readFileSync(path.join(root,file),'utf8').replace(/\r\n/g,'\n'));

function verifyAssets(sourceAssets,allowMissingLicensedPack=false) {
  for (const [asset,binding] of Object.entries(sourceAssets)) {
    if (!binding.sha256 && !binding.metaSHA256) continue;
    assert(asset.startsWith('Assets/')&&!asset.split(/[\\/]/).includes('..'),'Invalid footprint asset path '+asset);
    const file=path.join(unity,asset);
    if (allowMissingLicensedPack&&asset.startsWith('Assets/Synty/')&&!fs.existsSync(file)) continue;
    if (binding.sha256) assert.equal(digest(fs.readFileSync(file)),binding.sha256,'Native footprint asset changed '+asset);
    if (binding.metaSHA256) assert.equal(digest(fs.readFileSync(file+'.meta')),binding.metaSHA256,'Native footprint import changed '+asset);
  }
}
function explicitReceipt() {
  const request=process.env.ROA_SAVED_CLEARANCE_REQUEST,output=process.env.ROA_SAVED_CLEARANCE_OUT;
  assert(request&&output,'Pass both native scene request and receipt');
  const sourceBytes=fs.readFileSync(request), outputBytes=fs.readFileSync(output);
  const source=JSON.parse(sourceBytes),evidence=JSON.parse(outputBytes);
  assert.equal(source.schema,'roa.savedClearanceFootprintRequest.v1');
  assert.equal(evidence.schema,'roa.savedClearanceFootprints.v1');
  assert.equal(evidence.requestSHA256,digest(sourceBytes));
  assert.deepEqual(evidence.profiles.map(row=>row.zoneId),source.zones.map(row=>row.zoneId));
  verifyAssets(evidence.sourceAssets);
  evidence.profiles.forEach((profile,index)=>{
    const bound=source.zones[index];
    assert.equal(profile.locationId,bound.locationId);
    assert.equal(profile.sceneSHA256,bound.sceneSHA256);
    assert.deepEqual(profile.objects.map(row=>row.id),bound.objectIds);
  });
  return {source,evidence,exportSHA256:digest(outputBytes)};
}
function nativeReceipt(prepare) {
  if (process.env.ROA_SAVED_CLEARANCE_REQUEST||process.env.ROA_SAVED_CLEARANCE_OUT) {
    const {evidence}=explicitReceipt();
    return {profiles:new Map(evidence.profiles.map(profile=>[profile.zoneId,profile])),reviews:new Map()};
  }
  if (prepare||!fs.existsSync(bundleFile)) return {profiles:new Map(),reviews:new Map()};
  const bundle=read(bundleFile);
  assert.equal(bundle.schema,'roa.savedRoadClearanceFootprintBundle.v1');
  assert.deepEqual(Object.keys(bundle.probeSources).sort(),[...probeSources].sort());
  for (const [file,sha] of Object.entries(bundle.probeSources)) {
    assert.equal(sourceDigest(file),sha,'Saved footprint producer changed '+file);
  }
  for (const [file,sha] of Object.entries(bundle.appearanceSources||{})) {
    assert(file.startsWith('unity-client/Assets/')&&!file.split(/[\\/]/).includes('..'),'Invalid reviewed appearance source '+file);
    if (file.startsWith('unity-client/Assets/Synty/')&&!fs.existsSync(path.join(root,file))) continue;
    assert.equal(digest(fs.readFileSync(path.join(root,file))),sha,'Reviewed appearance changed '+file);
  }
  verifyAssets(bundle.sourceAssets,true);
  return {profiles:new Map(bundle.profiles.map(profile=>[profile.zoneId,profile])),
    reviews:new Map((bundle.reviews||[]).map(row=>[row.zoneId+'/'+row.id,row]))};
}
function bundleNative(output) {
  const {source,evidence,exportSHA256}=explicitReceipt();
  const profiles=evidence.profiles.filter((_profile,index)=>!source.zones[index].proposedPoses?.length)
    .map(({zoneId,locationId,scenePath,sceneSHA256,objects})=>({zoneId,locationId,scenePath,sceneSHA256,objects}));
  assert(profiles.length>0,'Missing published road objects in footprint receipt');
  const assets=new Set(profiles.flatMap(profile=>profile.objects.flatMap(row=>[row.prefabPath,
    ...row.renderers.flatMap(renderer=>[renderer.meshPath,...renderer.materials.map(material=>material.path)])])).filter(Boolean));
  const bundle={schema:'roa.savedRoadClearanceFootprintBundle.v1',requestSHA256:evidence.requestSHA256,exportSHA256,
    unityVersion:evidence.editorVersion,probeSources:Object.fromEntries(probeSources.map(file=>[file,sourceDigest(file)])),
    sourceAssets:Object.fromEntries([...assets].sort().map(asset=>[asset,evidence.sourceAssets[asset]])), profiles};
  fs.writeFileSync(output,JSON.stringify(bundle)+'\n');
  console.log(JSON.stringify({output,zones:profiles.length,objects:profiles.reduce((sum,profile)=>sum+profile.objects.length,0)}));
}

function collect() {
  const catalog=readSectorCatalog(process.env.ROA_SURFACE_INPUT||path.join(root,'data/kromka/sector-surfaces.json'));
  const layout=read(path.join(root,'data/kromka/road-presentation-layouts.json'));
  const defects=[], roadJobs=[];
  let zones=0,objects=0;
  for (const profile of catalog.profiles) {
    if (profile.legacyDam) continue;
    const {zoneId,locationId}=profile;
    const file=locationId===zoneId?'data/zones/authored/'+zoneId+'.json':'data/locations/'+locationId+'.json';
    const definition=read(path.join(root,file));
    const clearance=visualClearance(profile,catalog.relief,definition,{publishedPose:true});
    const paintedRoutes=presentationRoads(profile,layout,catalog.sourceHash);
    const painted=paintedRoutes===profile.roads?clearance:visualClearance({...profile,roads:paintedRoutes},catalog.relief,definition,{publishedPose:true});
    const placements=new Map((profile.placements||[]).map(row=>[row.id,row]));
    const containers=new Set((definition.containers||[]).map(row=>row.visualObjectId).filter(Boolean));
    const roadObjects=[];
    for (const row of definition.objects||[]) {
      if (!row.position || !clearanceSubject(row) || placements.get(row.id)?.remove) continue;
      const {x,z}=row.position, planned=placements.get(row.id), envelope=clearance.bounds.get(row.id);
      if (planned&&Math.hypot(planned.x-x,planned.z-z)>.002) defects.push({zone:zoneId,id:row.id,kind:'saved-authored-pose-differs'});
      if (!envelope) defects.push({zone:zoneId,id:row.id,kind:'missing-native-envelope'});
      const hit=clearance.intersections(row,x,z);
      if (hit.structure) defects.push({zone:zoneId,id:row.id,kind:'structural-intersection'});
      if (clearance.wet(row,x,z)) defects.push({zone:zoneId,id:row.id,kind:'water-intersection'});
      if (optionalScatter(row,containers)&&!nativeGroundSupport(profile,catalog.relief,row,row.position,envelope)) {
        defects.push({zone:zoneId,id:row.id,kind:'unsupported-rigid-decoration'});
      }
      if (hit.road||painted!==clearance&&painted.intersections(row,x,z).road) {
        roadObjects.push({id:row.id,position:row.position,footprint:row.footprint,envelope,protectedResource:row.resourceType||null});
      }
      objects++;
    }
    if (roadObjects.length) {
      verifyGeneratedSectorProfile(profile);
      roadJobs.push({zoneId,locationId,sourceHash:catalog.sourceHash,objects:roadObjects,profile});
    }
    zones++;
  }
  assert.equal(zones,196,'Incomplete world geometry clearance verification');
  return {zones,objects,defects,roadJobs};
}

function check() {
  const prepare=process.argv[2]==='--prepare-native'?process.argv[3]:null;
  assert(prepare?process.argv.length===4:process.argv.length===2,'Use --prepare-native <request.json> or run the visual audit without arguments');
  const native=nativeReceipt(prepare),{zones,objects,defects,roadJobs}=collect();
  const needed=[],measured=[],reviewed=[];
  for (const job of roadJobs) {
    const run=spawnSync(process.execPath,['--max-old-space-size=850',__filename,'--road-owner'],{
      input:JSON.stringify({...job,native:native.profiles.get(job.zoneId)}),encoding:'utf8',windowsHide:true,maxBuffer:16*1024*1024
    });
    if (run.error||run.status!==0) {
      defects.push({zone:job.zoneId,kind:'saved-road-audit-unavailable',reason:String(run.error||run.stderr||run.stdout).slice(0,1000)});
      continue;
    }
    const report=JSON.parse(run.stdout);
    measured.push(report);
    const ambiguous=[];
    for (const row of report.cases) {
      if (row.gap!==null&&row.gap<=0) defects.push({zone:job.zoneId,id:row.id,kind:'native-road-capsule-obstruction',gap:row.gap});
      if (!row.paint.some(mask=>mask.peakRed)) continue;
      if (!row.exact) { ambiguous.push(row.id); continue; }
      const peak=Math.max(0,...row.exact.map(mask=>Math.max(mask.peakRed,mask.colliderPeakRed)));
      if (!peak) continue;
      const protectedResource=job.objects.find(object=>object.id===row.id).protectedResource;
      const evidence=native.reviews.get(job.zoneId+'/'+row.id);
      const bearing=row.support?.samples&&row.support.maximumAir<=.35&&row.support.maximumEmbed<=.35;
      const clear=row.gap===null||row.gap>0;
      const allowedKind=peak<128?'feather':protectedResource&&row.exact.every(mask=>!mask.groundCorePixels&&mask.colliderPeakRed<128)?'raised-resource':null;
      const signature=roadObservation(row,report.sceneSHA256,report.groundSHA256,report.routeSHA256);
      if (allowedKind&&bearing&&clear&&evidence?.kind===allowedKind&&evidence.observationSHA256===signature) {
        reviewed.push({zone:job.zoneId,id:row.id,kind:allowedKind,peakRed:peak});
      } else {
        defects.push({zone:job.zoneId,id:row.id,kind:peak<128?'native-road-feather-contact':'native-road-projected-contact',peakRed:peak,
          protectedResource,allowedKind,bearing,observationSHA256:signature});
      }
    }
    if (ambiguous.length) needed.push({zoneId:report.zoneId,locationId:report.locationId,sceneSHA256:report.sceneSHA256,objectIds:ambiguous});
  }
  const foundReviews=new Set(reviewed.map(row=>row.zone+'/'+row.id));
  for (const [key,observation] of native.reviews) {
    if (!foundReviews.has(key)) defects.push({zone:observation.zoneId,id:observation.id,kind:'reviewed-native-contact-drift'});
  }
  if (prepare) fs.writeFileSync(prepare,JSON.stringify({schema:'roa.savedClearanceFootprintRequest.v1',zones:needed},null,2)+'\n');
  const summary={status:defects.length||needed.length?'OPEN':'PASS',zones,nativeObjects:objects,roadOwners:roadJobs.length,
    savedRoadCases:measured.reduce((count,row)=>count+row.cases.length,0),needsNative:needed,reviewed,defects};
  if (process.env.ROA_VISUAL_CLEARANCE_REPORT) fs.writeFileSync(process.env.ROA_VISUAL_CLEARANCE_REPORT,JSON.stringify({...summary,measured},null,2)+'\n');
  console.log(JSON.stringify(summary));
  if (!prepare) assert(!defects.length&&!needed.length,'Visual clearance has measured defects or needs a current Unity footprint receipt. Run with --prepare-native to record the exact saved scene selection.');
}

if (process.argv[2]==='--road-owner') {
  inspectRoadOwner(JSON.parse(fs.readFileSync(0,'utf8'))).then(report=>console.log(JSON.stringify(report))).catch(error=>{
    console.error(error.stack);
    process.exitCode=1;
  });
}
else if (process.argv[2]==='--bundle-native') {
  assert.equal(process.argv.length,4,'Use --bundle-native <bundle.json>');
  bundleNative(process.argv[3]);
}
else check();
