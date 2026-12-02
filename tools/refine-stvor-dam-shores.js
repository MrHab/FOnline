'use strict';
// Only the three retired Stvor crossing owners are exported/refined here.
const fs=require('node:fs'),path=require('node:path'),assert=require('node:assert/strict'),crypto=require('node:crypto');
const root=path.resolve(__dirname,'..'),work='D:/FOnline-work-runtime/dam-cleanup-oct24';
const ZONES=['z_09_13','z_10_13','z_10_14'],SCHEMA='roa.stvorDamCleanupNativeRefinement.v1';
const sha=v=>crypto.createHash('sha256').update(typeof v==='string'||Buffer.isBuffer(v)?v:JSON.stringify(v)).digest('hex');
const files={input:work+'/ground-input.json',request:work+'/ground-request.json',export:work+'/ground-export.json'};
const main='data/kromka/sector-surfaces.json',mirror='unity-client/Assets/Resources/RealmOfAshes/SectorSurfaces.json',RELIEF='RealmOfAshes/StvorGroundRelief';
function fingerprint(p){return sha({sourceReliefResource:p.sourceReliefResource,visibleShore:p.visibleShore,groundLattice:p.groundLattice,surfacePatches:p.surfacePatches,physicalShore:p.physicalShore,roadBankContactWalls:p.roadBankContactWalls,roadBankContactFootings:p.roadBankContactFootings});}
function bindRelief(){
 const bytes=fs.readFileSync(path.join(root,main)),c=JSON.parse(bytes),asset='unity-client/Assets/Resources/'+RELIEF+'.asset',meta=asset+'.meta';
 const script=/m_Script: (\{[^\r\n]+\})/.exec(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/RealmOfAshes/GlobalMapRelief.asset'),'utf8'));assert(script);
 const f=c.relief;assert(f.heights.every(v=>Number.isFinite(v)&&Math.fround(v)===v),'Canonical relief must consist of exact Float32 values');
 const header=`%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n--- !u!114 &11400000\nMonoBehaviour:\n  m_ObjectHideFlags: 0\n  m_CorrespondingSourceObject: {fileID: 0}\n  m_PrefabInstance: {fileID: 0}\n  m_PrefabAsset: {fileID: 0}\n  m_GameObject: {fileID: 0}\n  m_Enabled: 1\n  m_EditorHideFlags: 0\n  m_Script: ${script[1]}\n  m_Name: StvorGroundRelief\n  m_EditorClassIdentifier: Assembly-CSharp::RealmOfAshes.World.RoaGlobalMapRelief\n  SamplesX: ${f.samplesX}\n  SamplesY: ${f.samplesY}\n  WidthPoints: ${f.width}\n  HeightPoints: ${f.depth}\n  Heights:\n`;
 const text=header+f.heights.map(v=>'  - '+v+'\n').join('');
 for(const file of [main,mirror]){const dst=path.join(work,'pre-relief-binding',file);fs.mkdirSync(path.dirname(dst),{recursive:true});if(!fs.existsSync(dst))fs.copyFileSync(path.join(root,file),dst);}
 if(fs.existsSync(path.join(root,asset)))assert.equal(fs.readFileSync(path.join(root,asset),'utf8'),text,'Existing dedicated relief differs');else fs.writeFileSync(path.join(root,asset),text);
 if(!fs.existsSync(path.join(root,meta)))fs.writeFileSync(path.join(root,meta),`fileFormatVersion: 2\nguid: ${sha('roa.stvorGroundRelief.canonicalResource.v1').slice(0,32)}\nNativeFormatImporter:\n  externalObjects: {}\n  mainObjectFileID: 11400000\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n`);
 for(const p of c.profiles)if(ZONES.includes(p.zoneId))p.sourceReliefResource=RELIEF;
 const {sourceHash:unused,...body}=c;c.sourceHash=sha(body);const output=JSON.stringify(c)+'\n';for(const file of [main,mirror])fs.writeFileSync(path.join(root,file),output);
 for(const id of ZONES){const file=path.join(root,`data/zones/authored/${id}.json`),def=JSON.parse(fs.readFileSync(file));def.sectorSurfaceVersion=c.sourceHash;fs.writeFileSync(file,JSON.stringify(def,null,2)+'\n');}
 console.log(JSON.stringify({asset,resource:RELIEF,samples:f.heights.length,fieldSHA256:sha(f),sourceHash:c.sourceHash}));return c;
}
function verifyMarker(c){
 const m=c.stvorDamCleanupNativeRefinement;if(!m)return false;
 assert.equal(m.schema,SCHEMA);assert.deepEqual(m.zones.map(r=>r.zoneId),ZONES);
 assert.equal(m.reliefAssetSHA256,sha(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/'+RELIEF+'.asset'))),'Dedicated native relief changed');
 const L=require('../src/server/sector-ground-lattice');assert.equal(m.geometryHash,L.geometryHash(c));
 const engineering=require('../data/kromka/sector-engineering.json');
 for(const row of m.zones){const p=c.profiles.find(p=>p.zoneId===row.zoneId);assert(p.hasGroundLattice&&p.surfacePatches?.length&&p.physicalShore?.length);assert.equal(sha(engineering.surfaceRefinements.find(r=>r.zone===row.zoneId)),row.recipeSHA256,'Refinement recipe changed '+row.zoneId);assert.equal(fingerprint(p),row.fingerprint,'Refined Stvor geometry changed '+p.zoneId);}
 return true;
}
function prepare(){
 const c=JSON.parse(fs.readFileSync(path.join(root,main))),shore=require('./lib/sector-shore');
 for(const id of ZONES){const p=c.profiles.find(p=>p.zoneId===id);assert(!p.hasGroundLattice&&!p.surfacePatches?.length,'Export needs the uncached cleanup candidate');p.visibleShore=shore.visibleShore(p,c.relief);}
 fs.mkdirSync(work,{recursive:true});fs.writeFileSync(files.input,JSON.stringify(c)+'\n');
 const input=fs.readFileSync(files.input),request=require('./build-sector-ground-lattices').requestFor(input,ZONES);fs.writeFileSync(files.request,JSON.stringify(request));
 console.log(JSON.stringify({ready:true,...files,zoneIds:ZONES,geometryHash:request.geometryHash,codeHash:request.codeHash}));return request;
}
function apply(){
 const L=require('../src/server/sector-ground-lattice'),B=require('./build-sector-ground-lattices'),R=require('./lib/sector-surface-refinements'),W=require('./lib/sector-wet-retained'),banks=require('./lib/sector-road-bank');
 let liveBytes=fs.readFileSync(path.join(root,main)),inputBytes=fs.readFileSync(files.input),input=JSON.parse(inputBytes),request=JSON.parse(fs.readFileSync(files.request));const c=JSON.parse(liveBytes);liveBytes=null;
 if(verifyMarker(c)){const unchanged={unchanged:true,schema:SCHEMA,sourceHash:c.sourceHash};console.log(JSON.stringify(unchanged));return unchanged;}
 B.assertRequest(inputBytes,request);assert.deepEqual(request.zoneIds,ZONES);const cache=B.cacheFor(request,JSON.parse(fs.readFileSync(files.export)));
 const top=v=>Object.fromEntries(Object.entries(v).filter(([key])=>key!=='profiles'));
 assert.equal(sha(top(input)),sha(top(c)),'Live catalogue metadata changed while Unity exported');
 const sourceShores=new Map();for(const p of c.profiles){const source=input.profiles.find(q=>q.zoneId===p.zoneId);assert(source);if(ZONES.includes(p.zoneId)){sourceShores.set(p.zoneId,source.visibleShore);assert.equal(sha({...source,visibleShore:p.visibleShore}),sha(p),'Live cleanup owner changed during export '+p.zoneId);}else assert.equal(sha(source),sha(p),'Live foreign profile changed during export '+p.zoneId);}
 input=null;inputBytes=null;request.profiles=null;request.relief=null;if(global.gc)global.gc();
 const retained=new Map(c.profiles.filter(p=>!ZONES.includes(p.zoneId)).map(p=>[p.zoneId,sha(p)])),engineering=require('../data/kromka/sector-engineering.json');
 const report={schema:SCHEMA,geometryHash:request.geometryHash,codeHash:request.codeHash,zones:[],retainedOtherProfiles:retained.size,nativeAccepted:false,worldAccepted:false};
 for(const id of ZONES){const p=c.profiles.find(p=>p.zoneId===id),recipe=engineering.surfaceRefinements.find(r=>r.zone===id);assert(recipe&&recipe.nativeWetContour);p.visibleShore=sourceShores.get(id);p.groundLattice=cache.zones.find(z=>z.zoneId===id);p.hasGroundLattice=true;
  const patches=R.buildSurfacePatches(p,c.relief,recipe);assert(patches.validation.ok&&(!recipe.bankBand||patches.serializedValidation?.ok));p.surfacePatches=patches.cells;
  const shore=W.buildRetainedWetContour(p,c.relief);p.physicalShore=shore.edges;assert(p.physicalShore.length,'Empty actual retained wet contour '+id);
  if(p.roadBankWalls?.length){p.roadBankContactWalls=banks.fitRoadBankContactWalls(p);p.hasRoadBankContactWalls=true;p.roadBankContactFootings=banks.buildRoadBankContactFootings(p);p.hasRoadBankContactFootings=true;}
  report.zones.push({zoneId:id,fingerprint:fingerprint(p),latticeVertexSHA256:sha(p.groundLattice.vertexBits),patches:p.surfacePatches.length,physicalShore:p.physicalShore.length,recipeSHA256:sha(recipe)});
  if(global.gc)global.gc();
 }
 c.groundLatticeZones=[...new Set([...c.groundLatticeZones,...ZONES])].sort();
 for(const p of c.profiles)if(!ZONES.includes(p.zoneId))assert.equal(sha(p),retained.get(p.zoneId),'Foreign profile changed '+p.zoneId);
 assert.equal(L.geometryHash(c),request.geometryHash);L.assertCatalog(c,{expectedZones:c.groundLatticeZones});
 c.stvorDamCleanupNativeRefinement={schema:SCHEMA,geometryHash:request.geometryHash,reliefAssetSHA256:sha(fs.readFileSync(path.join(root,'unity-client/Assets/Resources/'+RELIEF+'.asset'))),zones:report.zones};assert(verifyMarker(c));const{sourceHash:old,...body}=c;c.sourceHash=sha(body);
 const backup=work+'/pre-native-refinement';for(const file of [main,mirror,...ZONES.map(id=>`data/zones/authored/${id}.json`)]){const dst=path.join(backup,file);fs.mkdirSync(path.dirname(dst),{recursive:true});if(!fs.existsSync(dst))fs.copyFileSync(path.join(root,file),dst);}
 // Verify the existing relocated lair against the completed candidate mesh.
 const modulePath=require.resolve('../data/kromka/sector-surfaces.json');if(require.cache[modulePath])require.cache[modulePath].exports=c;else{const Module=require('node:module'),entry=new Module(modulePath);entry.filename=modulePath;entry.loaded=true;entry.exports=c;require.cache[modulePath]=entry;}
 const placement=require('./lib/lair-placement'),a=require('../data/kromka/open-world-alife.json').lairAnchors.find(a=>a.id==='lair_z_10_14_0'),context=placement.context(a.locationId);assert.equal(placement.geometry(context,a,[],a.speciesId),'');assert(placement.habitat(context,a,a.speciesId));report.lair={...a,geometry:'',habitat:true};
 const text=JSON.stringify(c)+'\n';for(const file of [main,mirror])fs.writeFileSync(path.join(root,file),text);
 for(const id of ZONES){const file=path.join(root,`data/zones/authored/${id}.json`),original=fs.readFileSync(file,'utf8'),def=JSON.parse(original);def.sectorSurfaceVersion=c.sourceHash;fs.writeFileSync(file,JSON.stringify(def,null,2)+'\n');}
 report.sourceHash=c.sourceHash;fs.writeFileSync(work+'/native-refinement-report.json',JSON.stringify(report,null,2));console.log(JSON.stringify(report,null,2));return report;
}
if(require.main===module){try{if(process.argv[2]==='prepare')prepare();else if(process.argv[2]==='apply')apply();else if(process.argv[2]==='bind-relief')bindRelief();else throw Error('Usage: node tools/refine-stvor-dam-shores.js bind-relief|prepare|apply');}catch(e){console.error(e.stack);process.exitCode=1;}}
module.exports={prepare,apply,bindRelief,verifyMarker,fingerprint,SCHEMA};
